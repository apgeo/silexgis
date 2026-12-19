// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Shouldly;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>A resolved definition made into a plan: what the file asked for, with the installation's values where it asked for nothing.</summary>
public class PipelinePlannerTests
{
    private static readonly CompilerState Compiler = new(Available: true, Confined: true, TimeoutSeconds: 600);

    private static PlannerInput Input(
        PipelineTarget target, IReadOnlyList<string>? always = null, string? template = null, CompilerState? compiler = null, bool everyCommit = false)
    {
        var definition = new PipelineFileDefinition(1, "therion-project", template, [target]);
        return new PlannerInput(
            Guid.Parse("018f0000-0000-7000-8000-000000000001"),
            Guid.Parse("018f0000-0000-7000-8000-000000000002"),
            "refs/heads/main",
            "0123456789abcdef0123456789abcdef01234567",
            null,
            JsonSerializer.SerializeToElement(new Dictionary<string, string?> { ["ref"] = "refs/heads/main", ["commit"] = null }),
            target.ToPlannerTarget(),
            definition.Hash(),
            PipelineDefinitionSource.Repository,
            template,
            500,
            ["lox", "plan-pdf"],
            always ?? [],
            compiler ?? Compiler,
            null,
            null,
            everyCommit);
    }

    private static JsonElement Parameters(RunPlan plan, string step) => plan.Steps.Single(s => s.Id == step).Parameters;

    [Fact]
    public void A_files_target_is_compiled_with_its_path_scale_and_outputs_under_their_ids()
    {
        var target = new PipelineTarget("survey", "cave/main.thconfig", 250, [new PipelineOutput("model", "lox"), new PipelineOutput("plan", "plan-pdf"), new PipelineOutput("3d", "3d")]);

        var plan = PipelinePlanner.Plan(Input(target)).Plan.ShouldNotBeNull();

        plan.Steps.Select(s => s.Id).ShouldBe(["fetch", "inputs.survey", "compile.survey", "ingest"]);
        plan.Run.DefinitionSource.ShouldBe("repository");
        plan.Run.Template.ShouldBeNull();
        var compile = Parameters(plan, "compile.survey");
        compile.GetProperty("target").GetString().ShouldBe("survey");
        compile.GetProperty("thconfig").GetString().ShouldBe("cave/main.thconfig");
        compile.GetProperty("scale").GetInt32().ShouldBe(250);
        compile.GetProperty("scaleGiven").GetBoolean().ShouldBeTrue();

        // Catalogue order, whatever the file's order.
        compile.GetProperty("exports").EnumerateArray().Select(e => e.GetString()).ShouldBe(["lox", "3d", "plan-pdf"]);
        var ids = compile.GetProperty("outputIds");
        ids.GetProperty("lox").GetString().ShouldBe("model");
        ids.GetProperty("plan-pdf").GetString().ShouldBe("plan");
        ids.GetProperty("3d").GetString().ShouldBe("3d");
        Parameters(plan, "ingest").GetProperty("outputIds").GetRawText().ShouldBe(ids.GetRawText());
        RunPlan.Problems(plan, PipelineSteps.Find).ShouldBeEmpty();
    }

    [Fact]
    public void A_target_naming_no_scale_or_outputs_takes_the_installations()
    {
        var plan = PipelinePlanner.Plan(Input(new PipelineTarget("main", "thconfig", null, null))).Plan.ShouldNotBeNull();

        var compile = Parameters(plan, "compile.main");
        compile.GetProperty("scale").GetInt32().ShouldBe(500);

        // The installation's scale stands in only where the project's own configuration has none.
        compile.GetProperty("scaleGiven").GetBoolean().ShouldBeFalse();
        compile.GetProperty("exports").EnumerateArray().Select(e => e.GetString()).ShouldBe(["lox", "plan-pdf"]);
    }

    [Fact]
    public void The_installations_always_outputs_are_added_under_their_own_names()
    {
        var target = new PipelineTarget("main", "thconfig", null, [new PipelineOutput("model", "lox")]);

        var plan = PipelinePlanner.Plan(Input(target, always: ["shp"])).Plan.ShouldNotBeNull();

        var compile = Parameters(plan, "compile.main");
        compile.GetProperty("exports").EnumerateArray().Select(e => e.GetString()).ShouldBe(["lox", "shp"]);
        compile.GetProperty("outputIds").GetProperty("shp").GetString().ShouldBe("shp");
        compile.GetProperty("outputIds").GetProperty("lox").GetString().ShouldBe("model");
    }

    [Fact]
    public void The_compile_is_given_the_compilers_time_and_the_allowance_beyond_it()
    {
        var plan = PipelinePlanner.Plan(Input(new PipelineTarget("main", "thconfig", null, null))).Plan.ShouldNotBeNull();

        plan.Steps.Single(s => s.Id == "compile.main").Resources!.TimeoutSeconds.ShouldBe(600 + 480);
    }

    [Fact]
    public void A_plan_holds_the_template_it_was_resolved_through_and_the_definitions_hash()
    {
        var input = Input(new PipelineTarget("main", "thconfig", null, null), template: "silexgis/default@1");

        var plan = PipelinePlanner.Plan(input).Plan.ShouldNotBeNull();

        plan.Run.Template.ShouldBe("silexgis/default@1");
        plan.Run.DefinitionHash.ShouldBe(input.DefinitionHash);
    }

