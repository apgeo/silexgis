// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Scans;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Scans;
using SilexGis.Infrastructure.TestData;

namespace SilexGis.Api.Tests;

/// <summary>
/// Scans as a line of work of their own in the queue: they hold up nothing but each other, what a
/// lost run leaves behind is cleared up, and whatever wants a scan gone asks its run to stop first.
/// </summary>
public sealed class ScanLaneTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private readonly string hdmappingRoot = Path.Combine(TestScratch.Root, $"silexgis-test-scanlane-hd-{Guid.NewGuid():N}");
    private ScanBench bench = null!;

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(hdmappingRoot);
        bench = await ScanBench.StartAsync(postgres, "scanlane", new Dictionary<string, string?>
        {
            ["Scans:PickupSeconds"] = "20",
            // A second hand-off directory, as an installation with both workers has. Nothing here
            // gives the program behind it anything to do.
            ["Scans:HdmappingHandoffRoot"] = hdmappingRoot,
            ["Jobs:PollSeconds"] = "1",
            ["Jobs:SweepSeconds"] = "1",
        });
    }

    public async ValueTask DisposeAsync()
    {
        await bench.DisposeAsync();
        Directory.Delete(hdmappingRoot, recursive: true);
    }

    // ---- the lane ----

    [Fact]
    public async Task A_scan_waiting_for_its_worker_keeps_no_other_long_work_waiting()
    {
        var tiling = bench.Worker.Hold(Py3dtilesTileStep.StepId);
        var scan = await bench.SendCloudAsync();
        await using var scans = await RunningAsync<ScanJobWorker>();
        await tiling.Reached;

        // Asked for after the scan, and done while the scan's worker has not answered: a removal of
        // test data nobody made, which is the least there is to do on that lane.
        var other = await QueueAsync(ProcessingJobKinds.TestDataRemove, JsonSerializer.Serialize(new { runId = Guid.CreateVersion7() }));
        await using var terrain = await RunningAsync<TerrainProcessingJobWorker>();
        await UntilAsync(async () => (await JobAsync(other)).Status == ProcessingJobStatus.Succeeded, "the other long work was not done");
        (await UploadAsync(scan)).Status.ShouldBe(SurveyUploadStatus.Running);

        tiling.Release();
        await UntilAsync(async () => (await UploadAsync(scan)).Status == SurveyUploadStatus.Succeeded, "the scan was not finished");
    }

    [Theory]
    [InlineData(ScanJobWorker.LostRunnersAllowed - 1, SurveyUploadStatus.Succeeded)]
    [InlineData(ScanJobWorker.LostRunnersAllowed, SurveyUploadStatus.Failed)]
    public async Task A_run_is_taken_up_after_more_restarts_than_another_job_is_allowed(int lost, SurveyUploadStatus ends)
    {
        ScanJobWorker.LostRunnersAllowed.ShouldBeGreaterThan(JobRetry.MaxAttempts);
        var id = await bench.SendCloudAsync();
        var jobId = await bench.QueuedJobAsync(id);
        await bench.ReadAsync(db => db.SurveyUploads.Where(u => u.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.Status, SurveyUploadStatus.Running)));
        await bench.ReadAsync(db => db.ProcessingJobs.Where(j => j.Id == jobId).ExecuteUpdateAsync(s => s
            .SetProperty(j => j.Status, ProcessingJobStatus.Running)
            .SetProperty(j => j.Attempts, lost)
            .SetProperty(j => j.LeaseExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1))));

        await using var scans = await RunningAsync<ScanJobWorker>();
        await UntilAsync(
            async () => (await UploadAsync(id)).Status is not (SurveyUploadStatus.Queued or SurveyUploadStatus.Running), "the run did not end");
        (await UploadAsync(id)).Status.ShouldBe(ends);
    }

    [Fact]
    public async Task The_queues_page_shows_the_step_a_scan_is_in_and_nothing_of_the_scan()
    {
        await AuthHelper.CreateUserAsync(bench.Factory, GlobalRoles.Admin, $"scanlane-adm-{hdmappingRoot[^8..]}@t.local");
        using var admin = await AuthHelper.BearerClientAsync(bench.Factory, $"scanlane-adm-{hdmappingRoot[^8..]}@t.local");
        var tiling = bench.Worker.Hold(Py3dtilesTileStep.StepId);
        var id = await bench.SendCloudAsync();
        var run = await bench.StartRunAsync(id);
        await tiling.Reached;

        // Repository builds are switched off here, and it is answered all the same.
        var body = await admin.GetStringAsync("/api/v1/admin/pipelines/queue");
        var queue = JsonDocument.Parse(body).RootElement;
        queue.GetProperty("enabled").GetBoolean().ShouldBeFalse();
        var step = queue.GetProperty("runningScanSteps").EnumerateArray().ShouldHaveSingleItem();
        step.EnumerateObject().Select(p => p.Name).ShouldBe(["jobId", "stepId", "attempt", "startedAt"]);
        step.GetProperty("jobId").GetInt64().ShouldBe(run.JobId);
        step.GetProperty("stepId").GetString().ShouldBe(Py3dtilesTileStep.StepId);
        step.GetProperty("attempt").GetInt32().ShouldBe(1);
        queue.GetProperty("lanes").EnumerateArray().Single(l => l.GetProperty("lane").GetString() == "scans")
            .GetProperty("running").GetInt32().ShouldBeGreaterThanOrEqualTo(1);
        body.ShouldNotContain(id.ToString(), Case.Insensitive);
        body.ShouldNotContain(id.ToString("N"), Case.Insensitive);
        body.ShouldNotContain("Bench");

        tiling.Release();
        await run.Run;
        JsonDocument.Parse(await admin.GetStringAsync("/api/v1/admin/pipelines/queue")).RootElement
            .GetProperty("runningScanSteps").GetArrayLength().ShouldBe(0);
    }

    // ---- what a lost run leaves behind ----

    [Fact]
    public async Task What_no_run_wants_any_more_is_removed_and_what_is_not_the_applications_is_left()
    {
        var finished = await bench.SendCloudAsync();
        await bench.RunAsync(finished);
        string[] left =
        [
            Leftover(bench.HandoffRoot, $"{finished:N}-py3dtiles-tile-0a1b2c3d"),
            // From before a directory was named for its row, of a scan since deleted, on either side.
            Leftover(bench.HandoffRoot, $"{Guid.CreateVersion7():N}-py3dtiles-tile"),
            Leftover(hdmappingRoot, $"{Guid.CreateVersion7():N}-hdmapping-odometry-0a1b2c3d"),
        ];
        string[] others =
        [
            Leftover(bench.HandoffRoot, "lost+found"),
            Leftover(bench.HandoffRoot, $"{finished:N}"),
            Leftover(bench.HandoffRoot, "not-a-scan-but-a-name-long-enough-to-hold-one"),
        ];
        await SweepAsync();

        left.Where(Directory.Exists).ShouldBeEmpty();
        others.ShouldAllBe(d => Directory.Exists(d));
        foreach (var directory in others)
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task The_scans_worker_clears_up_by_itself()
    {
        var left = Leftover(hdmappingRoot, $"{Guid.CreateVersion7():N}-hdmapping-odometry-0a1b2c3d");
        await using var scans = await RunningAsync<ScanJobWorker>();
        await UntilAsync(() => Task.FromResult(!Directory.Exists(left)), "the directory was not removed");

        // And goes on doing so: not only when the application starts.
        left = Leftover(bench.HandoffRoot, $"{Guid.CreateVersion7():N}-py3dtiles-tile-0a1b2c3d");
        await UntilAsync(() => Task.FromResult(!Directory.Exists(left)), "the later directory was not removed");
    }

    [Fact]
    public async Task A_job_its_run_is_coming_back_for_is_left_with_the_worker()
    {
        var id = await bench.SendCloudAsync();
        var tiling = bench.Worker.Hold(Py3dtilesTileStep.StepId);
        var run = await bench.StartRunAsync(id);
        var directory = await tiling.Reached;
        await bench.RestartAsync(run);

        // The queue has the job back and nobody has taken it yet; the step's row is what says that
        // the worker's hours are still wanted.
        await SweepAsync();
        Directory.Exists(directory).ShouldBeTrue();
        tiling.WasCalledOff.ShouldBeFalse();
        await tiling.AnsweredAsync();
        await bench.RunAsync(id);
        bench.Worker.Steps.ShouldBe([PointCloudEstimateStep.StepId, Py3dtilesTileStep.StepId]);
        (await UploadAsync(id)).Status.ShouldBe(SurveyUploadStatus.Succeeded);
    }

    [Fact]
    public async Task A_directory_no_row_names_is_left_while_a_run_of_its_scan_is_under_way()
    {
        var id = await bench.SendCloudAsync();
        var tiling = bench.Worker.Hold(Py3dtilesTileStep.StepId);
        var run = await bench.StartRunAsync(id);
        var own = await tiling.Reached;

        // What an application from before the rows makes for the run it is carrying out.
        var unnamed = Leftover(bench.HandoffRoot, $"{id:N}-py3dtiles-tile");
        await SweepAsync();
        Directory.Exists(unnamed).ShouldBeTrue();
        Directory.Exists(own).ShouldBeTrue();

        tiling.Release();
        await run.Run;
        await SweepAsync();
        bench.JobDirectories.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_step_left_open_by_a_run_that_is_over_is_called_off_and_closed()
    {
        var id = await bench.SendCloudAsync();
        var tiling = bench.Worker.Hold(Py3dtilesTileStep.StepId);
        var run = await bench.StartRunAsync(id);
        var directory = await tiling.Reached;
        await bench.RestartAsync(run);
        await bench.StopAsync(id);
        await bench.ReadAsync(db => db.ProcessingJobs.Where(j => j.Id == run.JobId)
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, ProcessingJobStatus.Failed)));
        await SweepAsync();

        tiling.WasCalledOff.ShouldBeTrue();
        Directory.Exists(directory).ShouldBeFalse();
        var last = (await bench.StepRunsAsync(id))[^1];
        last.Status.ShouldBe(ScanStepRunStatus.Lost);
        last.FinishedAt.ShouldNotBeNull();

        // How the upload ended is not the clean-up's to say, nor whether somebody wanted it stopped.
        var upload = await UploadAsync(id);
        (upload.Status, upload.StopRequestedAt is null).ShouldBe((SurveyUploadStatus.Running, false));
    }

    // ---- taking test data away ----

    [Fact]
    public async Task Removing_test_data_stops_the_scans_of_it_first_and_tells_nobody()
    {
        var told = await FailureNoticesAsync();
        var waiting = await bench.SendCloudAsync();
        var waitingJob = await bench.QueuedJobAsync(waiting);
        var processed = await bench.SendCloudAsync();
        var tiling = bench.Worker.Hold(Py3dtilesTileStep.StepId);
        var run = await bench.StartRunAsync(processed);
        var directory = await tiling.Reached;

        var testData = await TestDataOfAsync(waiting, processed);
        await RemoveAsync(testData).WaitAsync(TimeSpan.FromSeconds(60));
        await run.Run.WaitAsync(TimeSpan.FromSeconds(20));

        tiling.WasCalledOff.ShouldBeTrue();
        Directory.Exists(directory).ShouldBeFalse();
        var row = await TestDataRunAsync(testData);
        (row.Status, row.Error).ShouldBe((TestDataRunStatus.Removed, null));
        (await bench.ReadAsync(db => db.SurveyUploads.CountAsync(u => u.Id == waiting || u.Id == processed))).ShouldBe(0);
        (await bench.ReadAsync(db => db.ProcessingJobs.CountAsync(j => j.Id == waitingJob))).ShouldBe(0);

        // The run ended as one that was stopped, before its rows went: its job is no failure.
        (await JobAsync(run.JobId)).Status.ShouldBe(ProcessingJobStatus.Succeeded);
        (await FailureNoticesAsync()).ShouldBe(told);
    }

    [Fact]
    public async Task A_removal_whose_scan_does_not_stop_removes_nothing_and_can_be_started_again()
    {
        // Its application went away in the middle of it: nobody is there to be asked.
        var id = await bench.SendCloudAsync();
        var tiling = bench.Worker.Hold(Py3dtilesTileStep.StepId);
        var run = await bench.StartRunAsync(id);
        await tiling.Reached;
        await bench.RestartAsync(run);

        var testData = await TestDataOfAsync(id);
        var removal = bench.Factory.Services.GetRequiredService<TestDataRemoval>();
        removal.ScanStopWait = TimeSpan.FromMilliseconds(300);
        (await Should.ThrowAsync<InvalidOperationException>(RemoveAsync(testData).WaitAsync(TimeSpan.FromSeconds(30))))
            .Message.ShouldBe(TestDataRemoval.ScansStillRunning);
        var failed = await TestDataRunAsync(testData);
        (failed.Status, failed.Error).ShouldBe((TestDataRunStatus.Failed, TestDataRemoval.RemovalFailedPrefix + TestDataRemoval.ScansStillRunning));
        var upload = await UploadAsync(id);
        (upload.Status, upload.StopRequestedAt is null, upload.StopRequestedBy).ShouldBe((SurveyUploadStatus.Running, false, null));

        // The queue comes to the run, which ends as it was asked to; then it can go.
        await bench.RunAsync(id);
        await bench.ReadAsync(db => db.TestDataRuns.Where(r => r.Id == testData)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, TestDataRunStatus.Removing)));
        await RemoveAsync(testData).WaitAsync(TimeSpan.FromSeconds(60));
        var removed = await TestDataRunAsync(testData);
        (removed.Status, removed.Error).ShouldBe((TestDataRunStatus.Removed, null));
        (await bench.ReadAsync(db => db.SurveyUploads.CountAsync(u => u.Id == id))).ShouldBe(0);
    }

    // ---- helpers ----

    private Task<int> FailureNoticesAsync() => bench.ReadAsync(db => db.Notifications.CountAsync(n =>
        n.TemplateKey == MessageTemplateCatalog.NotifySurveyUploadFailed));

    /// <summary>A directory as a run leaves one, with an input in it and no request.</summary>
    private static string Leftover(string root, string name)
    {
        var directory = Path.Combine(root, "jobs", name);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "input.laz"), "invented");
        return directory;
    }

    private async Task SweepAsync()
    {
        await using var scope = bench.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ScanStepRuns>().SweepAsync(CancellationToken.None);
    }

    /// <summary>Starts a worker of the queue as the application starts it, until it is disposed.</summary>
    private async Task<RunningWorker> RunningAsync<T>()
        where T : BackgroundService
    {
        var worker = ActivatorUtilities.CreateInstance<T>(bench.Factory.Services);
        await worker.StartAsync(CancellationToken.None);
        return new RunningWorker(worker);
    }

    private sealed class RunningWorker(BackgroundService worker) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await worker.StopAsync(CancellationToken.None);
            worker.Dispose();
        }
    }

    private static async Task UntilAsync(Func<Task<bool>> holds, string otherwise)
    {
        for (var waited = System.Diagnostics.Stopwatch.StartNew(); !await holds();)
        {
            waited.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(60), otherwise);
            await Task.Delay(100);
        }
    }

    private async Task<long> QueueAsync(string kind, string payload)
    {
        await using var scope = bench.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var job = new ProcessingJob { Kind = kind, Payload = payload };
        db.ProcessingJobs.Add(job);
        await db.SaveChangesAsync();
        return job.Id;
    }

    /// <summary>A run of the test-data generator being removed that listed these uploads and nothing else.</summary>
    private async Task<Guid> TestDataOfAsync(params Guid[] uploads)
    {
        await using var scope = bench.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var run = new TestDataRun { Profile = "{}", Status = TestDataRunStatus.Removing };
        db.TestDataRuns.Add(run);
        db.TestDataRows.AddRange(uploads.Select((id, i) => new TestDataRow
        {
            RunId = run.Id,
            TableName = "survey_uploads",
            RowId = id.ToString(),
            Sequence = i + 1,
        }));
        await db.SaveChangesAsync();
        return run.Id;
    }

    private Task RemoveAsync(Guid runId) =>
        bench.Factory.Services.GetRequiredService<TestDataRemoval>().RemoveAsync(runId, CancellationToken.None);

    private Task<TestDataRun> TestDataRunAsync(Guid id) => bench.ReadAsync(db => db.TestDataRuns.SingleAsync(r => r.Id == id));

    private Task<SurveyUpload> UploadAsync(Guid id) => bench.ReadAsync(db => db.SurveyUploads.SingleAsync(u => u.Id == id));

    private Task<ProcessingJob> JobAsync(long id) => bench.ReadAsync(db => db.ProcessingJobs.SingleAsync(j => j.Id == id));
}
