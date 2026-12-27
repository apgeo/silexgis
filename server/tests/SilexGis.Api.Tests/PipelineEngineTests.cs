// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests;

/// <summary>
/// The step engine on the real queue, where it differs from any executor: the windows between a
/// job's read, its open and its close; runners lost, late or failing in passing; the sweeps that
/// close what a lost job left open; reuse by key; the log's cap; retention.
/// </summary>
public sealed class PipelineEngineTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>, IDisposable
{
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";
    private const string OtherCommit = "89abcdef0123456789abcdef0123456789abcdef";

    private readonly string root = Path.Combine(TestScratch.Root, $"silexgis-test-pipeengine-{Guid.NewGuid():N}");
    private readonly InMemoryStepRunner runner = new(StepPlacements.Api, ConformanceSteps.Placement);

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static readonly IStepType Tooled = new TestStepType("test.tooled", reuseIncludesToolVersion: true);

    private static readonly IStepType Stubborn = new TestStepType("test.stubborn", cancellable: false);

    /// <summary>A step with a time limit of two seconds.</summary>
    private static readonly IStepType Brief = new TestStepType("test.brief", timeout: TimeSpan.FromSeconds(2));

    private static readonly IStepCatalogue Catalogue = new ListedStepCatalogue(
        PipelineSteps.Find(PipelineSteps.GitFetch)!, ConformanceSteps.Make, ConformanceSteps.Join, Tooled, Stubborn, Brief);

    private Task<QueuePipeline> PipelineAsync(
        Func<PipelineRun, RunPlan>? plan = null, IReadOnlyDictionary<string, string?>? settings = null) =>
        QueuePipeline.CreateAsync(
            postgres,
            new ConformanceSetup(
                Catalogue,
                runner,
                plan ?? ConformancePlans.Diamond,
                Path.Combine(root, "work"),
                Path.Combine(root, "store"),
                TimeSpan.FromSeconds(15),
                null),
            settings);

    /// <summary>The fetch, then one step of <paramref name="type"/> taking its snapshot.</summary>
    private static Func<PipelineRun, RunPlan> Linear(IStepType type) => run => PlanOf(
        run,
        ConformancePlans.Step("a", type, ["fetch"], [new("source", "fetch", "source")]));

    private static RunPlan PlanOf(PipelineRun run, params RunPlanStep[] after) => new(
        RunPlan.CurrentSchema,
        new RunPlanIdentity(
            run.PipelineProjectId,
            run.Ref,
            run.CommitSha!,
            new string('d', 64),
            Id: run.Id,
            Kind: PipelineDefinition.TherionProjectKind,
            DefinitionSource: "project"),
        [
            ConformancePlans.Step(
                "fetch",
                PipelineSteps.Find(PipelineSteps.GitFetch)!,
                [],
                [],
                new Dictionary<string, object?> { ["ref"] = run.Ref, ["commit"] = run.CommitSha }),
            .. after,
        ]);

    private string[] Dispatched() => [.. runner.Dispatched.Select(d => d.StepId)];

    /// <summary>A step that waits for the attempt to be given up by the engine, as a process that died would never answer.</summary>
    private static async Task<StepLaunchOutcome> NeverAnswersAsync(InMemoryStepCall call)
    {
        await Task.Delay(Timeout.Infinite, call.Aborted);
        return call.Exit(StepExitCodes.Ok);
    }

    /// <summary>Runs one turn of the lane and kills it once step <paramref name="stepId"/> has started: the process died mid-step.</summary>
    private async Task DieDuringAsync(QueuePipeline pipeline, string stepId, int attempt)
    {
        using var death = new CancellationTokenSource();
        var turn = pipeline.Lane.TurnAsync(death.Token);
        await WhenDispatchedAsync(stepId, attempt);
        await death.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(() => turn);
    }