    [Fact]
    public void Planning_twice_gives_the_same_bytes_and_the_plan_names_no_address_user_or_token()
    {
        var input = Input(new PipelineTarget("main", "cave/thconfig", 750, [new PipelineOutput("plan", "plan-pdf")]));

        var json = PipelinePlanner.Plan(input).Plan!.ToJson();

        PipelinePlanner.Plan(input).Plan!.ToJson().ShouldBe(json);
        json.ShouldNotContain("://");
        json.ShouldNotContain("token", Case.Insensitive);
        json.ShouldNotContain("user", Case.Insensitive);
        json.ShouldNotContain("password", Case.Insensitive);
    }

    [Fact]
    public void With_a_compiler_the_reading_feeds_the_compile_and_the_import_and_both_still_get_the_snapshot()
    {
        var plan = PipelinePlanner.Plan(Input(new PipelineTarget("main", "cave/thconfig", null, null))).Plan.ShouldNotBeNull();

        plan.Steps.Select(s => (s.Id, s.Type)).ShouldBe([
            ("fetch", PipelineSteps.GitFetch),
            ("inputs.main", PipelineSteps.TherionInputs),
            ("compile.main", PipelineSteps.TherionCompile),
            ("ingest", PipelineSteps.IngestUpload),
        ]);
        var inputs = plan.Steps.Single(s => s.Id == "inputs.main");
        inputs.DependsOn.ShouldBe(["fetch"]);
        inputs.Inputs!.Select(i => (i.Name, i.Step, i.Output)).ShouldBe([("source", "fetch", "source")]);
        inputs.Target.ShouldBe("main");

        var compile = plan.Steps.Single(s => s.Id == "compile.main");
        compile.DependsOn.ShouldBe(["fetch", "inputs.main"]);
        compile.Inputs!.Select(i => (i.Name, i.Step, i.Output)).ShouldBe([("source", "fetch", "source"), ("inputs", "inputs.main", "inputs")]);

        var ingest = plan.Steps.Single(s => s.Id == "ingest");
        ingest.DependsOn.ShouldBe(["fetch", "inputs.main", "compile.main"]);
        ingest.Inputs!.Select(i => (i.Name, i.Step, i.Output)).ShouldBe([
            ("source", "fetch", "source"), ("inputs", "inputs.main", "inputs"), ("config", "compile.main", "config"),
            ("outputs", "compile.main", "outputs"), ("log", "compile.main", "log"),
        ]);
        Parameters(plan, "ingest").GetProperty("mode").GetString().ShouldBe("compiled");
        RunPlan.Problems(plan, PipelineSteps.Find).ShouldBeEmpty();
    }

    [Fact]
    public void The_reading_is_given_everything_that_shapes_the_two_configurations_the_build_writes()
    {
        var plan = PipelinePlanner.Plan(Input(new PipelineTarget("main", "cave/thconfig", 250, [new PipelineOutput("plan", "plan-pdf")])))
            .Plan.ShouldNotBeNull();

        var reading = Parameters(plan, "inputs.main");
        var compile = Parameters(plan, "compile.main");
        reading.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal)
            .ShouldBe(["everyCommit", "exports", "scale", "scaleGiven", "thconfig"]);
        foreach (var name in new[] { "thconfig", "scale", "scaleGiven", "exports" })
        {
            reading.GetProperty(name).GetRawText().ShouldBe(compile.GetProperty(name).GetRawText(), name);
        }

        reading.GetProperty("everyCommit").GetBoolean().ShouldBeFalse();
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public void Every_commit_is_asked_by_the_installation_or_by_the_definition_and_neither_can_take_it_back(
        bool installation, bool definition, bool asked)
    {
        var target = new PipelineTarget("main", "thconfig", null, null) { EveryCommit = definition };

        var plan = PipelinePlanner.Plan(Input(target, everyCommit: installation)).Plan.ShouldNotBeNull();

        Parameters(plan, "inputs.main").GetProperty("everyCommit").GetBoolean().ShouldBe(asked);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Without_a_usable_compiler_the_commit_is_archived_in_two_steps_keyed_on_its_snapshot(bool available, bool confined)
    {
        var plan = PipelinePlanner.Plan(Input(
                new PipelineTarget("main", "thconfig", null, null), compiler: new CompilerState(available, confined, 600)))
            .Plan.ShouldNotBeNull();

        plan.Steps.Select(s => (s.Id, s.Type)).ShouldBe([("fetch", PipelineSteps.GitFetch), ("ingest", PipelineSteps.IngestArchive)]);
        var archive = plan.Steps.Single(s => s.Id == "ingest");
        archive.DependsOn.ShouldBe(["fetch"]);
        archive.Inputs!.Select(i => (i.Name, i.Step, i.Output)).ShouldBe([("source", "fetch", "source")]);
        Parameters(plan, "ingest").GetProperty("into").GetString().ShouldBe("survey-upload");
        Parameters(plan, "ingest").GetProperty("mode").GetString().ShouldBe("archive");
        plan.Warnings.ShouldNotBeNull().ShouldHaveSingleItem();
        RunPlan.Problems(plan, PipelineSteps.Find).ShouldBeEmpty();
    }
}
