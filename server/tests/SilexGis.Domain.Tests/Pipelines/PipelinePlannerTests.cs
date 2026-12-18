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

    private static PlannerInput Input(PipelineTarget target, IReadOnlyList<string>? always = null, string? template = null)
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
            Compiler,
            null,
            null);
    }

    private static JsonElement Parameters(RunPlan plan, string step) => plan.Steps.Single(s => s.Id == step).Parameters;

    [Fact]
    public void A_files_target_is_compiled_with_its_path_scale_and_outputs_under_their_ids()
    {
        var target = new PipelineTarget("survey", "cave/main.thconfig", 250, [new PipelineOutput("model", "lox"), new PipelineOutput("plan", "plan-pdf"), new PipelineOutput("3d", "3d")]);

        var plan = PipelinePlanner.Plan(Input(target)).Plan.ShouldNotBeNull();

        plan.Steps.Select(s => s.Id).ShouldBe(["fetch", "compile.survey", "ingest"]);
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
}