    private async Task WhenDispatchedAsync(string stepId, int attempt)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!runner.Dispatched.Contains((stepId, attempt)))
        {
            DateTime.UtcNow.ShouldBeLessThan(until, $"step {stepId} attempt {attempt} was never dispatched");
            await Task.Delay(20);
        }
    }

    /// <summary>The lease of a job that nothing renews any more runs out.</summary>
    private static async Task ExpireLeaseAsync(QueuePipeline pipeline, long jobId)
    {
        await using var scope = pipeline.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().ProcessingJobs
            .Where(j => j.Id == jobId)
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.LeaseExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
    }

    private static async Task<T> WithDbAsync<T>(QueuePipeline pipeline, Func<SilexGisDbContext, Task<T>> read)
    {
        await using var scope = pipeline.Services.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredService<SilexGisDbContext>());
    }

    [Fact]
    public async Task A_runner_that_dies_is_taken_back_and_run_again_in_clean_folders_and_three_losses_fail_the_step_as_lost()
    {
        var leftoverSeen = false;
        runner.Scripts["a"] = async call =>
        {
            if (call.Request.Attempt == 1)
            {
                call.Write("out", "left-behind.txt", "invented"u8.ToArray());
                return await NeverAnswersAsync(call);
            }

            leftoverSeen = Directory.EnumerateFiles(call.Folders.Output, "*", SearchOption.AllDirectories).Any();
            return await InMemoryScripts.Succeed()(call);
        };
        await using var pipeline = await PipelineAsync(Linear(ConformanceSteps.Make));
        var runId = await pipeline.StartAsync(Commit);
        (await pipeline.Lane.TurnAsync(CancellationToken.None)).ShouldBeTrue();

        await DieDuringAsync(pipeline, "a", 1);
        var stepId = (await pipeline.ReadAsync(runId)).Step("a").Id;
        var job = await pipeline.JobOfAsync(stepId);
        job.Status.ShouldBe(ProcessingJobStatus.Running);
        await ExpireLeaseAsync(pipeline, job.Id);
        await pipeline.SweepAsync();
        await pipeline.DrainAsync();

        var run = await pipeline.ReadAsync(runId);
        run.Status.ShouldBe(PipelineStatus.Succeeded);
        run.Step("a").Attempts.Select(a => a.Status).ShouldBe([PipelineAttemptStatus.Lost, PipelineAttemptStatus.Succeeded]);
        run.Step("a").Attempts[0].ErrorCode.ShouldBe(PipelineFailureSentences.StepLost);
        leftoverSeen.ShouldBeFalse();

        // Three lives, three deaths: the sweep gives the job up and the engine fails the step as lost.
        runner.Scripts["a"] = NeverAnswersAsync;
        var second = await pipeline.StartAsync(OtherCommit);
        (await pipeline.Lane.TurnAsync(CancellationToken.None)).ShouldBeTrue();
        var secondStep = (await pipeline.ReadAsync(second)).Step("a").Id;
        for (var attempt = 1; attempt <= JobRetry.MaxAttempts; attempt++)
        {
            await pipeline.MakeDueAsync();
            runner.Dispatched.Clear();
            await DieDuringAsync(pipeline, "a", attempt);
            await ExpireLeaseAsync(pipeline, (await pipeline.JobOfAsync(secondStep)).Id);
            await pipeline.SweepAsync();
        }

        (await pipeline.JobOfAsync(secondStep)).Status.ShouldBe(ProcessingJobStatus.Failed);
        var lost = await pipeline.ReadAsync(second);
        lost.Status.ShouldBe(PipelineStatus.Failed);
        lost.ErrorCode.ShouldBe(PipelineFailureSentences.StepLost);
        lost.Step("a").Status.ShouldBe(PipelineStatus.Failed);
        lost.Step("a").Attempts.Select(a => a.Status).ShouldAllBe(s => s == PipelineAttemptStatus.Lost);
        lost.Step("a").Attempts.Count.ShouldBe(JobRetry.MaxAttempts);
    }

    [Fact]
    public async Task A_cancel_committed_between_the_jobs_read_and_its_open_keeps_the_step_from_running_and_the_run_cancelled()
    {
        await using var pipeline = await PipelineAsync();
        var runId = await pipeline.StartAsync(Commit);
        (await pipeline.Lane.TurnAsync(CancellationToken.None)).ShouldBeTrue();
        var reads = new List<Guid>();
        pipeline.Observer.AfterRead = async stepRunId =>
        {
            reads.Add(stepRunId);
            if (reads.Count == 1)
            {
                (await pipeline.CancelAsync(runId)).ShouldBeTrue();
            }
        };

        // The cancel lands after the job read its step as queued and before it opened the attempt.
        (await pipeline.Lane.TurnAsync(CancellationToken.None)).ShouldBeTrue();
        await pipeline.DrainAsync();

        reads.ShouldNotBeEmpty();
        var run = await pipeline.ReadAsync(runId);
        run.Status.ShouldBe(PipelineStatus.Cancelled);
        run.Steps.Where(s => s.StepId != "fetch").ShouldAllBe(s => s.Status == PipelineStatus.Cancelled && s.Attempts.Count == 0);
        Dispatched().ShouldBe(["fetch"]);
    }

    [Fact]
    public async Task A_reclaim_after_a_cancel_closes_the_old_attempt_lost_and_cancels_even_a_step_that_cannot_be_stopped()
    {
        runner.Scripts["a"] = NeverAnswersAsync;
        await using var pipeline = await PipelineAsync(Linear(Stubborn));
        var runId = await pipeline.StartAsync(Commit);
        (await pipeline.Lane.TurnAsync(CancellationToken.None)).ShouldBeTrue();

        // The step's runner dies: its job is taken back, and the step stays running on the attempt left open.
        await DieDuringAsync(pipeline, "a", 1);
        var before = (await pipeline.ReadAsync(runId)).Step("a");
        await ExpireLeaseAsync(pipeline, (await pipeline.JobOfAsync(before.Id)).Id);
        await pipeline.SweepAsync();
        before.Status.ShouldBe(PipelineStatus.Running);
        (await pipeline.JobOfAsync(before.Id)).Status.ShouldBe(ProcessingJobStatus.Queued);
        (await pipeline.CancelAsync(runId)).ShouldBeTrue();
        (await pipeline.ReadAsync(runId)).Status.ShouldBe(PipelineStatus.Running);

        await pipeline.DrainAsync();

        var run = await pipeline.ReadAsync(runId);
        run.Status.ShouldBe(PipelineStatus.Cancelled);
        run.Step("a").Status.ShouldBe(PipelineStatus.Cancelled);
        run.Step("a").Attempts.Select(a => a.Status).ShouldBe([PipelineAttemptStatus.Lost]);
        Dispatched().ShouldBe(["fetch", "a"]);
    }

    /// <summary>
    /// An attempt that ended by itself is over: the next one waits for nothing, and the history has
    /// the reason it gave. Set to a time no test would sit out, the settle would show itself.
    /// </summary>
    [Fact]
    public async Task An_attempt_a_runner_handed_back_is_closed_with_its_own_code_and_the_next_opens_at_once()
    {
        runner.Scripts["a"] = InMemoryScripts.Transient(1, InMemoryScripts.Succeed(), code: "test.runner_away");
        await using var pipeline = await PipelineAsync(Linear(ConformanceSteps.Make));
        pipeline.Observer.FenceSettle = TimeSpan.FromHours(1);
        var runId = await pipeline.StartAsync(Commit);
        await TurnUntilNoneIsDueAsync(pipeline);

        // Between the two the step is still under way, as the claim that comes expects to find it.
        var between = (await pipeline.ReadAsync(runId)).Step("a");
        between.Status.ShouldBe(PipelineStatus.Running);
        var ended = between.Attempts.ShouldHaveSingleItem();
        (ended.Status, ended.ErrorCode).ShouldBe((PipelineAttemptStatus.Failed, "test.runner_away"));
        (await pipeline.JobOfAsync(between.Id)).Status.ShouldBe(ProcessingJobStatus.Queued);
        (await WithDbAsync(pipeline, db => db.PipelineStepAttempts.AsNoTracking().Where(a => a.PipelineStepRunId == between.Id)
            .Select(a => a.FinishedAt).SingleAsync())).ShouldNotBeNull();

        await pipeline.DrainAsync().WaitAsync(TimeSpan.FromMinutes(1));
        var run = await pipeline.ReadAsync(runId);
        run.Status.ShouldBe(PipelineStatus.Succeeded);
        run.Step("a").Attempts.Select(a => (a.Status, a.ErrorCode))
            .ShouldBe([(PipelineAttemptStatus.Failed, "test.runner_away"), (PipelineAttemptStatus.Succeeded, null)]);
    }

    /// <summary>A runner that never said its step is over leaves the attempt open, whatever the engine was told.</summary>
    [Fact]
    public async Task An_attempt_that_did_not_end_by_itself_is_left_open_and_the_next_waits_for_it_to_settle()
    {
        await using var pipeline = await PipelineAsync(Linear(ConformanceSteps.Make));
        var runId = await pipeline.StartAsync(Commit);
        (await pipeline.Lane.TurnAsync(CancellationToken.None)).ShouldBeTrue();

        // Whether it started anything is not known.
        runner.DispatchFails["a"] = new TimeoutException("The runner did not answer.");
        (await pipeline.Lane.TurnAsync(CancellationToken.None)).ShouldBeTrue();
        runner.DispatchFails.Clear();
        var left = (await pipeline.ReadAsync(runId)).Step("a");
        (await pipeline.JobOfAsync(left.Id)).Status.ShouldBe(ProcessingJobStatus.Queued);
        left.Attempts.ShouldHaveSingleItem().Status.ShouldBe(PipelineAttemptStatus.Running);

        await pipeline.DrainAsync();
        (await pipeline.ReadAsync(runId)).Step("a").Attempts.Select(a => (a.Status, a.ErrorCode))
            .ShouldBe([(PipelineAttemptStatus.Lost, PipelineFailureSentences.StepLost), (PipelineAttemptStatus.Succeeded, null)]);

        // And a host that stops while the step runs.
        runner.Scripts["a"] = NeverAnswersAsync;
        runner.Dispatched.Clear();
        var second = await pipeline.StartAsync(OtherCommit);
        (await pipeline.Lane.TurnAsync(CancellationToken.None)).ShouldBeTrue();
        await DieDuringAsync(pipeline, "a", 1);
        (await pipeline.ReadAsync(second)).Step("a").Attempts.ShouldHaveSingleItem().Status.ShouldBe(PipelineAttemptStatus.Running);
    }

    [Fact]
    public async Task A_late_runner_that_hands_its_attempt_back_closes_nothing()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        runner.Scripts["a"] = async call =>
        {
            await release.Task;
            throw new StepTransientException("test.runner_away", "The test runner says not now.");
        };
        await using var pipeline = await PipelineAsync(Linear(ConformanceSteps.Make));
        var runId = await pipeline.StartAsync(Commit);
        (await pipeline.Lane.TurnAsync(CancellationToken.None)).ShouldBeTrue();
        var late = pipeline.Lane.TurnAsync(CancellationToken.None);
        await WhenDispatchedAsync("a", 1);
        var stepId = (await pipeline.ReadAsync(runId)).Step("a").Id;
        await pipeline.SetJobAsync((await pipeline.JobOfAsync(stepId)).Id, ProcessingJobStatus.Running, 2);
        release.SetResult();
        await late.WaitAsync(TimeSpan.FromSeconds(60));

        (await pipeline.ReadAsync(runId)).Step("a").Attempts.ShouldHaveSingleItem().Status.ShouldBe(PipelineAttemptStatus.Running);
        (await pipeline.JobOfAsync(stepId)).Status.ShouldBe(ProcessingJobStatus.Running, "it is another runner's by now");
    }

    /// <summary>Nobody works on a step that waits in the queue for its next attempt, so its build ends when it is stopped.</summary>
    [Fact]
    public async Task A_build_stopped_while_a_step_waits_for_its_next_attempt_ends_at_once_and_so_does_one_stopped_just_before()
    {
        runner.Scripts["a"] = InMemoryScripts.Transient(1, InMemoryScripts.Succeed());
        await using var pipeline = await PipelineAsync(Linear(Stubborn));
        var runId = await pipeline.StartAsync(Commit);
        await TurnUntilNoneIsDueAsync(pipeline);
        (await pipeline.ReadAsync(runId)).Step("a").Status.ShouldBe(PipelineStatus.Running);
        (await pipeline.CancelAsync(runId)).ShouldBeTrue();
        await EndedAsync(runId);

        // Its job is still in the queue, and finds nothing to do.
        await pipeline.DrainAsync();
        await EndedAsync(runId);

        // Asked to stop while the attempt was still under way: ended with the attempt.
        var second = Guid.Empty;
        runner.Scripts["a"] = async _ =>
        {
            (await pipeline.CancelAsync(second)).ShouldBeTrue();
            throw new StepTransientException("test.not_now", "The test runner says not now.");
        };
        runner.Dispatched.Clear();
        second = await pipeline.StartAsync(OtherCommit);
        await TurnUntilNoneIsDueAsync(pipeline);
        await EndedAsync(second);

        async Task EndedAsync(Guid id)
        {
            var run = await pipeline.ReadAsync(id);
            run.Status.ShouldBe(PipelineStatus.Cancelled);
            run.Step("a").Status.ShouldBe(PipelineStatus.Cancelled);
            run.Step("a").Attempts.ShouldHaveSingleItem().Status.ShouldBe(PipelineAttemptStatus.Failed);
            Dispatched().ShouldBe(["fetch", "a"]);
        }
    }

    /// <summary>The tests here share a database: a step one of them killed must not be run by another's drain.</summary>
    [Fact]
    public async Task A_step_a_test_left_running_is_not_run_by_the_next_one()
    {
        runner.Scripts["a"] = NeverAnswersAsync;
        await using (var left = await PipelineAsync(Linear(ConformanceSteps.Make)))
        {
            var runId = await left.StartAsync(Commit);
            (await left.Lane.TurnAsync(CancellationToken.None)).ShouldBeTrue();
            await DieDuringAsync(left, "a", 1);
            await ExpireLeaseAsync(left, (await left.JobOfAsync((await left.ReadAsync(runId)).Step("a").Id)).Id);
        }

        runner.Scripts["a"] = InMemoryScripts.Succeed();
        runner.Dispatched.Clear();
        await using var next = await PipelineAsync(Linear(ConformanceSteps.Make));
        await next.SweepAsync();
        await next.DrainAsync();
        Dispatched().ShouldBeEmpty();
    }

    /// <summary>Runs what is due, and nothing that waits for its next attempt.</summary>
    private static async Task TurnUntilNoneIsDueAsync(QueuePipeline pipeline)
    {
        while (await pipeline.Lane.TurnAsync(CancellationToken.None))
        {
        }
    }

    [Fact]
    public async Task The_third_transient_failure_keeps_its_own_code()
    {
        runner.Scripts["a"] = InMemoryScripts.Transient(JobRetry.MaxAttempts, InMemoryScripts.Succeed(), code: "test.runner_away");
        await using var pipeline = await PipelineAsync(Linear(ConformanceSteps.Make));
        var runId = await pipeline.StartAsync(Commit);
        await pipeline.DrainAsync();

        var run = await pipeline.ReadAsync(runId);
        run.Status.ShouldBe(PipelineStatus.Failed);
        run.ErrorCode.ShouldBe("test.runner_away");
        var step = run.Step("a");
        step.ErrorCode.ShouldBe("test.runner_away");
        step.Attempts.Select(a => (a.Status, a.ErrorCode))
            .ShouldBe(Enumerable.Repeat((PipelineAttemptStatus.Failed, (string?)"test.runner_away"), JobRetry.MaxAttempts));
    }

    [Fact]
    public async Task Abandoning_a_step_already_ended_changes_nothing_and_a_step_never_opened_fails_as_lost()
    {
        await using var pipeline = await PipelineAsync(Linear(ConformanceSteps.Make));

        // The step committed its end, and the process died before the job's own outcome was saved.
        var done = await pipeline.StartAsync(Commit);
        await pipeline.DrainAsync();
        var before = await pipeline.ReadAsync(done);
        before.Status.ShouldBe(PipelineStatus.Succeeded);
        var doneJob = await pipeline.JobOfAsync(before.Step("a").Id);
        await StaleJobSweep.LoseOnLastAttemptAsync(pipeline.Services, doneJob.Id);
        await pipeline.SweepAsync();
        (await pipeline.ReadAsync(done)).ShouldBeEquivalentTo(before);
        (await pipeline.JobOfAsync(before.Step("a").Id)).Status.ShouldBe(ProcessingJobStatus.Failed);

        // A fetch whose job was lost three times before any attempt of it opened.
        var never = await pipeline.StartAsync(OtherCommit);
        var fetch = (await pipeline.ReadAsync(never)).Step("fetch");
        await StaleJobSweep.LoseOnLastAttemptAsync(pipeline.Services, (await pipeline.JobOfAsync(fetch.Id)).Id);
        await pipeline.SweepAsync();

        var run = await pipeline.ReadAsync(never);
        run.Status.ShouldBe(PipelineStatus.Failed);
        run.ErrorCode.ShouldBe(PipelineFailureSentences.StepLost);
        run.Step("fetch").Status.ShouldBe(PipelineStatus.Failed);
        run.Step("fetch").ErrorCode.ShouldBe(PipelineFailureSentences.StepLost);
        run.Step("fetch").Attempts.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_job_that_ended_with_its_step_still_running_is_found_by_the_orphan_sweep_and_the_project_builds_again()
    {
        await using var pipeline = await PipelineAsync(Linear(ConformanceSteps.Make));
        var closes = 0;
        pipeline.Observer.BeforeClose = _ => ++closes == 2
            ? throw new InvalidOperationException("The close could not be written.")
            : Task.CompletedTask;
        var runId = await pipeline.StartAsync(Commit);
        await pipeline.DrainAsync();
        pipeline.Observer.BeforeClose = null;

        var step = (await pipeline.ReadAsync(runId)).Step("a");
        step.Status.ShouldBe(PipelineStatus.Running);
        var job = await pipeline.JobOfAsync(step.Id);
        job.Status.ShouldBe(ProcessingJobStatus.Failed);

        // Just ended, the job may still be on its way to its outcome: not yet an orphan.
        await pipeline.SweepAsync();
        (await pipeline.ReadAsync(runId)).Step("a").Status.ShouldBe(PipelineStatus.Running);

        await WithDbAsync(pipeline, db => db.ProcessingJobs.Where(j => j.Id == job.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.CompletedAt, DateTimeOffset.UtcNow - PipelineEngine.OrphanAfter - TimeSpan.FromSeconds(30))));
        await pipeline.SweepAsync();

        var run = await pipeline.ReadAsync(runId);
        run.Status.ShouldBe(PipelineStatus.Failed);
        run.Step("a").ErrorCode.ShouldBe(PipelineFailureSentences.StepLost);
        run.Step("a").Attempts.Select(a => a.Status).ShouldBe([PipelineAttemptStatus.Lost]);

        var next = await pipeline.StartAsync(OtherCommit);
        await pipeline.DrainAsync();
        (await pipeline.ReadAsync(next)).Status.ShouldBe(PipelineStatus.Succeeded);
    }

    [Fact]
    public async Task The_pipeline_worker_fails_an_orphaned_step_on_its_own_sweep()
    {
        await using var pipeline = await PipelineAsync(Linear(ConformanceSteps.Make));
        var closes = 0;
        pipeline.Observer.BeforeClose = _ => ++closes == 2
            ? throw new InvalidOperationException("The close could not be written.")
            : Task.CompletedTask;
        var runId = await pipeline.StartAsync(Commit);
        await pipeline.DrainAsync();
        pipeline.Observer.BeforeClose = null;
        var stepId = (await pipeline.ReadAsync(runId)).Step("a").Id;
        var job = await pipeline.JobOfAsync(stepId);
        await WithDbAsync(pipeline, db => db.ProcessingJobs.Where(j => j.Id == job.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.CompletedAt, DateTimeOffset.UtcNow - PipelineEngine.OrphanAfter - TimeSpan.FromSeconds(30))));

        // The application's own worker on its own timer, polling and sweeping every second.
        var configuration = new ConfigurationBuilder()
            .AddConfiguration(pipeline.Services.GetRequiredService<IConfiguration>())
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Jobs:PollSeconds"] = "1", ["Jobs:SweepSeconds"] = "1" })
            .Build();
        using var worker = new PipelineStepWorker(
            pipeline.Services.GetRequiredService<IServiceScopeFactory>(),
            configuration,
            pipeline.Services.GetRequiredService<IOptions<PipelineOptions>>(),
            NullLogger<PipelineStepWorker>.Instance);
        await worker.StartAsync(CancellationToken.None);
        try
        {
            var until = DateTime.UtcNow.AddSeconds(20);
            while ((await pipeline.ReadAsync(runId)).Status != PipelineStatus.Failed)
            {
                DateTime.UtcNow.ShouldBeLessThan(until, "the worker never failed the orphaned step");
                await Task.Delay(100);
            }
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }

        var run = await pipeline.ReadAsync(runId);
        run.Step("a").Status.ShouldBe(PipelineStatus.Failed);
        run.Step("a").ErrorCode.ShouldBe(PipelineFailureSentences.StepLost);
    }

    [Fact]
    public async Task An_exception_while_planning_fails_the_run_as_an_invalid_plan_and_leaves_the_fetch_succeeded()
    {
        await using var pipeline = await PipelineAsync(_ => throw new InvalidOperationException("The planner met a defect."));
        var runId = await pipeline.StartAsync(Commit);
        await pipeline.DrainAsync();

        var run = await pipeline.ReadAsync(runId);
        run.Status.ShouldBe(PipelineStatus.Failed);
        run.ErrorCode.ShouldBe(PipelineFailureSentences.PlanInvalid);
        run.Step("fetch").Status.ShouldBe(PipelineStatus.Succeeded);
        run.Steps.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_planner_that_fails_in_passing_on_every_attempt_fails_the_run_on_the_last_and_keeps_every_attempts_log()
    {
        runner.Scripts["fetch"] = call =>
        {
            call.Invocation.Log.Write(StepLogStreams.Tool, $"fetch attempt {call.Request.Attempt}\n");
            return InMemoryScripts.Succeed()(call);
        };
        await using var pipeline = await PipelineAsync(_ => throw new TimeoutException("The planner's database did not answer."));
        var runId = await pipeline.StartAsync(Commit);
        await pipeline.DrainAsync();

        var run = await pipeline.ReadAsync(runId);
        run.Status.ShouldBe(PipelineStatus.Failed);
        run.ErrorCode.ShouldBe(PipelineFailureSentences.PlanInvalid);
        var fetch = run.Step("fetch");
        fetch.Status.ShouldBe(PipelineStatus.Succeeded);
        fetch.Attempts.Select(a => a.Status).ShouldBe([PipelineAttemptStatus.Lost, PipelineAttemptStatus.Lost, PipelineAttemptStatus.Succeeded]);

        // The closes of the first two rolled back; what their attempts wrote was written before.
        var log = string.Concat((await pipeline.ReadLogAsync(fetch.Id, 0, 100)).Select(c => c.Content));
        log.ShouldContain("fetch attempt 1\n");
        log.ShouldContain("fetch attempt 2\n");
        log.ShouldContain("fetch attempt 3\n");
    }

    [Fact]
    public async Task A_planner_query_that_fails_on_the_engines_connection_still_fails_the_run_as_an_invalid_plan()
    {
        await using var pipeline = await QueuePipeline.CreateAsync(
            postgres,
            new ConformanceSetup(Catalogue, runner, Linear(ConformanceSteps.Make), Path.Combine(root, "work"), Path.Combine(root, "store"), TimeSpan.FromSeconds(15), null),
            services: s => s.Replace(ServiceDescriptor.Scoped<IRunPlanSource, FailingQueryPlanSource>()));
        var runId = await pipeline.StartAsync(Commit);
        await pipeline.DrainAsync();

        var run = await pipeline.ReadAsync(runId);
        run.Status.ShouldBe(PipelineStatus.Failed);
        run.ErrorCode.ShouldBe(PipelineFailureSentences.PlanInvalid);
        run.Step("fetch").Status.ShouldBe(PipelineStatus.Succeeded);
    }

    // A plan every check passes can still be refused by the database when its rows are written:
    // the fetch's close must not roll back with it and leave the run running with nothing to end it.
    [Fact]
    public async Task A_plan_whose_rows_the_database_refuses_fails_the_run_and_leaves_nothing_running()
    {
        await using var pipeline = await QueuePipeline.CreateAsync(
            postgres,
            new ConformanceSetup(Catalogue, runner, Linear(ConformanceSteps.Make), Path.Combine(root, "work"), Path.Combine(root, "store"), TimeSpan.FromSeconds(15), null),
            services: s => s.Replace(ServiceDescriptor.Scoped<IRunPlanSource, RefusedRowsPlanSource>()));
        var runId = await pipeline.StartAsync(Commit);
        await pipeline.DrainAsync();

        var run = await pipeline.ReadAsync(runId);
        run.Status.ShouldBe(PipelineStatus.Failed);
        run.ErrorCode.ShouldBe(PipelineFailureSentences.PlanInvalid);
        run.Steps.Select(s => (s.StepId, s.Status)).ShouldBe([("fetch", PipelineStatus.Succeeded)]);
        var stored = await WithDbAsync(pipeline, db => db.PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == runId));
        stored.Plan.ShouldBeNull();
        stored.DefinitionHash.ShouldBeNull();
        stored.CommitSha.ShouldBe(Commit);

        // The project is free for the next build, which is run to its end: the class's tests share one
        // queue, and a job left waiting there would be claimed by the next test's lane.
        var next = await pipeline.StartAsync(OtherCommit);
        next.ShouldNotBe(runId);
        await pipeline.DrainAsync();
        (await pipeline.ReadAsync(next)).Status.ShouldBe(PipelineStatus.Failed);
    }

    [Fact]
    public async Task An_active_run_whose_plan_cannot_be_executed_is_failed_once_nothing_of_it_is_left_to_end()
    {
        await using var pipeline = await PipelineAsync(Linear(ConformanceSteps.Make));
        var runId = await pipeline.StartAsync(Commit);
        (await pipeline.Lane.TurnAsync(CancellationToken.None)).ShouldBeTrue();
        await WithDbAsync(pipeline, db => db.PipelineRuns.Where(r => r.Id == runId).ExecuteUpdateAsync(x => x.SetProperty(r => r.Plan, "{}")));

        async Task AdvanceAsync()
        {
            await using var scope = pipeline.Services.CreateAsyncScope();
            var engine = scope.ServiceProvider.GetRequiredService<PipelineEngine>();
            await using var transaction = await engine.Db.Database.BeginTransactionAsync();
            await engine.AdvanceAsync(runId, CancellationToken.None);
            await transaction.CommitAsync();
        }

        // A step of it is still queued: its job will end it, and the run with it.
        await AdvanceAsync();
        (await pipeline.ReadAsync(runId)).Status.ShouldBe(PipelineStatus.Running);

        await WithDbAsync(pipeline, db => db.PipelineStepRuns.Where(s => s.PipelineRunId == runId && s.StepId == "a")
            .ExecuteUpdateAsync(x => x.SetProperty(s => s.Status, PipelineStatus.Cancelled)));
        await AdvanceAsync();

        var run = await pipeline.ReadAsync(runId);
        run.Status.ShouldBe(PipelineStatus.Failed);
        run.ErrorCode.ShouldBe(PipelineFailureSentences.PlanInvalid);
        var next = await pipeline.StartAsync(OtherCommit);
        next.ShouldNotBe(runId);

        // The cancelled step's job and the next run's are still queued in the class's database, where
        // the next test's lane would take them for its own.
        await pipeline.DrainAsync();
    }

    [Fact]
    public async Task A_runner_that_cannot_be_asked_to_stop_is_stopped_after_the_grace_all_the_same()
    {
        var release = new TaskCompletionSource();
        runner.Scripts["a"] = InMemoryScripts.IgnoreCancellation(release.Task);
        runner.CancelFails = new IOException("The cancel marker could not be written.");
        try
        {
            await using var pipeline = await PipelineAsync(
                Linear(ConformanceSteps.Make),
                new Dictionary<string, string?> { ["Pipeline:CancelGrace"] = "00:00:00.200" });
            var runId = await pipeline.StartAsync(Commit);
            (await pipeline.Lane.TurnAsync(CancellationToken.None)).ShouldBeTrue();
            var turn = pipeline.Lane.TurnAsync(CancellationToken.None);
            await WhenDispatchedAsync("a", 1);

            (await pipeline.CancelAsync(runId)).ShouldBeTrue();
            (await turn.WaitAsync(TimeSpan.FromSeconds(30))).ShouldBeTrue();

            var run = await pipeline.ReadAsync(runId);
            run.Status.ShouldBe(PipelineStatus.Cancelled);
            var attempt = run.Step("a").Attempts.ShouldHaveSingleItem();
            attempt.Status.ShouldBe(PipelineAttemptStatus.Cancelled);
            attempt.ExitCode.ShouldBe(StepExitCodes.NotSeen);
        }
        finally
        {
            release.TrySetResult();
        }
    }

    /// <summary>
    /// Notes the attempt's folder, waits to be stopped (cancelled, or with <paramref name="onAbort"/>
    /// given up by the engine), then goes on <paramref name="after"/> longer, as a runner's own stop
    /// sequence does, and ends saying whether something it started may still run.
    /// </summary>
    private static InMemoryStepScript StopsLate(TimeSpan after, bool unsettled, Action<string> folder, bool onAbort = false) => async call =>
    {
        folder(call.Folders.Root);
        try
        {
            await Task.Delay(Timeout.Infinite, onAbort ? call.Aborted : call.Cancelled);
        }
        catch (OperationCanceledException)
        {
        }

        await Task.Delay(after, CancellationToken.None);
        return call.Exit(1) with { Unsettled = unsettled };
    };

    [Fact]
    public async Task A_stopped_step_is_waited_for_as_long_as_its_runners_own_stop_takes_and_an_unsettled_end_keeps_its_folder_and_says_so()
    {
        string? folder = null;
        runner.StopAllowance = TimeSpan.FromSeconds(5);
        runner.Scripts["a"] = StopsLate(TimeSpan.FromSeconds(1), unsettled: true, f => folder = f);
        await using var pipeline = await PipelineAsync(
            Linear(ConformanceSteps.Make),
            new Dictionary<string, string?> { ["Pipeline:CancelGrace"] = "00:00:00.200" });
        var runId = await pipeline.StartAsync(Commit);
        (await pipeline.Lane.TurnAsync(CancellationToken.None)).ShouldBeTrue();
        var turn = pipeline.Lane.TurnAsync(CancellationToken.None);
        await WhenDispatchedAsync("a", 1);

        (await pipeline.CancelAsync(runId)).ShouldBeTrue();
        (await turn.WaitAsync(TimeSpan.FromSeconds(30))).ShouldBeTrue();

        var step = (await pipeline.ReadAsync(runId)).Step("a");
        step.Status.ShouldBe(PipelineStatus.Cancelled);
        var attempt = step.Attempts.ShouldHaveSingleItem();
        attempt.ExitCode.ShouldBe(1, "the engine stopped waiting before the runner's own stop had ended");
        step.ErrorCode.ShouldBe(PipelineFailureSentences.CompileUnsettled);
        Directory.Exists(folder.ShouldNotBeNull()).ShouldBeTrue("the folder of a step that may still be running was deleted");

        // The same stop ended settled: the folder goes.
        string? settledFolder = null;
        runner.Scripts["a"] = StopsLate(TimeSpan.FromSeconds(1), unsettled: false, f => settledFolder = f);
        var next = await pipeline.StartAsync(OtherCommit);
        (await pipeline.Lane.TurnAsync(CancellationToken.None)).ShouldBeTrue();
        turn = pipeline.Lane.TurnAsync(CancellationToken.None);
        await UntilAsync(() => Task.FromResult(settledFolder is not null), "the second step never started");
        (await pipeline.CancelAsync(next)).ShouldBeTrue();
        (await turn.WaitAsync(TimeSpan.FromSeconds(30))).ShouldBeTrue();
        var settled = (await pipeline.ReadAsync(next)).Step("a");
        settled.Status.ShouldBe(PipelineStatus.Cancelled);
        settled.ErrorCode.ShouldBeNull();
        Directory.Exists(settledFolder!).ShouldBeFalse();
    }

    [Fact]
    public async Task A_stopped_step_that_never_ends_keeps_its_folder()
    {
        var release = new TaskCompletionSource();
        string? folder = null;
        runner.StopAllowance = TimeSpan.FromMilliseconds(300);
        runner.Scripts["a"] = async call =>
        {
            folder = call.Folders.Root;
            return await InMemoryScripts.IgnoreCancellation(release.Task)(call);
        };
        try
        {
            await using var pipeline = await PipelineAsync(
                Linear(ConformanceSteps.Make),
                new Dictionary<string, string?> { ["Pipeline:CancelGrace"] = "00:00:00.200" });
            var runId = await pipeline.StartAsync(Commit);
            (await pipeline.Lane.TurnAsync(CancellationToken.None)).ShouldBeTrue();
            var turn = pipeline.Lane.TurnAsync(CancellationToken.None);
            await WhenDispatchedAsync("a", 1);

            (await pipeline.CancelAsync(runId)).ShouldBeTrue();
            (await turn.WaitAsync(TimeSpan.FromSeconds(30))).ShouldBeTrue();

            var attempt = (await pipeline.ReadAsync(runId)).Step("a").Attempts.ShouldHaveSingleItem();
            attempt.Status.ShouldBe(PipelineAttemptStatus.Cancelled);
            attempt.ExitCode.ShouldBe(StepExitCodes.NotSeen);
            Directory.Exists(folder.ShouldNotBeNull()).ShouldBeTrue("the folder of a step still running was deleted under it");
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [Fact]
    public async Task A_step_whose_fence_is_lost_is_given_its_runners_stop_before_its_folder_is_decided()
    {
        string? folder = null;
        runner.StopAllowance = TimeSpan.FromSeconds(5);
        runner.Scripts["a"] = StopsLate(TimeSpan.FromSeconds(1), unsettled: true, f => folder = f, onAbort: true);
        await using var pipeline = await PipelineAsync(Linear(ConformanceSteps.Make));
        pipeline.Observer.FenceWatch = TimeSpan.FromSeconds(1);
        var runId = await pipeline.StartAsync(Commit);
        (await pipeline.Lane.TurnAsync(CancellationToken.None)).ShouldBeTrue();
        var stepId = (await pipeline.ReadAsync(runId)).Step("a").Id;
        await pipeline.SetJobAsync((await pipeline.JobOfAsync(stepId)).Id, ProcessingJobStatus.Queued, JobRetry.MaxAttempts - 1);

        var turn = pipeline.Lane.TurnAsync(CancellationToken.None);
        await WhenDispatchedAsync("a", JobRetry.MaxAttempts);
        var session = (await FenceSessionsAsync(pipeline)).ShouldHaveSingleItem();
        await WithDbAsync(pipeline, db => db.Database.SqlQueryRaw<bool>("SELECT pg_terminate_backend({0}) AS \"Value\"", session).SingleAsync());
        (await turn.WaitAsync(TimeSpan.FromSeconds(30))).ShouldBeTrue();

        (await pipeline.ReadAsync(runId)).Step("a").ErrorCode.ShouldBe(PipelineFailureSentences.StepBusy);
        Directory.Exists(folder.ShouldNotBeNull()).ShouldBeTrue("the folder was deleted before the runner said whether its step had settled");
    }

    [Fact]
    public async Task A_cancel_on_a_context_that_read_the_steps_before_one_started_does_not_cancel_it_from_that_read()
    {
        runner.Scripts["a"] = InMemoryScripts.BlockUntilCancelled();
        await using var pipeline = await PipelineAsync(Linear(ConformanceSteps.Make));
        var runId = await pipeline.StartAsync(Commit);
        (await pipeline.Lane.TurnAsync(CancellationToken.None)).ShouldBeTrue();

        // A caller reads the run's steps for its own checks while the step is still queued.
        await using var scope = pipeline.Services.CreateAsyncScope();
        var engine = scope.ServiceProvider.GetRequiredService<PipelineEngine>();
        (await engine.Db.PipelineStepRuns.Where(s => s.PipelineRunId == runId).ToListAsync())
            .Single(s => s.StepId == "a").Status.ShouldBe(PipelineStatus.Queued);

        var turn = pipeline.Lane.TurnAsync(CancellationToken.None);
        await WhenDispatchedAsync("a", 1);
        (await engine.RequestCancelAsync(runId, pipeline.OwnerId, CancellationToken.None)).ShouldBeTrue();

        // The step had started: it is the runner's to stop, not the walk's to cancel as queued.
        (await pipeline.ReadAsync(runId)).Step("a").Status.ShouldBe(PipelineStatus.Running);
        (await turn.WaitAsync(TimeSpan.FromSeconds(30))).ShouldBeTrue();
        var run = await pipeline.ReadAsync(runId);
        run.Status.ShouldBe(PipelineStatus.Cancelled);
        run.Step("a").Attempts.ShouldHaveSingleItem().Status.ShouldBe(PipelineAttemptStatus.Cancelled);
    }

    [Fact]
    public async Task A_late_runner_writes_nothing_once_the_next_attempt_has_been_claimed()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        runner.Scripts["a"] = async call =>
        {
            if (call.Request.Attempt > 1)
            {
                return await InMemoryScripts.Succeed()(call);
            }

            await release.Task;
            call.Invocation.Log.Write(StepLogStreams.Tool, "a late line\n");
            call.Invocation.Progress.Report(new StepProgress(call.Request.AttemptId, 0.9, "late progress", DateTimeOffset.UtcNow));
            await Task.Delay(TimeSpan.FromSeconds(1.5));
            var outputs = new[] { call.Write("out", "out.txt", "what the late attempt made"u8.ToArray()) };
            call.WriteResult(call.Result(StepContract.StatusOk, outputs));
            return call.Exit(StepExitCodes.Ok);
        };
        await using var pipeline = await PipelineAsync(Linear(ConformanceSteps.Make));
        var runId = await pipeline.StartAsync(Commit);
        (await pipeline.Lane.TurnAsync(CancellationToken.None)).ShouldBeTrue();

        var late = pipeline.Lane.TurnAsync(CancellationToken.None);
        await WhenDispatchedAsync("a", 1);
        var stepId = (await pipeline.ReadAsync(runId)).Step("a").Id;

        // The sweep took the job back from a runner it thought lost, and another claim has taken it
        // as attempt 2 — and not yet opened it, so the step's own row still names attempt 1. Only
        // the job's fence stands between the late runner and the step here.
        var job = await pipeline.JobOfAsync(stepId);
        await pipeline.SetJobAsync(job.Id, ProcessingJobStatus.Running, 2);
        release.SetResult();
        (await late.WaitAsync(TimeSpan.FromSeconds(60))).ShouldBeTrue();

        var window = await pipeline.ReadAsync(runId);
        window.Status.ShouldBe(PipelineStatus.Running);
        window.Step("a").Status.ShouldBe(PipelineStatus.Running);
        window.Step("a").Attempts.ShouldHaveSingleItem().Status.ShouldBe(PipelineAttemptStatus.Running);
        window.Artefacts.ShouldNotContain(a => a.StepId == "a");
        string.Concat((await pipeline.ReadLogAsync(stepId, 0, 1000)).Select(c => c.Content)).ShouldNotContain("a late line");
        (await WithDbAsync(pipeline, db => db.PipelineStepRuns.AsNoTracking().Where(s => s.Id == stepId).Select(s => s.ProgressMessage).SingleAsync()))
            .ShouldNotBe("late progress");

        // The claim of attempt 2 is given up in its turn and the job runs again: attempt 1 is closed lost.
        await pipeline.SetJobAsync(job.Id, ProcessingJobStatus.Queued, 1);
        await pipeline.DrainAsync();
        var run = await pipeline.ReadAsync(runId);
        run.Status.ShouldBe(PipelineStatus.Succeeded);
        run.Step("a").Attempts.Select(a => a.Status).ShouldBe([PipelineAttemptStatus.Lost, PipelineAttemptStatus.Succeeded]);
        var log = string.Concat((await pipeline.ReadLogAsync(stepId, 0, 1000)).Select(c => c.Content));
        log.ShouldNotContain("a late line");
        run.Artefacts.Where(a => a.StepId == "a").ShouldAllBe(a => a.Sha256 != Sha256Of("what the late attempt made"));
    }

    private static string Sha256Of(string text) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    [Fact]
    public async Task Two_steps_of_one_run_ending_together_enqueue_the_next_step_exactly_once()
    {
        await using var pipeline = await PipelineAsync();
        for (var round = 0; round < 20; round++)
        {
            var arrived = 0;
            var together = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            InMemoryStepScript meet = async call =>
            {
                if (Interlocked.Increment(ref arrived) == 2)
                {
                    together.TrySetResult();
                }

                await together.Task.WaitAsync(TimeSpan.FromSeconds(30));
                return await InMemoryScripts.Succeed()(call);
            };
            runner.Scripts["a"] = meet;
            runner.Scripts["b"] = meet;
            var runId = await pipeline.StartAsync($"{round:x2}{Commit[2..]}");
            (await pipeline.Lane.TurnAsync(CancellationToken.None)).ShouldBeTrue();

            var turns = await Task.WhenAll(pipeline.Lane.TurnAsync(CancellationToken.None), pipeline.Lane.TurnAsync(CancellationToken.None));
            turns.ShouldAllBe(t => t);
            await pipeline.DrainAsync();

            var run = await pipeline.ReadAsync(runId);
            run.Status.ShouldBe(PipelineStatus.Succeeded, $"round {round}");
            var c = run.Step("c");
            c.Attempts.ShouldHaveSingleItem();
            var payloads = await WithDbAsync(pipeline, db => db.ProcessingJobs.AsNoTracking()
                .Where(j => j.Kind == ProcessingJobKinds.PipelineStep).Select(j => j.Payload).ToListAsync());
            payloads.Count(p => p.Contains(c.Id.ToString(), StringComparison.Ordinal)).ShouldBe(1, $"round {round}");
        }
    }

    [Fact]
    public async Task The_advance_is_idempotent_and_a_crash_between_a_close_and_the_jobs_success_is_absorbed()
    {
        await using var pipeline = await PipelineAsync();
        var runId = await pipeline.StartAsync(Commit);
        (await pipeline.Lane.TurnAsync(CancellationToken.None)).ShouldBeTrue();

        async Task<(ConformanceRun Run, int Jobs)> SnapshotAsync() =>
            (await pipeline.ReadAsync(runId),
             await WithDbAsync(pipeline, db => db.ProcessingJobs.CountAsync(j => j.Kind == ProcessingJobKinds.PipelineStep)));

        var before = await SnapshotAsync();

        // A sweep between: step c is queued with no job yet — it waits for a and b — and is no orphan.
        await pipeline.SweepAsync();
        for (var i = 0; i < 2; i++)
        {
            await using var scope = pipeline.Services.CreateAsyncScope();
            var engine = scope.ServiceProvider.GetRequiredService<PipelineEngine>();
            await using var transaction = await engine.Db.Database.BeginTransactionAsync();
            await engine.AdvanceAsync(runId, CancellationToken.None);
            await transaction.CommitAsync();
        }

        var after = await SnapshotAsync();
        after.Jobs.ShouldBe(before.Jobs);
        after.Run.ShouldBeEquivalentTo(before.Run);

        await pipeline.DrainAsync();
        var done = await pipeline.ReadAsync(runId);
        done.Status.ShouldBe(PipelineStatus.Succeeded);
        var dispatched = runner.Dispatched.Count;

        // The step's close committed; the job's success did not, and its lease ran out.
        var job = await pipeline.JobOfAsync(done.Step("c").Id);
        await pipeline.SetJobAsync(job.Id, ProcessingJobStatus.Running, job.Attempts);
        await ExpireLeaseAsync(pipeline, job.Id);
        await pipeline.SweepAsync();
        await pipeline.DrainAsync();

        (await pipeline.JobOfAsync(done.Step("c").Id)).Status.ShouldBe(ProcessingJobStatus.Succeeded);
        (await pipeline.ReadAsync(runId)).ShouldBeEquivalentTo(done);
        runner.Dispatched.Count.ShouldBe(dispatched);
    }

    [Fact]
    public async Task A_project_has_one_active_run_and_a_cancel_of_a_run_whose_only_step_is_queued_ends_it_at_once()
    {
        await using var pipeline = await PipelineAsync();
        var runId = await pipeline.StartAsync(Commit);

        var refused = await Should.ThrowAsync<DbUpdateException>(() => pipeline.StartAsync(OtherCommit));
        PipelineBuilds.IsAlreadyBuilding(refused).ShouldBeTrue();

        (await pipeline.CancelAsync(runId)).ShouldBeTrue();
        var run = await pipeline.ReadAsync(runId);
        run.Status.ShouldBe(PipelineStatus.Cancelled);
        run.Step("fetch").Status.ShouldBe(PipelineStatus.Cancelled);

        await pipeline.DrainAsync();
        Dispatched().ShouldBeEmpty();
        (await pipeline.ReadAsync(runId)).ShouldBeEquivalentTo(run);

        var next = await pipeline.StartAsync(OtherCommit);
        await pipeline.DrainAsync();
        (await pipeline.ReadAsync(next)).Status.ShouldBe(PipelineStatus.Succeeded);
    }

    [Fact]
    public async Task A_build_of_another_commit_with_the_same_settings_reuses_nothing_after_the_fetch()
    {
        await using var pipeline = await PipelineAsync();
        var first = await pipeline.StartAsync(Commit);
        await pipeline.DrainAsync();
        runner.Dispatched.Clear();

        var second = await pipeline.StartAsync(OtherCommit);
        await pipeline.DrainAsync();

        var run = await pipeline.ReadAsync(second);
        run.Status.ShouldBe(PipelineStatus.Succeeded);
        run.Steps.ShouldAllBe(s => s.ReusedFrom == null);
        Dispatched().ShouldBe(["fetch", "a", "b", "c"], ignoreOrder: true);
        var before = await pipeline.ReadAsync(first);
        run.Step("a").ReuseKey.ShouldNotBe(before.Step("a").ReuseKey);

        // The same commit again reuses every step after the fetch.
        runner.Dispatched.Clear();
        var third = await pipeline.StartAsync(OtherCommit);
        await pipeline.DrainAsync();
        var again = await pipeline.ReadAsync(third);
        again.Step("c").ReusedFrom.ShouldBe(run.Step("c").Id);
        Dispatched().ShouldBe(["fetch"]);
    }

    [Fact]
    public async Task A_step_whose_tool_version_is_not_known_reuses_nothing_and_a_new_version_runs_again()
    {
        await using var pipeline = await PipelineAsync(Linear(Tooled));

        // No version from the result: no key is stored.
        runner.Scripts["a"] = InMemoryScripts.Succeed();
        var unversioned = await pipeline.StartAsync(Commit);
        await pipeline.DrainAsync();
        (await pipeline.ReadAsync(unversioned)).Step("a").ReuseKey.ShouldBeNull();

        // A version from the result is kept; but the runner does not know its version ahead, so the
        // next build has no key to look with and runs the step again.
        runner.Scripts["a"] = InMemoryScripts.Succeed(toolVersion: "7.1");
        var versioned = await pipeline.StartAsync(Commit);
        await pipeline.DrainAsync();
        var kept = (await pipeline.ReadAsync(versioned)).Step("a");
        kept.ReuseKey.ShouldNotBeNull();
        runner.Dispatched.Clear();
        var unknown = await pipeline.StartAsync(Commit);
        await pipeline.DrainAsync();
        (await pipeline.ReadAsync(unknown)).Step("a").ReusedFrom.ShouldBeNull();
        Dispatched().ShouldBe(["fetch", "a"]);

        // Known ahead and equal: reused.
        runner.Capabilities = InMemoryStepRunner.Holding("7.1");
        runner.Dispatched.Clear();
        var same = await pipeline.StartAsync(Commit);
        await pipeline.DrainAsync();
        (await pipeline.ReadAsync(same)).Step("a").ReusedFrom.ShouldNotBeNull();
        Dispatched().ShouldBe(["fetch"]);

        // A new version: run again.
        runner.Capabilities = InMemoryStepRunner.Holding("7.2");
        runner.Scripts["a"] = InMemoryScripts.Succeed(toolVersion: "7.2");
        runner.Dispatched.Clear();
        var newer = await pipeline.StartAsync(Commit);
        await pipeline.DrainAsync();
        (await pipeline.ReadAsync(newer)).Step("a").ReusedFrom.ShouldBeNull();
        Dispatched().ShouldBe(["fetch", "a"]);
    }

    [Fact]
    public async Task A_reuse_whose_blob_is_gone_runs_the_step_again()
    {
        await using var pipeline = await PipelineAsync(Linear(ConformanceSteps.Make));
        var first = await pipeline.StartAsync(Commit);
        await pipeline.DrainAsync();
        var made = (await pipeline.ReadAsync(first)).Artefacts.Single(a => a.StepId == "a");
        var store = pipeline.Services.GetRequiredService<PipelineArtefactStore>();
        File.Delete(store.BlobPath(made.Sha256));

        runner.Dispatched.Clear();
        var second = await pipeline.StartAsync(Commit);
        await pipeline.DrainAsync();

        var run = await pipeline.ReadAsync(second);
        run.Status.ShouldBe(PipelineStatus.Succeeded);
        run.Step("a").ReusedFrom.ShouldBeNull();
        Dispatched().ShouldBe(["fetch", "a"]);
        store.Exists(made.Sha256).ShouldBeTrue();
    }

    [Fact]
    public async Task A_log_past_its_cap_is_cut_once_with_the_cut_line_and_marked_truncated()
    {
        var lines = Enumerable.Range(0, 200).Select(i => $"line {i:D3} of an invented compiler's chatter\n").ToList();
        runner.Scripts["a"] = InMemoryScripts.Log(lines, InMemoryScripts.Succeed());
        await using var pipeline = await PipelineAsync(
            Linear(ConformanceSteps.Make),
            new Dictionary<string, string?> { ["Pipeline:MaxStepLogBytes"] = "1000" });
        var runId = await pipeline.StartAsync(Commit);
        await pipeline.DrainAsync();

        var step = (await pipeline.ReadAsync(runId)).Step("a");
        step.Status.ShouldBe(PipelineStatus.Succeeded);
        var log = string.Concat((await pipeline.ReadLogAsync(step.Id, 0, 10_000)).Select(c => c.Content));
        var cut = StepLogWriter.CutLine;
        (log.Length - log.Replace(cut, string.Empty, StringComparison.Ordinal).Length).ShouldBe(cut.Length);
        log.ShouldEndWith(cut);
        log.ShouldNotContain("line 199");
        step.LogBytes.ShouldBeLessThanOrEqualTo(1000 + Encoding.UTF8.GetByteCount(cut));
        step.LogBytes.ShouldBe(Encoding.UTF8.GetByteCount(log));
        (await WithDbAsync(pipeline, db => db.PipelineStepRuns.AsNoTracking().Where(s => s.Id == step.Id).Select(s => s.LogTruncated).SingleAsync()))
            .ShouldBeTrue();
    }

    [Fact]
    public async Task A_write_larger_than_can_wait_is_cut_with_its_head_kept_rather_than_dropped_whole()
    {
        // A failed compile's log reaches the step's log in one write; its head says what went wrong.
        const string head = "an invented compiler's first complaint\n";
        runner.Scripts["a"] = InMemoryScripts.Log([head + new string('x', 5 * 1024 * 1024)], InMemoryScripts.Succeed());
        await using var pipeline = await PipelineAsync(Linear(ConformanceSteps.Make));
        var runId = await pipeline.StartAsync(Commit);
        await pipeline.DrainAsync();

        var step = (await pipeline.ReadAsync(runId)).Step("a");
        step.Status.ShouldBe(PipelineStatus.Succeeded);
        var first = string.Concat((await pipeline.ReadLogAsync(step.Id, 0, 4)).Select(c => c.Content));
        first.ShouldStartWith(head);
        step.LogBytes.ShouldBeGreaterThan(1024 * 1024);
        step.LogBytes.ShouldBeLessThan(5L * 1024 * 1024);
        var last = string.Concat((await pipeline.ReadLogAsync(step.Id, step.LogBytes - (2 * StepLogWriter.ChunkBytes), 10)).Select(c => c.Content));
        last.ShouldContain(StepLogWriter.OverflowLine);

        // What follows the cut depends on whether the writer had flushed by the time the step's own
        // last line came: still full, the line is dropped; flushed, it is kept after the cut.
        last[(last.LastIndexOf(StepLogWriter.OverflowLine, StringComparison.Ordinal) + StepLogWriter.OverflowLine.Length)..]
            .ShouldBeOneOf(string.Empty, "a ran\n");
    }

    [Fact]
    public async Task Retention_keeps_the_newest_runs_deletes_the_rest_with_their_rows_and_then_the_blobs_nothing_names()
    {
        await using var pipeline = await PipelineAsync(
            Linear(ConformanceSteps.Make),
            new Dictionary<string, string?> { ["Pipeline:KeepRuns"] = "2", ["Pipeline:KeepNewestRuns"] = "1" });
        var runs = new List<Guid>();
        foreach (var commit in new[] { "1", "2", "3", "4" }.Select(d => d + Commit[1..]))
        {
            runs.Add(await pipeline.StartAsync(commit));
            await pipeline.DrainAsync();
        }

        var read = new List<ConformanceRun>();
        foreach (var id in runs)
        {
            read.Add(await pipeline.ReadAsync(id));
        }

        read.ShouldAllBe(r => r.Status == PipelineStatus.Succeeded);
        var store = pipeline.Services.GetRequiredService<PipelineArtefactStore>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(store.Root, "sha256"), "*", SearchOption.AllDirectories))
        {
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-2));
        }

        await using (var scope = pipeline.Services.CreateAsyncScope())
        {
            var handler = scope.ServiceProvider.GetServices<IProcessingJobHandler>().Single(h => h.Kind == ProcessingJobKinds.PipelineRetention);
            await handler.ExecuteAsync(new ProcessingJob { Kind = ProcessingJobKinds.PipelineRetention }, CancellationToken.None);
        }

        var left = await WithDbAsync(pipeline, db => db.PipelineRuns.AsNoTracking()
            .Where(r => r.PipelineProjectId == pipeline.ProjectId).Select(r => r.Id).ToListAsync());
        left.ShouldBe(runs[2..], ignoreOrder: true);
        var oldSteps = read[..2].SelectMany(r => r.Steps.Select(s => s.Id)).ToList();
        (await WithDbAsync(pipeline, db => db.PipelineStepRuns.CountAsync(s => oldSteps.Contains(s.Id)))).ShouldBe(0);
        (await WithDbAsync(pipeline, db => db.PipelineStepAttempts.CountAsync(a => oldSteps.Contains(a.PipelineStepRunId)))).ShouldBe(0);
        (await WithDbAsync(pipeline, db => db.PipelineStepLogs.CountAsync(l => oldSteps.Contains(l.PipelineStepRunId)))).ShouldBe(0);
        var oldRuns = runs[..2];
        (await WithDbAsync(pipeline, db => db.PipelineArtefacts.CountAsync(a => oldRuns.Contains(a.PipelineRunId)))).ShouldBe(0);

        read[..2].SelectMany(r => r.Artefacts).ShouldAllBe(a => !store.Exists(a.Sha256));
        read[2..].SelectMany(r => r.Artefacts).ShouldAllBe(a => store.Exists(a.Sha256));
    }

    [Fact]
    public async Task Retention_takes_only_the_reuse_link_from_a_kept_step_and_its_blobs_stay_named()
    {
        await using var pipeline = await PipelineAsync(
            Linear(ConformanceSteps.Make),
            new Dictionary<string, string?> { ["Pipeline:KeepRuns"] = "1", ["Pipeline:KeepNewestRuns"] = "1" });
        var first = await pipeline.StartAsync(Commit);
        await pipeline.DrainAsync();
        var second = await pipeline.StartAsync(Commit);
        await pipeline.DrainAsync();
        var kept = await pipeline.ReadAsync(second);
        kept.Step("a").ReusedFrom.ShouldBe((await pipeline.ReadAsync(first)).Step("a").Id);
        var reusedArtefacts = kept.Artefacts.Where(a => a.StepId == "a").ToList();
        reusedArtefacts.ShouldNotBeEmpty();

        var store = pipeline.Services.GetRequiredService<PipelineArtefactStore>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(store.Root, "sha256"), "*", SearchOption.AllDirectories))
        {
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-2));
        }

        await using (var scope = pipeline.Services.CreateAsyncScope())
        {
            var handler = scope.ServiceProvider.GetServices<IProcessingJobHandler>().Single(h => h.Kind == ProcessingJobKinds.PipelineRetention);
            await handler.ExecuteAsync(new ProcessingJob { Kind = ProcessingJobKinds.PipelineRetention }, CancellationToken.None);
        }

        (await WithDbAsync(pipeline, db => db.PipelineRuns.AsNoTracking().AnyAsync(r => r.Id == first))).ShouldBeFalse();
        var after = await pipeline.ReadAsync(second);
        after.Status.ShouldBe(PipelineStatus.Succeeded);
        after.Step("a").Status.ShouldBe(PipelineStatus.Succeeded);
        after.Step("a").ReusedFrom.ShouldBeNull();
        after.Artefacts.Where(a => a.StepId == "a").ShouldBe(reusedArtefacts);
        reusedArtefacts.ShouldAllBe(a => store.Exists(a.Sha256));
    }

    [Fact]
    public async Task Retention_waits_for_a_reuse_lookup_that_holds_its_source()
    {
        await using var pipeline = await PipelineAsync(Linear(ConformanceSteps.Make));
        var runId = await pipeline.StartAsync(Commit);
        await pipeline.DrainAsync();
        var source = (await pipeline.ReadAsync(runId)).Step("a");
        source.ReuseKey.ShouldNotBeNull();

        await using var lookupScope = pipeline.Services.CreateAsyncScope();
        var lookup = lookupScope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await using var held = await lookup.Database.BeginTransactionAsync();
        (await PipelineRunsSql.FindReusableAsync(lookup, pipeline.ProjectId, source.ReuseKey!, CancellationToken.None)).ShouldBe([source.Id]);

        var retention = Task.Run(async () =>
        {
            await using var scope = pipeline.Services.CreateAsyncScope();
            return await PipelineRunsSql.DeleteRunsBeyondAsync(scope.ServiceProvider.GetRequiredService<SilexGisDbContext>(), keep: 0, CancellationToken.None);
        });
        await Task.Delay(300);
        retention.IsCompleted.ShouldBeFalse("retention deleted a step a reuse lookup was holding");

        await held.CommitAsync();
        (await retention.WaitAsync(TimeSpan.FromSeconds(30))).ShouldBeGreaterThanOrEqualTo(1);
        (await WithDbAsync(pipeline, db => db.PipelineRuns.AsNoTracking().AnyAsync(r => r.Id == runId))).ShouldBeFalse();
    }

    [Fact]
    public async Task Retention_is_queued_at_start_with_watching_switched_off()
    {
        await using var pipeline = await PipelineAsync();
        await WithDbAsync(pipeline, db => db.ProcessingJobs
            .Where(j => j.Kind == ProcessingJobKinds.PipelineRetention || j.Kind == ProcessingJobKinds.PipelinePoll)
            .ExecuteDeleteAsync());
        var scheduler = new PipelineScheduler(
            pipeline.Services.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new PipelineOptions { Enabled = true, PollInterval = TimeSpan.Zero }),
            NullLogger<PipelineScheduler>.Instance);

        await scheduler.StartAsync(CancellationToken.None);
        try
        {
            var until = DateTime.UtcNow.AddSeconds(30);
            while (!await WithDbAsync(pipeline, db => db.ProcessingJobs.AnyAsync(j => j.Kind == ProcessingJobKinds.PipelineRetention)))
            {
                DateTime.UtcNow.ShouldBeLessThan(until, "retention was never queued");
                await Task.Delay(50);
            }
        }
        finally
        {
            await scheduler.StopAsync(CancellationToken.None);
        }

        (await WithDbAsync(pipeline, db => db.ProcessingJobs.CountAsync(j => j.Kind == ProcessingJobKinds.PipelineRetention))).ShouldBe(1);
        (await WithDbAsync(pipeline, db => db.ProcessingJobs.AnyAsync(j => j.Kind == ProcessingJobKinds.PipelinePoll))).ShouldBeFalse();
    }

    private static StepFenceConnection FenceOf(QueuePipeline pipeline) => pipeline.Services.GetRequiredService<StepFenceConnection>();

    private static async Task UntilAsync(Func<Task<bool>> condition, string what, int seconds = 30)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!await condition())
        {
            DateTime.UtcNow.ShouldBeLessThan(until, what);
            await Task.Delay(50);
        }
    }

    /// <summary>The server processes of this database's sessions that carry the fence's name.</summary>
    private static Task<List<int>> FenceSessionsAsync(QueuePipeline pipeline) => WithDbAsync(pipeline, db => db.Database
        .SqlQueryRaw<int>(
            "SELECT pid AS \"Value\" FROM pg_stat_activity WHERE datname = current_database() AND application_name = {0}",
            StepFenceSql.ApplicationName)
        .ToListAsync());

    /// <summary>How many locks of the fence's class any session of this database holds.</summary>
    private static Task<int> FenceLocksAsync(QueuePipeline pipeline) => WithDbAsync(pipeline, db => db.Database
        .SqlQueryRaw<int>(
            "SELECT count(*)::int AS \"Value\" FROM pg_locks WHERE locktype = 'advisory' AND database = "
            + "(SELECT oid FROM pg_database WHERE datname = current_database()) AND classid::bigint = {0} AND granted",
            (long)StepFenceSql.LockClass)
        .SingleAsync());

    /// <summary>
    /// A step that runs until the engine gives it up, saying when it saw that; a later attempt succeeds,
    /// unless <paramref name="always"/>, when every attempt runs until it is given up.
    /// </summary>
    private static InMemoryStepScript StopsOnlyWhenAborted(TaskCompletionSource stopped, bool always = false) => async call =>
    {
        if (!always && call.Request.Attempt > 1)
        {
            return await InMemoryScripts.Succeed()(call);
        }

        try
        {
            await Task.Delay(Timeout.Infinite, call.Aborted);
        }
        catch (OperationCanceledException)
        {
            stopped.TrySetResult();
            throw;
        }

        return call.Exit(StepExitCodes.Ok);
    };

    [Fact]
    public async Task A_claimant_that_finds_the_step_held_waits_for_it_without_opening_an_attempt_and_runs_once_it_is_let_go()
    {
        await using var pipeline = await PipelineAsync(Linear(ConformanceSteps.Make));
        var refusals = 0;
        pipeline.Observer.FencePoll = TimeSpan.FromMilliseconds(50);
        pipeline.Observer.FenceRefused = _ => Interlocked.Increment(ref refusals);
        var runId = await pipeline.StartAsync(Commit);
        (await pipeline.Lane.TurnAsync(CancellationToken.None)).ShouldBeTrue();
        var stepId = (await pipeline.ReadAsync(runId)).Step("a").Id;
        var locksAtClose = -1;
        pipeline.Observer.BeforeClose = async _ => locksAtClose = await FenceLocksAsync(pipeline);

        var held = (await StepFenceSql.TryHoldAsync(FenceOf(pipeline), stepId, null, CancellationToken.None)).ShouldNotBeNull();
        Task<bool> turn;
        try
        {
            turn = pipeline.Lane.TurnAsync(CancellationToken.None);

            // Asked again more often than the queue has attempts to give: answered by a retry each,
            // the step would have been given up by now without ever running.
            await UntilAsync(() => Task.FromResult(Volatile.Read(ref refusals) > 3 * JobRetry.MaxAttempts), "the claimant never asked for the fence again");
            turn.IsCompleted.ShouldBeFalse("the claimant stopped waiting for a fence that was still held");
            var waiting = await pipeline.ReadAsync(runId);
            waiting.Step("a").Status.ShouldBe(PipelineStatus.Queued);
            waiting.Step("a").Attempts.ShouldBeEmpty();
            var job = await pipeline.JobOfAsync(stepId);
            job.Status.ShouldBe(ProcessingJobStatus.Running);
            job.Attempts.ShouldBe(1);
        }
        finally
        {
            await held.DisposeAsync();
        }

        // The claimant's own fence is still held when it closes its attempt, and let go after.
        (await turn.WaitAsync(TimeSpan.FromSeconds(30))).ShouldBeTrue();
        locksAtClose.ShouldBe(1, "the step's fence was let go before its attempt was closed");
        (await FenceLocksAsync(pipeline)).ShouldBe(0);
        var run = await pipeline.ReadAsync(runId);
        run.Step("a").Status.ShouldBe(PipelineStatus.Succeeded);
        run.Step("a").Attempts.ShouldHaveSingleItem().Attempt.ShouldBe(1);
    }

    [Fact]
    public async Task A_holder_whose_fence_session_is_ended_stops_its_attempt_and_the_step_is_run_again()
    {
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        runner.Scripts["a"] = StopsOnlyWhenAborted(stopped);
        await using var pipeline = await PipelineAsync(Linear(ConformanceSteps.Make));

        // The fence's own look comes every fifteen seconds; a second here keeps the bound below far
        // from it under a loaded machine, and without a look at all nothing would ever stop the step.
        pipeline.Observer.FenceWatch = TimeSpan.FromSeconds(1);
        var runId = await pipeline.StartAsync(Commit);
        (await pipeline.Lane.TurnAsync(CancellationToken.None)).ShouldBeTrue();
        (await FenceSessionsAsync(pipeline)).ShouldBeEmpty();

        var turn = pipeline.Lane.TurnAsync(CancellationToken.None);
        await WhenDispatchedAsync("a", 1);

        // The fence's session is its own, never from the pool: it is found by its name.
        var session = (await FenceSessionsAsync(pipeline)).ShouldHaveSingleItem();
        (await FenceLocksAsync(pipeline)).ShouldBe(1);
        var clock = Stopwatch.StartNew();
        await WithDbAsync(pipeline, db => db.Database.SqlQueryRaw<bool>("SELECT pg_terminate_backend({0}) AS \"Value\"", session).SingleAsync());

        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(20));
        (await turn.WaitAsync(TimeSpan.FromSeconds(20))).ShouldBeTrue();
        clock.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(20));

        // A failure in passing: the job is put back, and the attempt is left for the next claim to close.
        var stepId = (await pipeline.ReadAsync(runId)).Step("a").Id;
        (await pipeline.JobOfAsync(stepId)).Status.ShouldBe(ProcessingJobStatus.Queued);
        (await pipeline.ReadAsync(runId)).Step("a").Attempts.ShouldHaveSingleItem().Status.ShouldBe(PipelineAttemptStatus.Running);

        await pipeline.DrainAsync();
        var run = await pipeline.ReadAsync(runId);
        run.Status.ShouldBe(PipelineStatus.Succeeded);
        run.Step("a").Attempts.Select(a => a.Status).ShouldBe([PipelineAttemptStatus.Lost, PipelineAttemptStatus.Succeeded]);

        // Every fence was let go with its session.
        (await FenceSessionsAsync(pipeline)).ShouldBeEmpty();
        (await FenceLocksAsync(pipeline)).ShouldBe(0);
    }

    [Fact]
    public async Task A_fence_lost_on_the_last_attempt_fails_the_step_as_busy()
    {
        // The step is first run on the queue's last attempt: it must still be running when its fence goes.
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        runner.Scripts["a"] = StopsOnlyWhenAborted(stopped, always: true);
        await using var pipeline = await PipelineAsync(Linear(ConformanceSteps.Make));
        pipeline.Observer.FenceWatch = TimeSpan.FromSeconds(1);
        var runId = await pipeline.StartAsync(Commit);
        (await pipeline.Lane.TurnAsync(CancellationToken.None)).ShouldBeTrue();
        var stepId = (await pipeline.ReadAsync(runId)).Step("a").Id;
        await pipeline.SetJobAsync((await pipeline.JobOfAsync(stepId)).Id, ProcessingJobStatus.Queued, JobRetry.MaxAttempts - 1);

        var turn = pipeline.Lane.TurnAsync(CancellationToken.None);
        await WhenDispatchedAsync("a", JobRetry.MaxAttempts);
        var session = (await FenceSessionsAsync(pipeline)).ShouldHaveSingleItem();
        await WithDbAsync(pipeline, db => db.Database.SqlQueryRaw<bool>("SELECT pg_terminate_backend({0}) AS \"Value\"", session).SingleAsync());
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(20));
        (await turn.WaitAsync(TimeSpan.FromSeconds(30))).ShouldBeTrue();

        var run = await pipeline.ReadAsync(runId);
        run.Status.ShouldBe(PipelineStatus.Failed);
        run.Step("a").ErrorCode.ShouldBe(PipelineFailureSentences.StepBusy);
        run.Step("a").Attempts.ShouldHaveSingleItem().ErrorCode.ShouldBe(PipelineFailureSentences.StepBusy);
    }

    [Fact]
    public async Task A_claimant_taking_over_an_attempt_left_open_opens_its_own_only_after_the_settle_time()
    {
        var calls = 0;
        runner.Scripts["a"] = async call => Interlocked.Increment(ref calls) == 1 ? await NeverAnswersAsync(call) : await InMemoryScripts.Succeed()(call);
        await using var pipeline = await PipelineAsync(Linear(ConformanceSteps.Make));
        var runId = await pipeline.StartAsync(Commit);
        (await pipeline.Lane.TurnAsync(CancellationToken.None)).ShouldBeTrue();
        await DieDuringAsync(pipeline, "a", 1);
        var stepId = (await pipeline.ReadAsync(runId)).Step("a").Id;
        await ExpireLeaseAsync(pipeline, (await pipeline.JobOfAsync(stepId)).Id);
        await pipeline.SweepAsync();
        await pipeline.MakeDueAsync();

        // The fence is free — its holder's session ended with it — and the step still shows the
        // attempt that holder opened: it may still be working, as after a database restart.
        (await FenceLocksAsync(pipeline)).ShouldBe(0);
        pipeline.Observer.FenceSettle = TimeSpan.FromSeconds(5);
        var clock = Stopwatch.StartNew();
        var turn = pipeline.Lane.TurnAsync(CancellationToken.None);

        // Inside the settle — the claimant holds the fence and waits: the attempt left open is still
        // the step's only one, still running, and nothing has been opened beside it or dispatched.
        await UntilAsync(async () => await FenceLocksAsync(pipeline) == 1, "the claimant never took the fence");
        await Task.Delay(TimeSpan.FromSeconds(1));
        var settling = await pipeline.ReadAsync(runId);
        var only = settling.Step("a").Attempts.ShouldHaveSingleItem("an attempt was opened during the settle");
        only.Attempt.ShouldBe(1);
        only.Status.ShouldBe(PipelineAttemptStatus.Running);
        runner.Dispatched.ShouldNotContain(("a", 2));

        await WhenDispatchedAsync("a", 2);
        clock.Elapsed.ShouldBeGreaterThanOrEqualTo(TimeSpan.FromSeconds(5));
        (await turn.WaitAsync(TimeSpan.FromSeconds(30))).ShouldBeTrue();

        var run = await pipeline.ReadAsync(runId);
        run.Step("a").Attempts.Select(a => a.Status).ShouldBe([PipelineAttemptStatus.Lost, PipelineAttemptStatus.Succeeded]);

        // A step whose earlier attempt was closed is opened at once.
        var next = await pipeline.StartAsync(OtherCommit);
        (await pipeline.Lane.TurnAsync(CancellationToken.None)).ShouldBeTrue();
        clock.Restart();
        (await pipeline.Lane.TurnAsync(CancellationToken.None)).ShouldBeTrue();
        clock.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(5));
        (await pipeline.ReadAsync(next)).Step("a").Status.ShouldBe(PipelineStatus.Succeeded);
    }

    [Fact]
    public async Task The_abandoning_sweep_leaves_a_step_whose_fence_is_held_and_the_orphan_sweep_fails_it_once_it_is_free()
    {
        runner.Scripts["a"] = NeverAnswersAsync;
        await using var pipeline = await PipelineAsync(Linear(ConformanceSteps.Make));
        var runId = await pipeline.StartAsync(Commit);
        (await pipeline.Lane.TurnAsync(CancellationToken.None)).ShouldBeTrue();
        using var death = new CancellationTokenSource();
        var holder = pipeline.Lane.TurnAsync(death.Token);
        await WhenDispatchedAsync("a", 1);
        var stepId = (await pipeline.ReadAsync(runId)).Step("a").Id;
        var job = await pipeline.JobOfAsync(stepId);

        // The queue thinks the runner lost on its last attempt, while it still works.
        await StaleJobSweep.LoseOnLastAttemptAsync(pipeline.Services, job.Id);
        await pipeline.SweepAsync();
        (await pipeline.JobOfAsync(stepId)).Status.ShouldBe(ProcessingJobStatus.Failed);
        (await pipeline.ReadAsync(runId)).Step("a").Status.ShouldBe(PipelineStatus.Running);

        // Long enough ended to be an orphan: still not failed from outside while somebody is inside.
        await WithDbAsync(pipeline, db => db.ProcessingJobs.Where(j => j.Id == job.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.CompletedAt, DateTimeOffset.UtcNow - PipelineEngine.OrphanAfter - TimeSpan.FromSeconds(30))));
        await pipeline.SweepAsync();
        var held = await pipeline.ReadAsync(runId);
        held.Step("a").Status.ShouldBe(PipelineStatus.Running);
        held.Step("a").Attempts.ShouldHaveSingleItem().Status.ShouldBe(PipelineAttemptStatus.Running);

        await death.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(() => holder);
        await pipeline.SweepAsync();

        var run = await pipeline.ReadAsync(runId);
        run.Status.ShouldBe(PipelineStatus.Failed);
        run.Step("a").ErrorCode.ShouldBe(PipelineFailureSentences.StepLost);
        run.Step("a").Attempts.ShouldHaveSingleItem().Status.ShouldBe(PipelineAttemptStatus.Lost);
    }

    [Fact]
    public async Task A_claimant_that_waits_longer_than_the_step_can_take_gives_its_job_up_and_the_step_is_failed_only_once_the_fence_is_free()
    {
        // An honest holder's time is the step's own two seconds alone: no grace, no wait for a
        // compiler, no settle and no grace after a cancel.
        await using var pipeline = await PipelineAsync(Linear(Brief), new Dictionary<string, string?>
        {
            ["Pipeline:CompileQueueWait"] = "00:00:00",
            ["Pipeline:CancelGrace"] = "00:00:00",
        });
        pipeline.Observer.TimeoutGrace = TimeSpan.Zero;
        var runId = await pipeline.StartAsync(Commit);
        (await pipeline.Lane.TurnAsync(CancellationToken.None)).ShouldBeTrue();
        var stepId = (await pipeline.ReadAsync(runId)).Step("a").Id;

        await using (var held = (await StepFenceSql.TryHoldAsync(FenceOf(pipeline), stepId, null, CancellationToken.None)).ShouldNotBeNull())
        {
            // Each claim waits out the step's two seconds and is a failure in passing; the third is the last.
            await pipeline.DrainAsync();
            var job = await pipeline.JobOfAsync(stepId);
            job.Status.ShouldBe(ProcessingJobStatus.Failed);
            job.Attempts.ShouldBe(JobRetry.MaxAttempts);
            var untouched = await pipeline.ReadAsync(runId);
            untouched.Step("a").Status.ShouldBe(PipelineStatus.Queued);
            untouched.Step("a").Attempts.ShouldBeEmpty();
            Dispatched().ShouldNotContain("a");

            await WithDbAsync(pipeline, db => db.ProcessingJobs.Where(j => j.Id == job.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(j => j.CompletedAt, DateTimeOffset.UtcNow - PipelineEngine.OrphanAfter - TimeSpan.FromSeconds(30))));
            await pipeline.SweepAsync();
            (await pipeline.ReadAsync(runId)).Step("a").Status.ShouldBe(PipelineStatus.Queued);
        }

        await pipeline.SweepAsync();
        var run = await pipeline.ReadAsync(runId);
        run.Status.ShouldBe(PipelineStatus.Failed);
        run.Step("a").ErrorCode.ShouldBe(PipelineFailureSentences.StepLost);
    }

    [Fact]
    public async Task A_step_that_begins_after_a_wait_has_its_time_counted_from_when_it_began()
    {
        // Two seconds of its own and no grace; it begins three seconds after it was dispatched and
        // runs half a second past that, its own time not yet spent.
        runner.StartAfter["a"] = TimeSpan.FromSeconds(3);
        runner.Scripts["a"] = async call =>
        {
            await Task.Delay(TimeSpan.FromSeconds(3.5), call.Aborted);
            return await InMemoryScripts.Succeed()(call);
        };
        await using var pipeline = await PipelineAsync(Linear(Brief));
        pipeline.Observer.TimeoutGrace = TimeSpan.Zero;
        var runId = await pipeline.StartAsync(Commit);
        await pipeline.DrainAsync();

        var run = await pipeline.ReadAsync(runId);
        run.Status.ShouldBe(PipelineStatus.Succeeded);
        run.Step("a").Attempts.ShouldHaveSingleItem().TimedOut.ShouldBeFalse();
    }

    [Fact]
    public async Task A_step_that_begins_at_once_still_times_out()
    {
        runner.Scripts["a"] = async call =>
        {
            await Task.Delay(TimeSpan.FromSeconds(3.5), call.Aborted);
            return await InMemoryScripts.Succeed()(call);
        };
        await using var pipeline = await PipelineAsync(Linear(Brief));
        pipeline.Observer.TimeoutGrace = TimeSpan.Zero;
        var runId = await pipeline.StartAsync(Commit);
        await pipeline.DrainAsync();

        var run = await pipeline.ReadAsync(runId);
        run.Status.ShouldBe(PipelineStatus.Failed);
        run.Step("a").ErrorCode.ShouldBe(PipelineFailureSentences.StepTimeout);
        run.Step("a").Attempts.ShouldHaveSingleItem().TimedOut.ShouldBeTrue();
    }

    [Fact]
    public async Task A_claimant_waits_for_a_holder_as_long_as_an_honest_one_can_hold_with_its_compile_wait_settle_and_cancel_grace()
    {
        // The step's own two seconds and no grace; an honest holder may also have waited four for a
        // compiler, settled three before it opened, and been given two after a cancel: eleven in all.
        await using var pipeline = await PipelineAsync(Linear(Brief), new Dictionary<string, string?>
        {
            ["Pipeline:CompileQueueWait"] = "00:00:04",
            ["Pipeline:CancelGrace"] = "00:00:02",
        });
        pipeline.Observer.TimeoutGrace = TimeSpan.Zero;
        pipeline.Observer.FenceSettle = TimeSpan.FromSeconds(3);
        var runId = await pipeline.StartAsync(Commit);
        (await pipeline.Lane.TurnAsync(CancellationToken.None)).ShouldBeTrue();
        var stepId = (await pipeline.ReadAsync(runId)).Step("a").Id;

        var held = (await StepFenceSql.TryHoldAsync(FenceOf(pipeline), stepId, null, CancellationToken.None)).ShouldNotBeNull();
        Task<bool> turn;
        try
        {
            // Held for ten seconds: longer than the step's own time with any one of the three, shorter
            // than all of them together. A claimant that gave up meanwhile would have spent an attempt
            // and, on the last one, thrown away an honest holder's work.
            turn = pipeline.Lane.TurnAsync(CancellationToken.None);
            await Task.Delay(TimeSpan.FromSeconds(10));
            turn.IsCompleted.ShouldBeFalse("the claimant gave up on a holder that may still be honest");
        }
        finally
        {
            await held.DisposeAsync();
        }

        (await turn.WaitAsync(TimeSpan.FromSeconds(30))).ShouldBeTrue();
        (await pipeline.JobOfAsync(stepId)).Attempts.ShouldBe(1);
        var run = await pipeline.ReadAsync(runId);
        run.Step("a").Status.ShouldBe(PipelineStatus.Succeeded);
        run.Step("a").Attempts.ShouldHaveSingleItem().Attempt.ShouldBe(1);
    }

    [Fact]
    public async Task A_step_that_begins_after_a_wait_and_never_ends_times_out_its_own_time_after_it_began()
    {
        // It begins a second after it was dispatched, has two seconds of its own and no grace, and
        // never answers: only the timeout armed when it began can end it.
        runner.StartAfter["a"] = TimeSpan.FromSeconds(1);
        runner.Scripts["a"] = NeverAnswersAsync;
        await using var pipeline = await PipelineAsync(Linear(Brief));
        pipeline.Observer.TimeoutGrace = TimeSpan.Zero;
        var runId = await pipeline.StartAsync(Commit);
        (await pipeline.Lane.TurnAsync(CancellationToken.None)).ShouldBeTrue();

        var clock = Stopwatch.StartNew();
        (await pipeline.Lane.TurnAsync(CancellationToken.None).WaitAsync(TimeSpan.FromMinutes(1))).ShouldBeTrue();
        clock.Elapsed.ShouldBeGreaterThanOrEqualTo(TimeSpan.FromSeconds(3));
        clock.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(30));

        var run = await pipeline.ReadAsync(runId);
        run.Status.ShouldBe(PipelineStatus.Failed);
        run.Step("a").ErrorCode.ShouldBe(PipelineFailureSentences.StepTimeout);
        run.Step("a").Attempts.ShouldHaveSingleItem().TimedOut.ShouldBeTrue();
    }

    [Fact]
    public async Task The_fences_sessions_ask_the_server_for_keepalives_of_their_own_and_keep_the_options_already_given()
    {
        // A host that vanished without closing its socket would otherwise keep its fence until the
        // server's own keepalive notices, which by default is after two hours.
        var given = new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Options = "-c jit=off" }.ConnectionString;
        await using var session = new NpgsqlConnection(StepFenceConnection.From(given).ConnectionString);
        await session.OpenAsync();

        async Task<string?> SettingAsync(string name)
        {
            await using var command = session.CreateCommand();
            command.CommandText = "SELECT setting FROM pg_settings WHERE name = @name";
            command.Parameters.AddWithValue("name", name);
            return (string?)await command.ExecuteScalarAsync();
        }

        (await SettingAsync("tcp_keepalives_idle")).ShouldBe("30");
        (await SettingAsync("tcp_keepalives_interval")).ShouldBe("10");
        (await SettingAsync("tcp_keepalives_count")).ShouldBe("3");
        (await SettingAsync("jit")).ShouldBe("off");
        (await SettingAsync("application_name")).ShouldBe(StepFenceSql.ApplicationName);
    }

    /// <summary>A plan source whose query fails on the engine's own connection, aborting its transaction.</summary>
    private sealed class FailingQueryPlanSource(SilexGisDbContext db) : IRunPlanSource
    {
        public async Task<PlannerResult> PlanAsync(PipelineRun run, PipelineProject project, PipelineStepRun fetch, CancellationToken ct)
        {
            await db.ProcessingJobs.Where(j => 1 / (j.Attempts - j.Attempts) == 0).CountAsync(ct);
            throw new InvalidOperationException("The query above was meant to fail.");
        }
    }

    /// <summary>
    /// A plan source whose plan the database refuses when its rows are saved: it adds a row of its own
    /// for the plan's step 'a', so the engine's row for the same step breaks the index that keeps a
    /// run's step ids unique.
    /// </summary>
    private sealed class RefusedRowsPlanSource(SilexGisDbContext db) : IRunPlanSource
    {
        public Task<PlannerResult> PlanAsync(PipelineRun run, PipelineProject project, PipelineStepRun fetch, CancellationToken ct)
        {
            db.PipelineStepRuns.Add(new PipelineStepRun { PipelineRunId = run.Id, StepId = "a", StepType = fetch.StepType, Position = 99 });
            return Task.FromResult(new PlannerResult(Linear(ConformanceSteps.Make)(run), []));
        }
    }

    /// <summary>A test step type: as the conformance suite's, with its reuse and cancel answers chosen.</summary>
    private sealed class TestStepType(string id, bool reuseIncludesToolVersion = false, bool cancellable = true, TimeSpan? timeout = null) : IStepType
    {
        public string Id => id;

        public int Version => 1;

        public string DisplayName => id;

        public string Placement => ConformanceSteps.Placement;

        public IReadOnlyList<StepPort> Inputs { get; } = [new StepPort("source", ArtefactKinds.GitSnapshot)];

        public IReadOnlyList<StepPort> Outputs { get; } = [new("out", ConformanceSteps.BlobKind)];

        public string ParameterSchemaJson =>
            """{"type":"object","additionalProperties":false,"required":["step"],"properties":{"step":{"type":"string"}}}""";

        public string ResourceClass => StepResourceClasses.Small;

        public TimeSpan DefaultTimeout => timeout ?? TimeSpan.FromMinutes(5);

        public bool Cancellable => cancellable;

        public bool Reusable => true;

        public bool ReuseIncludesToolVersion => reuseIncludesToolVersion;

        public StepSandbox? Sandbox => null;
    }
}
