// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Shouldly;
using SilexGis.Domain.Pipelines;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>The run plan's two formats, and every rule a plan of the second must keep to be run.</summary>
public class RunPlanTests
{
    private static IReadOnlyList<string> Problems(RunPlan plan) => RunPlan.Problems(plan, PlanFixtures.Find);

    [Fact]
    public void A_second_format_plan_round_trips_and_is_executable()
    {
        var plan = PlanFixtures.Diamond() with { Warnings = [new PlanWarning("pipeline.compiler_unavailable", "No compiler.")] };

        var read = RunPlan.Parse(plan.ToJson()).ShouldNotBeNull();

        read.IsExecutable.ShouldBeTrue();
        read.ToJson().ShouldBe(plan.ToJson());
        read.Steps.Select(s => s.Id).ShouldBe(["fetch", "a", "b", "c"]);
        read.Steps[3].Inputs!.Select(i => (i.Name, i.Step, i.Output)).ShouldBe([("left", "a", "out"), ("right", "b", "out")]);
        Problems(read).ShouldBeEmpty();
        plan.ToJson().ShouldNotContain("isExecutable");
    }

    [Fact]
    public void A_stored_first_format_plan_is_read_with_its_steps_and_is_not_executable()
    {
        // What the first repository builds stored, kept as written.
        const string stored = """
            {"schema":"silexgis/run-plan@1","run":{"project":"0193c3a1-0000-7000-8000-000000000001","ref":"refs/heads/main","commit":"0123456789abcdef0123456789abcdef01234567","definitionHash":"dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd"},"steps":[{"id":"fetch","type":"git.fetch@1","dependsOn":[],"placement":"api","parameters":{"gitRef":"refs/heads/main","commit":"0123456789abcdef0123456789abcdef01234567"}},{"id":"compile","type":"therion.compile@1","dependsOn":["fetch"],"placement":"worker:therion","parameters":{"thconfig":"thconfig","outputs":["lox"],"scale":500},"sandbox":{"network":"none","inputs":"read-only"}},{"id":"ingest","type":"ingest.upload@1","dependsOn":["compile"],"placement":"api","parameters":{"into":"survey-upload"}}]}
            """;

        var plan = RunPlan.Parse(stored).ShouldNotBeNull();

        plan.Schema.ShouldBe(RunPlan.SchemaV1);
        plan.IsExecutable.ShouldBeFalse();
        plan.Steps.Select(s => s.Type).ShouldBe(["git.fetch@1", "therion.compile@1", "ingest.upload@1"]);
        plan.Steps.Select(s => PipelineSteps.Find(s.Type)!.DisplayName).ShouldAllBe(name => name.Length > 0);
        Problems(plan).ShouldHaveSingleItem().ShouldContain("only silexgis/run-plan@2 is executed");
    }

    [Theory]
    [InlineData("""{"schema":"silexgis/run-plan@3","run":{"project":"0193c3a1-0000-7000-8000-000000000001","ref":"r","commit":"c","definitionHash":"d"},"steps":[]}""")]
    [InlineData("""{"run":{"project":"0193c3a1-0000-7000-8000-000000000001","ref":"r","commit":"c","definitionHash":"d"},"steps":[]}""")]
    [InlineData("""{"schema":"silexgis/run-plan@2"}""")]
    [InlineData("not json")]
    public void Anything_that_is_not_a_plan_of_either_format_is_not_read(string json) =>
        RunPlan.Parse(json).ShouldBeNull();

    [Fact]
    public void A_stored_plan_with_a_step_missing_its_parameters_or_a_step_that_is_null_is_not_read()
    {
        // Each is valid JSON of the plan's shape; a step without parameters cannot be cloned and
        // would otherwise throw out of every reader of the run.
        var plan = PlanFixtures.Diamond().ToJson();
        using var document = JsonDocument.Parse(plan);
        var steps = document.RootElement.GetProperty("steps");
        steps[1].TryGetProperty("parameters", out _).ShouldBeTrue();

        var withoutParameters = System.Text.Json.Nodes.JsonNode.Parse(plan)!;
        withoutParameters["steps"]![1]!.AsObject().Remove("parameters");
        RunPlan.Parse(withoutParameters.ToJsonString()).ShouldBeNull();

        var withNull = System.Text.Json.Nodes.JsonNode.Parse(plan)!;
        withNull["steps"]![1] = null;
        RunPlan.Parse(withNull.ToJsonString()).ShouldBeNull();

        RunPlan.Parse(plan).ShouldNotBeNull();
    }

    [Fact]
    public void A_cycle_is_refused()
    {
        var plan = PlanFixtures.Diamond();
        var cyclic = plan with { Steps = [.. plan.Steps.Select(s => s.Id == "a" ? s with { DependsOn = ["fetch", "c"] } : s)] };
        Problems(cyclic).ShouldContain(p => p.Contains("circle"));
    }

    [Fact]
    public void A_dependency_on_a_step_the_plan_does_not_have_is_refused()
    {
        var plan = Change("c", s => s with { DependsOn = ["a", "b", "z"] });
        Problems(plan).ShouldContain(p => p.Contains("waits for 'z'"));
    }

