// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Scans;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Scans;
using SilexGis.Infrastructure.Storage;

namespace SilexGis.Api.Tests;

/// <summary>
/// Two scans processed at the same time: how many may start, that two runs of one scan never do, that
/// a worker is given one step at a time, and that each counts on no room the other is about to use.
/// </summary>
public sealed class ScansAtOnceTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const long AccountQuota = 1L << 30;
    private const long ScanCap = 2L << 30;

    /// <summary>Longer than a worker is given to pick up a job here.</summary>
    private static readonly TimeSpan AWhile = TimeSpan.FromSeconds(6);

    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);

    private readonly string hdmappingRoot = Path.Combine(TestScratch.Root, $"silexgis-test-twoscans-hd-{Guid.NewGuid():N}");
    private readonly ToldVolumes volumes = new();
    private ScanBench bench = null!;
    private CannedScanWorker hdmapping = null!;

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(hdmappingRoot);
        bench = await ScanBench.StartAsync(postgres, "twoscans", new Dictionary<string, string?>
        {
            ["Scans:RunsAtOnce"] = "2",
            ["Scans:PickupSeconds"] = "4",
            ["Scans:MaxTotalBytes"] = $"{ScanCap}",
            ["Scans:HdmappingHandoffRoot"] = hdmappingRoot,
            ["Files:DefaultUserQuotaBytes"] = $"{AccountQuota}",
            ["Jobs:PollSeconds"] = "1",
            ["Jobs:SweepSeconds"] = "1",
            ["ActivityLog:Profile"] = "Full",
        },
        services => services.AddSingleton<VolumeSpace>(volumes));
        CannedScanWorker.Announce(hdmappingRoot, [.. ScanWorkerHandoff.HdmappingWorkerSteps]);
        Directory.CreateDirectory(Path.Combine(hdmappingRoot, "defaults"));
        foreach (var file in Directory.GetFiles(Path.Combine(bench.HandoffRoot, "defaults")))
        {
            File.Copy(file, Path.Combine(hdmappingRoot, "defaults", Path.GetFileName(file)));
        }

        hdmapping = new CannedScanWorker(hdmappingRoot) { Answer = ScanBench.Answer };
    }

    public async ValueTask DisposeAsync()
    {
        await hdmapping.DisposeAsync();
        await bench.DisposeAsync();
        Directory.Delete(hdmappingRoot, recursive: true);
    }

    // ---- which run starts ----

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task As_many_scans_start_as_the_setting_says_and_the_next_when_one_has_ended(int atOnce)
    {
        long[] jobs = [await QueuedAsync(), await QueuedAsync(), await QueuedAsync()];

        // Asked by many at the same moment, as by more than one process of the application.
        var claims = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => ClaimAsync(atOnce))));
        claims.OfType<long>().Order().ShouldBe(jobs[..atOnce]);

        await EndAsync(jobs[0]);
        (await ClaimAsync(atOnce)).ShouldBe(jobs[atOnce]);
        (await ClaimAsync(atOnce)).ShouldBeNull();
    }

    [Fact]
    public async Task A_run_that_left_a_step_with_a_worker_goes_first_and_counts_until_it_is_back()
    {
        var older = await QueuedAsync();
        var (left, leftJob) = await LeftWithAWorkerAsync(Py3dtilesTileStep.StepId);

        // Its application is gone, and the queue does not know it yet: nothing starts in its place.
        await bench.ReadAsync(db => db.ProcessingJobs.Where(j => j.Id == leftJob).ExecuteUpdateAsync(s => s
            .SetProperty(j => j.Status, ProcessingJobStatus.Running)
            .SetProperty(j => j.LeaseExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1))));
        (await ClaimAsync(1)).ShouldBeNull();

        // Nor while it is back in the queue and has to wait there before it is tried again.
        await bench.ReturnToQueueAsync(leftJob);
        await NotBeforeAsync(leftJob, DateTimeOffset.UtcNow.AddMinutes(5));
        (await ClaimAsync(1)).ShouldBeNull();
        await NotBeforeAsync(leftJob, null);
        (await ClaimAsync(1)).ShouldBe(leftJob);
        (await ClaimAsync(1)).ShouldBeNull();
        await EndAsync(leftJob);
        await bench.ReadAsync(db => db.ScanStepRuns.Where(r => r.SurveyUploadId == left)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, ScanStepRunStatus.Succeeded)));
        (await ClaimAsync(1)).ShouldBe(older);
    }

    [Fact]
    public async Task Two_runs_that_were_under_way_both_go_on_when_the_setting_was_lowered_to_one()
    {
        // Each may need the worker that has the other's step, so neither can wait for the other to end.
        var (_, first) = await LeftWithAWorkerAsync(Py3dtilesTileStep.StepId);
        var (_, second) = await LeftWithAWorkerAsync(HdmappingOdometryStep.StepId);
        await QueuedAsync();
        (await ClaimAsync(1)).ShouldBe(first);
        (await ClaimAsync(1)).ShouldBe(second);
        (await ClaimAsync(1)).ShouldBeNull();
    }

    [Fact]
    public async Task A_run_waits_for_an_earlier_run_of_the_same_scan_and_holds_up_no_other_scan()
    {
        var id = await bench.SendCloudAsync();
        var first = await bench.QueuedJobAsync(id);
        await bench.StopAsync(id);
        await bench.RerunAsync(id, new { });
        var other = await QueuedAsync();

        (await ClaimAsync(2)).ShouldBe(first);
        (await ClaimAsync(2)).ShouldBe(other);
        await EndAsync(other);
        (await ClaimAsync(2)).ShouldBeNull();
        await EndAsync(first);
        (await ClaimAsync(2)).ShouldNotBeNull();
    }

    [Fact(Timeout = 600_000)]
    public async Task Of_two_runs_queued_for_one_scan_the_later_is_the_one_that_is_done()
    {
        // Stopped before it began, and asked for again: the first run's job is still in the queue.
        var id = await bench.SendCloudAsync();
        var first = await bench.QueuedJobAsync(id);
        await bench.StopAsync(id);
        await bench.RerunAsync(id, new { });
        var second = await bench.ReadAsync(db => db.ProcessingJobs
            .Where(j => j.Kind == ProcessingJobKinds.PointCloudPipeline && j.Id > first).Select(j => j.Id).SingleAsync());

        var tiling = bench.Worker.Hold(Py3dtilesTileStep.StepId);
        await using var one = await bench.StartWorkerAsync<ScanJobWorker>();
        await using var two = await bench.StartWorkerAsync<ScanJobWorker>();
        await tiling.Reached;
        await Task.Delay(AWhile);
        tiling.WasCalledOff.ShouldBeFalse();
        (await JobAsync(first)).Status.ShouldBe(ProcessingJobStatus.Succeeded);

        tiling.Release();
        await ScanBench.UntilAsync(async () => (await JobAsync(second)).Status == ProcessingJobStatus.Succeeded, "the second job was not ended");
        (await UploadAsync(id)).Status.ShouldBe(SurveyUploadStatus.Succeeded);
        bench.Worker.Steps.ShouldBe([PointCloudEstimateStep.StepId, Py3dtilesTileStep.StepId]);
        (await bench.StepRunsAsync(id)).Select(r => r.JobId).Distinct().ShouldBe([second]);
    }

    [Fact(Timeout = 600_000)]
    public async Task A_step_asked_for_again_is_done_again_though_the_queue_still_has_the_job_of_the_run_before()
    {
        // The run wrote its verdict and lost its application before its job was ended.
        var id = await bench.SendCloudAsync();
        var before = await bench.QueuedJobAsync(id);
        await bench.RunAsync(id);
        await bench.ReturnToQueueAsync(before);
        bench.Worker.Steps.Clear();
        await bench.RerunAsync(id, new { fromStep = Py3dtilesTileStep.StepId });

        await using var one = await bench.StartWorkerAsync<ScanJobWorker>();
        await ScanBench.UntilAsync(
            () => bench.ReadAsync(async db => !await db.ProcessingJobs.AnyAsync(j => j.Kind == ProcessingJobKinds.PointCloudPipeline
                && (j.Status == ProcessingJobStatus.Queued || j.Status == ProcessingJobStatus.Running))),
            "the runs were not ended");
        bench.Worker.Steps.ShouldBe([Py3dtilesTileStep.StepId]);
        (await UploadAsync(id)).Status.ShouldBe(SurveyUploadStatus.Succeeded);
        var again = (await bench.StepRunsAsync(id)).Where(r => r.StepId == Py3dtilesTileStep.StepId).ToList();
        again.Select(r => (r.JobId == before, r.Status)).ShouldBe([(true, ScanStepRunStatus.Succeeded), (false, ScanStepRunStatus.Succeeded)]);

        // The job left over ended without doing anything, and the log does not say that it did.
        (await bench.ActOfAsync(again[^1].JobId)).Status.ShouldBe((short)200);
        (await JobAsync(before)).Status.ShouldBe(ProcessingJobStatus.Succeeded);
        (await bench.ActsOfAsync(before)).ShouldBeEmpty();
    }

    [Fact(Timeout = 600_000)]
    public async Task A_run_asked_for_while_the_job_of_the_run_before_starts_is_left_to_its_own_job()
    {
        var id = await bench.SendCloudAsync();
        var before = await bench.QueuedJobAsync(id);
        await bench.RunAsync(id);
        await bench.ReturnToQueueAsync(before);
        bench.Worker.Steps.Clear();

        // Asked for at the very moment the job left over is about to take the scan up.
        var asked = false;
        await bench.RunWatchedAsync(id, (statement, _) =>
        {
            if (!asked && statement.Contains("UPDATE survey_uploads", StringComparison.Ordinal))
            {
                asked = true;
                Task.Run(() => bench.RerunAsync(id, new { })).GetAwaiter().GetResult();
            }
        });
        asked.ShouldBeTrue();
        bench.Worker.Steps.ShouldBeEmpty();
        (await UploadAsync(id)).Status.ShouldBe(SurveyUploadStatus.Queued);
        await bench.RunAsync(id);
        (await UploadAsync(id)).Status.ShouldBe(SurveyUploadStatus.Succeeded);
    }

    // ---- one step for a worker ----

    [Fact(Timeout = 600_000)]
    public async Task Two_scans_are_processed_side_by_side_one_in_each_worker()
    {
        var odometry = hdmapping.Hold(HdmappingOdometryStep.StepId);
        var tiling = bench.Worker.Hold(Py3dtilesTileStep.StepId);
        var recording = await bench.SendRecordingAsync();
        var cloud = await bench.SendCloudAsync();
        await using var one = await bench.StartWorkerAsync<ScanJobWorker>();
        await using var two = await bench.StartWorkerAsync<ScanJobWorker>();
        await odometry.Reached;
        await tiling.Reached;

        var open = await OpenStepsAsync();
        open.Select(r => (r.SurveyUploadId, r.Worker)).ShouldBe([(recording, "hdmapping"), (cloud, "tiler")], ignoreOrder: true);
        // What each was estimated to need is on its row, for the other to leave alone.
        var ofRecording = open.Single(r => r.SurveyUploadId == recording);
        var bytes = ScanBench.Recording().Sum(f => f.Bytes.LongLength);
        (ofRecording.EstimatedStoreBytes, ofRecording.EstimatedWorkerBytes).ShouldBe((bytes, bytes * ScanStorageNeeds.OdometryWorkerFactor));

        tiling.Release();
        odometry.Release();
        foreach (var id in new[] { recording, cloud })
        {
            await ScanBench.UntilAsync(async () => (await UploadAsync(id)).Status == SurveyUploadStatus.Succeeded, "a scan was not finished");
        }
    }

    [Fact(Timeout = 600_000)]
    public async Task Two_scans_that_need_the_same_worker_take_turns_and_neither_takes_it_for_absent()
    {
        var tiling = bench.Worker.Hold(Py3dtilesTileStep.StepId);
        var first = await bench.SendCloudAsync();
        var firstRun = await bench.StartRunAsync(first);
        await tiling.Reached;
        var second = await bench.SendCloudAsync();
        var secondRun = await bench.StartRunAsync(second);
        await ScanBench.UntilAsync(
            async () => (await UploadAsync(second)).Message == SurveyPipelineNotes.WaitingForWorker, "the second scan does not say that it waits");

        // For longer than a worker is given to pick a job up. The waiting run has left nothing behind it.
        await Task.Delay(AWhile);
        (await UploadAsync(second)).Status.ShouldBe(SurveyUploadStatus.Running);
        (await bench.StepRunsAsync(second)).ShouldBeEmpty();
        bench.JobDirectories.ShouldHaveSingleItem();

        tiling.Release();
        await firstRun.Run;
        await secondRun.Run;
        (await UploadAsync(first)).Status.ShouldBe(SurveyUploadStatus.Succeeded);
        (await UploadAsync(second)).Status.ShouldBe(SurveyUploadStatus.Succeeded);
    }

    [Fact(Timeout = 600_000)]
    public async Task A_run_that_waits_for_a_worker_can_be_stopped()
    {
        var tiling = bench.Worker.Hold(Py3dtilesTileStep.StepId);
        var firstRun = await bench.StartRunAsync(await bench.SendCloudAsync());
        await tiling.Reached;
        var second = await bench.SendCloudAsync();
        var secondRun = await bench.StartRunAsync(second);
        await ScanBench.UntilAsync(
            async () => (await UploadAsync(second)).Message == SurveyPipelineNotes.WaitingForWorker, "the second scan does not say that it waits");

        await bench.StopAsync(second);
        await secondRun.Run.WaitAsync(TimeSpan.FromSeconds(20));
        var upload = await UploadAsync(second);
        (upload.Status, upload.ErrorCode).ShouldBe((SurveyUploadStatus.Failed, SurveyPipelineFailures.Stopped));

        tiling.WasCalledOff.ShouldBeFalse();
        tiling.Release();
        await firstRun.Run;
    }

    [Fact(Timeout = 600_000)]
    public async Task A_step_from_before_its_worker_was_noted_is_waited_for_whichever_worker_is_needed()
    {
        var odometry = hdmapping.Hold(HdmappingOdometryStep.StepId);
        var recording = await bench.SendRecordingAsync();
        var recordingRun = await bench.StartRunAsync(recording);
        await odometry.Reached;
        await bench.ReadAsync(db => db.ScanStepRuns.Where(r => r.SurveyUploadId == recording).ExecuteUpdateAsync(s => s
            .SetProperty(r => r.Worker, (string?)null)
            .SetProperty(r => r.EstimatedStoreBytes, (long?)null)
            .SetProperty(r => r.EstimatedWorkerBytes, (long?)null)));

        var cloud = await bench.SendCloudAsync();
        var cloudRun = await bench.StartRunAsync(cloud);
        await ScanBench.UntilAsync(
            async () => (await UploadAsync(cloud)).Message == SurveyPipelineNotes.WaitingForWorker, "the scan did not wait");
        odometry.Release();
        await Task.WhenAll(recordingRun.Run, cloudRun.Run);
        (await UploadAsync(cloud)).Status.ShouldBe(SurveyUploadStatus.Succeeded);
    }

    [Fact(Timeout = 600_000)]
    public async Task A_step_left_open_by_a_run_that_is_over_is_not_waited_for_for_ever()
    {
        // No worker of the queue is up here to clear it away, as when both are on runs that wait.
        var (left, job) = await LeftWithAWorkerAsync(Py3dtilesTileStep.StepId);
        await bench.ReadAsync(db => db.ProcessingJobs.Where(j => j.Id == job)
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, ProcessingJobStatus.Failed)));

        var id = await bench.SendCloudAsync();
        await bench.RunAsync(id).WaitAsync(TimeSpan.FromSeconds(60));
        (await UploadAsync(id)).Status.ShouldBe(SurveyUploadStatus.Succeeded);
        (await bench.StepRunsAsync(left))[^1].Status.ShouldBe(ScanStepRunStatus.Lost);
    }

    [Fact]
    public async Task A_worker_goes_to_one_of_two_runs_that_ask_for_it_at_the_same_moment()
    {
        var step = new ScanRecipeStep(Py3dtilesTileStep.StepId, JsonSerializer.SerializeToElement(new { }), "0123456789abcdef");
        ScanRun[] runs = [await ClaimedAsync(), await ClaimedAsync()];
        for (var round = 0; round < 12; round++)
        {
            var together = new Barrier(runs.Length);
            var turns = await Task.WhenAll(runs.Select(run => Task.Run(async () =>
            {
                await using var scope = bench.Factory.Services.CreateAsyncScope();
                var steps = scope.ServiceProvider.GetRequiredService<ScanStepRuns>();
                var planned = steps.Plan(run, step, [], attempt: 1, new ScanStepNeed(1, 1));
                await steps.StillOursAsync(run, CancellationToken.None);
                together.SignalAndWait();
                var turn = await steps.TryOpenAsync(run, planned, (_, _) => Task.FromResult(true), CancellationToken.None);

                // Asked again by the one that has it, as when the database went away before it could answer.
                return turn == ScanStepTurn.Opened
                    ? await steps.TryOpenAsync(run, planned, (_, _) => Task.FromResult(true), CancellationToken.None)
                    : turn;
            })));
            turns.Order().ShouldBe([ScanStepTurn.Opened, ScanStepTurn.WorkerTaken]);
            await bench.ReadAsync(db => db.ScanStepRuns.Where(r => r.Status == ScanStepRunStatus.Running)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, ScanStepRunStatus.Lost)));
        }
    }

    // ---- room ----

    /// <summary>What the other scan's step is said to need, and what is short because of it.</summary>
    public enum Taken
    {
        /// <summary>The quota of the account both scans are of, and nothing the installation has.</summary>
        Account,

        /// <summary>The scans' cap; the other scan is somebody else's.</summary>
        Scans,

        /// <summary>The worker's disk.</summary>
        WorkerDisk,
    }

    [Theory(Timeout = 600_000)]
    [InlineData(Taken.Account)]
    [InlineData(Taken.Scans)]
    [InlineData(Taken.WorkerDisk)]
    public async Task A_step_that_does_not_fit_beside_another_scans_waits_for_that_one_and_is_not_refused(Taken taken)
    {
        var odometry = hdmapping.Hold(HdmappingOdometryStep.StepId);
        var recording = await bench.SendRecordingAsync();
        var recordingRun = await bench.StartRunAsync(recording);
        await odometry.Reached;
        var store = taken switch { Taken.Account => AccountQuota, Taken.Scans => ScanCap, _ => 0L };
        var worker = taken == Taken.WorkerDisk ? 1L << 60 : 0L;
        await bench.ReadAsync(db => db.ScanStepRuns.Where(r => r.SurveyUploadId == recording).ExecuteUpdateAsync(s => s
            .SetProperty(r => r.EstimatedStoreBytes, store)
            .SetProperty(r => r.EstimatedWorkerBytes, worker)));
        if (taken == Taken.Scans)
        {
            var other = await AuthHelper.CreateUserAsync(bench.Factory, GlobalRoles.Editor, $"twoscans-other-{Guid.NewGuid():N}@t.local");
            await bench.ReadAsync(db => db.SurveyUploads.Where(u => u.Id == recording)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.RequestedBy, other)));
        }

        var cloud = await bench.SendCloudAsync();
        var cloudRun = await bench.StartRunAsync(cloud);
        await ScanBench.UntilAsync(
            async () => (await UploadAsync(cloud)).Message == SurveyPipelineNotes.WaitingForRoom, "the scan did not wait for room");
        (await bench.StepRunsAsync(cloud)).ShouldBeEmpty();

        // The room is no longer spoken for: the scan goes on, beside the other.
        await bench.ReadAsync(db => db.ScanStepRuns.Where(r => r.SurveyUploadId == recording).ExecuteUpdateAsync(s => s
            .SetProperty(r => r.EstimatedStoreBytes, 1)
            .SetProperty(r => r.EstimatedWorkerBytes, 1)));
        await cloudRun.Run.WaitAsync(TimeSpan.FromSeconds(60));
        (await UploadAsync(cloud)).Status.ShouldBe(SurveyUploadStatus.Succeeded);
        odometry.WasCalledOff.ShouldBeFalse();
        odometry.Release();
        await recordingRun.Run;
    }

    /// <summary>What the disks say of themselves in these tests, when a test says it for them.</summary>
    private sealed class ToldVolumes : VolumeSpace
    {
        public const long Gigabyte = 1L << 30;

        private readonly ConcurrentDictionary<string, VolumeFigures> told = new(StringComparer.Ordinal);

        public void Tell(string directory, long free, long total) => told[Path.GetFullPath(directory)] = new VolumeFigures(free, total);

        public override VolumeFigures? Read(string directory) =>
            told.TryGetValue(Path.GetFullPath(directory), out var figures) ? figures : base.Read(directory);
    }

    /// <summary>Says how much is free on the workers' disk and on the store's: one disk under both, or two.</summary>
    private void Disks(long workersFree, long storeFree, bool one)
    {
        volumes.Tell(bench.HandoffRoot, workersFree, 1000 * ToldVolumes.Gigabyte);
        volumes.Tell(hdmappingRoot, workersFree, 1000 * ToldVolumes.Gigabyte);
        volumes.Tell(Path.GetDirectoryName(bench.HandoffRoot)!, storeFree, (one ? 1000 : 500) * ToldVolumes.Gigabyte);
    }

    [Theory(Timeout = 600_000)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task A_disk_another_scans_step_fills_and_empties_again_refuses_no_step_in_between(bool one, bool fullAtFirst)
    {
        const long gigabyte = ToldVolumes.Gigabyte;
        var odometry = hdmapping.Hold(HdmappingOdometryStep.StepId);
        var recording = await bench.SendRecordingAsync();
        var recordingRun = await bench.StartRunAsync(recording);
        await odometry.Reached;
        await bench.ReadAsync(db => db.ScanStepRuns.Where(r => r.SurveyUploadId == recording).ExecuteUpdateAsync(s => s
            .SetProperty(r => r.EstimatedStoreBytes, 1)
            .SetProperty(r => r.EstimatedWorkerBytes, 10 * gigabyte)));

        void Free(long bytes) => Disks(bytes, one ? bytes : 200 * gigabyte, one);
        var cloud = await bench.SendCloudAsync();
        Free(fullAtFirst ? 0 : 5 * gigabyte);
        var cloudRun = await bench.StartRunAsync(cloud);
        await ScanBench.UntilAsync(
            async () => (await UploadAsync(cloud)).Status != SurveyUploadStatus.Running || (await UploadAsync(cloud)).Message == SurveyPipelineNotes.WaitingForRoom,
            "the scan neither waited nor ended");

        // The other step has written what the disk had left.
        Free(0);
        await Task.Delay(AWhile);
        var waiting = await UploadAsync(cloud);
        (waiting.Status, waiting.Message, waiting.ErrorCode).ShouldBe((SurveyUploadStatus.Running, SurveyPipelineNotes.WaitingForRoom, null));
        (await bench.StepRunsAsync(cloud)).ShouldBeEmpty();

        // It ends, and what it needed is free again.
        Free(100 * gigabyte);
        odometry.Release();
        await recordingRun.Run.WaitAsync(TimeSpan.FromSeconds(60));
        await cloudRun.Run.WaitAsync(TimeSpan.FromSeconds(60));
        (await UploadAsync(cloud)).Status.ShouldBe(SurveyUploadStatus.Succeeded);
    }

    [Fact(Timeout = 600_000)]
    public async Task A_step_that_waited_for_room_is_refused_when_the_other_scan_has_ended_and_there_is_none()
    {
        var odometry = hdmapping.Hold(HdmappingOdometryStep.StepId);
        var recording = await bench.SendRecordingAsync();
        var recordingRun = await bench.StartRunAsync(recording);
        await odometry.Reached;
        Disks(0, 200 * ToldVolumes.Gigabyte, one: false);
        await bench.ReadAsync(db => db.ScanStepRuns.Where(r => r.SurveyUploadId == recording)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.EstimatedWorkerBytes, 10 * ToldVolumes.Gigabyte)));
        var cloud = await bench.SendCloudAsync();
        var cloudRun = await bench.StartRunAsync(cloud);
        await ScanBench.UntilAsync(
            async () => (await UploadAsync(cloud)).Message == SurveyPipelineNotes.WaitingForRoom, "the scan did not wait for room");

        await bench.StopAsync(recording);
        await recordingRun.Run.WaitAsync(TimeSpan.FromSeconds(20));
        await Should.ThrowAsync<InvalidOperationException>(cloudRun.Run.WaitAsync(TimeSpan.FromSeconds(20)));
        var refused = await UploadAsync(cloud);
        (refused.Status, refused.ErrorCode).ShouldBe((SurveyUploadStatus.Failed, SurveyPipelineFailures.StorageInsufficient));
        refused.ErrorMessage.ShouldNotBeNull().ShouldContain("where 0 are left");
    }

    [Theory(Timeout = 600_000)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_step_that_would_not_fit_even_after_the_other_scan_is_refused_at_once(bool onTheStoresDisk)
    {
        var odometry = hdmapping.Hold(HdmappingOdometryStep.StepId);
        var recording = await bench.SendRecordingAsync();
        var recordingRun = await bench.StartRunAsync(recording);
        await odometry.Reached;

        // The other step gives a disk back what it uses there and no more: nothing to speak of on this one.
        await bench.ReadAsync(db => db.ScanStepRuns.Where(r => r.SurveyUploadId == recording).ExecuteUpdateAsync(s => s
            .SetProperty(r => r.EstimatedStoreBytes, 1)
            .SetProperty(r => r.EstimatedWorkerBytes, onTheStoresDisk ? 10 * ToldVolumes.Gigabyte : 1)));
        var cloud = await bench.SendCloudAsync();
        Disks(onTheStoresDisk ? 200 * ToldVolumes.Gigabyte : 0, onTheStoresDisk ? 0 : 200 * ToldVolumes.Gigabyte, one: false);
        await Should.ThrowAsync<InvalidOperationException>(bench.RunAsync(cloud).WaitAsync(TimeSpan.FromSeconds(30)));
        var refused = await UploadAsync(cloud);
        (refused.Status, refused.ErrorCode).ShouldBe((SurveyUploadStatus.Failed, SurveyPipelineFailures.StorageInsufficient));
        refused.ErrorMessage.ShouldNotBeNull().ShouldContain("where 1 would be left once the scan being processed now is done");

        Disks(200 * ToldVolumes.Gigabyte, 200 * ToldVolumes.Gigabyte, one: true);
        odometry.WasCalledOff.ShouldBeFalse();
        odometry.Release();
        await recordingRun.Run;
    }

    [Fact]
    public void One_disk_under_two_directories_is_known_by_its_size_or_by_what_is_free()
    {
        var disk = new VolumeFigures(100_000, 1_000_000);
        disk.MayBeOneWith(new VolumeFigures(50_000, 1_000_000)).ShouldBeTrue();
        disk.MayBeOneWith(new VolumeFigures(99_500, 2_000_000)).ShouldBeTrue();
        disk.MayBeOneWith(new VolumeFigures(98_000, 2_000_000)).ShouldBeFalse();
        var read = new VolumeSpace().Read(hdmappingRoot).ShouldNotBeNull();
        read.FreeBytes.ShouldBeInRange(1, read.TotalBytes);
    }

    // ---- the setting ----

    [Theory]
    [InlineData("0")]
    [InlineData("3")]
    [InlineData("-1")]
    public void A_number_of_scans_there_is_not_refuses_to_start(string value)
    {
        using var misconfigured = new SilexGisApiFactory(postgres.ConnectionString, new Dictionary<string, string?> { ["Scans:RunsAtOnce"] = value });
        Should.Throw<OptionsValidationException>(() => misconfigured.CreateClient()).Message.ShouldBe(ScanOptions.RunsAtOnceRefusal);
    }

    [Fact]
    public void The_application_has_a_worker_for_each_scan_there_can_be_at_once_and_processes_one_unless_told_otherwise()
    {
        new ScanOptions().RunsAtOnce.ShouldBe(1);
        using var ordinary = new SilexGisApiFactory(postgres.ConnectionString, new Dictionary<string, string?> { ["Jobs:PollSeconds"] = "0" });
        ordinary.Services.GetServices<IHostedService>().OfType<ScanJobWorker>().Count().ShouldBe(ScanOptions.MostRunsAtOnce);
    }

    // ---- helpers ----

    private async Task<long?> ClaimAsync(int atOnce)
    {
        await using var scope = bench.Factory.Services.CreateAsyncScope();
        return await ScanRunsSql.ClaimNextAsync(
            scope.ServiceProvider.GetRequiredService<SilexGisDbContext>(), atOnce, Lease, CancellationToken.None);
    }

    private async Task<long> QueuedAsync() => await bench.QueuedJobAsync(await bench.SendCloudAsync());

    private async Task<ScanRun> ClaimedAsync()
    {
        var id = await bench.SendCloudAsync();
        await bench.QueuedJobAsync(id);
        var job = await JobAsync((await ClaimAsync(2)).ShouldNotBeNull());
        return ScanRun.Of(id, job);
    }

    private Task EndAsync(long job) => bench.ReadAsync(db => db.ProcessingJobs.Where(j => j.Id == job)
        .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, ProcessingJobStatus.Succeeded)));

    private Task NotBeforeAsync(long job, DateTimeOffset? at) => bench.ReadAsync(db => db.ProcessingJobs.Where(j => j.Id == job)
        .ExecuteUpdateAsync(s => s.SetProperty(j => j.NotBefore, at)));

    /// <summary>A scan whose run was cut short with a step in a worker's hands, and is back in the queue.</summary>
    private async Task<(Guid Upload, long Job)> LeftWithAWorkerAsync(string stepId)
    {
        var id = await bench.SendCloudAsync();
        var job = await bench.QueuedJobAsync(id);
        await using var scope = bench.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        db.ScanStepRuns.Add(new ScanStepRun
        {
            SurveyUploadId = id,
            JobId = job,
            StepId = stepId,
            ParamsHash = "0123456789abcdef",
            Directory = $"{id:N}-left-0a1b2c3d",
            Worker = bench.Factory.Services.GetRequiredService<ScanWorkerHandoff>().WorkerFor(stepId),
            IssuedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync();
        return (id, job);
    }

    private Task<List<ScanStepRun>> OpenStepsAsync() =>
        bench.ReadAsync(db => db.ScanStepRuns.Where(r => r.Status == ScanStepRunStatus.Running).ToListAsync());

    private Task<SurveyUpload> UploadAsync(Guid id) => bench.ReadAsync(db => db.SurveyUploads.SingleAsync(u => u.Id == id));

    private Task<ProcessingJob> JobAsync(long id) => bench.ReadAsync(db => db.ProcessingJobs.SingleAsync(j => j.Id == id));
}
