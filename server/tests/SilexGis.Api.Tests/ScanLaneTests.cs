// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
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
            ["ActivityLog:Profile"] = "Full",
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
        await using var scans = await bench.StartWorkerAsync<ScanJobWorker>();
        await tiling.Reached;

        // Asked for after the scan, and done while the scan's worker has not answered: a removal of
        // test data nobody made, which is the least there is to do on that lane.
        var other = await QueueAsync(ProcessingJobKinds.TestDataRemove, JsonSerializer.Serialize(new { runId = Guid.CreateVersion7() }));
        await using var terrain = await bench.StartWorkerAsync<TerrainProcessingJobWorker>();
        await ScanBench.UntilAsync(async () => (await JobAsync(other)).Status == ProcessingJobStatus.Succeeded, "the other long work was not done");
        (await UploadAsync(scan)).Status.ShouldBe(SurveyUploadStatus.Running);

        tiling.Release();
        await ScanBench.UntilAsync(async () => (await UploadAsync(scan)).Status == SurveyUploadStatus.Succeeded, "the scan was not finished");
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

        await using var scans = await bench.StartWorkerAsync<ScanJobWorker>();
        await ScanBench.UntilAsync(
            async () => (await UploadAsync(id)).Status is not (SurveyUploadStatus.Queued or SurveyUploadStatus.Running), "the run did not end");
        (await UploadAsync(id)).Status.ShouldBe(ends);
    }

    // ---- a database away for a moment ----

    /// <summary>What a run writes once the worker has finished the step, and before the step counts as done.</summary>
    public enum Storing
    {
        /// <summary>What the worker's program said, on the upload.</summary>
        WhatTheToolSaid,

        /// <summary>The products' rows, their bytes being in the store already.</summary>
        TheProducts,

        /// <summary>The end of the step, the products being recorded already.</summary>
        TheStepsEnd,
    }

    [Theory(Timeout = 600_000)]
    [InlineData(Storing.WhatTheToolSaid)]
    [InlineData(Storing.TheProducts)]
    [InlineData(Storing.TheStepsEnd)]
    public async Task A_finished_step_is_kept_when_the_database_goes_away_while_it_is_stored(Storing when)
    {
        var id = await bench.SendCloudAsync();
        var jobId = await bench.QueuedJobAsync(id);
        var tiling = bench.Worker.Hold(Py3dtilesTileStep.StepId);
        var failures = 0;
        var over = false;
        await using var scans = await bench.StartWorkerAsync<ScanJobWorker>(statement =>
        {
            if (Volatile.Read(ref over) && statement.Contains(StatementOf(when), StringComparison.Ordinal) && failures++ == 0)
            {
                throw Away();
            }
        });
        var directory = await tiling.Reached;
        await UntilTheRunWaitsAsync(id);
        Volatile.Write(ref over, true);
        tiling.Release();
        await ScanBench.UntilAsync(async () => (await JobAsync(jobId)).NotBefore is not null, "the job was not put back");

        // The hours the worker spent are still there, and nobody is told anything.
        failures.ShouldBe(1);
        var waiting = await JobAsync(jobId);
        (waiting.Status, waiting.Attempts).ShouldBe((ProcessingJobStatus.Queued, 1));
        File.Exists(Path.Combine(directory, "result.json")).ShouldBeTrue();
        (await bench.StepRunsAsync(id))[^1].Status.ShouldBe(ScanStepRunStatus.Running);
        var upload = await UploadAsync(id);
        (upload.Status, upload.ErrorCode).ShouldBe((SurveyUploadStatus.Running, null));

        await AtOnceAsync(jobId);
        await ScanBench.UntilAsync(async () => (await JobAsync(jobId)).Status == ProcessingJobStatus.Succeeded, "the run was not taken up again");
        (await UploadAsync(id)).Status.ShouldBe(SurveyUploadStatus.Succeeded);
        bench.Worker.Steps.ShouldBe([PointCloudEstimateStep.StepId, Py3dtilesTileStep.StepId]);
        (await bench.StepRunsAsync(id)).Select(r => (r.StepId, r.Status)).ShouldBe(
            [(PointCloudEstimateStep.StepId, ScanStepRunStatus.Succeeded), (Py3dtilesTileStep.StepId, ScanStepRunStatus.Succeeded)]);
        var tiles = (await bench.ArtefactsAsync(id)).Where(a => a.Kind == ScanArtifactKind.PointCloudTiles).ShouldHaveSingleItem();
        (await bench.ReadAsync(db => db.StoredFiles.CountAsync(f => f.StoragePath.EndsWith(".zip")
            && db.ScanArtifacts.Any(a => a.SurveyUploadId == id && a.FileId == f.Id)))).ShouldBe(1);
        bench.StoredFiles(".zip").ShouldHaveSingleItem();
        tiles.SizeBytes.ShouldBe(ScanBench.Tiles.LongLength);
        bench.JobDirectories.ShouldBeEmpty();

        // The attempt that was put back is not an end: the job is logged once, as done, in two attempts.
        var act = await bench.ActOfAsync(jobId);
        (act.Status, act.Data).ShouldBe(((short)200, """{"attempts": 2}"""));
    }

    [Fact(Timeout = 600_000)]
    public async Task A_connection_the_database_ends_in_the_middle_of_a_write_is_one_of_those_moments()
    {
        var id = await bench.SendCloudAsync();
        var jobId = await bench.QueuedJobAsync(id);
        var ended = 0;
        await using var scans = await bench.StartWorkerAsync<ScanJobWorker>(statement =>
        {
            if (bench.Worker.Taken > 0 && statement.Contains("INSERT INTO scan_artifacts", StringComparison.Ordinal) && ended++ == 0)
            {
                // As a database that is restarted does it, to whoever is in a transaction.
                using var other = new NpgsqlConnection(postgres.ConnectionString);
                other.Open();
                using var end = new NpgsqlCommand(
                    """
                    SELECT count(pg_terminate_backend(pid)) FROM pg_stat_activity
                    WHERE datname = current_database() AND pid <> pg_backend_pid() AND state = 'idle in transaction'
                    """, other);
                end.ExecuteScalar().ShouldBe(1L);
            }
        });
        await ScanBench.UntilAsync(async () => (await JobAsync(jobId)).NotBefore is not null, "the job was not put back");
        (await UploadAsync(id)).Status.ShouldBe(SurveyUploadStatus.Running);

        await AtOnceAsync(jobId);
        await ScanBench.UntilAsync(async () => (await UploadAsync(id)).Status == SurveyUploadStatus.Succeeded, "the scan was not finished");
        bench.Worker.Steps.ShouldBe([PointCloudEstimateStep.StepId, Py3dtilesTileStep.StepId]);
    }

    [Fact(Timeout = 600_000)]
    public async Task A_database_that_goes_away_every_time_ends_the_run_as_failed_and_says_so_once()
    {
        var told = await FailureNoticesAsync();
        var id = await bench.SendCloudAsync();
        var jobId = await bench.QueuedJobAsync(id);
        await bench.ReadAsync(db => db.ProcessingJobs.Where(j => j.Id == jobId)
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.Attempts, ScanJobWorker.LostRunnersAllowed - 2)));
        var failures = 0;
        await using var scans = await bench.StartWorkerAsync<ScanJobWorker>(statement =>
        {
            if (bench.Worker.Taken > 0 && statement.Contains("INSERT INTO scan_artifacts", StringComparison.Ordinal))
            {
                failures++;
                throw Away();
            }
        });
        await ScanBench.UntilAsync(async () => (await JobAsync(jobId)).NotBefore is not null, "the job was not put back");
        (await FailureNoticesAsync()).ShouldBe(told);

        await AtOnceAsync(jobId);
        await ScanBench.UntilAsync(async () => (await JobAsync(jobId)).Status == ProcessingJobStatus.Failed, "the run was not ended");
        failures.ShouldBe(2);
        (await JobAsync(jobId)).Attempts.ShouldBe(ScanJobWorker.LostRunnersAllowed);
        var upload = await UploadAsync(id);
        (upload.Status, upload.ErrorCode).ShouldBe((SurveyUploadStatus.Failed, SurveyPipelineFailures.Unexpected));
        (await bench.StepRunsAsync(id)).ShouldHaveSingleItem().Status.ShouldBe(ScanStepRunStatus.Failed);
        (await FailureNoticesAsync()).ShouldBe(told + 1);
        bench.JobDirectories.ShouldBeEmpty();
        (await bench.ActOfAsync(jobId)).Status.ShouldBe((short)500);
    }

    [Fact(Timeout = 600_000)]
    public async Task A_run_another_process_has_taken_over_is_not_logged_as_ended_by_the_one_that_lost_it()
    {
        var tiling = bench.Worker.Hold(Py3dtilesTileStep.StepId);
        var id = await bench.SendCloudAsync();
        var jobId = await bench.QueuedJobAsync(id);
        await using var scans = await bench.StartWorkerAsync<ScanJobWorker>();
        await tiling.Reached;
        await UntilTheRunWaitsAsync(id);

        // The other process took the job up as its next attempt, and has ended it since.
        await bench.ReadAsync(db => db.ProcessingJobs.Where(j => j.Id == jobId).ExecuteUpdateAsync(s => s
            .SetProperty(j => j.Attempts, 2)
            .SetProperty(j => j.Status, ProcessingJobStatus.Succeeded)
            .SetProperty(j => j.LeaseExpiresAt, (DateTimeOffset?)null)));

        // This one goes on to the next scan, and so is through with the job it lost.
        var next = await bench.SendCloudAsync();
        var nextJob = await bench.QueuedJobAsync(next);
        await ScanBench.UntilAsync(async () => (await UploadAsync(next)).Status == SurveyUploadStatus.Succeeded, "the next scan was not processed");
        (await bench.ActOfAsync(nextJob)).Status.ShouldBe((short)200);
        (await bench.ActsOfAsync(jobId)).ShouldBeEmpty();
    }

    [Fact]
    public void Only_a_scans_run_and_only_for_the_database_is_taken_up_again_by_itself()
    {
        using var scope = bench.Factory.Services.CreateScope();
        var handlers = scope.ServiceProvider.GetServices<IProcessingJobHandler>().ToList();
        var scan = handlers.Single(h => h.Kind == ProcessingJobKinds.PointCloudPipeline);
        var compile = handlers.Single(h => h.Kind == ProcessingJobKinds.SurveyUploadPipeline);
        var often = Tried(ScanJobWorker.LostRunnersAllowed - 1);

        scan.RunsAgainAfter(often, Away(), CancellationToken.None).ShouldBeTrue();
        scan.RunsAgainAfter(often, new DbUpdateException("not saved", Away()), CancellationToken.None).ShouldBeTrue();
        scan.RunsAgainAfter(Tried(ScanJobWorker.LostRunnersAllowed), Away(), CancellationToken.None).ShouldBeFalse();
        scan.RunsAgainAfter(often, Away(), new CancellationToken(canceled: true)).ShouldBeFalse();

        // Neither another passing failure nor a database that has answered, and said no.
        scan.RunsAgainAfter(often, new IOException("disk full"), CancellationToken.None).ShouldBeFalse();
        scan.RunsAgainAfter(often, new TimeoutException(), CancellationToken.None).ShouldBeFalse();
        scan.RunsAgainAfter(
            often, new DbUpdateException("not saved", new PostgresException("duplicate", "ERROR", "ERROR", PostgresErrorCodes.UniqueViolation)), CancellationToken.None)
            .ShouldBeFalse();

        compile.RetriesPassingFailures.ShouldBeFalse();
        compile.RunsAgainAfter(Tried(1), Away(), CancellationToken.None).ShouldBeFalse();

        static ProcessingJob Tried(int attempts) => new() { Kind = ProcessingJobKinds.PointCloudPipeline, Payload = "{}", Attempts = attempts };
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
        await using var scans = await bench.StartWorkerAsync<ScanJobWorker>();
        await ScanBench.UntilAsync(() => Task.FromResult(!Directory.Exists(left)), "the directory was not removed");

        // And goes on doing so: not only when the application starts.
        left = Leftover(bench.HandoffRoot, $"{Guid.CreateVersion7():N}-py3dtiles-tile-0a1b2c3d");
        await ScanBench.UntilAsync(() => Task.FromResult(!Directory.Exists(left)), "the later directory was not removed");
    }

    [Fact(Timeout = 600_000)]
    public async Task A_run_lost_after_the_look_at_start_is_taken_back_though_the_queue_is_set_to_look_only_then()
    {
        await using var once = await ScanBench.StartAsync(postgres, "scanonce", new Dictionary<string, string?>
        {
            ["Jobs:PollSeconds"] = "1",
            ["Jobs:SweepSeconds"] = "0",
        });
        var lost = await once.SendCloudAsync();
        var lostJob = await once.QueuedJobAsync(lost);
        await once.ReadAsync(db => db.SurveyUploads.Where(u => u.Id == lost)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.Status, SurveyUploadStatus.Running)));

        // The application was away for less than the run's lease.
        await once.ReadAsync(db => db.ProcessingJobs.Where(j => j.Id == lostJob).ExecuteUpdateAsync(s => s
            .SetProperty(j => j.Status, ProcessingJobStatus.Running)
            .SetProperty(j => j.Attempts, 1)
            .SetProperty(j => j.LeaseExpiresAt, DateTimeOffset.UtcNow.AddSeconds(20))));
        var waiting = await once.SendCloudAsync();
        await using var scans = await once.StartWorkerAsync<ScanJobWorker>();

        foreach (var id in new[] { lost, waiting })
        {
            await ScanBench.UntilAsync(
                async () => (await UploadAsync(id)).Status == SurveyUploadStatus.Succeeded, "a scan was not processed",
                TimeSpan.FromSeconds(JobQueueOptions.DefaultSweepSeconds + 60));
        }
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

    /// <summary>What the database's driver says when the database does not answer.</summary>
    private static NpgsqlException Away() => new("the database did not answer", new TimeoutException());

    private static string StatementOf(Storing when) => when switch
    {
        Storing.WhatTheToolSaid => "log_tail",
        Storing.TheProducts => "INSERT INTO scan_artifacts",
        _ => "UPDATE scan_step_runs",
    };

    /// <summary>Until the step's request is with the worker, so that no write of the step's beginning is still to come.</summary>
    private Task UntilTheRunWaitsAsync(Guid id) => ScanBench.UntilAsync(
        async () => (await bench.StepRunsAsync(id))[^1] is { StepId: Py3dtilesTileStep.StepId, DeadlineAt: not null }, "the step was not handed over");

    /// <summary>Ends the pause a job that was put back waits out.</summary>
    private Task AtOnceAsync(long job) => bench.ReadAsync(db => db.ProcessingJobs.Where(j => j.Id == job)
        .ExecuteUpdateAsync(s => s.SetProperty(j => j.NotBefore, (DateTimeOffset?)null)));

    private async Task SweepAsync()
    {
        await using var scope = bench.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ScanStepRuns>().SweepAsync(CancellationToken.None);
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
