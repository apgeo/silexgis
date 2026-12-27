// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Auth;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Runners;
using SilexGis.TherionService.Worker;

namespace SilexGis.Api.Tests;

/// <summary>
/// The executor conformance suite with its steps on another machine: the production engine offers
/// every step of the test's worker placement to a build worker, and the worker program's own loop
/// takes it over the real routes, runs it and brings it back. What a step leaves is a file here.
/// </summary>
public sealed class RemoteWorkerConformanceTests(PostgresFixture postgres)
    : RemoteWorkerConformance(postgres, resultAsObject: false), IClassFixture<PostgresFixture>;

/// <summary>What the two runs of the suite over a build worker share; they differ in how the worker's runner hands a result back.</summary>
/// <remarks>
/// <para>
/// The fetch, which runs in the application, stays with the suite's runner there. The same runner
/// is the worker's for everything else, so a script runs on the worker's side of the routes and in
/// the worker's own folder.
/// </para>
/// <para>
/// Every case runs as the suite writes it. That of a link among the inputs too: the link is planted
/// on the server, and it is the server's own look at the attempt's folder, before the step is given
/// to any runner, that refuses it.
/// </para>
/// </remarks>
public abstract class RemoteWorkerConformance(PostgresFixture postgres, bool resultAsObject) : ExecutorConformance
{
    /// <summary>
    /// A stopped step on a worker ends as soon as the worker has been told: the server neither waits
    /// for the machine nor runs out of the grace, and has the ending of a step that was stopped.
    /// </summary>
    protected override int ExitCodeOfAStepThatIgnoresItsCancel => StepExitCodes.Ok;

    /// <summary>A worker's code is kept only when it is one a compile ends with, which none of the suite's is.</summary>
    protected override string CodeOfAnAttemptHandedBack(string given) => PipelineFailureSentences.WorkerRefused;

    protected override IConformanceExecutor Create(ConformanceSetup setup) => new Adapter(setup, postgres, resultAsObject);

    private sealed class Adapter(ConformanceSetup setup, PostgresFixture postgres, bool resultAsObject) : IConformanceExecutor
    {
        private const string Machine = "invented conformance box";

        private readonly CancellationTokenSource stop = new();
        private readonly WorkerLog log = new();
        private readonly string work = WorkerStage.NewWork();
        private QueuePipeline? pipeline;
        private AskingHandler? asking;
        private WorkerClient? client;
        private WorkerTaskFolder? folder;
        private Task<int>? working;
        private string stepWorker = "";

        public async Task<Guid> StartAsync(string commit)
        {
            if (pipeline is null)
            {
                await SetUpAsync();
            }

            return await pipeline!.StartAsync(commit);
        }

        public Task<Guid> RetryAsync(Guid runId, string fromStep) => pipeline!.RetryAsync(runId, fromStep);

        /// <summary>
        /// The engine is done when it has closed the last step, and waits for no machine; the test
        /// does, so that what a script did on being stopped is there to be looked at.
        /// </summary>
        public async Task DrainAsync()
        {
            await pipeline!.DrainAsync();
            await AsksAgainAsync();
        }

        public Task<bool> CancelAsync(Guid runId) => pipeline!.CancelAsync(runId);

        public Task ClaimAgainAsync(Guid stepRunId) => pipeline!.ClaimAgainAsync(stepRunId);

        public async Task<ConformanceRun> ReadAsync(Guid runId)
        {
            // The suite would pass as well with every step run in the application.
            await using var scope = pipeline!.Services.CreateAsyncScope();
            var ran = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().PipelineStepRuns
                .Where(s => s.PipelineRunId == runId && s.Placement == ConformanceSteps.Placement && s.Status == PipelineStatus.Succeeded && !s.Reused)
                .Select(s => s.Worker)
                .ToList();
            ran.ShouldAllBe(w => w == stepWorker);
            return await pipeline.ReadAsync(runId);
        }

        public Task<IReadOnlyList<ConformanceLogChunk>> ReadLogAsync(Guid stepRunId, long offset, int limit) =>
            pipeline!.ReadLogAsync(stepRunId, offset, limit);

        public async ValueTask DisposeAsync()
        {
            await stop.CancelAsync();
            if (working is not null)
            {
                (await working.WaitAsync(WorkerBeats.Guard)).ShouldBe(WorkerExitCodes.Ok);
            }

            client?.Dispose();
            folder?.Dispose();
            if (pipeline is not null)
            {
                await pipeline.DisposeAsync();
            }

            stop.Dispose();
            Directory.Delete(work, recursive: true);
        }