    [Fact]
    public void Two_steps_with_one_id_are_refused()
    {
        var plan = PlanFixtures.Diamond();
        Problems(plan with { Steps = [.. plan.Steps, plan.Steps[1]] }).ShouldContain(p => p.Contains("more than one step"));
    }

    [Fact]
    public void A_step_id_outside_the_pattern_is_refused() =>
        Problems(Change("a", s => s with { Id = "A b" })).ShouldContain(p => p.Contains("not of the form"));

    [Theory]
    [InlineData("test.unknown@1", "does not have")]
    [InlineData("therion.compile@1", "retired")]
    public void An_unknown_or_retired_type_is_refused(string type, string expected) =>
        Problems(Change("a", s => s with { Type = type })).ShouldContain(p => p.Contains(expected));

    [Fact]
    public void A_step_placed_elsewhere_than_its_type_runs_is_refused() =>
        Problems(Change("a", s => s with { Placement = "api" })).ShouldContain(p => p.Contains("placed on 'api'"));

    [Fact]
    public void A_step_whose_cancellability_or_resource_class_differs_from_its_type_is_refused()
    {
        Problems(Change("a", s => s with { Cancellable = false })).ShouldContain(p => p.Contains("stopped midway"));
        Problems(Change("a", s => s with { Resources = new StepResources("large", 60) })).ShouldContain(p => p.Contains("resource class"));
    }

    [Fact]
    public void A_parameters_hash_that_is_not_the_hash_of_the_parameters_is_refused() =>
        Problems(Change("a", s => s with { Parameters = JsonSerializer.SerializeToElement(new { step = "other" }) }))
            .ShouldContain(p => p.Contains("parameters hash"));

    [Fact]
    public void An_input_from_a_step_not_waited_for_is_refused() =>
        Problems(Change("c", s => s with { DependsOn = ["a"] })).ShouldContain(p => p.Contains("does not wait for"));

    [Fact]
    public void An_input_naming_an_output_the_step_does_not_write_or_a_port_the_type_does_not_have_is_refused()
    {
        Problems(Change("c", s => s with { Inputs = [new("left", "a", "nothing"), new("right", "b", "out")] }))
            .ShouldContain(p => p.Contains("writes no such output"));
        Problems(Change("c", s => s with { Inputs = [new("left", "a", "out"), new("right", "b", "out"), new("extra", "a", "out")] }))
            .ShouldContain(p => p.Contains("a port its type does not have"));
    }

    [Fact]
    public void An_input_of_another_kind_is_refused() =>
        Problems(Change("a", s => s with { DependsOn = ["fetch"], Inputs = [new("source", "fetch", "definition")] }))
            .ShouldContain(p => p.Contains("different kinds"));

    [Fact]
    public void A_required_port_that_nothing_feeds_is_refused() =>
        Problems(Change("c", s => s with { Inputs = [new("left", "a", "out")] })).ShouldContain(p => p.Contains("given nothing on 'right'"));

    [Fact]
    public void A_sandbox_is_carried_exactly_when_the_type_has_one_and_never_looser()
    {
        var sandboxed = PlanFixtures.Plan(
            PlanFixtures.Step("fetch", PlanFixtures.Fetch, [], [], new Dictionary<string, object?> { ["ref"] = "r" }),
            PlanFixtures.Step("s", PlanFixtures.Sandboxed, ["fetch"], [new("source", "fetch", "source")]));
        Problems(sandboxed).ShouldBeEmpty();

        Problems(Change(sandboxed, "s", s => s with { Sandbox = null })).ShouldContain(p => p.Contains("carries no sandbox"));
        Problems(Change(sandboxed, "s", s => s with { Sandbox = new StepSandbox("egress", "read-only", "confined") }))
            .ShouldContain(p => p.Contains("looser"));
        Problems(Change(sandboxed, "s", s => s with { Sandbox = new StepSandbox("none", "read-only") }))
            .ShouldContain(p => p.Contains("looser"));
        Problems(Change(sandboxed, "s", s => s with { Sandbox = new StepSandbox("none", "read-only", "per-job") })).ShouldBeEmpty();
        Problems(Change("a", s => s with { Sandbox = new StepSandbox("none", "read-only") })).ShouldContain(p => p.Contains("carries a sandbox"));
    }

    [Fact]
    public void A_plan_of_more_than_sixty_four_steps_is_refused()
    {
        var steps = Enumerable.Range(0, RunPlan.MaxSteps + 1)
            .Select(i => PlanFixtures.Step($"s{i}", PlanFixtures.Fetch, [], [], new Dictionary<string, object?> { ["ref"] = "r" }))
            .ToArray();
        Problems(PlanFixtures.Plan(steps)).ShouldHaveSingleItem().ShouldContain("from 1 to 64");
        Problems(PlanFixtures.Plan(steps[..RunPlan.MaxSteps])).ShouldBeEmpty();
    }

    private static RunPlan Change(string id, Func<RunPlanStep, RunPlanStep> change) => Change(PlanFixtures.Diamond(), id, change);

    private static RunPlan Change(RunPlan plan, string id, Func<RunPlanStep, RunPlanStep> change) =>
        plan with { Steps = [.. plan.Steps.Select(s => s.Id == id ? change(s) : s)] };
}
