// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Runners;
using SilexGis.Infrastructure.Surveys;
using SilexGis.TherionService.Worker;

namespace SilexGis.Api.Tests;

/// <summary>
/// What a build worker says of itself, held against what a server does with it: a worker of the
/// server's own settings must be offered the compiles that server plans.
/// </summary>
public sealed class WorkerAnnouncerTests
{
    [Theory]
    [InlineData(600)]
    [InlineData(10)]
    [InlineData(7200)]
    [InlineData(1)]
    public void A_worker_of_the_servers_own_settings_is_offered_the_compiles_it_plans(int timeoutSeconds)
    {
        // Both sides from their own code: the plan as the application makes it, the announcement as the
        // worker does. If either came to reckon a compile's time in another way, no worker would ever
        // be offered one again, and nothing else would say so.
        var settings = new SurveyCompilerOptions { TimeoutSeconds = timeoutSeconds };
        var compile = Planned(settings);

        WorkerOffer.Refusal(Vouched, Announcer(settings).Announce(once: false), Facts(compile)).ShouldBe(WorkerRefusal.None);
    }

    [Fact]
    public void A_worker_with_less_time_than_the_server_is_not_offered_what_it_would_cut_short()
    {
        var compile = Planned(new SurveyCompilerOptions { TimeoutSeconds = 600 });

        WorkerOffer.Refusal(Vouched, Announcer(new SurveyCompilerOptions { TimeoutSeconds = 599 }).Announce(once: false), Facts(compile))
            .ShouldBe(WorkerRefusal.LimitsTooSmall);
    }

    [Fact]
    public void It_announces_the_live_types_its_runner_runs_and_what_the_runner_says()
    {
        var said = Announcer(new SurveyCompilerOptions()).Announce(once: true);

        said.Steps.ShouldHaveSingleItem().Type.ShouldBe(PipelineSteps.TherionCompile);
        said.Steps[0].ToolVersion.ShouldBe(FakeSurveyCompiler.FakeVersion);
        said.Steps[0].TimeoutSeconds.ShouldBe(1080);
        said.Capabilities.ShouldBe(["therion"]);
        said.Runner.MaxInputBytes.ShouldBe(new PipelineOptions().MaxRepositoryBytes);
        said.Runner.MaxOutputBytes.ShouldBe(new SurveyCompilerOptions().MaxOutputBytes);
        said.Once.ShouldBeTrue();
        SilexGis.Infrastructure.Pipelines.Engine.PipelineSchemaValidation
            .Validate(WorkerSchemas.Hello, JsonSerializer.Deserialize<JsonElement>(WorkerProtocol.ToJson(said))).ShouldBeEmpty();
    }

    [Fact]
    public void Without_a_compiler_it_announces_no_step_and_promises_nothing()
    {
        var said = Announcer(new SurveyCompilerOptions(), new NoSurveyCompiler()).Announce(once: false);

        said.Steps.ShouldBeEmpty();
        said.Runner.Confined.ShouldBeFalse();
        said.Runner.NetworkIsolation.ShouldBeFalse();
    }

    [Fact]
    public void A_compiler_that_does_not_confine_is_announced_as_one_that_does_not()
    {
        var settings = new SurveyCompilerOptions();

        WorkerOffer.Refusal(Vouched, Announcer(settings, new FakeSurveyCompiler { Confined = false }).Announce(once: false), Facts(Planned(settings)))
            .ShouldBe(WorkerRefusal.SandboxUnmet);
    }

    [Fact]
    public void A_retired_version_or_another_capabilitys_step_is_not_one_it_runs()
    {
        var announcer = Announcer(new SurveyCompilerOptions());

        announcer.TypeOf("therion", PipelineSteps.TherionCompile).ShouldNotBeNull();
        announcer.TypeOf("therion", "therion.compile@3").ShouldBeNull();
        announcer.TypeOf("therion", PipelineSteps.GitFetch).ShouldBeNull();
        announcer.TypeOf("render", PipelineSteps.TherionCompile).ShouldBeNull();
    }

    private static readonly WorkerFacts Vouched = new(true, ["therion"], SandboxAttested: true, HasOperator: true);

    private static WorkerAnnouncer Announcer(SurveyCompilerOptions settings, ISurveyCompiler? compiler = null)
    {
        compiler ??= new FakeSurveyCompiler();
        var options = Options.Create(settings);
        var runner = new TherionCompileStepRunner(
            compiler, new CompileTurns(options, compiler), Options.Create(new PipelineOptions()), options, TimeProvider.System,
            NullLogger<TherionCompileStepRunner>.Instance);
        return new WorkerAnnouncer([runner], ["therion"], "silexgis-worker 0.1.0", _ => WorkerAnnouncer.CompileTimeLimit(settings));
    }

    private static WorkerTaskFacts Facts(RunPlanStep compile) => new(
        Guid.NewGuid(), "therion", compile.Type, compile.Sandbox, DisclosesLocation: true, compile.Resources!.TimeoutSeconds, 1024, 1024);

    private static RunPlanStep Planned(SurveyCompilerOptions settings)
    {
        var target = new PlannerTarget("main", "cave/thconfig", null, null, null);
        var input = new PlannerInput(
            Guid.NewGuid(), Guid.NewGuid(), "refs/heads/main", "0123456789abcdef0123456789abcdef01234567", null,
            JsonSerializer.SerializeToElement(new Dictionary<string, string?> { ["ref"] = "refs/heads/main", ["commit"] = null }),
            [target],
            new PipelineFileDefinition(1, "therion-project", PipelineDefinition.DefaultTemplate, [new PipelineTarget("main", "cave/thconfig", null, null)]).Hash(),
            PipelineDefinitionSource.Project, PipelineDefinition.DefaultTemplate, 500, ["lox"], [],
            // As the application's reader gives it: the compiler's own limit, held to its bounds.
            new CompilerState(Available: true, Confined: true, (int)settings.Timeout.TotalSeconds), null, null);
        return PipelinePlanner.Plan(input).Plan.ShouldNotBeNull().Steps.Single(s => s.Type == PipelineSteps.TherionCompile);
    }
}
