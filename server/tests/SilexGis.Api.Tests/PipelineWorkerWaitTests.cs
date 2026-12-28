// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Auth;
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
/// What a step's wait for a build worker costs: nothing that this server could do meanwhile. A step
/// it can run itself is run here as soon as no worker has room for it, or none took it in a short
/// while, and never in both places; one that only a worker can run waits without keeping a step
/// worker from the builds behind it.
/// </summary>
/// <remarks>Every repository, cave and machine is invented. Times are moved in the rows, never waited for.</remarks>
public sealed class PipelineWorkerWaitTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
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
            });
        await world.ForgetWorkersAsync();
    }

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Fact]
    public async Task A_step_is_built_here_at_once_while_every_worker_has_its_hands_full()
    {
        using var worker = await ReadyWorkerAsync();
        var first = await world.BuildAsync(await LinkAsync());
        var building = Start(first);
        var held = await worker.TakeAsync();

        // The one worker there is has a step, and may have one.
        var second = await world.BuildAsync(await LinkAsync());
        (await world.RunBuildAsync(second)).ShouldNotBeNull();
        var compile = (await ReadAsync(second)).Compile;
        (compile.Worker, compile.Attempt).ShouldBe(("therion-local", 1));
        (await TasksAsync(second)).ShouldBeEmpty("it was not put on offer to a worker that could not take it");

        // Room for another, and the next step is offered to it again.
        await world.DbAsync(db => db.PipelineWorkers.ExecuteUpdateAsync(s => s.SetProperty(w => w.MaxConcurrent, 2)));
        var third = await world.BuildAsync(await LinkAsync());
        var buildingThird = Start(third);
        await worker.BuildAsync(await worker.ClaimAsync());
        (await buildingThird).ShouldNotBeNull();
        (await ReadAsync(third)).Compile.Worker.ShouldNotBe("therion-local");

        await worker.BuildAsync(held);
        (await building).ShouldNotBeNull();
        (await ReadAsync(first)).Compile.Worker.ShouldNotBe("therion-local");
    }

    [Theory]
    [InlineData("the worker goes away")]
    [InlineData("the worker's hands fill up")]
    [InlineData("nobody takes it for a while")]
    public async Task A_step_on_offer_is_taken_back_and_built_here_in_the_same_attempt_when(string what)
    {
        // Built while there is no worker at all: a step for one to have in hand.
        var earlier = await world.BuildAsync(await LinkAsync());
        (await world.RunBuildAsync(earlier)).ShouldNotBeNull();
        var calls = own.Calls;
        using var worker = await ReadyWorkerAsync();
        var runId = await world.BuildAsync(await LinkAsync());
        var building = Start(runId);
        var offered = await OfferedAsync(runId);
        await Task.Delay(500);
        (await world.TaskAsync(offered.Id)).State.ShouldBe(PipelineWorkerTaskState.Offered, "there is a worker with room, and not much time has gone by");

        switch (what)
        {
            case "the worker goes away":
                await AwayAsync();
                break;
            case "the worker's hands fill up":
                await world.HoldAsync(earlier, await world.DbAsync(db => db.PipelineWorkers.Select(w => w.Id).SingleAsync()));
                break;
            default:
                await AgedAsync(offered.Id, StepRouter.ShortOffer);
                break;
        }

        (await building).ShouldNotBeNull();
        var (_, compile) = await ReadAsync(runId);
        (compile.Worker, compile.Attempt).ShouldBe(("therion-local", 1));
        (await AttemptsAsync(compile.Id)).ShouldHaveSingleItem().Status.ShouldBe(PipelineAttemptStatus.Succeeded);
        var task = (await TasksAsync(runId)).ShouldHaveSingleItem();
        task.ClosedAs.ShouldBe(WorkerTaskClosings.Unclaimed);
        (task.ClosedAt - offered.CreatedAt).ShouldNotBeNull().ShouldBeLessThan(StepRouter.ShortOffer, "nobody is waited for who cannot take it");
        (own.Calls - calls).ShouldBe(1);
        (await world.DbAsync(db => db.PipelineStepLogs.AnyAsync(l => l.PipelineStepRunId == compile.Id && l.Content.Contains("runs on this server")))).ShouldBeTrue();
        (await worker.Client.ClaimAsync()).ShouldBeNull("what was taken back is nobody's any more");
    }

    [Fact]
    public async Task A_build_stopped_after_its_step_was_taken_back_stops_the_compile_here()
    {
        using var worker = await ReadyWorkerAsync();
        var compiling = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        own.Before = async ct =>
        {
            compiling.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        };
        var runId = await world.BuildAsync(await LinkAsync());
        var building = Start(runId);
        await OfferedAsync(runId);
        await AwayAsync();
        await compiling.Task.WaitAsync(TimeSpan.FromSeconds(60));
        (await world["owner"].Client.PostAsync($"/api/v1/pipeline-runs/{runId}/cancel", null)).IsSuccessStatusCode.ShouldBeTrue();
        await building;
        var (run, compile) = await ReadAsync(runId);
        (run.Status, compile.Status, compile.Worker, compile.Attempt)
            .ShouldBe((PipelineStatus.Cancelled, PipelineStatus.Cancelled, "therion-local", 1));
        own.Calls.ShouldBe(0, "it was stopped where it stood");
    }

    [Fact]
    public async Task A_step_says_that_it_was_taken_before_the_worker_says_anything_and_that_it_waits_once_it_is_put_back()
    {
        using var worker = await ReadyWorkerAsync();
        own.IsAvailable = false;
        var runId = await world.BuildAsync(await LinkAsync());
        var building = Start(runId);
        var offered = await OfferedAsync(runId);
        await UntilAsync(async () => (await ReadAsync(runId)).Compile.ProgressCode == StepProgressCodes.WorkerWaiting);

        // The worker has it and has said nothing of it yet: no sign of life, no download.
        await worker.ClaimAsync();
        await UntilAsync(async () => (await ReadAsync(runId)).Compile.ProgressCode == StepProgressCodes.WorkerFetching);

        // It never does, so the step is anybody's again.
        await world.DbAsync(db => db.PipelineWorkerTasks.Where(t => t.Id == offered.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.LeaseExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1))));
        await UntilAsync(async () => (await ReadAsync(runId)).Compile.ProgressCode == StepProgressCodes.WorkerWaiting);
        await worker.BuildAsync(await worker.ClaimAsync());
        (await building).ShouldNotBeNull();
        (await ReadAsync(runId)).Run.Status.ShouldBe(PipelineStatus.Succeeded);
    }

    /// <summary>A machine that is started when there is work needs the step to stay on offer while it starts.</summary>
    [Fact]
    public async Task A_step_waits_longer_for_a_worker_that_is_started_on_demand()
    {
        using var worker = await ReadyWorkerAsync();
        await world.DbAsync(db => db.PipelineWorkers.ExecuteUpdateAsync(s => s
            .SetProperty(w => w.OnDemand, true).SetProperty(w => w.LastSeenAt, DateTimeOffset.UtcNow.AddDays(-1))));
        var runId = await world.BuildAsync(await LinkAsync());
        var building = Start(runId);
        var offered = await OfferedAsync(runId);
        await AgedAsync(offered.Id, TimeSpan.FromMinutes(5));
        await Task.Delay(500);
        (await world.TaskAsync(offered.Id)).State.ShouldBe(PipelineWorkerTaskState.Offered);
        await AgedAsync(offered.Id, TimeSpan.FromMinutes(6));
        (await building).ShouldNotBeNull();
        (await ReadAsync(runId)).Compile.Worker.ShouldBe("therion-local");
    }

    /// <summary>
    /// The worker's claim holds the row while the server, which sees no worker any more, takes the
    /// offer back: the claim is there first, and the step is not begun here.
    /// </summary>
    [Fact]
    public async Task A_step_claimed_in_the_moment_it_is_taken_back_is_the_workers_alone()
    {
        using var worker = await ReadyWorkerAsync();
        var runId = await world.BuildAsync(await LinkAsync());
        var building = Start(runId);
        var offered = await OfferedAsync(runId);
        var workerId = await world.DbAsync(db => db.PipelineWorkers.Select(w => w.Id).SingleAsync());
        await world.DbAsync(async db =>
        {
            await using var claim = await db.Database.BeginTransactionAsync();
            (await WorkerTasksSql.LeaseAsync(
                db, offered.Id, workerId, WorkerTokens.MintLease().Hash, TimeSpan.FromMinutes(5), isProtected: false, CancellationToken.None)).ShouldBeTrue();
            await AwayAsync();
            await UntilAsync(() => world.DbAsync(async other =>
                await other.Database.SqlQueryRaw<int>(
                    "SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'").SingleAsync() > 0));
            await claim.CommitAsync();
        });

        await Task.Delay(TimeSpan.FromSeconds(1));
        (await world.TaskAsync(offered.Id)).State.ShouldBe(PipelineWorkerTaskState.Claimed);
        own.Calls.ShouldBe(0);

        // Given back, it is run here as any step a worker gave up.
        (await world.DbAsync(db => WorkerTasksSql.CloseAsync(db, offered.Id, WorkerTaskClosings.Withdrawn, CancellationToken.None))).ShouldBeTrue();
        (await building).ShouldNotBeNull();
        own.Calls.ShouldBe(1);
    }

    [Fact]
    public async Task However_a_claim_and_a_take_back_meet_a_step_is_run_once()
    {
        using var worker = await ReadyWorkerAsync();
        for (var build = 0; build < 6; build++)
        {
            var before = own.Calls;
            var runId = await world.BuildAsync(await LinkAsync());
            var building = Start(runId);
            var offered = await OfferedAsync(runId);
            var claiming = Task.Run(() => worker.Client.ClaimAsync());
            await AgedAsync(offered.Id, TimeSpan.FromHours(1));
            var held = await claiming;
            if (held is not null)
            {
                await worker.BuildAsync(held);
            }

            (await building).ShouldNotBeNull();
            var (_, compile) = await ReadAsync(runId);
            (await AttemptsAsync(compile.Id)).Count.ShouldBe(1);
            (own.Calls - before).ShouldBe(held is null ? 1 : 0);
            (compile.Worker == "therion-local").ShouldBe(held is null);
        }
    }

    /// <summary>
    /// One step worker, two builds that wait for a machine, and a third that needs none. Then the stop
    /// of one that waits, and the machine, back, for the other.
    /// </summary>
    [Fact]
    public async Task Builds_that_wait_for_a_worker_keep_no_step_worker_from_the_builds_behind_them()
    {
        using var worker = await ReadyWorkerAsync();
        own.IsAvailable = false;
        using var steps = StepWorker();
        await steps.StartAsync(CancellationToken.None);
        var first = await world.BuildAsync(await LinkAsync());
        var second = await world.BuildAsync(await LinkAsync());
        var waiting = await OfferedAsync(first);
        await OfferedAsync(second);
        foreach (var run in new[] { first, second })
        {
            await UntilAsync(async () => (await ReadAsync(run)).Compile.ProgressCode == StepProgressCodes.WorkerWaiting);
        }

        await AwayAsync();
        own.IsAvailable = true;
        var third = await world.BuildAsync(await LinkAsync());
        await EndedAsync(third);
        (await ReadAsync(third)).Run.Status.ShouldBe(PipelineStatus.Succeeded);
        (await ReadAsync(third)).Compile.Worker.ShouldBe("therion-local");
        foreach (var run in new[] { first, second })
        {
            var compile = (await ReadAsync(run)).Compile;
            (compile.Status, compile.Attempt, compile.ProgressCode).ShouldBe((PipelineStatus.Running, 1, StepProgressCodes.WorkerWaiting));
        }

        var clock = Stopwatch.StartNew();
        (await world["owner"].Client.PostAsync($"/api/v1/pipeline-runs/{second}/cancel", null)).IsSuccessStatusCode.ShouldBeTrue();
        await EndedAsync(second);
        clock.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(20));
        (await ReadAsync(second)).Run.Status.ShouldBe(PipelineStatus.Cancelled);

        var held = await worker.ClaimAsync();
        held.Id.ShouldBe(waiting.Id);
        await worker.BuildAsync(held);
        await EndedAsync(first);
        (await ReadAsync(first)).Run.Status.ShouldBe(PipelineStatus.Succeeded);
        await steps.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_step_worker_lets_only_so_many_steps_go_at_once()
    {
        using var worker = await ReadyWorkerAsync();
        own.IsAvailable = false;
        // Eight workers share what one process lets go: two each.
        using var steps = StepWorker(workers: 8);
        await steps.StartAsync(CancellationToken.None);
        var runs = new List<Guid>();
        for (var build = 0; build < PipelineStepWorker.MostElsewhere / 8 + 1; build++)
        {
            runs.Add(await world.BuildAsync(await LinkAsync()));
            await OfferedAsync(runs[^1]);
        }

        // The last of them kept its worker, so nothing takes the next build until one has ended.
        var behind = await world.BuildAsync(await LinkAsync());
        await Task.Delay(TimeSpan.FromSeconds(3));
        (await ReadRunAsync(behind)).ShouldBe(PipelineStatus.Queued);
        (await world["owner"].Client.PostAsync($"/api/v1/pipeline-runs/{runs[^1]}/cancel", null)).IsSuccessStatusCode.ShouldBeTrue();
        await OfferedAsync(behind);
        await steps.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_step_that_waits_when_the_application_stops_is_offered_again_when_it_is_back()
    {
        using var worker = await ReadyWorkerAsync();
        own.IsAvailable = false;
        var runId = await world.BuildAsync(await LinkAsync());
        PipelineWorkerTask offered;
        using (var steps = StepWorker())
        {
            await steps.StartAsync(CancellationToken.None);
            offered = await OfferedAsync(runId);
            await steps.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
        }

        (await world.TaskAsync(offered.Id)).ClosedAs.ShouldBe(WorkerTaskClosings.Withdrawn, "the application does not end under a step it let go");
        (await AttemptsAsync((await ReadAsync(runId)).Compile.Id)).ShouldHaveSingleItem().Status.ShouldBe(PipelineAttemptStatus.Running);

        await world.DbAsync(db => db.ProcessingJobs.Where(j => j.Kind == ProcessingJobKinds.PipelineStep && j.Status == ProcessingJobStatus.Running)
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.LeaseExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1))));
        await AwayAsync();
        using var next = StepWorker();
        await next.StartAsync(CancellationToken.None);
        await UntilAsync(async () => (await TasksAsync(runId)) is { Count: 2 } tasks && tasks[^1].State == PipelineWorkerTaskState.Offered);
        await worker.BuildAsync(await worker.ClaimAsync());
        await EndedAsync(runId);
        (await ReadAsync(runId)).Run.Status.ShouldBe(PipelineStatus.Succeeded);
        await next.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task An_application_that_stops_waits_until_the_offer_of_its_step_is_taken_back()
    {
        using var worker = await ReadyWorkerAsync();
        own.IsAvailable = false;
        var runId = await world.BuildAsync(await LinkAsync());
        using var steps = StepWorker();
        await steps.StartAsync(CancellationToken.None);
        var offered = await OfferedAsync(runId);

        // Something holds the task's row, so that taking the offer back cannot end yet.
        Task stopping = Task.CompletedTask;
        await world.DbAsync(async db =>
        {
            await using var held = await db.Database.BeginTransactionAsync();
            await db.PipelineWorkerTasks.Where(t => t.Id == offered.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.LogBytes, t => t.LogBytes));
            stopping = steps.StopAsync(CancellationToken.None);
            await Task.WhenAny(stopping, Task.Delay(TimeSpan.FromSeconds(1)));
            stopping.IsCompleted.ShouldBeFalse("the application ended under an offer it was still taking back");
            await held.RollbackAsync();
            return true;
        });

        await stopping.WaitAsync(TimeSpan.FromSeconds(30));
        (await world.TaskAsync(offered.Id)).ClosedAs.ShouldBe(WorkerTaskClosings.Withdrawn);
    }

    // ---- what the tests share ----------------------------------------------------------------

    private PipelineStepWorker StepWorker(int workers = 1)
    {
        var services = world.Factory.Services;
        var configuration = new ConfigurationBuilder()
            .AddConfiguration(services.GetRequiredService<IConfiguration>())
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Jobs:PollSeconds"] = "1", ["Jobs:SweepSeconds"] = "1" })
            .Build();
        return new PipelineStepWorker(
            services.GetRequiredService<IServiceScopeFactory>(),
            configuration,
            Options.Create(new PipelineOptions { Enabled = true, StepWorkers = workers }),
            NullLogger<PipelineStepWorker>.Instance);
    }

    private async Task<TestBuildWorker> ReadyWorkerAsync()
    {
        var issued = await world.IssueAsync();
        var worker = new TestBuildWorker(world, issued.Token);
        (await world.HelloAsync(issued.Token, worker.Client.Announcement)).StatusCode.ShouldBe(HttpStatusCode.OK);
        return worker;
    }

    private async Task<Guid> LinkAsync() =>
        (await world.LinkAsync(await world.CreateCaveAsync(), world.Repository().Url)).GetProperty("id").GetGuid();

    private Task<Guid?> Start(Guid runId) => Task.Run(() => world.RunBuildAsync(runId)).WaitAsync(TimeSpan.FromMinutes(2));

    /// <summary>No worker has called for a day.</summary>
    private Task AwayAsync() => world.DbAsync(db => db.PipelineWorkers
        .ExecuteUpdateAsync(s => s.SetProperty(w => w.LastSeenAt, DateTimeOffset.UtcNow.AddDays(-1))));

    /// <summary>Lets time pass for a task on offer.</summary>
    private Task AgedAsync(Guid taskId, TimeSpan by) => world.DbAsync(db => db.PipelineWorkerTasks.Where(t => t.Id == taskId)
        .ExecuteUpdateAsync(s => s.SetProperty(t => t.CreatedAt, t => t.CreatedAt - by)));

    private async Task<PipelineWorkerTask> OfferedAsync(Guid runId)
    {
        PipelineWorkerTask? offered = null;
        await UntilAsync(async () =>
        {
            offered = (await TasksAsync(runId)).SingleOrDefault(t => t.State == PipelineWorkerTaskState.Offered);
            return offered is not null;
        });
        return offered!;
    }

    private Task EndedAsync(Guid runId) => UntilAsync(async () =>
        await ReadRunAsync(runId) is PipelineStatus.Succeeded or PipelineStatus.Failed or PipelineStatus.Cancelled);

    private static async Task UntilAsync(Func<Task<bool>> happened)
    {
        var deadline = Stopwatch.StartNew();
        while (!await happened())
        {
            deadline.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(60));
            await Task.Delay(50);
        }
    }

    private Task<List<PipelineWorkerTask>> TasksAsync(Guid runId) => world.DbAsync(db => db.PipelineWorkerTasks.AsNoTracking()
        .Where(t => t.RunId == runId).OrderBy(t => t.Id).ToListAsync());

    private Task<List<PipelineStepAttempt>> AttemptsAsync(Guid stepRunId) => world.DbAsync(db => db.PipelineStepAttempts.AsNoTracking()
        .Where(a => a.PipelineStepRunId == stepRunId).OrderBy(a => a.Attempt).ToListAsync());

    private Task<PipelineStatus> ReadRunAsync(Guid runId) =>
        world.DbAsync(db => db.PipelineRuns.Where(r => r.Id == runId).Select(r => r.Status).SingleAsync());

    private async Task<(PipelineRun Run, PipelineStepRun Compile)> ReadAsync(Guid runId) => await world.DbAsync(async db => (
        await db.PipelineRuns.AsNoTracking().SingleAsync(r => r.Id == runId),
        await db.PipelineStepRuns.AsNoTracking().SingleAsync(s => s.PipelineRunId == runId && s.StepType == PipelineSteps.TherionCompile)));
}
