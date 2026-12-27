// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Runners;
using SilexGis.Infrastructure.Pipelines.Workers;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// The choice of a step's runner while no step may leave this server: for every placement and every
/// kind of compiler, each answer is what the expression written at each of the places that now ask
/// the router gave. Those expressions are kept here, word for word, as what the answers are held to.
/// </summary>
public sealed class StepRouterTests
{
    /// <summary>The compilers an installation can have, by what they say of themselves.</summary>
    private static readonly Dictionary<string, Func<ISurveyCompiler>> Compilers = new(StringComparer.Ordinal)
    {
        ["none"] = () => new NoSurveyCompiler(),
        ["confined"] = () => new SayingCompiler(true, true, "therion 6.3.4", "9f2c61d0a7b34e58"),
        ["confined, of no known environment"] = () => new SayingCompiler(true, true, "therion 6.3.4", null),
        ["confined, of no known version"] = () => new SayingCompiler(true, true, null, "9f2c61d0a7b34e58"),
        ["not confined"] = () => new SayingCompiler(true, false, "therion 6.3.4", null),
        ["not there, though it says confined"] = () => new SayingCompiler(false, true, "therion 6.3.4", null),
        ["a service that has not answered"] = () => new ServiceSurveyCompiler(
            new NoNetwork(), Options.Create(new SurveyCompilerOptions { Url = "http://compiler.invalid" }), NullLogger<ServiceSurveyCompiler>.Instance),
    };

    private static readonly string[] Placements =
        [StepPlacements.Api, StepPlacements.TherionWorker, "worker:blender", "worker:", "nowhere", ""];

    public static TheoryData<string, string> Every()
    {
        var all = new TheoryData<string, string>();
        foreach (var compiler in Compilers.Keys)
        {
            foreach (var placement in Placements)
            {
                all.Add(compiler, placement);
            }
        }

        return all;
    }

    public static TheoryData<string> EveryCompiler() => [.. Compilers.Keys];

    [Theory]
    [MemberData(nameof(Every))]
    public async Task A_step_goes_to_the_first_of_this_servers_runners_that_serves_its_placement(string kind, string placement)
    {
        var (router, runnerList, _) = Installation(kind);

        var route = await router.RouteAsync(new StepRouteQuestion(Step(placement), placement, 1, null), CancellationToken.None);

        var runner = runnerList.FirstOrDefault(r => r.Serves(placement));
        route.Runner.ShouldBeSameAs(runner);
        route.Capabilities.ShouldBe(runner?.Capabilities);
        route.FailureCode.ShouldBe(runner is null ? PipelineFailureSentences.CapabilityMissing : null);
        route.Passing.ShouldBeFalse();
        route.TransferAllowance.ShouldBe(TimeSpan.Zero);
        router.LocalRunner(placement).ShouldBeSameAs(runner);
    }

    [Theory]
    [MemberData(nameof(Every))]
    public async Task A_result_is_looked_up_by_the_tool_of_the_runner_the_step_would_go_to(string kind, string placement)
    {
        var (router, runnerList, _) = Installation(kind);

        var tool = await router.ToolEntryAsync(Step(placement), placement, CancellationToken.None);

        var capabilities = runnerList.FirstOrDefault(r => r.Serves(placement))?.Capabilities;
        tool.ShouldBe(StepReuse.ToolEntry(capabilities?.ToolVersion, capabilities?.ToolEnvironment));
    }

    [Theory]
    [MemberData(nameof(EveryCompiler))]
    public async Task A_build_is_compiled_when_this_servers_compiler_can_and_confined_when_it_says_so(string kind)
    {
        var (router, _, compiler) = Installation(kind);

        foreach (var link in new Guid?[] { null, Guid.NewGuid() })
        {
            var state = await router.CompileStateAsync(link, CancellationToken.None);

            // As a build's plan asked it.
            (state.Available, state.Confined).ShouldBe((compiler.IsAvailable, compiler.IsAvailable && compiler.Confined));

            // As a cave's page asked it, builds being switched on.
            state.Confined.ShouldBe(compiler.IsAvailable && compiler.Confined);
            state.Warning.ShouldBeNull();
        }
    }

