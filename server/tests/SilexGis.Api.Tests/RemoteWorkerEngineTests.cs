// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Runners;
using SilexGis.Infrastructure.Pipelines.Workers;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// A build whose compile runs on another machine, through the real engine and the real routes: how it
/// ends well, and what each way of its going wrong costs. The machine is a worker inside the test,
/// which leaves out what the test is about; times are moved in the rows, never waited for.
/// </summary>
/// <remarks>Every repository, cave and machine is invented.</remarks>
public sealed class RemoteWorkerEngineTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private readonly SwitchedCompiler own = new(new FakeSurveyCompiler());
    private readonly PipelineStepObserver observer = new()
    {
        FencePoll = TimeSpan.FromMilliseconds(100), FenceSettle = TimeSpan.Zero, TimeoutGrace = TimeSpan.FromSeconds(1),
    };

    private PipelineRightsWorld world = null!;

    public async ValueTask InitializeAsync()
    {
        world = await PipelineRightsWorld.CreateAsync(
            postgres.ConnectionString,
            configure: services =>
            {
                services.Replace(ServiceDescriptor.Singleton<ISurveyCompiler>(own));
                services.AddSingleton(observer);
                services.Replace(ServiceDescriptor.Singleton(sp =>
                    ActivatorUtilities.CreateInstance<RemoteWorkerStepRunner>(sp, TimeSpan.FromMilliseconds(50))));
            },
            settings: new Dictionary<string, string?>
            {
                ["Pipeline:Workers:Enabled"] = "true",
                ["Pipeline:Workers:Prefer"] = "workers",
                ["Pipeline:Workers:TransferAllowance"] = "00:00:02",
            });
        await world.ForgetWorkersAsync();
    }

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Fact]
    public async Task A_build_compiled_on_a_worker_ends_as_one_compiled_here_and_its_result_stands_in_until_the_worker_is_withdrawn()
    {
        own.IsAvailable = false;
        // A name with both of the marks a step's row sets round it.
        const string name = "invented #2: the box";
        var issued = await world.IssueAsync(name: name);
        using var worker = new TestBuildWorker(world, issued.Token);
        await SayHelloAsync(worker, issued);
        var linkId = await LinkAsync();
        var runId = await world.BuildAsync(linkId);
        var building = Start(runId);
        await worker.BuildAsync(await worker.ClaimAsync());
        (await building).ShouldNotBeNull("the build is recorded as a version");

        var (run, compile) = await ReadAsync(runId);
        run.Status.ShouldBe(PipelineStatus.Succeeded);
        compile.Worker.ShouldBe(WorkerStepName.Of(name, issued.Id));
        compile.ToolVersion.ShouldBe(FakeSurveyCompiler.FakeVersion);
        compile.ReuseKey.ShouldNotBeNull();

        // The build's page names the machine for the one step it ran, and no step of this server's.
        (await WorkersShownAsync(runId)).ShouldBe([(compile.StepId, name)]);
        var attempt = (await AttemptsAsync(compile.Id)).ShouldHaveSingleItem();
        (attempt.Status, attempt.ExitCode, attempt.TimedOut).ShouldBe((PipelineAttemptStatus.Succeeded, StepExitCodes.Ok, false));
        var log = await LogAsync(compile.Id);
        log.ShouldContain(l => l.Stream == StepLogStreams.Engine && l.Content.Contains("The worker's own last line."));
        log.ShouldContain(l => l.Stream == StepLogStreams.Tool && l.Content.Contains("reading source files"));
        var task = (await TasksAsync(runId)).ShouldHaveSingleItem();
        (task.State, task.ClosedAs).ShouldBe((PipelineWorkerTaskState.Closed, WorkerTaskClosings.Completed));
        Directory.Exists(world.FoldersOf(task.AttemptId).Root).ShouldBeFalse("the attempt's folder goes as any step's does");

        // The same commit again: answered from the first, since the worker's own tool is what would run it.
        var second = await BuiltAsync(linkId);
        (await ReadAsync(second)).Compile.ReusedFromStepRunId.ShouldBe(compile.Id);
        (await WorkersShownAsync(second)).ShouldBeEmpty("a step answered from an earlier result ran nowhere");
        (await TasksAsync(second)).ShouldBeEmpty();

        // Withdrawn, with what it built: the copy stands in for nothing either, and the next worker compiles.
        (await world["admin"].Client.DeleteAsync($"{WorkerWorld.Admin}/{issued.Id}?stopReuse=true")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var nextIssued = await world.IssueAsync();
        using var next = new TestBuildWorker(world, nextIssued.Token);
        await SayHelloAsync(next, nextIssued);
        var third = await world.BuildAsync(linkId);
        building = Start(third);
        await next.BuildAsync(await next.ClaimAsync());
        (await building).ShouldNotBeNull();
        (await ReadAsync(third)).Compile.Worker.ShouldEndWith(WorkerStepName.Suffix(nextIssued.Id));
    }

    /// <summary>
    /// The moment between a result read and its step closed. The withdrawal clears what is stored by
    /// then, and this is not stored yet.
    /// </summary>
    [Fact]
    public async Task A_result_whose_worker_is_withdrawn_before_its_step_is_closed_is_the_builds_and_no_later_ones()
    {
        own.IsAvailable = false;
        var issued = await world.IssueAsync();
        using var worker = new TestBuildWorker(world, issued.Token);
        await SayHelloAsync(worker, issued);
        var runId = await world.BuildAsync(await LinkAsync());
        observer.BeforeClose = async stepRunId =>
        {
            if (await world.DbAsync(db => db.PipelineStepRuns.AnyAsync(s => s.Id == stepRunId && s.StepType == PipelineSteps.TherionCompile)))
            {
                (await world["admin"].Client.DeleteAsync($"{WorkerWorld.Admin}/{issued.Id}?stopReuse=true")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
            }
        };
        var building = Start(runId);
        await worker.BuildAsync(await worker.ClaimAsync());
        (await building).ShouldNotBeNull();

        var (_, compile) = await ReadAsync(runId);
        compile.Status.ShouldBe(PipelineStatus.Succeeded);
        compile.Worker.ShouldBe(WorkerStepName.Of(issued.Shown.GetProperty("name").GetString()!, issued.Id));
        compile.ReuseKey.ShouldBeNull();
    }

    [Fact]
    public async Task A_step_no_worker_takes_is_compiled_here_in_the_same_attempt_and_fails_so_when_there_is_no_compiler_here()
    {
        await ReadyWorkerAsync();
        var linkId = await LinkAsync();
        var runId = await world.BuildAsync(linkId);
        var building = Start(runId);
        await WaitedTooLongAsync(runId, 1);
        (await building).ShouldNotBeNull();
        var (_, compile) = await ReadAsync(runId);
        compile.Worker.ShouldBe("therion-local");
        (await AttemptsAsync(compile.Id)).Select(a => (a.Status, a.ErrorCode)).ShouldBe([(PipelineAttemptStatus.Succeeded, null)]);
        (await TasksAsync(runId)).ShouldHaveSingleItem().ClosedAs.ShouldBe(WorkerTaskClosings.Unclaimed);

        // With no compiler of its own the installation asks again, until the queue tries no more.
        own.IsAvailable = false;
        var other = await world.BuildAsync(await LinkAsync());
        building = Start(other);
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            await WaitedTooLongAsync(other, attempt);
        }

        (await building).ShouldBeNull();
        (await ReadAsync(other)).Compile.ErrorCode.ShouldBe(PipelineFailureSentences.WorkerUnavailable);
    }

    [Fact]
    public async Task A_worker_that_goes_quiet_costs_one_attempt_and_its_late_calls_change_nothing()
    {
        using var worker = await ReadyWorkerAsync();
        var runId = await world.BuildAsync(await LinkAsync());
        var building = Start(runId);
        var held = await worker.TakeAsync();
        await world.LoseLeaseAsync(held.Id);
        (await building).ShouldNotBeNull();

        var (_, compile) = await ReadAsync(runId);
        compile.Worker.ShouldBe("therion-local", "a worker that has just died is taken for one that is there, and is not asked again");
        (await AttemptsAsync(compile.Id)).Select(a => (a.Status, a.ErrorCode)).ShouldBe(
            [(PipelineAttemptStatus.Failed, PipelineFailureSentences.WorkerLost), (PipelineAttemptStatus.Succeeded, null)]);
        (await TasksAsync(runId)).ShouldHaveSingleItem().ClosedAs.ShouldBe(WorkerTaskClosings.Expired);
        (await world.DbAsync(db => WorkerTasksSql.PreviousClosingAsync(db, compile.Id, 2, CancellationToken.None))).ShouldBe(WorkerTaskClosings.Expired);
        (await world.DbAsync(db => WorkerTasksSql.PreviousClosingAsync(db, compile.Id, 3, CancellationToken.None)))
            .ShouldBeNull("the second attempt was no worker's, whatever became of the first");
        await NotHeldAsync(worker.Client.CompleteAsync(held));
        await NotHeldAsync(worker.Client.PutAsync(held, "files/late", "x"));
        Directory.Exists(world.FoldersOf((await world.TaskAsync(held.Id)).AttemptId).Root).ShouldBeFalse();
    }

    [Fact]
    public async Task A_claim_whose_answer_never_arrived_is_offered_again_and_costs_no_attempt()
    {
        own.IsAvailable = false;
        using var worker = await ReadyWorkerAsync();
        using var other = await ReadyWorkerAsync();
        var runId = await world.BuildAsync(await LinkAsync());
        var building = Start(runId);
        var lost = await worker.ClaimAsync();
        await world.LoseLeaseAsync(lost.Id);
        var held = await other.ClaimAsync();
        held.Id.ShouldBe(lost.Id);
        await NotHeldOrGoneAsync(worker.Client.BeatAsync(lost));
        await other.BuildAsync(held);
        (await building).ShouldNotBeNull();
        (await AttemptsAsync((await ReadAsync(runId)).Compile.Id)).Count.ShouldBe(1);

        // Silent, and nobody wants it: it is not offered for ever.
        var second = await world.BuildAsync(await LinkAsync());
        building = Start(second);
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            lost = await worker.ClaimAsync();
            await world.DbAsync(db => db.PipelineWorkerTasks.Where(t => t.Id == lost.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.CreatedAt, t => t.CreatedAt.AddHours(-2))));
            await world.LoseLeaseAsync(lost.Id);
            await ClosedAsync(lost.Id);
            (await world.TaskAsync(lost.Id)).ClosedAs.ShouldBe(WorkerTaskClosings.Expired);
        }

        (await building).ShouldBeNull();
        (await ReadAsync(second)).Compile.ErrorCode.ShouldBe(PipelineFailureSentences.WorkerLost);
    }

    [Fact]
    public async Task A_stopped_build_ends_when_its_worker_was_told_and_waits_for_nothing_it_does_then()
    {
        using var worker = await ReadyWorkerAsync();
        var runId = await world.BuildAsync(await LinkAsync());
        var building = Start(runId);
        var held = await worker.TakeAsync();
        await StopAsync(runId);
        await UntilAsync(async () => (await world.TaskAsync(held.Id)).CancelRequestedAt is not null);
        using (var told = await worker.Client.BeatAsync(held))
        {
            using var answer = JsonDocument.Parse(await told.Content.ReadAsStringAsync());
            answer.RootElement.GetProperty("action").GetString().ShouldBe(WorkerProtocol.ActionCancel);
        }

        // The worker does nothing more, and the build has ended all the same.
        await building.WaitAsync(TimeSpan.FromSeconds(30));
        var (run, compile) = await ReadAsync(runId);
        (run.Status, compile.Status, compile.ErrorCode).ShouldBe((PipelineStatus.Cancelled, PipelineStatus.Cancelled, null));
        (await world.TaskAsync(held.Id)).ClosedAs.ShouldBe(WorkerTaskClosings.Cancelled);
        await NotHeldAsync(worker.Client.CompleteAsync(held));

        // One nobody has taken yet waits for nobody either.
        var second = await world.BuildAsync(await LinkAsync());
        building = Start(second);
        await OfferedAsync(second, 1);
        await StopAsync(second);
        await building.WaitAsync(TimeSpan.FromSeconds(30));
        (await ReadAsync(second)).Run.Status.ShouldBe(PipelineStatus.Cancelled);
        (await TasksAsync(second)).ShouldHaveSingleItem().ClosedAs.ShouldBe(WorkerTaskClosings.Cancelled);
    }

    [Fact]
    public async Task The_time_limit_starts_when_the_worker_shows_itself_and_has_room_for_the_transfers()
    {
        using var worker = await ReadyWorkerAsync();
        var runId = await world.BuildAsync(await LinkAsync());
        var lane = await ToTheCompileAsync(runId);
        await world.DbAsync(db => db.PipelineStepRuns.Where(s => s.PipelineRunId == runId && s.StepType == PipelineSteps.TherionCompile)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.TimeoutSeconds, 1)));
        var turn = lane.TurnAsync(CancellationToken.None);
        var held = await worker.ClaimAsync();
        await Task.Delay(TimeSpan.FromSeconds(5));
        (await world.TaskAsync(held.Id)).State.ShouldBe(PipelineWorkerTaskState.Claimed, "a step nobody has begun spends no time");
        var clock = Stopwatch.StartNew();
        (await worker.Client.BeatAsync(held)).StatusCode.ShouldBe(HttpStatusCode.OK);
        await turn;

        // One second of its own, one of the engine's grace, two for the transfers.
        clock.Elapsed.ShouldBeGreaterThan(TimeSpan.FromSeconds(3.5));
        var (_, compile) = await ReadAsync(runId);
        compile.ErrorCode.ShouldBe(PipelineFailureSentences.StepTimeout);
        (await world.TaskAsync(held.Id)).ClosedAs.ShouldBe(WorkerTaskClosings.Withdrawn);
        await NotHeldAsync(worker.Client.BeatAsync(held));
    }

    [Fact]
    public async Task An_application_that_stops_takes_its_task_back_and_one_that_died_leaves_it_to_the_next_attempt_and_the_sweep()
    {
        using var worker = await ReadyWorkerAsync();
        own.IsAvailable = false;
        var runId = await world.BuildAsync(await LinkAsync());
        var lane = await ToTheCompileAsync(runId);
        using var stopping = new CancellationTokenSource();
        var turn = lane.TurnAsync(stopping.Token);
        var held = await worker.TakeAsync();
        await stopping.CancelAsync();
        await Record.ExceptionAsync(() => turn);
        (await world.TaskAsync(held.Id)).ClosedAs.ShouldBe(WorkerTaskClosings.Withdrawn);
        await NotHeldAsync(worker.Client.BeatAsync(held));

        // The process that held the step is gone and closed nothing: its attempt and its task are open.
        await world.DbAsync(db => db.PipelineWorkerTasks.Where(t => t.Id == held.Id).ExecuteUpdateAsync(s => s
            .SetProperty(t => t.State, PipelineWorkerTaskState.Claimed).SetProperty(t => t.ClosedAs, (string?)null)));
        await world.DbAsync(db => db.ProcessingJobs.Where(j => j.Kind == ProcessingJobKinds.PipelineStep && j.Status == ProcessingJobStatus.Running)
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, ProcessingJobStatus.Queued)));
        var building = Start(runId);
        var again = await worker.ClaimAsync();
        again.Id.ShouldNotBe(held.Id, "it holds one step at a time, and the first is not held against it any more");
        (await world.TaskAsync(held.Id)).ClosedAs.ShouldBe(WorkerTaskClosings.Withdrawn);
        await worker.BuildAsync(again);
        (await building).ShouldNotBeNull();

        // And one whose attempt no claim will come back to: the sweep's.
        var orphan = await world.HoldAsync(runId, (await world.TaskAsync(again.Id)).WorkerId);
        var configuration = new ConfigurationBuilder()
            .AddConfiguration(world.Factory.Services.GetRequiredService<IConfiguration>())
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Jobs:PollSeconds"] = "1", ["Jobs:SweepSeconds"] = "1" })
            .Build();
        using var steps = new PipelineStepWorker(
            world.Factory.Services.GetRequiredService<IServiceScopeFactory>(),
            configuration,
            world.Factory.Services.GetRequiredService<IOptions<PipelineOptions>>(),
            NullLogger<PipelineStepWorker>.Instance);
        await steps.StartAsync(CancellationToken.None);
        await ClosedAsync(orphan.Id);
        await steps.StopAsync(CancellationToken.None);
        (await world.TaskAsync(orphan.Id)).ClosedAs.ShouldBe(WorkerTaskClosings.Withdrawn);
    }

    [Fact]
    public async Task A_task_taken_back_or_gone_is_a_failure_in_passing_and_one_that_cannot_be_closed_keeps_its_folder()
    {
        own.IsAvailable = false;
        using var worker = await ReadyWorkerAsync();
        var runId = await world.BuildAsync(await LinkAsync());
        var building = Start(runId);

        // By another hand, as a refused download or the worker's withdrawal closes one.
        var held = await worker.TakeAsync();
        (await world.DbAsync(db => WorkerTasksSql.CloseAsync(db, held.Id, WorkerTaskClosings.Withdrawn, CancellationToken.None))).ShouldBeTrue();

        // And with its row gone.
        held = await worker.TakeAsync();
        await world.DbAsync(db => db.PipelineWorkerTasks.Where(t => t.Id == held.Id).ExecuteDeleteAsync());

        // The third ends well on the worker, and the database will not have it closed.
        held = await worker.ClaimAsync();
        var attemptId = (await world.TaskAsync(held.Id)).AttemptId;
        await ExecuteAsync("""
            CREATE FUNCTION no_close() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'invented refusal'; END $$;
            CREATE TRIGGER no_close BEFORE UPDATE ON pipeline_worker_tasks FOR EACH ROW WHEN (NEW.state = 3) EXECUTE FUNCTION no_close();
            """);
        try
        {
            await worker.BuildAsync(held);
            (await building).ShouldBeNull();
        }
        finally
        {
            await ExecuteAsync("DROP TRIGGER no_close ON pipeline_worker_tasks; DROP FUNCTION no_close()");
        }

        var (_, compile) = await ReadAsync(runId);
        compile.Status.ShouldBe(PipelineStatus.Failed);
        (await AttemptsAsync(compile.Id)).Select(a => (a.Status, a.ErrorCode)).ShouldBe(
        [
            (PipelineAttemptStatus.Failed, PipelineFailureSentences.WorkerUnavailable),
            (PipelineAttemptStatus.Failed, PipelineFailureSentences.WorkerUnavailable),
            (PipelineAttemptStatus.Failed, compile.ErrorCode),
        ]);
        File.Exists(Path.Combine(world.FoldersOf(attemptId).Output, StepContract.ResultFile)).ShouldBeTrue("nothing of the folder is touched");
        (await world.TaskAsync(held.Id)).State.ShouldBe(PipelineWorkerTaskState.Reported);
        (await LogAsync(compile.Id)).ShouldContain(l => l.Content.Contains("its folder is kept"));

        // The sweep has it, once the database will.
        (await world.DbAsync(db => WorkerTasksSql.CloseOrphanedAsync(db, CancellationToken.None))).ShouldBe(1);
    }

    [Fact]
    public async Task What_a_worker_gives_up_is_tried_again_only_when_it_says_not_now()
    {
        own.IsAvailable = false;
        using var worker = await ReadyWorkerAsync();

        // Not now, three times: the step fails with the worker's own code.
        var runId = await world.BuildAsync(await LinkAsync());
        var building = Start(runId);
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            var held = await worker.TakeAsync();
            (await worker.Client.PostAsync($"/tasks/{held.Id}/fail", held.Lease, new WorkerFail(
                WorkerProtocol.Version, WorkerProtocol.FailTransient, attempt < 3 ? "Not A Code" : SurveyPipelineFailures.CompilerUnavailable, "invented words"))).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        (await building).ShouldBeNull();
        var (_, compile) = await ReadAsync(runId);
        compile.ErrorCode.ShouldBe(SurveyPipelineFailures.CompilerUnavailable);
        (await LogAsync(compile.Id)).Count(l => l.Content.Contains("invented words")).ShouldBeGreaterThan(0);
        compile.ErrorMessage!.ShouldNotContain("invented words");

        foreach (var (reason, code) in new[]
        {
            (WorkerProtocol.FailRefused, PipelineFailureSentences.WorkerRefused),
            (WorkerProtocol.FailCrashed, PipelineFailureSentences.WorkerRefused),
            (WorkerProtocol.FailUnsettled, PipelineFailureSentences.CompileUnsettled),
        })
        {
            runId = await world.BuildAsync(await LinkAsync());
            building = Start(runId);
            var held = await worker.TakeAsync();
            (await worker.Client.FailAsync(held, reason)).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await building).ShouldBeNull();
            (_, compile) = await ReadAsync(runId);
            (compile.Status, compile.ErrorCode).ShouldBe((PipelineStatus.Failed, code), reason);
            (await AttemptsAsync(compile.Id)).Count.ShouldBe(1, reason);
            var task = await world.TaskAsync(held.Id);
            task.ClosedAs.ShouldBe(WorkerTaskClosings.Failed);
            Directory.Exists(world.FoldersOf(task.AttemptId).Root).ShouldBeFalse("what may still run is on the worker, not here");
        }
    }

    /// <summary>
    /// A code is more than words: that there is no room for builds is told to everybody who looks
    /// after the server. A worker says why a compile ended, in a compile's own codes.
    /// </summary>
    [Fact]
    public async Task A_worker_gives_a_failure_a_compiles_own_code_and_no_other()
    {
        own.IsAvailable = false;
        using var worker = await ReadyWorkerAsync();
        foreach (var (given, kept) in new[]
        {
            (PipelineFailureSentences.StoreFull, PipelineFailureSentences.WorkerRefused),
            (PipelineFailureSentences.ProjectStoreFull, PipelineFailureSentences.WorkerRefused),
            ("invented.reason", PipelineFailureSentences.WorkerRefused),
            (SurveyPipelineFailures.CompileFailed, SurveyPipelineFailures.CompileFailed),
        })
        {
            var runId = await world.BuildAsync(await LinkAsync());
            var building = Start(runId);
            var held = await worker.TakeAsync();
            var attemptId = (await world.TaskAsync(held.Id)).AttemptId;
            var result = System.Text.Json.Nodes.JsonNode.Parse(StepContract.ToJson(new StepResult(
                StepContract.ResultSchema, attemptId, StepContract.StatusFailed, given, null, [], null, null)));
            (await worker.Client.CompleteAsync(held, result, exitCode: 1)).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await building).ShouldBeNull();
            var (run, compile) = await ReadAsync(runId);
            (compile.Status, compile.ErrorCode).ShouldBe((PipelineStatus.Failed, kept), given);
            run.ErrorCode.ShouldBe(kept, given);
        }

        // Nor by giving the step up, for as long as it is tried.
        var last = await world.BuildAsync(await LinkAsync());
        var trying = Start(last);
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            var held = await worker.TakeAsync();
            (await worker.Client.PostAsync($"/tasks/{held.Id}/fail", held.Lease, new WorkerFail(
                WorkerProtocol.Version, WorkerProtocol.FailTransient, PipelineFailureSentences.StoreFull))).StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        (await trying).ShouldBeNull();
        (await ReadAsync(last)).Run.ErrorCode.ShouldBe(PipelineFailureSentences.WorkerRefused);
    }

    /// <summary>
    /// Which of the two will take a step is not known before one has, so no result is looked up; and
    /// each result is kept under the tool that made it.
    /// </summary>
    [Fact]
    public async Task Two_workers_of_different_tools_stand_in_for_each_other_and_for_no_earlier_result()
    {
        own.IsAvailable = false;
        using var worker = await ReadyWorkerAsync();
        var other = await world.IssueAsync();
        var announcement = WorkerWorld.Announcement();
        announcement["steps"]![0]!["toolVersion"] = "another tool 2";
        (await world.HelloAsync(other.Token, announcement)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var linkId = await LinkAsync();
        var keys = new List<string?>();
        for (var build = 0; build < 2; build++)
        {
            var runId = await world.BuildAsync(linkId);
            var building = Start(runId);
            await worker.BuildAsync(await worker.ClaimAsync());
            (await building).ShouldNotBeNull();
            var (_, compile) = await ReadAsync(runId);
            compile.ReusedFromStepRunId.ShouldBeNull();
            keys.Add(compile.ReuseKey);
        }

        keys[0].ShouldNotBeNull();
        keys[1].ShouldBe(keys[0]);

        // With one of them gone it is known again, and the result is found.
        (await world["admin"].Client.DeleteAsync($"{WorkerWorld.Admin}/{other.Id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await ReadAsync(await BuiltAsync(linkId))).Compile.ReuseKey.ShouldBe(keys[0]);
    }

    /// <summary>
    /// What a build may be sent to is asked at the attempt, not at the plan: a worker let have
    /// protected caves when the build was planned and not any more is not offered it.
    /// </summary>
    [Fact]
    public async Task A_build_planned_for_a_worker_that_may_not_have_it_any_more_is_compiled_here_or_fails_saying_so()
    {
        foreach (var here in new[] { false, true })
        {
            own.IsAvailable = false;
            var issued = await world.IssueAsync(exactLocations: true);
            using var worker = new TestBuildWorker(world, issued.Token);
            await SayHelloAsync(worker, issued);
            var cave = await world.CreateCaveAsync(locationProtected: true);
            var runId = await world.BuildAsync((await world.LinkAsync(cave, world.Repository().Url)).GetProperty("id").GetGuid());
            await ToTheCompileAsync(runId);
            await world.DbAsync(db => db.PipelineWorkers.ExecuteUpdateAsync(s => s.SetProperty(w => w.ExactLocations, false)));
            own.IsAvailable = here;
            await world.RunBuildAsync(runId);
            var (_, compile) = await ReadAsync(runId);
            (compile.Status, compile.ErrorCode, compile.Worker).ShouldBe(here
                ? (PipelineStatus.Succeeded, null, "therion-local")
                : (PipelineStatus.Failed, PipelineFailureSentences.WorkerNotTrusted, null));
            (await TasksAsync(runId)).ShouldBeEmpty();
        }
    }

    /// <summary>
    /// A step is offered while the only worker that may have it is away, so that it is found by it the
    /// moment it is back. When it is not back in all that time the queue asks again, three times in
    /// all, and offers nothing more.
    /// </summary>
    [Fact]
    public async Task A_step_whose_worker_went_away_after_the_plan_waits_on_offer_and_goes_to_it_when_it_is_back()
    {
        own.IsAvailable = false;
        using var worker = await ReadyWorkerAsync();
        var runId = await world.BuildAsync(await LinkAsync());
        await ToTheCompileAsync(runId);
        await SeenAsync(daysAgo: 1);
        var building = Start(runId);
        await WaitedTooLongAsync(runId, 1);
        (await building).ShouldBeNull();
        var (_, compile) = await ReadAsync(runId);
        (await TasksAsync(runId)).Count.ShouldBe(1);
        (compile.Status, compile.ErrorCode).ShouldBe((PipelineStatus.Failed, PipelineFailureSentences.WorkerUnavailable));
        (await AttemptsAsync(compile.Id)).Count.ShouldBe(3);
        (await LogAsync(compile.Id)).ShouldContain(l => l.Content.Contains(PipelineFailureSentences.For(PipelineFailureSentences.WorkerUnavailable)));

        await SeenAsync(daysAgo: 0);
        runId = await world.BuildAsync(await LinkAsync());
        await ToTheCompileAsync(runId);
        await SeenAsync(daysAgo: 1);
        building = Start(runId);
        await OfferedAsync(runId, 1);
        await worker.BuildAsync(await worker.ClaimAsync());
        (await building).ShouldNotBeNull();
        (await AttemptsAsync((await ReadAsync(runId)).Compile.Id)).Count.ShouldBe(1);

        Task SeenAsync(int daysAgo) => world.DbAsync(db => db.PipelineWorkers
            .ExecuteUpdateAsync(s => s.SetProperty(w => w.LastSeenAt, DateTimeOffset.UtcNow.AddDays(-daysAgo))));
    }

    /// <summary>
    /// The wait for a step another process holds, less all that a step on this server could need of
    /// it: what is left is what one on a worker needs, and it is still waited for.
    /// </summary>
    [Fact]
    public async Task A_step_another_process_holds_is_waited_for_as_long_as_one_on_a_worker_can_last()
    {
        using var worker = await ReadyWorkerAsync();
        var runId = await world.BuildAsync(await LinkAsync());
        var lane = await ToTheCompileAsync(runId);
        var services = world.Factory.Services;
        var stepRunId = (await ReadAsync(runId)).Compile.Id;
        await world.DbAsync(db => db.PipelineStepRuns.Where(s => s.Id == stepRunId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.TimeoutSeconds, 600)));
        observer.TimeoutGrace = -PipelineStepJobHandler.LongestHold(
            TimeSpan.FromSeconds(600), TimeSpan.Zero, TimeSpan.Zero, services.GetRequiredService<IOptions<PipelineOptions>>().Value,
            services.GetServices<IStepRunner>(), default);
        var refused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        observer.FenceRefused = _ => refused.TrySetResult();
        Task<bool> turn;
        await using (var fence = await StepFenceSql.TryHoldAsync(
            services.GetRequiredService<StepFenceConnection>(), stepRunId, null, CancellationToken.None))
        {
            fence.ShouldNotBeNull();
            turn = Task.Run(() => lane.TurnAsync(CancellationToken.None));
            await refused.Task.WaitAsync(TimeSpan.FromSeconds(30));
            observer.TimeoutGrace = TimeSpan.FromSeconds(1);
            await Task.Delay(TimeSpan.FromSeconds(2));
            turn.IsCompleted.ShouldBeFalse("the holder may be waiting for a machine");
        }

        await worker.BuildAsync(await worker.ClaimAsync());
        await turn;
        (await ReadAsync(runId)).Compile.Status.ShouldBe(PipelineStatus.Succeeded);
        (await AttemptsAsync(stepRunId)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task An_attempt_is_offered_once_and_the_queue_page_says_who_holds_what()
    {
        var issued = await world.IssueAsync(name: "a box on the page");
        using var worker = new TestBuildWorker(world, issued.Token);
        await SayHelloAsync(worker, issued);
        var runId = await world.BuildAsync(await LinkAsync());
        var building = Start(runId);
        var held = await worker.TakeAsync();
        var task = await world.TaskAsync(held.Id);

        var line = (await QueueAsync()).GetProperty("workers").EnumerateArray().ShouldHaveSingleItem();
        (line.GetProperty("name").GetString(), line.GetProperty("online").GetBoolean(), line.GetProperty("onDemand").GetBoolean(),
            line.GetProperty("holding").GetInt32(), line.GetProperty("maxConcurrent").GetInt32()).ShouldBe(("a box on the page", true, false, 1, 1));
        line.EnumerateObject().Count().ShouldBe(5);
        (await QueueAsync()).GetProperty("stepsElsewhere").GetInt32()
            .ShouldBe(PipelineStepWorker.MostElsewhere, "beside the one step this application runs at once");
        (await QueueAsync()).GetProperty("runners").EnumerateArray().Select(r => r.GetProperty("name").GetString()).ShouldNotContain("remote-worker");

        var folders = world.FoldersOf(task.AttemptId);
        var request = JsonSerializer.Deserialize<StepRequest>(
            await File.ReadAllTextAsync(Path.Combine(folders.Control, StepContract.RequestFile)), JsonSerializerOptions.Web)!;
        var twice = await Should.ThrowAsync<StepTransientException>(() => world.Factory.Services.GetRequiredService<RemoteWorkerStepRunner>()
            .DispatchAsync(new StepInvocation(request, folders, new Silent(), new Progress<StepProgress>()), CancellationToken.None));
        twice.Code.ShouldBe(PipelineFailureSentences.WorkerUnavailable);
        (await TasksAsync(runId)).ShouldHaveSingleItem().State.ShouldBe(PipelineWorkerTaskState.Claimed);

        await worker.BuildAsync(held);
        (await building).ShouldNotBeNull();
        (await QueueAsync()).GetProperty("workers")[0].GetProperty("holding").GetInt32().ShouldBe(0);
    }

    // ---- what the tests share ----------------------------------------------------------------

    private sealed class Silent : IStepLogSink
    {
        public void Write(int stream, string text)
        {
        }
    }

    private async Task<TestBuildWorker> ReadyWorkerAsync()
    {
        var issued = await world.IssueAsync();
        var worker = new TestBuildWorker(world, issued.Token);
        await SayHelloAsync(worker, issued);
        return worker;
    }

    private async Task SayHelloAsync(TestBuildWorker worker, WorkerWorld.Issued issued) =>
        (await world.HelloAsync(issued.Token, worker.Client.Announcement)).StatusCode.ShouldBe(HttpStatusCode.OK);

    private async Task<Guid> LinkAsync() =>
        (await world.LinkAsync(await world.CreateCaveAsync(), world.Repository().Url)).GetProperty("id").GetGuid();

    /// <summary>Runs a build beside the test, which plays its worker meanwhile.</summary>
    private Task<Guid?> Start(Guid runId) => Task.Run(() => world.RunBuildAsync(runId)).WaitAsync(TimeSpan.FromMinutes(2));

    private async Task<Guid> BuiltAsync(Guid linkId)
    {
        var runId = await world.BuildAsync(linkId);
        await world.RunBuildAsync(runId);
        return runId;
    }

    /// <summary>Turns the lane until the build's compile is what comes next.</summary>
    private async Task<QueuePipeline.LaneWorker> ToTheCompileAsync(Guid runId)
    {
        var lane = new QueuePipeline.LaneWorker(
            world.Factory.Services.GetRequiredService<IServiceScopeFactory>(), world.Factory.Services.GetRequiredService<IConfiguration>());
        for (var turn = 0; turn < 10; turn++)
        {
            // The plan's steps are all there from the start, each queued; the compile is next once those before it are done.
            if (await world.DbAsync(db => db.PipelineStepRuns.AnyAsync(s =>
                s.PipelineRunId == runId && s.StepType == PipelineSteps.TherionCompile && s.Status == PipelineStatus.Queued
                && !db.PipelineStepRuns.Any(e => e.PipelineRunId == runId && e.Position < s.Position && e.Status != PipelineStatus.Succeeded))))
            {
                return lane;
            }

            (await lane.TurnAsync(CancellationToken.None)).ShouldBeTrue();
        }

        throw new TimeoutException("The build never came to its compile.");
    }

    private async Task StopAsync(Guid runId) =>
        (await world["owner"].Client.PostAsync($"/api/v1/pipeline-runs/{runId}/cancel", null)).IsSuccessStatusCode.ShouldBeTrue();

    private async Task<JsonElement> QueueAsync() =>
        await world["admin"].Client.GetFromJsonAsync<JsonElement>("/api/v1/admin/pipelines/queue");

    private async Task<PipelineWorkerTask> OfferedAsync(Guid runId, int attempt)
    {
        PipelineWorkerTask? offered = null;
        await UntilAsync(async () =>
        {
            var tasks = await TasksAsync(runId);
            offered = tasks.Count == attempt && tasks[^1].State == PipelineWorkerTaskState.Offered ? tasks[^1] : null;
            return offered is not null;
        });
        return offered!;
    }

    /// <summary>Waits until an attempt has put its task on offer, and lets the time a step waits for a worker pass.</summary>
    private async Task WaitedTooLongAsync(Guid runId, int attempt)
    {
        var offered = await OfferedAsync(runId, attempt);
        await world.DbAsync(db => db.PipelineWorkerTasks.Where(t => t.Id == offered.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.CreatedAt, t => t.CreatedAt.AddHours(-2))));
        await ClosedAsync(offered.Id);
    }

    private Task ClosedAsync(Guid taskId) => UntilAsync(async () => (await world.TaskAsync(taskId)).State == PipelineWorkerTaskState.Closed);

    private static async Task UntilAsync(Func<Task<bool>> happened)
    {
        var deadline = Stopwatch.StartNew();
        while (!await happened())
        {
            deadline.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(60));
            await Task.Delay(50);
        }
    }

    private static async Task NotHeldAsync(Task<HttpResponseMessage> call)
    {
        using var response = await call;
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await PipelineRightsWorld.CodeAsync(response)).ShouldBe(WorkerProtocol.NotHeld);
    }

    /// <summary>A task offered again is another worker's by now: to the first it is not there.</summary>
    private static async Task NotHeldOrGoneAsync(Task<HttpResponseMessage> call)
    {
        using var response = await call;
        response.StatusCode.ShouldBeOneOf(HttpStatusCode.Conflict, HttpStatusCode.NotFound);
    }

    private Task ExecuteAsync(string sql) => world.DbAsync(async db =>
    {
        await db.Database.ExecuteSqlRawAsync(sql);
    });

    private Task<List<PipelineWorkerTask>> TasksAsync(Guid runId) => world.DbAsync(db => db.PipelineWorkerTasks.AsNoTracking()
        .Where(t => t.RunId == runId).OrderBy(t => t.Id).ToListAsync());

    private Task<List<PipelineStepAttempt>> AttemptsAsync(Guid stepRunId) => world.DbAsync(db => db.PipelineStepAttempts.AsNoTracking()
        .Where(a => a.PipelineStepRunId == stepRunId).OrderBy(a => a.Attempt).ToListAsync());

    private Task<List<PipelineStepLog>> LogAsync(Guid stepRunId) => world.DbAsync(db => db.PipelineStepLogs.AsNoTracking()
        .Where(l => l.PipelineStepRunId == stepRunId).OrderBy(l => l.ByteOffset).ToListAsync());

    /// <summary>The steps of a build whose answer names a machine, as a reader of the build is told.</summary>
    private async Task<IReadOnlyList<(string Step, string Worker)>> WorkersShownAsync(Guid runId)
    {
        var run = await world["admin"].Client.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-runs/{runId}");
        var steps = run.GetProperty("steps").EnumerateArray().ToList();
        steps.Count.ShouldBeGreaterThan(1);
        return [.. steps.Where(s => s.GetProperty("worker").ValueKind != JsonValueKind.Null)
            .Select(s => (s.GetProperty("stepId").GetString()!, s.GetProperty("worker").GetString()!))];
    }

    private async Task<(PipelineRun Run, PipelineStepRun Compile)> ReadAsync(Guid runId) => await world.DbAsync(async db => (
        await db.PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == runId),
        await db.PipelineStepRuns.AsNoTracking().SingleAsync(s => s.PipelineRunId == runId && s.StepType == PipelineSteps.TherionCompile)));
}