        private async Task SetUpAsync()
        {
            pipeline = await QueuePipeline.CreateAsync(
                postgres,
                setup,
                new Dictionary<string, string?>
                {
                    ["Pipeline:Workers:Enabled"] = "true",
                    ["Pipeline:Workers:Prefer"] = "workers",
                    // The loop asks again by itself, faster than a held claim looks.
                    ["Pipeline:Workers:ClaimHoldSeconds"] = "0",
                },
                services =>
                {
                    services.RemoveAll<IStepRunner>();
                    services.AddSingleton<IStepRunner>(new InTheApplication(setup.Runner));
                    services.Replace(ServiceDescriptor.Singleton(sp =>
                        ActivatorUtilities.CreateInstance<RemoteWorkerStepRunner>(sp, TimeSpan.FromMilliseconds(20))));
                });

            var (token, hash, prefix) = WorkerTokens.Mint();
            var worker = new PipelineWorker
            {
                Name = Machine,
                TokenPrefix = prefix,
                TokenHash = hash,
                // One the route that issues workers knows nothing of: it is the suite's own.
                Capabilities = [StepPlacements.CapabilityOf(ConformanceSteps.Placement)!],
                OperatorUserId = pipeline.OwnerId,
                SandboxAttested = true,
                TokenSetBy = pipeline.OwnerId,
                CreatedBy = pipeline.OwnerId,
            };
            await using (var scope = pipeline.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
                // The database is the class's: the worker of the case before is still on it.
                await db.PipelineWorkerTasks.ExecuteDeleteAsync();
                await db.PipelineWorkers.ExecuteDeleteAsync();
                db.PipelineWorkers.Add(worker);
                await db.SaveChangesAsync();
            }

            stepWorker = WorkerStepName.Of(Machine, worker.Id);
            // An application's first request builds all its routes. That is a second alone and minutes
            // beside other tests that build theirs, which a worker takes for a server that does not
            // answer. No case is about a slow server, so none of them may depend on how slow it is.
            using (var first = new HttpClient(pipeline.Factory.Server.CreateHandler()) { Timeout = WorkerBeats.Guard })
            {
                (await first.GetAsync(new Uri(pipeline.Factory.Server.BaseAddress, "/health/live"))).EnsureSuccessStatusCode();
            }

            asking = new AskingHandler(pipeline.Factory.Server.CreateHandler());
            client = new WorkerClient(
                pipeline.Factory.Server.BaseAddress, token, asking, WorkerStage.QuickClient with { MessageTimeout = WorkerBeats.Guard },
                log.For<WorkerClient>());
            folder = WorkerTaskFolder.Open(work, TimeSpan.FromHours(1), TimeProvider.System, log.For<WorkerTaskFolder>());
            var loop = new WorkerLoop(
                client,
                new WorkerAnnouncer(
                    [resultAsObject ? new HandsResultsBack(setup.Runner) : setup.Runner], worker.Capabilities, "silexgis-worker 0.1.0", _ => 3600,
                    setup.Catalogue),
                new FakeWorkerCompiler(),
                folder,
                new WorkerLoopSettings
                {
                    HeartbeatEvery = TimeSpan.FromMilliseconds(30),
                    IdlePause = TimeSpan.FromMilliseconds(20),
                    // Waited out twice by the case whose step never stops; every other one stops when asked.
                    StopGrace = TimeSpan.FromSeconds(2),
                },
                log.For<WorkerLoop>());
            working = Task.Run(() => loop.RunAsync(stop.Token), CancellationToken.None);
            // A worker is offered nothing before it has said what it can do.
            await AsksAgainAsync();
        }

        /// <summary>Waits until the loop has nothing in hand: it asks for its next step.</summary>
        private async Task AsksAgainAsync()
        {
            var before = asking!.Claims;
            await WorkerBeats.UntilAsync(
                () => asking.Claims > before || working!.IsCompleted,
                otherwise: () => "The worker's loop did not ask for a step. It said:\n" + string.Join('\n', log.Lines));
            working!.IsCompleted.ShouldBeFalse(string.Join('\n', log.Lines));
        }
    }

    /// <summary>The way to the application, counting how often the loop asks for a step.</summary>
    private sealed class AskingHandler(HttpMessageHandler server) : DelegatingHandler(server)
    {
        private int claims;

        public int Claims => Volatile.Read(ref claims);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/claim", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref claims);
            }

            return base.SendAsync(request, cancellationToken);
        }
    }

    /// <summary>The suite's runner as the application has it: for what no other machine may run.</summary>
    private sealed class InTheApplication(InMemoryStepRunner runner) : IStepRunner
    {
        public string Name => runner.Name;

        public RunnerCapabilities Capabilities => runner.Capabilities;

        public TimeSpan StopAllowance => runner.StopAllowance;

        public bool Serves(string placement) => placement == StepPlacements.Api && runner.Serves(placement);

        public Task<StepExecution> DispatchAsync(StepInvocation step, CancellationToken ct) => runner.DispatchAsync(step, ct);

        public Task CancelAsync(StepExecution execution, CancellationToken ct) => runner.CancelAsync(execution, ct);
    }

    /// <summary>The suite's runner, handing back as an object the result its step wrote, and leaving no file of it.</summary>
    private sealed class HandsResultsBack(InMemoryStepRunner runner) : IStepRunner
    {
        public string Name => runner.Name;

        public RunnerCapabilities Capabilities => runner.Capabilities;

        public TimeSpan StopAllowance => runner.StopAllowance;

        public bool Serves(string placement) => runner.Serves(placement);

        public async Task<StepExecution> DispatchAsync(StepInvocation step, CancellationToken ct)
        {
            var execution = await runner.DispatchAsync(step, ct);
            return new StepExecution(execution.AttemptId, WithResultAsync(step.Folders, execution.Completion), execution.Started);
        }

        public Task CancelAsync(StepExecution execution, CancellationToken ct) => runner.CancelAsync(execution, ct);

        private static async Task<StepLaunchOutcome> WithResultAsync(StepFolderPaths folders, Task<StepLaunchOutcome> completion)
        {
            var outcome = await completion;
            var file = Path.Combine(folders.Output, StepContract.ResultFile);
            if (!File.Exists(file))
            {
                return outcome;
            }

            var result = StepContract.ParseResult(await File.ReadAllTextAsync(file));
            File.Delete(file);
            return outcome with { Result = result };
        }
    }
}