    /// <summary>
    /// The answers are not all one answer: a table in which nothing ever served, or nothing was ever
    /// known, would hold the tests above to nothing.
    /// </summary>
    [Fact]
    public async Task The_kinds_of_compiler_differ_in_what_they_answer()
    {
        var compile = await Installation("confined").Router.RouteAsync(
            new StepRouteQuestion(Step(StepPlacements.TherionWorker), StepPlacements.TherionWorker, 1, null), CancellationToken.None);
        compile.Runner.ShouldBeOfType<TherionCompileStepRunner>();
        compile.Capabilities.ShouldNotBeNull().Confined.ShouldBeTrue();
        (await Installation("none").Router.RouteAsync(
            new StepRouteQuestion(Step(StepPlacements.TherionWorker), StepPlacements.TherionWorker, 1, null), CancellationToken.None))
            .Runner.ShouldBeNull();
        (await Installation("none").Router.RouteAsync(
            new StepRouteQuestion(Step(StepPlacements.Api), StepPlacements.Api, 1, null), CancellationToken.None))
            .Runner.ShouldBeOfType<InProcessStepRunner>();

        async Task<string?> Tool(string kind) => await Installation(kind).Router.ToolEntryAsync(
            Step(StepPlacements.TherionWorker), StepPlacements.TherionWorker, CancellationToken.None);
        (await Tool("confined")).ShouldBe("therion 6.3.4 [9f2c61d0a7b34e58]");
        (await Tool("confined, of no known environment")).ShouldBe("therion 6.3.4");
        (await Tool("confined, of no known version")).ShouldBeNull();
        (await Tool("none")).ShouldBeNull();
    }

    /// <summary>Two runners that both serve a placement: the one registered first is the one, as it was.</summary>
    [Fact]
    public async Task Of_two_runners_that_serve_a_placement_the_first_takes_the_step()
    {
        var first = new InMemoryStepRunner(StepPlacements.TherionWorker) { Capabilities = InMemoryStepRunner.Holding("first 1") };
        var second = new InMemoryStepRunner(StepPlacements.Api, StepPlacements.TherionWorker) { Capabilities = InMemoryStepRunner.Holding("second 2") };
        var router = RouterOf([first, second], new NoSurveyCompiler());

        var route = await router.RouteAsync(
            new StepRouteQuestion(Step(StepPlacements.TherionWorker), StepPlacements.TherionWorker, 2, PipelineFailureSentences.WorkerLost),
            CancellationToken.None);

        route.Runner.ShouldBeSameAs(first);
        (await router.ToolEntryAsync(Step(StepPlacements.TherionWorker), StepPlacements.TherionWorker, CancellationToken.None)).ShouldBe("first 1");
        router.LocalRunner(StepPlacements.Api).ShouldBeSameAs(second);
    }

    [Theory]
    // The step's limit, the installation's wait for a turn and its grace for a cancel, and what the
    // two runners' own stops take, all in seconds; a setting below nothing counts as nothing.
    [InlineData(600, 1800, 30, 10, 130)]
    [InlineData(600, 1800, 300, 10, 130)]
    [InlineData(1080, 0, 0, 0, 0)]
    [InlineData(60, -5, -5, -5, 20)]
    public void The_longest_hold_of_a_step_is_what_it_was_while_no_step_leaves_this_server(
        int limit, int queueWait, int cancelGrace, int oneStop, int otherStop)
    {
        var timeLimit = TimeSpan.FromSeconds(limit);
        var settings = new PipelineOptions { CompileQueueWait = TimeSpan.FromSeconds(queueWait), CancelGrace = TimeSpan.FromSeconds(cancelGrace) };
        IReadOnlyList<IStepRunner> runnerList =
        [
            new InMemoryStepRunner(StepPlacements.Api) { StopAllowance = TimeSpan.FromSeconds(oneStop) },
            new InMemoryStepRunner(StepPlacements.TherionWorker) { StopAllowance = TimeSpan.FromSeconds(otherStop) },
        ];
        var router = RouterOf(runnerList, new NoSurveyCompiler());
        router.RemoteHold.ShouldBe((TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero));

        foreach (var runners in new[] { runnerList, [] })
        {
            var hold = PipelineStepJobHandler.LongestHold(
                timeLimit, PipelineStepJobHandler.TimeoutGrace, StepFenceSql.Settle, settings, runners, router.RemoteHold);

            var longestStop = runners.Count == 0 ? TimeSpan.Zero : runners.Max(r => StopAllowanceOf(r));
            hold.ShouldBe(timeLimit + PipelineStepJobHandler.TimeoutGrace + settings.EffectiveCompileQueueWait + StepFenceSql.Settle
                + CancelGraceFor(settings, longestStop) + longestStop);
        }

        static TimeSpan StopAllowanceOf(IStepRunner runner) =>
            runner.StopAllowance < TimeSpan.Zero ? TimeSpan.Zero : runner.StopAllowance;

        static TimeSpan CancelGraceFor(PipelineOptions settings, TimeSpan stopAllowance)
        {
            var grace = settings.CancelGrace < TimeSpan.Zero ? TimeSpan.Zero : settings.CancelGrace;
            return grace > stopAllowance ? grace : stopAllowance;
        }
    }

