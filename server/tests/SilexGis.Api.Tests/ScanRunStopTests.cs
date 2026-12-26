// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Scans;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Scans;

namespace SilexGis.Api.Tests;

/// <summary>
/// Stopping a scan's processing: who may, what it does to a run wherever the run is, and that
/// nothing a finished step made is lost by it. And what an upload says its last run did.
/// </summary>
public sealed class ScanRunStopTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];
    private ScanBench bench = null!;

    public async ValueTask InitializeAsync() =>
        bench = await ScanBench.StartAsync(postgres, "scanstop", new Dictionary<string, string?> { ["Scans:PickupSeconds"] = "20" });

    public ValueTask DisposeAsync() => bench.DisposeAsync();

    // ---- who may, and when ----

    [Fact]
    public async Task Only_who_may_write_the_cave_may_stop_its_scan_and_who_may_not_see_it_hears_of_none()
    {
        var id = await bench.SendCloudAsync();
        using var anonymous = bench.Factory.CreateClient();
        await ShouldAnswerAsync(anonymous, id, HttpStatusCode.Unauthorized);

        var (_, reader) = await UserAsync(GlobalRoles.Viewer, "rd");
        await ShouldAnswerAsync(reader, id, HttpStatusCode.Forbidden);

        // An editor, who could stop it but for a deny written for them on the cave.
        var (deniedId, denied) = await UserAsync(GlobalRoles.Editor, "dn");
        await bench.ReadAsync(async db =>
        {
            db.AccessEntries.Add(new AccessEntry
            {
                SubjectKind = AccessSubjectKind.User,
                SubjectId = deniedId,
                Effect = AccessEffect.Deny,
                Domain = AccessDomain.Features,
                Actions = AccessAction.Read,
                ScopeKind = AccessScopeKind.Object,
                ScopeFeatureId = await db.SurveyUploads.Where(u => u.Id == id).Select(u => u.CaveFeatureId).SingleAsync(),
            });
            return await db.SaveChangesAsync();
        });
        await ShouldAnswerAsync(denied, id, HttpStatusCode.NotFound, "survey_upload.not_found");
        await ShouldAnswerAsync(bench.Owner, Guid.CreateVersion7(), HttpStatusCode.NotFound, "survey_upload.not_found");

        // A cave kept to its owner: somebody without a word about it hears of no upload either.
        await bench.ReadAsync(db => db.Features
            .Where(f => db.SurveyUploads.Any(u => u.Id == id && u.CaveFeatureId == f.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.Visibility, Visibility.Private)));
        await ShouldAnswerAsync(reader, id, HttpStatusCode.NotFound, "survey_upload.not_found");

        var row = await UploadAsync(id);
        (row.Status, row.StopRequestedAt).ShouldBe((SurveyUploadStatus.Queued, null));
        (await bench.StopAsync(id)).GetProperty("status").GetString().ShouldBe("failed");
    }

    [Fact]
    public async Task Only_a_scan_whose_processing_is_queued_or_running_is_stopped()
    {
        var finished = await bench.SendCloudAsync();
        await bench.RunAsync(finished);
        await ShouldAnswerAsync(bench.Owner, finished, HttpStatusCode.Conflict, "survey_upload.not_running");
        (await UploadAsync(finished)).StopRequestedAt.ShouldBeNull();

        // Waiting for a step done on another computer, nothing runs.
        var waiting = await bench.SendRecordingAsync(HdmappingOdometryStep.StepId);
        await bench.RunAsync(waiting);
        await ShouldAnswerAsync(bench.Owner, waiting, HttpStatusCode.Conflict, "survey_upload.not_running");

        var opened = await bench.Owner.PostAsJsonAsync("/api/v1/survey-uploads", new
        {
            source = "topodroid",
            cave = new { id = await bench.CreateCaveAsync() },
            surveyTitle = "Not a scan",
            files = new[] { new { name = "survey.zip", size = 10, role = "archive" } },
        });
        opened.StatusCode.ShouldBe(HttpStatusCode.Created, await opened.Content.ReadAsStringAsync());
        var survey = (await opened.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await ShouldAnswerAsync(bench.Owner, survey, HttpStatusCode.Conflict, "survey_upload.stop_not_offered");
    }

    [Fact]
    public async Task A_stop_asked_twice_is_the_first_ones()
    {
        var id = await bench.SendCloudAsync();
        var tiling = bench.Worker.Hold(Py3dtilesTileStep.StepId);
        var run = await bench.StartRunAsync(id);
        await tiling.Reached;
        await bench.RestartAsync(run);

        var asked = await bench.StopAsync(id);
        asked.GetProperty("status").GetString().ShouldBe("running");
        asked.GetProperty("stopRequested").GetBoolean().ShouldBeTrue();
        var first = await UploadAsync(id);
        first.StopRequestedAt.ShouldNotBeNull();

        var (_, another) = await UserAsync(GlobalRoles.Editor, "tw");
        (await bench.StopAsync(id, another)).GetProperty("stopRequested").GetBoolean().ShouldBeTrue();
        var second = await UploadAsync(id);
        (second.StopRequestedAt, second.StopRequestedBy).ShouldBe((first.StopRequestedAt, first.RequestedBy));

        // The act is in the cave's history, once.
        var trail = await bench.ReadAsync(db => db.AuditEntries.Where(a => a.EntityId == id.ToString()).Select(a => a.Changes).ToListAsync());
        trail.Count(c => c is not null && c.Contains("StopRequestedAt", StringComparison.OrdinalIgnoreCase)).ShouldBe(1);
        await bench.RunAsync(id);
    }

    // ---- where the run is when it is asked ----

    [Fact]
    public async Task A_step_with_the_worker_is_called_off_and_what_was_finished_is_kept()
    {
        var id = await bench.SendCloudAsync();
        var tiling = bench.Worker.Hold(Py3dtilesTileStep.StepId);
        var run = await bench.StartRunAsync(id);
        var directory = await tiling.Reached;
        await bench.StopAsync(id);
        await run.Run.WaitAsync(TimeSpan.FromSeconds(20));

        tiling.WasCalledOff.ShouldBeTrue();
        Directory.Exists(directory).ShouldBeFalse();
        var shown = await ShouldHaveStoppedAsync(id, "tile");
        shown.GetProperty("progress").GetInt32().ShouldBeInRange(1, 99);
        var rows = await bench.StepRunsAsync(id);
        rows.Select(r => (r.StepId, r.Status, r.ErrorCode)).ShouldBe(
            [(PointCloudEstimateStep.StepId, ScanStepRunStatus.Succeeded, null), (Py3dtilesTileStep.StepId, ScanStepRunStatus.Stopped, null)]);
        rows[1].FinishedAt.ShouldNotBeNull();
        (await bench.FactsAsync(id)).Estimate.ShouldNotBeNull();
        var estimate = (await bench.ArtefactsAsync(id)).Single(a => a.StepId == PointCloudEstimateStep.StepId).Id;

        // The run did as it was told: its job is no failure.
        (await bench.ReadAsync(db => db.ProcessingJobs.Where(j => j.Id == run.JobId).Select(j => j.Status).SingleAsync()))
            .ShouldBe(ProcessingJobStatus.Succeeded);

        // Asked for again, only the step that was called off is done.
        bench.Worker.Steps.Clear();
        await bench.RerunAsync(id, new { });
        (await UploadAsync(id)).StopRequestedAt.ShouldBeNull();
        await bench.RunAsync(id);
        bench.Worker.Steps.ShouldBe([Py3dtilesTileStep.StepId]);
        await ShouldBeTiledAsync(id);
        (await bench.ArtefactsAsync(id)).Single(a => a.StepId == PointCloudEstimateStep.StepId).Id.ShouldBe(estimate);
        Steps(await bench.ShownAsync(id)).ShouldBe([(PointCloudEstimateStep.StepId, "kept"), (Py3dtilesTileStep.StepId, "succeeded")]);
    }

    [Fact]
    public async Task A_run_still_in_the_queue_ends_at_once_and_its_job_then_does_nothing()
    {
        var id = await bench.SendCloudAsync();
        await bench.RunAsync(id);
        bench.Worker.Steps.Clear();
        await bench.RerunAsync(id, new { fromStep = PointCloudEstimateStep.StepId });

        // Before its first step a run has none to show, and least of all the last run's.
        (await bench.ShownAsync(id)).TryGetProperty("steps", out _).ShouldBeFalse();
        var rowsBefore = (await bench.StepRunsAsync(id)).Count;

        await bench.StopAsync(id);
        var shown = await ShouldHaveStoppedAsync(id, "archive");
        shown.GetProperty("finishedAt").ValueKind.ShouldBe(JsonValueKind.String);
        shown.GetProperty("pointCloud").GetProperty("tileCount").GetInt32().ShouldBe(4);

        await bench.RunAsync(id);
        bench.Worker.Steps.ShouldBeEmpty();
        await ShouldHaveStoppedAsync(id, "archive");
        (await bench.StepRunsAsync(id)).Count.ShouldBe(rowsBefore);

        // And one stopped before the scan was ever processed.
        var never = await bench.SendCloudAsync();
        await bench.StopAsync(never);
        await bench.RunAsync(never);
        bench.Worker.Steps.ShouldBeEmpty();
        await ShouldHaveStoppedAsync(never, "archive");
        await bench.RerunAsync(never, new { });
        await bench.RunAsync(never);
        await ShouldBeTiledAsync(never);
    }

    [Fact]
    public async Task A_run_asked_for_right_after_a_stop_in_the_queue_is_done_once()
    {
        var id = await bench.SendCloudAsync();
        var stopped = await bench.QueuedJobAsync(id);
        await bench.StopAsync(id);
        await bench.RerunAsync(id, new { });
        (await bench.ShownAsync(id)).TryGetProperty("stopRequested", out _).ShouldBeFalse();

        // The queue still holds the job of the run that was stopped, and comes to it first. It is not
        // the one that was asked for, and leaves the scan to that one.
        await QueuedJob.RunAsync(bench.Factory.Services, stopped);
        bench.Worker.Steps.ShouldBeEmpty();
        (await bench.ShownAsync(id)).GetProperty("status").GetString().ShouldBe("queued");
        await bench.RunAsync(id);
        bench.Worker.Steps.ShouldBe([PointCloudEstimateStep.StepId, Py3dtilesTileStep.StepId]);
        await ShouldBeTiledAsync(id);
        Steps(await bench.ShownAsync(id)).ShouldBe([(PointCloudEstimateStep.StepId, "succeeded"), (Py3dtilesTileStep.StepId, "succeeded")]);
    }

    [Fact]
    public async Task A_stop_that_meets_a_run_starting_stops_the_run()
    {
        var id = await bench.SendCloudAsync();
        await using var scope = bench.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        Task<JsonElement> stopping;
        await using (var starting = await db.Database.BeginTransactionAsync())
        {
            (await Infrastructure.Surveys.SurveyUploadWrites.StartAsync(db, id, CancellationToken.None)).ShouldBeTrue();
            stopping = Task.Run(() => bench.StopAsync(id));
            await LockWaits.UntilParkedAsync(db, 1, stopping, "the stop");
            await starting.CommitAsync();
        }

        // Read as queued, it was running by the time the stop was written: it is asked, not ended.
        var asked = await stopping;
        asked.GetProperty("status").GetString().ShouldBe("running");
        asked.GetProperty("stopRequested").GetBoolean().ShouldBeTrue();
        await bench.RunAsync(id);
        bench.Worker.Steps.ShouldBeEmpty();
        await ShouldHaveStoppedAsync(id, "archive");
    }

    [Fact]
    public async Task A_step_whose_products_are_being_stored_is_finished_first()
    {
        var id = await bench.SendCloudAsync();
        await StopAtAsync(id, statement =>
            bench.Worker.Taken == 1 && statement.Contains("INSERT INTO scan_artifacts", StringComparison.Ordinal));

        bench.Worker.Steps.ShouldBe([PointCloudEstimateStep.StepId]);
        await ShouldHaveStoppedAsync(id, stage: null);
        (await bench.StepRunsAsync(id)).ShouldHaveSingleItem().Status.ShouldBe(ScanStepRunStatus.Succeeded);
        (await bench.FactsAsync(id)).Estimate.ShouldNotBeNull();

        await bench.RerunAsync(id, new { });
        await bench.RunAsync(id);
        bench.Worker.Steps.ShouldBe([PointCloudEstimateStep.StepId, Py3dtilesTileStep.StepId]);
        await ShouldBeTiledAsync(id);
    }

    [Fact]
    public async Task An_answer_already_there_when_the_stop_is_asked_for_is_kept()
    {
        var id = await bench.SendCloudAsync();
        await StopAtAsync(id, _ => Answered(PointCloudEstimateStep.StepId));

        bench.Worker.Steps.ShouldBe([PointCloudEstimateStep.StepId]);
        await ShouldHaveStoppedAsync(id, stage: null);
        (await bench.StepRunsAsync(id)).ShouldHaveSingleItem().Status.ShouldBe(ScanStepRunStatus.Succeeded);
        (await bench.ArtefactsAsync(id)).ShouldContain(a => a.StepId == PointCloudEstimateStep.StepId);
    }

    // The first is before the files are copied, the second after the last look between two of them.
    [Theory]
    [InlineData("INSERT INTO scan_step_runs")]
    [InlineData("FROM files AS")]
    public async Task A_step_being_made_ready_is_not_given_to_the_worker(string at)
    {
        var id = await bench.SendCloudAsync();
        var opened = false;
        await StopAtAsync(id, statement =>
        {
            opened |= statement.Contains("INSERT INTO scan_step_runs", StringComparison.Ordinal);
            return opened && statement.Contains(at, StringComparison.Ordinal);
        });

        bench.Worker.Steps.ShouldBeEmpty();
        await ShouldHaveStoppedAsync(id, stage: null);
        var row = (await bench.StepRunsAsync(id)).ShouldHaveSingleItem();
        (row.Status, row.DeadlineAt).ShouldBe((ScanStepRunStatus.Stopped, null));
    }

    [Fact]
    public async Task A_step_its_worker_was_stopped_in_is_not_tried_again_for_a_run_asked_to_stop()
    {
        bench.Worker.Answer = (directory, _) =>
        {
            CannedScanWorker.Finish(directory, "interrupted", [], reason: "the worker stopped during the step");
            return Task.CompletedTask;
        };
        var id = await bench.SendCloudAsync();
        await StopAtAsync(id, _ => Answered(PointCloudEstimateStep.StepId));

        bench.Worker.Steps.ShouldBe([PointCloudEstimateStep.StepId]);
        await ShouldHaveStoppedAsync(id, stage: null);
        (await bench.StepRunsAsync(id)).ShouldHaveSingleItem().Status.ShouldBe(ScanStepRunStatus.Stopped);
    }

    [Fact]
    public async Task A_stop_that_comes_as_the_run_ends_changes_nothing()
    {
        var id = await bench.SendCloudAsync();
        var tiled = false;
        await StopAtAsync(id, statement =>
        {
            tiled |= statement.Contains("INSERT INTO scan_artifacts", StringComparison.Ordinal) && bench.Worker.Taken == 2;
            return tiled && statement.Contains("UPDATE survey_uploads", StringComparison.Ordinal)
                && statement.Contains("finished_at", StringComparison.Ordinal);
        });

        await ShouldBeTiledAsync(id);
        (await bench.ShownAsync(id)).TryGetProperty("stopRequested", out _).ShouldBeFalse();
        await ShouldAnswerAsync(bench.Owner, id, HttpStatusCode.Conflict, "survey_upload.not_running");

        // And is not left lying for the next run.
        await bench.RerunAsync(id, new { fromStep = Py3dtilesTileStep.StepId });
        await bench.RunAsync(id);
        await ShouldBeTiledAsync(id);
    }

    [Fact]
    public async Task A_run_waiting_for_a_worker_to_announce_itself_stops()
    {
        File.Delete(Path.Combine(bench.HandoffRoot, "capabilities.json"));
        var id = await bench.SendCloudAsync();
        var run = await bench.StartRunAsync(id);
        for (var waited = 0; (await bench.ShownAsync(id)).GetProperty("pointCloud").ValueKind == JsonValueKind.Null; waited++)
        {
            waited.ShouldBeLessThan(200);
            await Task.Delay(50);
        }

        await bench.StopAsync(id);
        await run.Run.WaitAsync(TimeSpan.FromSeconds(10));
        await ShouldHaveStoppedAsync(id, "inspect");
        (await bench.ShownAsync(id)).TryGetProperty("steps", out _).ShouldBeFalse();
    }

    // A stop lands between any two statements of a run. The stride is how many statements apart the
    // stops are; 1 tries every one of them, and is what to set it to for once after a change to the
    // order a run writes in.
    [Fact]
    public async Task A_run_asked_to_stop_at_any_statement_of_its_own_loses_nothing_finished()
    {
        const int stride = 5;
        var stops = 0;
        var ended = 0;
        for (var at = 1; ; at += stride)
        {
            var id = await bench.SendCloudAsync();
            bench.Worker.Steps.Clear();
            var asked = false;
            var asking = Task.CompletedTask;
            await bench.RunWatchedAsync(id, (_, number) =>
            {
                if (number == at)
                {
                    asked = true;
                    asking = Stop(id);
                }
            });
            await asking;
            var where = $"asked to stop at statement {at}";
            var shown = await bench.ShownAsync(id);
            var rows = await bench.StepRunsAsync(id);
            rows.ShouldNotContain(r => r.Status == ScanStepRunStatus.Running, where);
            bench.JobDirectories.ShouldBeEmpty(where);
            if (!asked)
            {
                await ShouldBeTiledAsync(id, where);
                break;
            }

            stops++;
            if (shown.GetProperty("status").GetString() == "succeeded")
            {
                ended++;
                await ShouldBeTiledAsync(id, where);
                continue;
            }

            shown.GetProperty("error").GetProperty("code").GetString().ShouldBe(SurveyPipelineFailures.Stopped, where);
            var done = rows.Where(r => r.Status == ScanStepRunStatus.Succeeded).Select(r => r.StepId).ToList();
            bench.Worker.Steps.Clear();
            await bench.RerunAsync(id, new { });
            await bench.RunAsync(id);
            await ShouldBeTiledAsync(id, where);
            string[] both = [PointCloudEstimateStep.StepId, Py3dtilesTileStep.StepId];
            bench.Worker.Steps.ShouldBe(both.Except(done), ignoreOrder: false, where);
        }

        stops.ShouldBeGreaterThan(5);
        ended.ShouldBeLessThan(stops);
    }

    // ---- a stop and a restart ----

    [Fact]
    public async Task A_stop_asked_for_while_the_application_was_away_ends_the_run_where_it_was()
    {
        var id = await bench.SendCloudAsync();
        var tiling = bench.Worker.Hold(Py3dtilesTileStep.StepId);
        var run = await bench.StartRunAsync(id);
        var directory = await tiling.Reached;
        await bench.RestartAsync(run);
        var progress = (await bench.StopAsync(id)).GetProperty("progress").GetInt32();
        tiling.WasCalledOff.ShouldBeFalse();
        await bench.RunAsync(id);

        tiling.WasCalledOff.ShouldBeTrue();
        Directory.Exists(directory).ShouldBeFalse();
        bench.Worker.Steps.ShouldBe([PointCloudEstimateStep.StepId, Py3dtilesTileStep.StepId]);
        var shown = await ShouldHaveStoppedAsync(id, "tile");
        shown.GetProperty("progress").GetInt32().ShouldBe(progress);
        Steps(shown).ShouldBe([(PointCloudEstimateStep.StepId, "succeeded"), (Py3dtilesTileStep.StepId, "stopped")]);
    }

    [Fact]
    public async Task An_application_restarted_again_and_again_while_it_stops_a_run_still_stops_it()
    {
        var id = await bench.SendCloudAsync();
        var tiling = bench.Worker.Hold(Py3dtilesTileStep.StepId);
        var run = await bench.StartRunAsync(id);
        await tiling.Reached;
        await bench.RestartAsync(run);
        await bench.StopAsync(id);

        var at = 1;
        for (; await bench.RunUntilAsync(id, (_, number) => number == at) is not null; at++)
        {
            at.ShouldBeLessThan(100);
        }

        at.ShouldBeGreaterThan(4);
        tiling.WasCalledOff.ShouldBeTrue();
        await ShouldHaveStoppedAsync(id, "tile");
        (await bench.StepRunsAsync(id))[^1].Status.ShouldBe(ScanStepRunStatus.Stopped);
        (await NoticesAsync(id)).ShouldBe(0);
    }

    [Fact]
    public async Task A_database_away_for_a_moment_does_not_leave_a_stopped_scan_running_for_ever()
    {
        var id = await bench.SendCloudAsync();
        var tiling = bench.Worker.Hold(Py3dtilesTileStep.StepId);
        var run = await bench.StartRunAsync(id);
        await tiling.Reached;
        await bench.RestartAsync(run);
        await bench.StopAsync(id);
        var failures = 0;
        await bench.RunWatchedAsync(id, (statement, _) =>
        {
            if (statement.Contains("UPDATE survey_uploads", StringComparison.Ordinal) && failures++ == 0)
            {
                throw new NpgsqlException("the database did not answer", new TimeoutException());
            }
        });

        failures.ShouldBe(2);
        await ShouldHaveStoppedAsync(id, "tile");
    }

    [Fact]
    public async Task A_run_asked_to_stop_and_then_given_up_by_the_queue_was_stopped()
    {
        var id = await bench.SendCloudAsync();
        var tiling = bench.Worker.Hold(Py3dtilesTileStep.StepId);
        var run = await bench.StartRunAsync(id);
        await tiling.Reached;
        await bench.RestartAsync(run);
        await bench.StopAsync(id);
        await using (var scope = bench.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var job = await db.ProcessingJobs.SingleAsync(j => j.Id == run.JobId);
            job.Status = ProcessingJobStatus.Failed;
            job.CompletedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetServices<IProcessingJobHandler>().Single(h => h.Kind == job.Kind)
                .AbandonedAsync(job, CancellationToken.None);
            await db.SaveChangesAsync();
        }

        var shown = await ShouldHaveStoppedAsync(id, "tile", directoriesGone: false);
        Steps(shown).Length.ShouldBe(2);
        (await NoticesAsync(id)).ShouldBe(0);
        tiling.Release();
    }

    // ---- who is told ----

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_uploader_is_told_of_a_stop_unless_it_was_their_own(bool running)
    {
        var (_, another) = await UserAsync(GlobalRoles.Editor, "nt");
        foreach (var (client, notices) in new[] { (bench.Owner, 0), (another, 1) })
        {
            var id = await bench.SendCloudAsync();
            if (running)
            {
                var tiling = bench.Worker.Hold(Py3dtilesTileStep.StepId);
                var run = await bench.StartRunAsync(id);
                await tiling.Reached;
                await bench.StopAsync(id, client);
                await run.Run.WaitAsync(TimeSpan.FromSeconds(20));
            }
            else
            {
                await bench.StopAsync(id, client);
                await bench.RunAsync(id);
            }

            (await UploadAsync(id)).ErrorCode.ShouldBe(SurveyPipelineFailures.Stopped);
            (await NoticesAsync(id)).ShouldBe(notices);
        }
    }

    // ---- what the last run did ----

    [Fact]
    public async Task An_upload_tells_its_readers_what_its_last_run_did_and_the_public_page_does_not()
    {
        var interrupted = 0;
        bench.Worker.Answer = (directory, request) =>
        {
            if (request.GetProperty("step").GetString() != Py3dtilesTileStep.StepId || interrupted++ > 0)
            {
                return ScanBench.Answer(directory, request);
            }

            CannedScanWorker.Finish(directory, "interrupted", [], reason: "the worker stopped during the step", seconds: 0);
            return Task.CompletedTask;
        };
        var id = await bench.SendCloudAsync();
        await bench.RunAsync(id);

        var (_, reader) = await UserAsync(GlobalRoles.Viewer, "st");
        var shown = await reader.GetFromJsonAsync<JsonElement>($"/api/v1/survey-uploads/{id}");
        Steps(shown).ShouldBe(
            [(PointCloudEstimateStep.StepId, "succeeded"), (Py3dtilesTileStep.StepId, "failed"), (Py3dtilesTileStep.StepId, "succeeded")]);
        var steps = shown.GetProperty("steps").EnumerateArray().ToList();
        steps.Select(s => s.GetProperty("attempt").GetInt32()).ShouldBe([1, 1, 2]);
        steps[1].GetProperty("errorCode").GetString().ShouldBe(SurveyPipelineFailures.WorkerInterrupted);
        // The worker that found the step cut short did none of it: its own nought is not how long the step took.
        steps[1].GetProperty("seconds").ValueKind.ShouldBe(JsonValueKind.Null);
        steps[2].GetProperty("tool").GetString().ShouldBe("py3dtiles");
        steps[2].GetProperty("toolVersion").GetString().ShouldBe("test-1.0");
        steps[2].GetProperty("finishedAt").GetDateTimeOffset().ShouldBeGreaterThanOrEqualTo(steps[2].GetProperty("startedAt").GetDateTimeOffset());
        steps[2].EnumerateObject().Select(p => p.Name).ShouldBe(
            ["stepId", "status", "attempt", "startedAt", "finishedAt", "seconds", "tool", "toolVersion", "errorCode"]);

        // The page anybody holding the link may open names no step, and no wish to stop one.
        await bench.RerunAsync(id, new { fromStep = Py3dtilesTileStep.StepId });
        var tiling = bench.Worker.Hold(Py3dtilesTileStep.StepId);
        var run = await bench.StartRunAsync(id);
        await tiling.Reached;
        await bench.RestartAsync(run);
        await bench.StopAsync(id);
        Steps(await bench.ShownAsync(id)).ShouldBe([(PointCloudEstimateStep.StepId, "kept"), (Py3dtilesTileStep.StepId, "running")]);
        var link = (await bench.ShownAsync(id)).GetProperty("publicLink").GetProperty("url").GetString()!;
        using var anonymous = bench.Factory.CreateClient();
        var page = await anonymous.GetFromJsonAsync<JsonElement>($"/api/v1/public/survey-uploads/{link["/p/survey/".Length..]}");
        page.GetProperty("status").GetString().ShouldBe("running");
        page.TryGetProperty("steps", out _).ShouldBeFalse();
        page.TryGetProperty("stopRequested", out _).ShouldBeFalse();
        await bench.RunAsync(id);
    }

    // ---- helpers ----

    /// <summary>Runs an upload's job and asks it to stop, once, as the first statement chosen is about to be sent.</summary>
    private async Task StopAtAsync(Guid id, Func<string, bool> at)
    {
        Task? asking = null;
        await bench.RunWatchedAsync(id, (statement, _) =>
        {
            if (asking is null && at(statement))
            {
                asking = Stop(id);
            }
        });
        await asking.ShouldNotBeNull("the run never came to the statement the stop was to meet");
    }

    /// <summary>
    /// Asks for the stop in the middle of a statement of the run's, and waits for the answer so that
    /// the run cannot get ahead of it. Not for long: where the run itself holds the upload's row, the
    /// request is answered only once the run goes on. The caller waits for the rest.
    /// </summary>
    private Task Stop(Guid id)
    {
        var asking = Task.Run(async () =>
        {
            var response = await bench.Owner.PostAsync($"/api/v1/survey-uploads/{id}/stop", null);
            response.StatusCode.ShouldBeOneOf(HttpStatusCode.Accepted, HttpStatusCode.Conflict);
        });
        Task.WaitAny([asking], TimeSpan.FromSeconds(3));
        return asking;
    }

    /// <summary>Whether the worker's answer to a step is there to be read.</summary>
    private bool Answered(string stepId) =>
        bench.JobDirectories.Any(d =>
            d.Contains(stepId.Replace('.', '-'), StringComparison.Ordinal) && File.Exists(Path.Combine(d, "result.json")));

    private async Task<(Guid Id, HttpClient Client)> UserAsync(string role, string prefix)
    {
        var email = $"scanstop-{prefix}-{suffix}@t.local";
        var id = await AuthHelper.CreateUserAsync(bench.Factory, role, email);
        return (id, await AuthHelper.BearerClientAsync(bench.Factory, email));
    }

    private static async Task ShouldAnswerAsync(HttpClient client, Guid id, HttpStatusCode status, string? code = null)
    {
        var response = await client.PostAsync($"/api/v1/survey-uploads/{id}/stop", null);
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(status, body);
        if (code is not null)
        {
            JsonDocument.Parse(body).RootElement.GetProperty("code").GetString().ShouldBe(code);
        }
    }

    private Task<SurveyUpload> UploadAsync(Guid id) => bench.ReadAsync(db => db.SurveyUploads.SingleAsync(u => u.Id == id));

    private async Task<JsonElement> ShouldHaveStoppedAsync(Guid id, string? stage, bool directoriesGone = true)
    {
        var shown = await bench.ShownAsync(id);
        shown.GetProperty("status").GetString().ShouldBe("failed");
        shown.GetProperty("error").GetProperty("code").GetString().ShouldBe(SurveyPipelineFailures.Stopped);
        shown.GetProperty("error").GetProperty("message").GetString().ShouldBe(SurveyPipelineNotes.Stopped);
        shown.TryGetProperty("stopRequested", out _).ShouldBeFalse();
        if (stage is not null)
        {
            shown.GetProperty("stage").GetString().ShouldBe(stage);
        }

        (await bench.StepRunsAsync(id)).ShouldNotContain(r => r.Status == ScanStepRunStatus.Running);
        if (directoriesGone)
        {
            bench.JobDirectories.ShouldBeEmpty();
        }

        return shown;
    }

    private async Task ShouldBeTiledAsync(Guid id, string? where = null)
    {
        var shown = await bench.ShownAsync(id);
        shown.GetProperty("status").GetString().ShouldBe("succeeded", where);
        shown.GetProperty("pointCloud").GetProperty("tileCount").GetInt32().ShouldBe(4, where);
        (await bench.ArtefactsAsync(id)).Count(a => a.Kind == ScanArtifactKind.PointCloudTiles).ShouldBe(1, where);
        bench.JobDirectories.ShouldBeEmpty(where);
    }

    /// <summary>How many "your survey upload failed" notices name this upload's page.</summary>
    private async Task<int> NoticesAsync(Guid id)
    {
        var failed = await bench.ReadAsync(db => db.Notifications
            .Where(n => n.TemplateKey == MessageTemplateCatalog.NotifySurveyUploadFailed)
            .Select(n => n.Placeholders)
            .ToListAsync());
        return failed.Count(p => p.Contains(id.ToString(), StringComparison.Ordinal));
    }

    private static (string, string)[] Steps(JsonElement shown) =>
        [.. shown.GetProperty("steps").EnumerateArray().Select(s => (s.GetProperty("stepId").GetString()!, s.GetProperty("status").GetString()!))];
}
