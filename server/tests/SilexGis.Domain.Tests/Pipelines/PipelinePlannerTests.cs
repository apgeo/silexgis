// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Shouldly;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Checks;
using SilexGis.Domain.Pipelines.Stages;
using SilexGis.Domain.Pipelines.Steps;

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
            [target.ToPlannerTarget()],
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

        plan.Steps.Select(s => s.Id).ShouldBe(["fetch", "inputs.survey", "compile.survey", "release"]);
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
        Parameters(plan, "release").GetProperty("targets")[0].GetProperty("outputs").EnumerateArray()
            .Select(o => (o.GetProperty("id").GetString(), o.GetProperty("export").GetString()))
            .ShouldBe([("model", "lox"), ("3d", "3d"), ("plan", "plan-pdf")]);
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
    public void With_a_compiler_the_reading_feeds_the_compile_and_the_release_follows_it_given_the_compiles_files_and_log()
    {
        var plan = PipelinePlanner.Plan(Input(new PipelineTarget("main", "cave/thconfig", null, null))).Plan.ShouldNotBeNull();

        plan.Steps.Select(s => (s.Id, s.Type)).ShouldBe([
            ("fetch", PipelineSteps.GitFetch),
            ("inputs.main", PipelineSteps.TherionInputs),
            ("compile.main", PipelineSteps.TherionCompile),
            ("release", PipelineSteps.ReleaseRecord),
        ]);
        var inputs = plan.Steps.Single(s => s.Id == "inputs.main");
        inputs.DependsOn.ShouldBe(["fetch"]);
        inputs.Inputs!.Select(i => (i.Name, i.Step, i.Output)).ShouldBe([("source", "fetch", "source")]);
        inputs.Target.ShouldBe("main");

        var compile = plan.Steps.Single(s => s.Id == "compile.main");
        compile.DependsOn.ShouldBe(["fetch", "inputs.main"]);
        compile.Inputs!.Select(i => (i.Name, i.Step, i.Output)).ShouldBe([("source", "fetch", "source"), ("inputs", "inputs.main", "inputs")]);

        var release = plan.Steps.Single(s => s.Id == "release");
        release.DependsOn.ShouldBe(["fetch", "inputs.main", "compile.main"]);
        release.Inputs!.Select(i => (i.Name, i.Step, i.Output)).ShouldBe([("outputs", "compile.main", "outputs"), ("log", "compile.main", "log")]);
        release.Target.ShouldBeNull();
        Parameters(plan, "release").GetProperty("mode").GetString().ShouldBe("compiled");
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
    public void Without_a_usable_compiler_a_release_of_the_archive_is_recorded_in_two_steps_keyed_on_its_snapshot(bool available, bool confined)
    {
        var plan = PipelinePlanner.Plan(Input(
                new PipelineTarget("main", "thconfig", null, null), compiler: new CompilerState(available, confined, 600)))
            .Plan.ShouldNotBeNull();

        plan.Steps.Select(s => (s.Id, s.Type)).ShouldBe([("fetch", PipelineSteps.GitFetch), ("release", PipelineSteps.ReleaseRecord)]);
        var archive = plan.Steps.Single(s => s.Id == "release");
        archive.DependsOn.ShouldBe(["fetch"]);
        archive.Inputs!.Select(i => (i.Name, i.Step, i.Output)).ShouldBe([("snapshot", "fetch", "source")]);
        Parameters(plan, "release").GetProperty("mode").GetString().ShouldBe("archive");
        plan.Warnings.ShouldNotBeNull().ShouldHaveSingleItem();
        RunPlan.Problems(plan, PipelineSteps.Find).ShouldBeEmpty();
    }

    [Fact]
    public void Where_no_worker_may_have_the_repository_the_plan_is_the_archives_and_says_that_instead()
    {
        RunPlan Planned(CompilerState compiler) => PipelinePlanner.Plan(
            Input(new PipelineTarget("main", "thconfig", null, null), compiler: compiler)).Plan.ShouldNotBeNull();

        var none = Planned(new CompilerState(false, false, 600));
        var mayNot = Planned(new CompilerState(false, false, 600, PipelinePlanner.WorkersMayNotReceiveWarning));

        none.Warnings.ShouldNotBeNull().Select(w => w.Code).ShouldBe([PipelinePlanner.CompilerUnavailableWarning]);
        mayNot.Warnings.ShouldNotBeNull().Select(w => w.Code).ShouldBe([PipelinePlanner.WorkersMayNotReceiveWarning]);
        mayNot.Warnings![0].Message.ShouldNotBe(none.Warnings![0].Message);
        mayNot.Steps.Select(s => (s.Id, s.Type)).ShouldBe(none.Steps.Select(s => (s.Id, s.Type)));

        // Said only where there is nothing to compile with: a compiler that can be used compiles.
        Planned(new CompilerState(true, true, 600, PipelinePlanner.WorkersMayNotReceiveWarning)).Steps
            .ShouldContain(s => s.Type == PipelineSteps.TherionCompile);
    }

    private static PlannerInput Several(int? trialScale = null, CompilerState? compiler = null, params PipelineTarget[] targets) =>
        Input(targets[0], compiler: compiler) with
        {
            Targets = [.. targets.Select(t => t.ToPlannerTarget())],
            TrialScale = trialScale,
        };

    [Fact]
    public void Several_targets_are_each_read_and_compiled_and_one_release_follows_them_all()
    {
        var plan = PipelinePlanner.Plan(Several(
            targets: [new PipelineTarget("north", "north/main.thconfig", null, null), new PipelineTarget("south", "south/main.thconfig", 1000, null)]))
            .Plan.ShouldNotBeNull();

        plan.Steps.Select(s => (s.Id, s.Type, s.Target)).ShouldBe([
            ("fetch", PipelineSteps.GitFetch, (string?)null),
            ("inputs.north", PipelineSteps.TherionInputs, "north"),
            ("compile.north", PipelineSteps.TherionCompile, "north"),
            ("inputs.south", PipelineSteps.TherionInputs, "south"),
            ("compile.south", PipelineSteps.TherionCompile, "south"),
            ("release", PipelineSteps.ReleaseRecord, null),
        ]);
        var release = plan.Steps.Single(s => s.Id == "release");
        release.DependsOn.ShouldBe(["fetch", "inputs.north", "compile.north", "inputs.south", "compile.south"]);
        release.Inputs!.Select(i => (i.Name, i.Step, i.Output)).ShouldBe([
            ("outputs", "compile.north", "outputs"), ("log", "compile.north", "log"),
            ("outputs", "compile.south", "outputs"), ("log", "compile.south", "log"),
        ]);
        var parameters = Parameters(plan, "release");
        parameters.GetProperty("mode").GetString().ShouldBe("compiled");
        parameters.GetProperty("targets").EnumerateArray().Select(t => (t.GetProperty("id").GetString(), t.GetProperty("scale").GetInt32()))
            .ShouldBe([("north", 500), ("south", 1000)]);
        Parameters(plan, "compile.south").GetProperty("thconfig").GetString().ShouldBe("south/main.thconfig");
        RunPlan.Problems(plan, PipelineSteps.Find).ShouldBeEmpty();
    }

    [Fact]
    public void A_trial_of_several_targets_compiles_each_and_records_nothing()
    {
        var plan = PipelinePlanner.Plan(Several(
            trialScale: 2000, targets: [new PipelineTarget("north", "north.thconfig", null, null), new PipelineTarget("south", "south.thconfig", null, null)]))
            .Plan.ShouldNotBeNull();

        plan.Steps.Select(s => s.Id).ShouldBe(["fetch", "inputs.north", "compile.north", "inputs.south", "compile.south"]);
        Parameters(plan, "compile.south").GetProperty("scale").GetInt32().ShouldBe(2000);
        RunPlan.Problems(plan, PipelineSteps.Find).ShouldBeEmpty();
    }

    [Fact]
    public void The_trial_of_a_join_reads_and_compiles_the_commit_with_the_join_in_it_and_records_nothing()
    {
        PipelineTarget[] targets = [new PipelineTarget("north", "north.thconfig", null, null), new PipelineTarget("south", "south.thconfig", 1000, null)];
        var join = Guid.Parse("018f0000-0000-7000-8000-00000000000a");
        var plan = PipelinePlanner.Plan(Several(targets: targets) with { JoinId = join, JoinChangeSet = new string('a', 64) }).Plan.ShouldNotBeNull();

        plan.Steps.Select(s => s.Id).ShouldBe(["fetch", "join", "inputs.north", "compile.north", "inputs.south", "compile.south"]);
        plan.Run.JoinTrial.ShouldBe(true);
        plan.Run.TrialScale.ShouldBeNull();
        var put = plan.Steps.Single(s => s.Id == "join");
        put.Type.ShouldBe(PipelineSteps.JoinApply);
        put.DependsOn.ShouldBe(["fetch"]);
        put.Parameters.EnumerateObject().Select(p => (p.Name, p.Value.GetString())).ShouldBe(
            [("changeSet", new string('a', 64)), ("join", join.ToString())], ignoreOrder: true);

        // Nothing after it may be given the commit without the join.
        plan.Steps.Skip(2).SelectMany(s => s.Inputs!).Where(i => i.Name == "source").Select(i => i.Step).Distinct().ShouldBe(["join"]);
        plan.Steps.Skip(2).SelectMany(s => s.DependsOn).ShouldNotContain("fetch");
        RunPlan.Problems(plan, PipelineSteps.Find).ShouldBeEmpty();

        // What is compiled, and how, is what the ordinary build of the commit compiles.
        var ordinary = PipelinePlanner.Plan(Several(targets: targets)).Plan.ShouldNotBeNull();
        ordinary.Run.JoinTrial.ShouldBeNull();
        foreach (var compile in plan.Steps.Where(s => s.Type == PipelineSteps.TherionCompile))
        {
            compile.Parameters.GetRawText().ShouldBe(ordinary.Steps.Single(s => s.Id == compile.Id).Parameters.GetRawText());
        }
    }

    [Fact]
    public void No_plan_a_build_makes_imports_into_the_cave_and_every_build_but_a_trial_ends_with_its_release()
    {
        var one = PipelinePlanner.Plan(Several(targets: [new PipelineTarget("main", "main.thconfig", null, null)])).Plan.ShouldNotBeNull();
        var archive = PipelinePlanner.Plan(Several(
            compiler: new CompilerState(false, false, 600), targets: [new PipelineTarget("main", "main.thconfig", null, null)])).Plan.ShouldNotBeNull();
        var trial = PipelinePlanner.Plan(Several(trialScale: 2000, targets: [new PipelineTarget("main", "main.thconfig", null, null)])).Plan.ShouldNotBeNull();

        foreach (var plan in new[] { one, archive, trial })
        {
            plan.Steps.ShouldAllBe(s => !s.Type.StartsWith("ingest.", StringComparison.Ordinal));
        }

        one.Steps[^1].Type.ShouldBe(PipelineSteps.ReleaseRecord);
        archive.Steps[^1].Type.ShouldBe(PipelineSteps.ReleaseRecord);
        trial.Steps[^1].Type.ShouldBe(PipelineSteps.TherionCompile);
    }

    [Fact]
    public void Without_a_usable_compiler_a_release_of_the_archive_is_recorded_from_the_snapshot()
    {
        var plan = PipelinePlanner.Plan(Several(
                compiler: new CompilerState(false, false, 600),
                targets: [new PipelineTarget("north", "north.thconfig", null, null), new PipelineTarget("south", "south.thconfig", null, null)]))
            .Plan.ShouldNotBeNull();

        plan.Steps.Select(s => s.Id).ShouldBe(["fetch", "release"]);
        var release = plan.Steps.Single(s => s.Id == "release");
        release.DependsOn.ShouldBe(["fetch"]);
        release.Inputs!.Select(i => (i.Name, i.Step, i.Output)).ShouldBe([("snapshot", "fetch", "source")]);
        Parameters(plan, "release").GetProperty("mode").GetString().ShouldBe("archive");
        RunPlan.Problems(plan, PipelineSteps.Find).ShouldBeEmpty();
    }

    [Fact]
    public void A_plan_of_no_target_or_more_than_sixteen_is_refused()
    {
        PipelinePlanner.Plan(Several(targets: [new PipelineTarget("main", "main.thconfig", null, null)]) with { Targets = [] })
            .Plan.ShouldBeNull();
        var many = Enumerable.Range(0, 17).Select(i => new PipelineTarget($"t{i}", $"t{i}.thconfig", null, null)).ToArray();
        PipelinePlanner.Plan(Several(targets: many)).Plan.ShouldBeNull();
        PipelinePlanner.Plan(Several(targets: many[..16])).Plan.ShouldNotBeNull().Steps.Count.ShouldBe(1 + (16 * 2) + 1);
    }

    [Fact]
    public void Own_exports_and_taken_files_reach_the_compile_and_the_reading_hears_only_of_kept_exports()
    {
        var own = new PipelineTarget("main", "cave/main.thconfig", null, [
            new PipelineOutput("model", "lox"),
            new PipelineOutput("outline", null) { FromThconfig = "cave/outline.kml", Publish = new PipelineOutputPublish("vector-layer") },
        ]) { OwnExports = true };
        var plain = new PipelineTarget("main", "cave/main.thconfig", null, [new PipelineOutput("model", "lox")]);

        var plan = PipelinePlanner.Plan(Several(targets: [own])).Plan.ShouldNotBeNull();
        var compile = Parameters(plan, "compile.main");
        compile.GetProperty("ownExports").GetBoolean().ShouldBeTrue();
        compile.GetProperty("take").EnumerateArray().Select(t => (t.GetProperty("id").GetString(), t.GetProperty("path").GetString()))
            .ShouldBe([("outline", "cave/outline.kml")]);
        compile.GetProperty("exports").EnumerateArray().Select(e => e.GetString()).ShouldBe(["lox"]);
        Parameters(plan, "inputs.main").GetProperty("ownExports").GetBoolean().ShouldBeTrue();

        // A build that keeps no exports of its own reads as it always read, so its reading is reused as before.
        var before = PipelinePlanner.Plan(Several(targets: [plain])).Plan.ShouldNotBeNull();
        Parameters(before, "inputs.main").TryGetProperty("ownExports", out _).ShouldBeFalse();
        var compileBefore = Parameters(before, "compile.main");
        compileBefore.GetProperty("ownExports").GetBoolean().ShouldBeFalse();
        compileBefore.GetProperty("take").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public void A_target_that_names_only_taken_files_gets_the_outputs_always_built_and_not_the_defaults()
    {
        var target = new PipelineTarget("main", "main.thconfig", null, [new PipelineOutput("outline", null) { FromThconfig = "outline.kml" }])
        {
            OwnExports = true,
        };

        var plan = PipelinePlanner.Plan(Input(target, always: ["lox"])).Plan.ShouldNotBeNull();

        Parameters(plan, "compile.main").GetProperty("exports").EnumerateArray().Select(e => e.GetString()).ShouldBe(["lox"]);
    }

    [Fact]
    public void The_release_says_what_publishing_each_output_does_its_own_word_or_the_default()
    {
        var target = new PipelineTarget("main", "cave/main.thconfig", null, [
            new PipelineOutput("model", "lox"),
            new PipelineOutput("plan", "plan-pdf") { Publish = new PipelineOutputPublish("document", "Plan", null, new PipelineOverlay("map-sheet")) },
            new PipelineOutput("csv", "csv"),
            new PipelineOutput("outline", null) { FromThconfig = "cave/outline.kml", Publish = new PipelineOutputPublish("vector-layer") },
            new PipelineOutput("atlas", null) { FromThconfig = "cave/atlas.pdf" },
        ]) { OwnExports = true, CaveRecord = new PipelineCaveRecord(Length: "update") };

        var plan = PipelinePlanner.Plan(Several(targets: [target])).Plan.ShouldNotBeNull();

        var released = Parameters(plan, "release").GetProperty("targets")[0];
        var outputs = released.GetProperty("outputs").EnumerateArray().ToDictionary(o => o.GetProperty("id").GetString()!);
        outputs.Keys.ShouldBe(["model", "plan", "csv", "outline", "atlas"]);
        (outputs["model"].GetProperty("export").GetString(), outputs["model"].GetProperty("publish").GetProperty("to").GetString(),
            outputs["model"].GetProperty("publish").GetProperty("current").GetBoolean()).ShouldBe(("lox", "model", true));
        var plan_ = outputs["plan"].GetProperty("publish");
        (plan_.GetProperty("to").GetString(), plan_.GetProperty("title").GetString(), plan_.GetProperty("placement").GetString())
            .ShouldBe(("document", "Plan", "manual"));
        outputs["csv"].GetProperty("publish").GetProperty("to").GetString().ShouldBe("none");
        (outputs["outline"].GetProperty("fromThconfig").GetString(), outputs["outline"].GetProperty("publish").GetProperty("to").GetString())
            .ShouldBe(("cave/outline.kml", "vector-layer"));
        outputs["atlas"].GetProperty("publish").GetProperty("to").GetString().ShouldBe("document");
        released.GetProperty("caveRecord").GetProperty("length").GetString().ShouldBe("update");
        released.GetProperty("caveRecord").GetProperty("depth").GetString().ShouldBe("keep");
        RunPlan.Problems(plan, PipelineSteps.Find).ShouldBeEmpty();
    }

    private static readonly PipelineCheck Strict = new(
        PipelineChecks.TherionLog, null, new Dictionary<string, double> { ["errors"] = 0 }, null);

    [Fact]
    public void Checks_are_made_after_every_compile_and_the_release_is_given_what_they_found()
    {
        var input = Input(new PipelineTarget("main", "thconfig", null, null)) with { Checks = [Strict] };

        var plan = PipelinePlanner.Plan(input).Plan.ShouldNotBeNull();

        plan.Steps.Select(s => s.Id).ShouldBe(["fetch", "inputs.main", "compile.main", "checks", "release"]);
        RunPlan.Problems(plan, PipelineSteps.Find).ShouldBeEmpty();
        var checks = plan.Steps[3];
        checks.DependsOn.ShouldBe(["compile.main"]);
        checks.Parameters.GetProperty("targets").EnumerateArray().Select(t => t.GetString()).ShouldBe(["main"]);
        checks.Parameters.GetProperty("checks")[0].GetRawText().ShouldBe("""{"uses":"quality.therion-log","failOn":{"errors":0}}""");
        var release = plan.Steps[4];
        release.DependsOn.ShouldContain("checks");
        release.Inputs!.ShouldContain(i => i.Name == "checks" && i.Step == "checks" && i.Output == "report");
    }

    [Fact]
    public void A_definition_without_checks_is_planned_as_it_always_was()
    {
        var plan = PipelinePlanner.Plan(Input(new PipelineTarget("main", "thconfig", null, null))).Plan.ShouldNotBeNull();

        plan.Steps.Select(s => s.Id).ShouldBe(["fetch", "inputs.main", "compile.main", "release"]);
        plan.ToString()!.ShouldNotContain("checks");
        plan.Steps[^1].Parameters.TryGetProperty("checks", out _).ShouldBeFalse();
    }

    private static readonly PipelineExtraStep Loops = new("loops", ExtraSteps.Loops, "main", [], null, []);

    private static readonly PipelineExtraStep Bundle = new("everything", ExtraSteps.Bundle, "main", ["loops"], ["lox"], ["loops"]);

    [Fact]
    public void Added_steps_run_after_their_targets_compile_and_after_the_steps_they_need_and_the_release_takes_their_files()
    {
        var input = Input(new PipelineTarget("main", "thconfig", null, null)) with { Steps = [Loops, Bundle] };

        var plan = PipelinePlanner.Plan(input).Plan.ShouldNotBeNull();

        RunPlan.Problems(plan, PipelineSteps.Find).ShouldBeEmpty();
        plan.Steps.Select(s => s.Id).ShouldBe(["fetch", "inputs.main", "compile.main", "step.loops", "step.everything", "release"]);
        plan.Steps[3].DependsOn.ShouldBe(["compile.main"]);
        plan.Steps[4].DependsOn.ShouldBe(["compile.main", "step.loops"]);
        plan.Steps[4].Parameters.GetRawText().ShouldBe("""{"target":"main","file":"files/step-files/everything.zip","outputs":["lox"]}""");
        plan.Steps[5].Inputs!.Where(i => i.Name == "files").Select(i => i.Step).ShouldBe(["step.loops", "step.everything"]);

        // The release lists each file as a download, and nothing else publishes it.
        var outputs = plan.Steps[5].Parameters.GetProperty("targets")[0].GetProperty("outputs").EnumerateArray()
            .Where(o => o.TryGetProperty("step", out _)).ToList();
        outputs.Select(o => o.GetProperty("id").GetString()).ShouldBe(["loops", "everything"]);
        outputs.ShouldAllBe(o => o.GetProperty("publish").GetProperty("to").GetString() == "none");
    }

    [Fact]
    public void Commands_are_planned_on_the_application_and_never_for_a_worker_or_from_an_earlier_result()
    {
        var commands = new PipelineExtraStep("report", ExtraSteps.Shell, "main", [], ["lox"], []) { Command = new ShellCommand("tools", "true\n", 60) };

        var plan = PipelinePlanner.Plan(Input(new PipelineTarget("main", "thconfig", null, null)) with { Steps = [commands] }).Plan.ShouldNotBeNull();

        RunPlan.Problems(plan, PipelineSteps.Find).ShouldBeEmpty();
        var step = plan.Steps.Single(s => s.Id == "step.report");
        (step.Type, step.Placement).ShouldBe((PipelineSteps.RunShell, StepPlacements.Api));
        step.Parameters.GetRawText().ShouldBe(
            """{"target":"main","file":"files/step-files/report.zip","outputs":["lox"],"image":"tools","script":"true\n","seconds":60}""");
        PipelineSteps.Find(PipelineSteps.RunShell)!.Reusable.ShouldBeFalse();
    }

    [Fact]
    public void Added_steps_are_no_part_of_a_trial_or_of_an_archive()
    {
        var target = new PipelineTarget("main", "thconfig", null, null);

        PipelinePlanner.Plan(Input(target) with { Steps = [Loops], TrialScale = 1000 }).Plan!.Steps
            .ShouldNotContain(s => s.Id.StartsWith(PipelinePlanner.ExtraStepPrefix));
        var archive = PipelinePlanner.Plan(Input(target, compiler: new CompilerState(false, false, 600)) with { Steps = [Loops] }).Plan!;
        archive.Steps.Select(s => s.Id).ShouldBe(["fetch", "release"]);
        RunPlan.Problems(archive, PipelineSteps.Find).ShouldBeEmpty();
    }

    [Fact]
    public void The_release_is_given_the_stages_and_a_definition_without_any_is_planned_as_it_always_was()
    {
        var target = new PipelineTarget("main", "thconfig", null, null);
        var stage = new PipelineStageRule("reviewed", "Reviewed", StageRules.WhoPublish, StageRules.ChecksPassed, []);

        var plan = PipelinePlanner.Plan(Input(target) with { Stages = [stage] }).Plan.ShouldNotBeNull();

        RunPlan.Problems(plan, PipelineSteps.Find).ShouldBeEmpty();
        var kept = plan.Steps[^1].Parameters.GetProperty("stages").GetRawText();
        StageRules.Read(kept).ShouldHaveSingleItem().Title.ShouldBe("Reviewed");
        PipelinePlanner.Plan(Input(target)).Plan!.Steps[^1].Parameters.TryGetProperty("stages", out _).ShouldBeFalse();
    }

    [Fact]
    public void Without_a_compiler_the_release_is_told_what_was_to_be_checked_and_a_trial_checks_nothing()
    {
        var input = Input(new PipelineTarget("main", "thconfig", null, null), compiler: new CompilerState(false, false, 600)) with { Checks = [Strict] };
        var archive = PipelinePlanner.Plan(input).Plan.ShouldNotBeNull();
        archive.Steps.Select(s => s.Id).ShouldBe(["fetch", "release"]);
        archive.Steps[1].Parameters.GetProperty("checks").GetArrayLength().ShouldBe(1);
        RunPlan.Problems(archive, PipelineSteps.Find).ShouldBeEmpty();

        var trial = PipelinePlanner.Plan(Input(new PipelineTarget("main", "thconfig", null, null)) with { Checks = [Strict], TrialScale = 1000 }).Plan.ShouldNotBeNull();
        trial.Steps.Select(s => s.Id).ShouldBe(["fetch", "inputs.main", "compile.main"]);
    }
}