    /// <summary>
    /// Whoever waits for a step must outwait a holder whose step may be on another machine: one that
    /// waited for a worker may wait for a turn here after it, so both waits count; of the stops only
    /// the longer does; and the transfers come on top.
    /// </summary>
    [Fact]
    public void A_step_that_may_leave_this_server_can_be_held_for_both_waits_the_longer_stop_and_the_transfers()
    {
        var settings = new PipelineOptions { CompileQueueWait = TimeSpan.FromSeconds(1000), CancelGrace = TimeSpan.FromSeconds(30) };
        TimeSpan Hold(int wait, int stop, int transfer) => PipelineStepJobHandler.LongestHold(
            TimeSpan.FromSeconds(600), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(10), settings,
            [new InMemoryStepRunner(StepPlacements.Api) { StopAllowance = TimeSpan.FromSeconds(50) }],
            (TimeSpan.FromSeconds(wait), TimeSpan.FromSeconds(stop), TimeSpan.FromSeconds(transfer)));

        var here = Hold(0, 0, 0);
        here.ShouldBe(TimeSpan.FromSeconds(600 + 30 + 10 + 1000 + 50 + 50));
        Hold(0, 8, 0).ShouldBe(here, "the stop is no longer than what a step here can take");
        Hold(900, 8, 0).ShouldBe(here + TimeSpan.FromSeconds(900));
        Hold(0, 70, 0).ShouldBe(here + TimeSpan.FromSeconds(40), "the stop counts twice: before the engine gives up on it, and after");
        Hold(0, 0, 300).ShouldBe(here + TimeSpan.FromSeconds(300));
    }

    [Fact]
    public void What_a_step_is_to_whoever_may_be_sent_it_comes_from_its_type_and_its_plan()
    {
        var runId = Guid.NewGuid();
        var compile = PipelineSteps.Find(PipelineSteps.TherionCompile)!;

        StepRouter.FactsOf(compile, runId, compile.Placement, planned: null, 1080, 2048, 4096)
            .ShouldBe(new WorkerTaskFacts(runId, "therion", PipelineSteps.TherionCompile, compile.Sandbox, true, 1080, 2048, 4096));

        var planned = new StepSandbox(StepSandbox.NoNetwork, StepSandbox.ReadOnlyInputs, StepSandbox.PerJob);
        StepRouter.FactsOf(compile, runId, compile.Placement, planned, 60).Sandbox.ShouldBe(planned);

        var fetch = PipelineSteps.Find(PipelineSteps.GitFetch)!;
        var here = StepRouter.FactsOf(fetch, runId, fetch.Placement, null, 60);
        here.Capability.ShouldBeEmpty("a step of the application asks nothing of a worker");
        WorkerOffer.KnownCapabilities.ShouldNotContain(here.Capability);
    }

    private static WorkerTaskFacts Step(string placement) =>
        StepRouter.FactsOf(PipelineSteps.Find(PipelineSteps.TherionCompile)!, Guid.NewGuid(), placement, null, 600);

    /// <summary>The application's own two runners in the order it registers them, over a compiler of the kind.</summary>
    private static (StepRouter Router, IReadOnlyList<IStepRunner> Runners, ISurveyCompiler Compiler) Installation(string kind)
    {
        var compiler = Compilers[kind]();
        IReadOnlyList<IStepRunner> runners =
        [
            new InProcessStepRunner(
                new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), NullLogger<InProcessStepRunner>.Instance),
            new TherionCompileStepRunner(
                compiler,
                new CompileTurns(Options.Create(new SurveyCompilerOptions()), compiler),
                Options.Create(new PipelineOptions()),
                Options.Create(new SurveyCompilerOptions()),
                TimeProvider.System,
                NullLogger<TherionCompileStepRunner>.Instance),
        ];
        return (RouterOf(runners, compiler), runners, compiler);
    }

    /// <summary>The router of an installation that has not switched build workers on: it needs nothing else to answer.</summary>
    private static StepRouter RouterOf(IReadOnlyList<IStepRunner> runners, ISurveyCompiler compiler)
    {
        var scopes = new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        var workers = Options.Create(new PipelineWorkerOptions());
        var remote = new RemoteWorkerStepRunner(
            scopes, new WorkerStepSinks(), new PipelineStepCatalogue(), workers, TimeProvider.System, NullLogger<RemoteWorkerStepRunner>.Instance);
        return new StepRouter(runners, compiler, remote, scopes, workers, Options.Create(new SurveyCompilerOptions()));
    }

    /// <summary>A compiler that only speaks of itself.</summary>
    private sealed class SayingCompiler(bool available, bool confined, string? version, string? environment) : ISurveyCompiler
    {
        public bool IsAvailable => available;

        public bool Confined => confined;

        public string? Version => version;

        public string? Environment => environment;

        public Task<SurveyCompileResult> CompileAsync(
            SurveyCompileRequest request, IProgress<SurveyCompileProgress> progress, CancellationToken ct) =>
            throw new NotSupportedException("Nothing is compiled here.");
    }

    private sealed class NoNetwork : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new Refusing());

        private sealed class Refusing : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                throw new HttpRequestException("No service answers in this test.");
        }
    }
}
