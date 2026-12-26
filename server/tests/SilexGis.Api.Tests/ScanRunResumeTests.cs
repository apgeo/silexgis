// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Scans;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Scans;

namespace SilexGis.Api.Tests;

/// <summary>
/// A scan's run whose application is restarted under it. The worker is another process and goes on
/// with the step it was given for hours; the run that is taken up again finds that job, waits for
/// it or reads its answer, and does over nothing that was done.
/// </summary>
public sealed class ScanRunResumeTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private ScanBench bench = null!;

    public async ValueTask InitializeAsync() => bench = await ScanBench.StartAsync(postgres, "scanres");

    public ValueTask DisposeAsync() => bench.DisposeAsync();

    [Fact]
    public async Task The_job_a_worker_is_on_when_the_application_restarts_is_waited_for_and_not_given_again()
    {
        var id = await bench.SendCloudAsync();
        var tiling = bench.Worker.Hold(Py3dtilesTileStep.StepId);
        var run = await bench.StartRunAsync(id);
        var directory = await tiling.Reached;
        await bench.RestartAsync(run);

        // The worker has not been told anything, and the row says what it is doing.
        tiling.WasCalledOff.ShouldBeFalse();
        Directory.Exists(directory).ShouldBeTrue();
        var left = (await bench.StepRunsAsync(id)).Single(r => r.Status == ScanStepRunStatus.Running);
        left.StepId.ShouldBe(Py3dtilesTileStep.StepId);
        left.JobId.ShouldBe(run.JobId);
        left.Attempt.ShouldBe(1);
        left.Directory.ShouldBe(Path.GetFileName(directory));
        left.DeadlineAt.ShouldBe(left.IssuedAt + TimeSpan.FromSeconds(60));

        var again = await bench.StartRunAsync(id);
        again.JobId.ShouldBe(run.JobId);
        await Task.Delay(TimeSpan.FromMilliseconds(500));
        again.Run.IsCompleted.ShouldBeFalse();
        tiling.WasCalledOff.ShouldBeFalse();
        tiling.Release();
        await again.Run.WaitAsync(TimeSpan.FromSeconds(30));

        bench.Worker.Steps.ShouldBe([PointCloudEstimateStep.StepId, Py3dtilesTileStep.StepId]);
        await ShouldBeTiledAsync(id);
        var rows = await bench.StepRunsAsync(id);
        rows.Select(r => (r.StepId, r.Status)).ShouldBe(
            [(PointCloudEstimateStep.StepId, ScanStepRunStatus.Succeeded), (Py3dtilesTileStep.StepId, ScanStepRunStatus.Succeeded)]);
        rows[1].Id.ShouldBe(left.Id);
        rows[1].Tool.ShouldBe("py3dtiles");
        rows[1].ToolVersion.ShouldBe("test-1.0");
        rows[1].FinishedAt.ShouldNotBeNull();
        rows[1].ErrorCode.ShouldBeNull();
        rows[1].InputArtifactIds.ShouldBe([(await bench.ArtefactsAsync(id)).Single(a => a.StepId == ScanSteps.UploadStepId).Id]);
    }

    [Fact]
    public async Task An_answer_given_while_the_application_was_away_is_read()
    {
        var id = await bench.SendCloudAsync();
        var tiling = bench.Worker.Hold(Py3dtilesTileStep.StepId);
        var run = await bench.StartRunAsync(id);
        await tiling.Reached;
        await bench.RestartAsync(run);
        await tiling.AnsweredAsync();
        await bench.RunAsync(id);

        bench.Worker.Steps.ShouldBe([PointCloudEstimateStep.StepId, Py3dtilesTileStep.StepId]);
        await ShouldBeTiledAsync(id);
    }

    [Fact]
    public async Task What_a_finished_step_found_outlives_two_restarts_during_a_later_one()
    {
        var id = await bench.SendCloudAsync();
        var tiling = bench.Worker.Hold(Py3dtilesTileStep.StepId);
        var run = await bench.StartRunAsync(id);
        await tiling.Reached;
        await bench.RestartAsync(run);
        for (var restart = 0; restart < 2; restart++)
        {
            run = await bench.StartRunAsync(id);
            await Task.Delay(TimeSpan.FromMilliseconds(500));
            await bench.RestartAsync(run);
            (await bench.FactsAsync(id)).Estimate.ShouldNotBeNull();
        }

        tiling.Release();
        await bench.RunAsync(id);
        bench.Worker.Steps.ShouldBe([PointCloudEstimateStep.StepId, Py3dtilesTileStep.StepId]);
        (await bench.FactsAsync(id)).Estimate!.Voxels.Count.ShouldBe(1);
        await ShouldBeTiledAsync(id);
    }

    [Fact]
    public async Task A_step_stored_and_not_yet_recorded_when_the_application_stopped_is_recorded_once()
    {
        var id = await bench.SendCloudAsync();
        var stored = false;
        var stoppedAt = await bench.RunUntilAsync(id, (statement, _) =>
        {
            stored |= statement.Contains("INSERT INTO scan_artifacts", StringComparison.Ordinal);
            return stored && statement.Contains("UPDATE survey_models", StringComparison.Ordinal);
        });
        stoppedAt.ShouldNotBeNull();
        (await bench.ArtefactsAsync(id)).ShouldContain(a => a.StepId == PointCloudEstimateStep.StepId);
        (await bench.FactsAsync(id)).Estimate.ShouldBeNull();
        (await bench.StepRunsAsync(id)).ShouldHaveSingleItem().Status.ShouldBe(ScanStepRunStatus.Running);

        await bench.RunAsync(id);
        bench.Worker.Steps.ShouldBe([PointCloudEstimateStep.StepId, Py3dtilesTileStep.StepId]);
        (await bench.FactsAsync(id)).Estimate.ShouldNotBeNull();
        (await bench.ArtefactsAsync(id)).Count(a => a.StepId == PointCloudEstimateStep.StepId).ShouldBe(1);
        await ShouldBeTiledAsync(id);
    }

    [Fact]
    public async Task Steps_asked_to_be_done_again_are_done_again_across_a_restart_and_once()
    {
        var id = await bench.SendCloudAsync();
        await bench.RunAsync(id);
        bench.Worker.Steps.Clear();

        // Stopped in the first of the two steps to be done again: the second still is, though what it
        // reads has not changed and its tiles of the last run would do.
        await bench.RerunAsync(id, new { fromStep = PointCloudEstimateStep.StepId });
        var estimating = bench.Worker.Hold(PointCloudEstimateStep.StepId);
        var run = await bench.StartRunAsync(id);
        await estimating.Reached;
        await bench.RestartAsync(run);
        estimating.Release();

        // And stopped again in the second: the first is not done a third time.
        var tiling = bench.Worker.Hold(Py3dtilesTileStep.StepId);
        run = await bench.StartRunAsync(id);
        await tiling.Reached;
        await bench.RestartAsync(run);
        tiling.Release();
        await bench.RunAsync(id);

        bench.Worker.Steps.ShouldBe([PointCloudEstimateStep.StepId, Py3dtilesTileStep.StepId]);
        await ShouldBeTiledAsync(id);

        // The request was the last run's. A plain rerun keeps everything.
        bench.Worker.Steps.Clear();
        await bench.RerunAsync(id, new { });
        await bench.RunAsync(id);
        bench.Worker.Steps.ShouldBeEmpty();
        var last = (await bench.StepRunsAsync(id)).Where(r => r.JobId != run.JobId).OrderBy(r => r.IssuedAt).TakeLast(2).ToList();
        last.Select(r => (r.StepId, r.Status)).ShouldBe(
            [(PointCloudEstimateStep.StepId, ScanStepRunStatus.Kept), (Py3dtilesTileStep.StepId, ScanStepRunStatus.Kept)]);
    }

    [Fact]
    public async Task A_surface_asked_for_is_saved_as_a_wall_mesh_once_when_the_application_restarts_under_it()
    {
        var id = await bench.SendCloudAsync();
        await bench.RunAsync(id);
        bench.Worker.Steps.Clear();
        await bench.AskForSurfaceAsync(id);
        var meshing = bench.Worker.Hold(MeshSurfaceStep.StepId);
        var run = await bench.StartRunAsync(id);
        await meshing.Reached;
        await bench.RestartAsync(run);
        meshing.Release();
        await bench.RunAsync(id);

        bench.Worker.Steps.ShouldBe([MeshSurfaceStep.StepId]);
        (await WallMeshesAsync(id)).ShouldBe(1);
        (await bench.RecipeAsync(id)).Surface.ShouldBeNull();
        await ShouldHaveSucceededAsync(id);
    }

    [Theory]
    [InlineData("INSERT INTO survey_models")]
    [InlineData("UPDATE survey_uploads")]
    public async Task A_surface_whose_saving_was_cut_short_is_saved_when_the_run_is_taken_up(string statement)
    {
        var id = await bench.SendCloudAsync();
        await bench.RunAsync(id);
        bench.Worker.Steps.Clear();
        await bench.AskForSurfaceAsync(id);
        var stored = false;
        (await bench.RunUntilAsync(id, (text, _) =>
        {
            stored |= text.Contains("INSERT INTO scan_artifacts", StringComparison.Ordinal);
            return stored && text.Contains(statement, StringComparison.Ordinal);
        })).ShouldNotBeNull();
        (await WallMeshesAsync(id)).ShouldBe(0);
        (await bench.RecipeAsync(id)).Surface.ShouldNotBeNull();

        await bench.RunAsync(id);
        bench.Worker.Steps.ShouldBe([MeshSurfaceStep.StepId]);
        (await WallMeshesAsync(id)).ShouldBe(1);
        await ShouldHaveSucceededAsync(id);
    }

    [Fact]
    public async Task A_surface_saved_just_before_the_application_stopped_is_not_made_twice()
    {
        var id = await bench.SendCloudAsync();
        await bench.RunAsync(id);
        bench.Worker.Steps.Clear();
        await bench.AskForSurfaceAsync(id);

        // At the first statement by which somebody else can see the mesh: it has been committed.
        bool Seen()
        {
            // Not a statement of the run's own, though it is made in the middle of one.
            using var apart = ExecutionContext.SuppressFlow();
            return Task.Run(() => WallMeshesAsync(id)).GetAwaiter().GetResult() == 1;
        }

        var saving = false;
        (await bench.RunUntilAsync(id, (text, _) =>
        {
            var stop = saving && Seen();
            saving |= text.Contains("INSERT INTO survey_models", StringComparison.Ordinal);
            return stop;
        })).ShouldNotBeNull();
        (await WallMeshesAsync(id)).ShouldBe(1);

        // The step is over with the mesh it was to make, and is not said to have been cut short.
        var step = (await bench.StepRunsAsync(id))[^1];
        (step.StepId, step.Status, step.Tool).ShouldBe((MeshSurfaceStep.StepId, ScanStepRunStatus.Succeeded, "open3d"));

        await bench.RunAsync(id);
        bench.Worker.Steps.ShouldBe([MeshSurfaceStep.StepId]);
        (await WallMeshesAsync(id)).ShouldBe(1);
        await ShouldHaveSucceededAsync(id);
        (await bench.StepRunsAsync(id)).Where(r => r.StepId == MeshSurfaceStep.StepId).ShouldHaveSingleItem()
            .Status.ShouldBe(ScanStepRunStatus.Succeeded);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_job_left_with_other_inputs_or_parameters_than_the_step_needs_now_is_called_off(bool inputs)
    {
        var id = await bench.SendCloudAsync();
        var tiling = bench.Worker.Hold(Py3dtilesTileStep.StepId);
        var run = await bench.StartRunAsync(id);
        var directory = await tiling.Reached;
        await bench.RestartAsync(run);
        Guid[] others = [Guid.CreateVersion7()];
        await bench.ReadAsync(db => db.ScanStepRuns.Where(r => r.SurveyUploadId == id && r.Status == ScanStepRunStatus.Running)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.InputArtifactIds, r => inputs ? others : r.InputArtifactIds)
                .SetProperty(r => r.ParamsHash, r => inputs ? r.ParamsHash : "another")));

        await bench.RunAsync(id);
        tiling.WasCalledOff.ShouldBeTrue();
        Directory.Exists(directory).ShouldBeFalse();
        bench.Worker.Steps.ShouldBe([PointCloudEstimateStep.StepId, Py3dtilesTileStep.StepId, Py3dtilesTileStep.StepId]);
        (await bench.StepRunsAsync(id)).Where(r => r.StepId == Py3dtilesTileStep.StepId).Select(r => (r.Status, r.Attempt)).ShouldBe(
            [(ScanStepRunStatus.Lost, 1), (ScanStepRunStatus.Succeeded, 1)]);
        await ShouldBeTiledAsync(id);
    }

    [Fact]
    public async Task A_job_whose_inputs_were_still_being_copied_is_made_ready_again()
    {
        var id = await bench.SendCloudAsync();

        // The time limit is written when the copying is over, just before the request.
        (await bench.RunUntilAsync(id, (text, _) => text.Contains("SET issued_at", StringComparison.Ordinal))).ShouldNotBeNull();
        bench.Worker.Steps.ShouldBeEmpty();
        (await bench.StepRunsAsync(id)).ShouldHaveSingleItem().DeadlineAt.ShouldBeNull();

        await bench.RunAsync(id);
        bench.Worker.Steps.ShouldBe([PointCloudEstimateStep.StepId, Py3dtilesTileStep.StepId]);
        (await bench.StepRunsAsync(id)).Select(r => r.Status).ShouldBe(
            [ScanStepRunStatus.Lost, ScanStepRunStatus.Succeeded, ScanStepRunStatus.Succeeded]);
        await ShouldBeTiledAsync(id);
    }

    [Fact]
    public async Task The_steps_before_the_one_a_worker_is_on_are_kept_without_calling_it_off()
    {
        var id = await bench.SendRecordingAsync();
        var exporting = bench.Worker.Hold(HdmappingExportStep.StepId);
        var run = await bench.StartRunAsync(id);
        await exporting.Reached;
        await bench.RestartAsync(run);
        exporting.Release();
        await bench.RunAsync(id);

        exporting.WasCalledOff.ShouldBeFalse();
        bench.Worker.Steps.ShouldBe(
        [
            HdmappingOdometryStep.StepId, HdmappingExportStep.StepId, PointCloudCheckStep.StepId, PointCloudRasterStep.StepId,
            PointCloudEstimateStep.StepId, Py3dtilesTileStep.StepId,
        ]);
        (await bench.StepRunsAsync(id)).ShouldAllBe(r => r.Status == ScanStepRunStatus.Succeeded);
        await ShouldBeTiledAsync(id);
    }

    [Fact]
    public async Task A_scan_with_no_line_to_draw_takes_up_the_pictures_left_with_the_worker()
    {
        // One pose: the application finds nothing to draw a line from, and stores nothing.
        bench.Worker.Answer = async (directory, request) =>
        {
            if (request.GetProperty("step").GetString() != HdmappingExportStep.StepId)
            {
                await ScanBench.Answer(directory, request);
                return;
            }

            CannedScanWorker.Finish(
                directory, "ok",
                [
                    CannedScanWorker.Output(directory, "pointCloudLaz", "export.laz", SyntheticLas.Las(7, compressed: true)),
                    CannedScanWorker.Output(directory, "trajectory", "trajectory.csv", Encoding.ASCII.GetBytes("1 0 0 0 0 0 0 0 1\n")),
                ],
                new { export = new { pointsWritten = 7 } }, tool: "hdmapping");
        };
        var id = await bench.SendRecordingAsync();
        var drawing = bench.Worker.Hold(PointCloudRasterStep.StepId);
        var run = await bench.StartRunAsync(id);
        await drawing.Reached;
        await bench.RestartAsync(run);
        drawing.Release();
        await bench.RunAsync(id);

        drawing.WasCalledOff.ShouldBeFalse();
        bench.Worker.Steps.Count(s => s == PointCloudRasterStep.StepId).ShouldBe(1);
        (await bench.StepRunsAsync(id)).Count(r => r.StepId == ScanCentrelineStep.StepId).ShouldBe(1);
        await ShouldBeTiledAsync(id);
    }

    [Fact]
    public async Task A_time_limit_that_passed_while_the_application_was_away_has_passed()
    {
        var id = await bench.SendCloudAsync();
        var tiling = bench.Worker.Hold(Py3dtilesTileStep.StepId);
        var run = await bench.StartRunAsync(id);
        var directory = await tiling.Reached;
        await bench.RestartAsync(run);
        await PassTheLimitAsync(id);

        var again = await bench.StartRunAsync(id);
        await Should.ThrowAsync<InvalidOperationException>(again.Run.WaitAsync(TimeSpan.FromSeconds(20)));
        tiling.WasCalledOff.ShouldBeTrue();
        Directory.Exists(directory).ShouldBeFalse();
        await ShouldHaveFailedAsync(id, SurveyPipelineFailures.WorkerTimeout, "tile");
        var row = (await bench.StepRunsAsync(id))[^1];
        (row.Status, row.ErrorCode).ShouldBe((ScanStepRunStatus.Failed, SurveyPipelineFailures.WorkerTimeout));
    }

    [Fact]
    public async Task A_job_called_off_for_its_time_limit_just_before_a_restart_says_so_after_it()
    {
        var id = await bench.SendCloudAsync();
        var tiling = bench.Worker.Hold(Py3dtilesTileStep.StepId);
        var run = await bench.StartRunAsync(id);
        var directory = await tiling.Reached;
        await bench.RestartAsync(run);

        // The worker's answer to being called off is "cancelled"; why it was is the application's to know.
        await PassTheLimitAsync(id);
        await File.WriteAllTextAsync(Path.Combine(directory, "cancel"), "now");
        for (var waited = 0; !tiling.WasCalledOff; waited++)
        {
            waited.ShouldBeLessThan(500);
            await Task.Delay(20);
        }

        await Should.ThrowAsync<InvalidOperationException>(bench.RunAsync(id));
        await ShouldHaveFailedAsync(id, SurveyPipelineFailures.WorkerTimeout, "tile");
    }

    [Fact]
    public async Task An_answer_given_before_the_time_limit_was_looked_at_is_used_however_late_it_is_read()
    {
        var id = await bench.SendCloudAsync();
        var tiling = bench.Worker.Hold(Py3dtilesTileStep.StepId);
        var run = await bench.StartRunAsync(id);
        await tiling.Reached;
        await bench.RestartAsync(run);
        await tiling.AnsweredAsync();
        await PassTheLimitAsync(id);
        await bench.RunAsync(id);
        bench.Worker.Steps.ShouldBe([PointCloudEstimateStep.StepId, Py3dtilesTileStep.StepId]);
        await ShouldBeTiledAsync(id);
    }

    [Fact]
    public async Task A_step_its_worker_was_stopped_in_is_tried_once_more()
    {
        InterruptTheFirst(1);
        var id = await bench.SendCloudAsync();
        await bench.RunAsync(id);

        bench.Worker.Steps.ShouldBe([PointCloudEstimateStep.StepId, Py3dtilesTileStep.StepId, Py3dtilesTileStep.StepId]);
        await ShouldBeTiledAsync(id);
        var tries = (await bench.StepRunsAsync(id)).Where(r => r.StepId == Py3dtilesTileStep.StepId).ToList();
        tries.Select(r => (r.Attempt, r.Status, r.ErrorCode)).ShouldBe(
            [(1, ScanStepRunStatus.Failed, SurveyPipelineFailures.WorkerInterrupted), (2, ScanStepRunStatus.Succeeded, null)]);
        tries[0].Directory.ShouldNotBe(tries[1].Directory);
    }

    [Fact]
    public async Task A_step_its_worker_was_stopped_in_twice_fails_the_run()
    {
        InterruptTheFirst(int.MaxValue);
        var id = await bench.SendCloudAsync();
        var run = await bench.StartRunAsync(id);
        await Should.ThrowAsync<InvalidOperationException>(run.Run.WaitAsync(TimeSpan.FromSeconds(20)));
        bench.Worker.Steps.ShouldBe([PointCloudEstimateStep.StepId, Py3dtilesTileStep.StepId, Py3dtilesTileStep.StepId]);
        await ShouldHaveFailedAsync(id, SurveyPipelineFailures.WorkerInterrupted, "tile");
    }

    [Fact]
    public async Task A_restart_between_two_tries_does_not_grant_a_third()
    {
        InterruptTheFirst(int.MaxValue);
        var id = await bench.SendCloudAsync();
        var tiling = bench.Worker.Hold(Py3dtilesTileStep.StepId);
        var run = await bench.StartRunAsync(id);
        await tiling.Reached;
        await bench.RestartAsync(run);
        await tiling.AnsweredAsync();

        // Taken up, the first try's end is read, and the second is stopped in as well.
        var second = bench.Worker.Hold(Py3dtilesTileStep.StepId);
        run = await bench.StartRunAsync(id);
        await second.Reached;
        await bench.RestartAsync(run);
        await second.AnsweredAsync();
        await Should.ThrowAsync<InvalidOperationException>(bench.RunAsync(id));
        bench.Worker.Steps.Count(s => s == Py3dtilesTileStep.StepId).ShouldBe(2);
        await ShouldHaveFailedAsync(id, SurveyPipelineFailures.WorkerInterrupted, "tile");

        // Asked for again by a person, it has its two tries again.
        InterruptTheFirst(0);
        await bench.RerunAsync(id, new { });
        await bench.RunAsync(id);
        await ShouldBeTiledAsync(id);
    }

    [Fact]
    public async Task A_run_whose_job_was_handed_to_another_process_leaves_the_worker_and_the_scan_alone()
    {
        var id = await bench.SendCloudAsync();
        var tiling = bench.Worker.Hold(Py3dtilesTileStep.StepId);
        var run = await bench.StartRunAsync(id);
        var directory = await tiling.Reached;

        // Its lease ran out while the database was out of its reach, and the queue handed the job on.
        await bench.ReadAsync(db => db.ProcessingJobs.Where(j => j.Id == run.JobId)
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.Attempts, j => j.Attempts + 1)));
        await run.Run.WaitAsync(TimeSpan.FromSeconds(20));

        tiling.WasCalledOff.ShouldBeFalse();
        Directory.Exists(directory).ShouldBeTrue();
        (await bench.StepRunsAsync(id))[^1].Status.ShouldBe(ScanStepRunStatus.Running);
        (await bench.ShownAsync(id)).GetProperty("status").GetString().ShouldBe("running");

        await bench.ReturnToQueueAsync(run.JobId);
        tiling.Release();
        await bench.RunAsync(id);
        bench.Worker.Steps.ShouldBe([PointCloudEstimateStep.StepId, Py3dtilesTileStep.StepId]);
        await ShouldBeTiledAsync(id);
    }

    [Fact]
    public async Task A_run_that_lost_its_job_while_storing_stores_nothing()
    {
        var id = await bench.SendCloudAsync();
        var tiling = bench.Worker.Hold(Py3dtilesTileStep.StepId);
        var run = await bench.StartRunAsync(id);
        await tiling.Reached;

        // Handed on and answered in the same moment: the answer is there before the run next asks
        // whether the job is still its own.
        await bench.ReadAsync(db => db.ProcessingJobs.Where(j => j.Id == run.JobId)
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.Attempts, j => j.Attempts + 1)));
        await tiling.AnsweredAsync();
        await run.Run.WaitAsync(TimeSpan.FromSeconds(20));

        (await bench.ArtefactsAsync(id)).ShouldNotContain(a => a.StepId == Py3dtilesTileStep.StepId);
        (await bench.StepRunsAsync(id))[^1].Status.ShouldBe(ScanStepRunStatus.Running);
        Directory.Exists(await tiling.Reached).ShouldBeTrue();
        await bench.ReturnToQueueAsync(run.JobId);
        await bench.RunAsync(id);
        bench.Worker.Steps.ShouldBe([PointCloudEstimateStep.StepId, Py3dtilesTileStep.StepId]);
        await ShouldBeTiledAsync(id);
    }

    [Fact]
    public async Task A_job_of_an_earlier_run_or_of_an_application_that_kept_no_rows_is_called_off_when_a_run_starts()
    {
        var id = await bench.SendCloudAsync();
        await bench.RunAsync(id);
        bench.Worker.Steps.Clear();

        // As an application that named a job's directory by its step alone left one, taken by the
        // worker; and another scan's, which is nobody's business here.
        var left = LeaveJob($"{id:N}-py3dtiles-tile");
        var others = LeaveJob($"{Guid.CreateVersion7():N}-py3dtiles-tile");
        var row = Guid.CreateVersion7();
        await bench.ReadAsync(async db =>
        {
            db.ScanStepRuns.Add(new ScanStepRun
            {
                Id = row, SurveyUploadId = id, JobId = -1, StepId = Py3dtilesTileStep.StepId, ParamsHash = "gone", IssuedAt = DateTimeOffset.UtcNow,
            });
            return await db.SaveChangesAsync();
        });

        await bench.RerunAsync(id, new { fromStep = Py3dtilesTileStep.StepId });
        await bench.RunAsync(id);
        Directory.Exists(left).ShouldBeFalse();
        Directory.Exists(others).ShouldBeTrue();
        (await bench.StepRunsAsync(id)).Single(r => r.Id == row).Status.ShouldBe(ScanStepRunStatus.Lost);
        bench.Worker.Steps.ShouldBe([Py3dtilesTileStep.StepId]);
        Directory.Delete(others, recursive: true);
        await ShouldBeTiledAsync(id);

        string LeaveJob(string name)
        {
            var directory = Path.Combine(bench.HandoffRoot, "jobs", name);
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "started"), "then");
            File.WriteAllText(Path.Combine(directory, "request.json"), "{}");
            return directory;
        }
    }

    [Fact]
    public async Task A_run_the_queue_gives_up_ends_its_open_step()
    {
        var id = await bench.SendCloudAsync();
        var tiling = bench.Worker.Hold(Py3dtilesTileStep.StepId);
        var run = await bench.StartRunAsync(id);
        await tiling.Reached;
        await bench.RestartAsync(run);
        await using (var scope = bench.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var job = await db.ProcessingJobs.SingleAsync(j => j.Id == run.JobId);
            job.Status = ProcessingJobStatus.Failed;
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetServices<IProcessingJobHandler>().Single(h => h.Kind == job.Kind)
                .AbandonedAsync(job, CancellationToken.None);
            await db.SaveChangesAsync();
        }

        (await bench.StepRunsAsync(id))[^1].Status.ShouldBe(ScanStepRunStatus.Lost);
        await ShouldHaveFailedAsync(id, SurveyPipelineFailures.Unexpected, "tile", directoriesGone: false);

        // The next run calls the job off and has the step done again.
        await bench.RerunAsync(id, new { });
        await bench.RunAsync(id);
        tiling.WasCalledOff.ShouldBeTrue();
        await ShouldBeTiledAsync(id);
    }

    [Fact]
    public async Task A_run_taken_up_where_processing_was_switched_off_meanwhile_calls_its_job_off()
    {
        var id = await bench.SendCloudAsync();
        var tiling = bench.Worker.Hold(Py3dtilesTileStep.StepId);
        var run = await bench.StartRunAsync(id);
        var directory = await tiling.Reached;
        await bench.RestartAsync(run);
        bench.Factory.Services.GetRequiredService<IOptions<ScanOptions>>().Value.ProcessingEnabled = false;
        await bench.RunAsync(id);

        tiling.WasCalledOff.ShouldBeTrue();
        Directory.Exists(directory).ShouldBeFalse();
        await ShouldHaveSucceededAsync(id);
        (await bench.ShownAsync(id)).GetProperty("message").GetString().ShouldBe(SurveyPipelineNotes.NoTiler);
        (await bench.StepRunsAsync(id))[^1].Status.ShouldBe(ScanStepRunStatus.Lost);
    }

    // The stride is how many statements apart the stops are. 1 stops at every one of them, some
    // minutes' work, and is what to set it to for once after a change to the order a run writes in.
    [Theory]
    [InlineData(false, 7, false)]
    [InlineData(true, 29, false)]
    [InlineData(false, 7, true)]
    public async Task A_run_cut_short_at_any_statement_of_its_own_ends_as_one_that_was_not(bool recording, int stride, bool databaseAway)
    {
        string[] asked = recording
            ? [
                HdmappingOdometryStep.StepId, HdmappingExportStep.StepId, PointCloudCheckStep.StepId, PointCloudRasterStep.StepId,
                PointCloudEstimateStep.StepId, Py3dtilesTileStep.StepId,
            ]
            : [PointCloudEstimateStep.StepId, Py3dtilesTileStep.StepId];

        // Every answer is of its own number, so what a run found cannot be taken for what an earlier
        // one did.
        var number = 0;
        bench.Worker.Answer = (directory, request) => NumberedAsync(directory, request, number);
        var id = recording ? await bench.SendRecordingAsync() : await bench.SendCloudAsync();
        await bench.RunAsync(id);

        var stops = 0;
        for (var at = 1; ; at += stride)
        {
            number++;
            bench.Worker.Steps.Clear();
            await bench.RerunAsync(id, new { fromStep = asked[0] });
            var jobId = await bench.QueuedJobAsync(id);
            var stoppedAt = databaseAway ? await FailAtAsync(id, jobId, at) : await bench.RunUntilAsync(id, (_, count) => count == at);
            if (stoppedAt is not null)
            {
                stops++;
                if (await bench.ReadAsync(db => db.ProcessingJobs.AnyAsync(j => j.Id == jobId && j.Status == ProcessingJobStatus.Queued)))
                {
                    await bench.RunAsync(id);
                }
            }

            var where = $"stopped at statement {at}: {stoppedAt}";
            bench.Worker.Steps.ShouldBe(asked, ignoreOrder: false, where);
            var facts = await bench.FactsAsync(id);
            facts.Estimate!.Voxels[0].Points.ShouldBe(number, where);
            facts.TileCount.ShouldBe(number, where);
            var rows = (await bench.StepRunsAsync(id)).Where(r => r.JobId == jobId && r.Status != ScanStepRunStatus.Lost).ToList();
            rows.ShouldAllBe(r => r.Status == ScanStepRunStatus.Succeeded, where);
            rows.Select(r => r.StepId).Where(s => s != ScanCentrelineStep.StepId).ShouldBe(asked, ignoreOrder: false, where);
            await ShouldBeTiledAsync(id, where);
            if (stoppedAt is null)
            {
                break;
            }
        }

        stops.ShouldBeGreaterThan(3);
    }

    /// <summary>
    /// Runs an upload's job with one statement of it failing because the database does not answer. The
    /// job is back in the queue afterwards, unless the run did without the statement. Answers the
    /// statement, or null when the run ended without coming to that number.
    /// </summary>
    private async Task<string?> FailAtAsync(Guid id, long jobId, int at)
    {
        string? failed = null;
        try
        {
            await bench.RunWatchedAsync(id, (statement, count) =>
            {
                if (count == at)
                {
                    failed = statement;
                    throw new NpgsqlException("the database did not answer", new TimeoutException());
                }
            });
        }
        catch (Exception e) when (JobRetry.IsPassingOfDatabase(e))
        {
            await bench.ReturnToQueueAsync(jobId);
        }

        return failed;
    }

    [Fact]
    public async Task A_step_to_be_done_again_on_another_computer_is_waited_for_wherever_the_run_was_stopped()
    {
        var id = await bench.SendRecordingAsync(HdmappingOdometryStep.StepId);
        await bench.RunAsync(id);
        await bench.SendSessionAsync(id);
        await bench.RunAsync(id);

        string[] asked =
        [
            HdmappingExportStep.StepId, PointCloudCheckStep.StepId, PointCloudRasterStep.StepId,
            PointCloudEstimateStep.StepId, Py3dtilesTileStep.StepId,
        ];
        for (var at = 1; ; at += 5)
        {
            bench.Worker.Steps.Clear();
            await bench.RerunAsync(id, new { fromStep = HdmappingOdometryStep.StepId });
            var stoppedAt = await bench.RunUntilAsync(id, (_, count) => count == at);
            if (stoppedAt is not null)
            {
                await bench.RunAsync(id);
            }

            // The session of the last time would do, and is not taken: it was asked for again.
            var where = $"stopped at statement {at}: {stoppedAt}";
            (await bench.ShownAsync(id)).GetProperty("stage").GetString().ShouldBe("awaitingExternal", where);
            bench.Worker.Steps.ShouldBeEmpty(where);

            // The new one is, and the request ends with it.
            await bench.SendSessionAsync(id);
            await bench.RunAsync(id);
            bench.Worker.Steps.ShouldBe(asked, ignoreOrder: false, where);
            await ShouldBeTiledAsync(id, where);
            if (stoppedAt is null)
            {
                break;
            }
        }
    }

    // ---- what is looked at ----

    private async Task ShouldBeTiledAsync(Guid id, string? where = null)
    {
        await ShouldHaveSucceededAsync(id, where);
        var artefacts = await bench.ArtefactsAsync(id);
        var tiles = artefacts.Where(a => a.Kind == ScanArtifactKind.PointCloudTiles).ShouldHaveSingleItem(where);
        artefacts.Where(a => a.StepId == PointCloudEstimateStep.StepId).ShouldHaveSingleItem(where);
        var facts = await bench.FactsAsync(id);
        facts.TileCount.ShouldNotBeNull(where);
        facts.Estimate.ShouldNotBeNull(where);
        var converted = await bench.ReadAsync(db => db.SurveyModels
            .Where(m => m.SurveyUploadId == id && m.PointCloud != null).Select(m => m.ConvertedFileId).SingleAsync());
        converted.ShouldBe(tiles.FileId, where);
    }

    private async Task ShouldHaveSucceededAsync(Guid id, string? where = null)
    {
        (await bench.ShownAsync(id)).GetProperty("status").GetString().ShouldBe("succeeded", where);
        bench.JobDirectories.ShouldBeEmpty(where);
        (await bench.StepRunsAsync(id)).ShouldNotContain(r => r.Status == ScanStepRunStatus.Running, where);
    }

    private async Task ShouldHaveFailedAsync(Guid id, string code, string stage, bool directoriesGone = true)
    {
        var shown = await bench.ShownAsync(id);
        shown.GetProperty("status").GetString().ShouldBe("failed");
        shown.GetProperty("stage").GetString().ShouldBe(stage);
        shown.GetProperty("error").GetProperty("code").GetString().ShouldBe(code);
        (await bench.StepRunsAsync(id)).ShouldNotContain(r => r.Status == ScanStepRunStatus.Running);
        if (directoriesGone)
        {
            bench.JobDirectories.ShouldBeEmpty();
        }
    }

    // The meshes a surface was saved as: of the scan's cave, and no part of the scan itself.
    private Task<int> WallMeshesAsync(Guid uploadId) =>
        bench.ReadAsync(db => db.SurveyModels.CountAsync(m =>
            m.SurveyUploadId == null && m.CaveFeatureId == db.SurveyUploads.Where(u => u.Id == uploadId).Select(u => u.CaveFeatureId).Single()));

    private Task PassTheLimitAsync(Guid uploadId) =>
        bench.ReadAsync(db => db.ScanStepRuns.Where(r => r.SurveyUploadId == uploadId && r.Status == ScanStepRunStatus.Running)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.DeadlineAt, DateTimeOffset.UtcNow.AddMinutes(-1))));

    // ---- what the worker answers ----

    private void InterruptTheFirst(int tilings)
    {
        var interrupted = 0;
        bench.Worker.Answer = (directory, request) =>
        {
            if (request.GetProperty("step").GetString() != Py3dtilesTileStep.StepId || interrupted++ >= tilings)
            {
                return ScanBench.Answer(directory, request);
            }

            CannedScanWorker.Finish(directory, "interrupted", [], reason: "the worker stopped during the step");
            return Task.CompletedTask;
        };
    }

    private static Task NumberedAsync(string directory, JsonElement request, int number)
    {
        if (request.GetProperty("step").GetString() == PointCloudEstimateStep.StepId)
        {
            var data = new
            {
                pointCount = 30,
                hasRgb = false,
                hasIntensity = true,
                full = new { points = 30, estimatedTileBytes = 510, estimatedSeconds = 17 },
                voxels = new[] { new { voxelCm = 5.0, points = number, estimatedTileBytes = 85, estimatedSeconds = 17 } },
            };
            CannedScanWorker.Finish(
                directory, "ok", [CannedScanWorker.Output(directory, "estimate", "estimate.json", JsonSerializer.SerializeToUtf8Bytes(data))], data);
        }
        else if (request.GetProperty("step").GetString() != Py3dtilesTileStep.StepId)
        {
            return ScanBench.Answer(directory, request);
        }
        else
        {
            CannedScanWorker.Finish(
                directory, "ok", [CannedScanWorker.Output(directory, "pointCloudTiles", "tiles.zip", ScanBench.Tiles)],
                new { pointCount = 30, originShift = new[] { 0.5, 0.5, 0.5 }, tileCount = number, archiveBytes = ScanBench.Tiles.LongLength, intensity = true },
                tool: "py3dtiles");
        }

        return Task.CompletedTask;
    }
}
