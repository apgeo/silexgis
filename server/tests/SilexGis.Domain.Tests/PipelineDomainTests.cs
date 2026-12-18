// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Shouldly;
using SilexGis.Domain.Documents;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;

namespace SilexGis.Domain.Tests;

/// <summary>
/// A repository's Therion configuration as a build reads and rewrites it, the definition a project
/// is configured by, and the plan a run is carried out by. Every configuration here is invented.
/// </summary>
public class PipelineDomainTests
{
    [Fact]
    public void A_system_command_is_refused_with_its_line_wherever_it_starts_a_command()
    {
        const string text = "encoding utf-8\nsource cave.th\n# system \"commented out\"\n  SYSTEM \"echo one\"\nexport model -o x.lox\n";

        var refused = TherionConfigText.Refusals(text).ShouldHaveSingleItem();

        refused.Line.ShouldBe(4);
        refused.Command.ShouldBe("system");
    }

    [Fact]
    public void A_system_word_starting_a_line_is_refused_inside_a_block_too()
    {
        const string text = """
            source
            survey inline
              # a block of survey data given in the configuration itself
            endsurvey
            system inside the block
            endsource
            layout L
              code metapost
                system at the start of a code line
              endcode
            endlayout
            export map -o plan.pdf
            """;

        // Where a block ends is where the two readers could disagree, so a block hides nothing.
        TherionConfigText.Refusals(text).Select(r => r.Line).ShouldBe([5, 9]);
    }

    [Theory]
    [InlineData("system\v\"echo\"\n")]
    [InlineData("system\r\"echo\"\n")]
    [InlineData("\u0001system \"echo\"\n")]
    [InlineData("sys\\\ntem \"echo\"\n")]
    [InlineData("sys\\   \ntem \"echo\"\n")]
    public void A_system_command_is_found_however_Therion_would_cut_the_line(string text) =>
        TherionConfigText.Refusals(text).ShouldHaveSingleItem().Command.ShouldBe("system");

    [Fact]
    public void A_line_is_read_only_up_to_a_nul_as_Therion_reads_it()
    {
        TherionConfigText.Refusals("\0system \"echo\"\n").ShouldBeEmpty();
        TherionConfigText.Refusals("encoding utf-8\0\nsystem \"echo\"\n").ShouldHaveSingleItem().Line.ShouldBe(2);
    }

    [Fact]
    public void A_continued_line_belongs_to_its_command_and_is_commented_out_with_it()
    {
        const string text = "source cave.th\nexport map -proj plan \\\n  -o plan.pdf\nexport model -o cave.lox\nselect cave\n";

        var built = TherionConfigText.WithoutExports(text);

        built.ShouldBe("source cave.th\n# export map -proj plan \\\n#   -o plan.pdf\n# export model -o cave.lox\nselect cave\n");
    }

    [Fact]
    public void A_command_continued_onto_the_next_line_is_one_command_from_its_first_line()
    {
        TherionConfigText.Refusals("source cave.th\nsystem \\\n  \"echo\"\n").ShouldHaveSingleItem().Line.ShouldBe(2);
        TherionConfigText.Refusals("source cave.th \\\nsystem.th\n").ShouldBeEmpty();
    }

    [Fact]
    public void Exports_inside_a_layout_are_kept_and_everything_else_is_kept_as_written()
    {
        const string text = "encoding utf-8\r\nsource cave.th\r\nlayout L\r\n  export is not a layout command\r\nendlayout\r\nexport model\r\n";

        var built = TherionConfigText.WithoutExports(text);

        // The file's own line endings stay: only the exports' lines change.
        built.ShouldBe("encoding utf-8\r\nsource cave.th\r\nlayout L\r\n  export is not a layout command\r\nendlayout\r\n# export model\r\n");
    }

    [Fact]
    public void Inputs_are_listed_quoted_or_bare_wherever_they_are_given()
    {
        // Inside a block too: Therion opens an input wherever it is given.
        TherionConfigText.Inputs("input common.thc\ninput \"sub dir/more.thc\"\nlayout L\ninput inner.thc\nendlayout\n")
            .ShouldBe(["common.thc", "sub dir/more.thc", "inner.thc"]);
    }

    [Theory]
    [InlineData("thconfig", "thconfig")]
    [InlineData("./cave/thconfig", "cave/thconfig")]
    [InlineData("cave\\thconfig.thc", "cave/thconfig.thc")]
    [InlineData("../thconfig", null)]
    [InlineData("/etc/passwd", null)]
    [InlineData("c:/thconfig", null)]
    [InlineData("cave/\"thconfig", null)]
    [InlineData("", null)]
    [InlineData("a/.. /.. /b", null)]
    [InlineData("a/..../b", null)]
    [InlineData("a/.../b", null)]
    [InlineData("cave./thconfig", null)]
    [InlineData("cave /thconfig", null)]
    [InlineData("cave/thconfig.", null)]
    [InlineData("a/\u200B../b", null)]
    [InlineData("a\uFEFFb", null)]
    [InlineData("a\u2028b", null)]
    [InlineData("a\u2029b", null)]
    [InlineData("a\u202Eb", null)]
    [InlineData("cave/thconfig.thc", "cave/thconfig.thc")]
    [InlineData(".therion/thconfig", ".therion/thconfig")]
    [InlineData("cave dir/thconfig", "cave dir/thconfig")]
    [InlineData("peșteră/thconfig", "peșteră/thconfig")]
    public void A_configuration_path_must_stay_inside_the_repository(string path, string? expected)
    {
        PipelineDefinition.RelativePath(path).ShouldBe(expected);
    }

    [Fact]
    public void The_default_definition_round_trips_through_its_json_form_and_has_a_stable_hash()
    {
        var definition = PipelineDefinition.Default("cave/thconfig", 1000);

        var json = definition.ToJson();
        json.ShouldBe("""{"version":1,"kind":"therion-project","extends":"silexgis/default@1","inputs":{"thconfig":"cave/thconfig","scale":1000}}""");

        var parsed = PipelineDefinition.Parse(json).ShouldNotBeNull();
        parsed.ShouldBe(definition);
        parsed.Hash().ShouldBe(definition.Hash());
        PipelineDefinition.Default("cave/thconfig", 500).Hash().ShouldNotBe(definition.Hash());
    }

    [Theory]
    [InlineData("""{"version":2,"kind":"therion-project","extends":"silexgis/default@1","inputs":{"thconfig":"thconfig"}}""")]
    [InlineData("""{"version":1,"kind":"scans","extends":"silexgis/default@1","inputs":{"thconfig":"thconfig"}}""")]
    [InlineData("""{"version":1,"kind":"therion-project","extends":"club/other@3","inputs":{"thconfig":"thconfig"}}""")]
    [InlineData("""{"version":1,"kind":"therion-project","extends":"silexgis/default@1","inputs":{"thconfig":"../x"}}""")]
    [InlineData("""{"version":1,"kind":"therion-project","extends":"silexgis/default@1","inputs":{"thconfig":"thconfig","scale":10}}""")]
    [InlineData("not json")]
    public void A_definition_this_version_cannot_run_is_not_parsed(string json)
    {
        PipelineDefinition.Parse(json).ShouldBeNull();
    }

    [Fact]
    public void The_default_plan_fetches_compiles_in_a_sandbox_and_imports_in_order()
    {
        var input = PlannerInputFor(new CompilerState(Available: true, Confined: true, TimeoutSeconds: 600));

        var planned = PipelinePlanner.Plan(input);

        planned.Problems.ShouldBeEmpty();
        var plan = planned.Plan.ShouldNotBeNull();
        plan.Schema.ShouldBe(RunPlan.CurrentSchema);
        plan.IsExecutable.ShouldBeTrue();
        plan.Run.Kind.ShouldBe("therion-project");
        plan.Run.DefinitionSource.ShouldBe("project");
        plan.Run.DefinitionHash.ShouldBe(input.DefinitionHash);
        plan.Warnings.ShouldBeNull();
        plan.Steps.Select(s => (s.Id, s.Type, string.Join(',', s.DependsOn), s.Placement)).ShouldBe(
        [
            ("fetch", "git.fetch@2", "", "api"),
            ("compile.main", "therion.compile@2", "fetch", "worker:therion"),
            ("ingest", "ingest.upload@2", "fetch,compile.main", "api"),
        ]);

        // Only the step that runs over the repository's content is sandboxed, with no network.
        var compile = plan.Steps[1];
        compile.Sandbox.ShouldBe(new StepSandbox("none", "read-only", "confined"));
        plan.Steps[0].Sandbox.ShouldBeNull();
        compile.Target.ShouldBe("main");
        compile.Parameters.GetProperty("thconfig").GetString().ShouldBe("cave/thconfig");
        compile.Parameters.GetProperty("scale").GetInt32().ShouldBe(500);
        compile.Parameters.GetProperty("exports").EnumerateArray().Select(e => e.GetString()).ShouldBe(["lox", "plan-pdf"]);
        compile.Parameters.GetProperty("outputIds").GetProperty("lox").GetString().ShouldBe("lox");

        // The compile's time is the compiler's and the room around it.
        compile.Resources!.TimeoutSeconds.ShouldBe(600 + (int)PipelinePlanner.CompileAllowance.TotalSeconds);
        plan.Steps[2].Inputs!.Select(i => (i.Name, i.Step, i.Output)).ShouldBe(
        [
            ("source", "fetch", "source"),
            ("config", "compile.main", "config"),
            ("outputs", "compile.main", "outputs"),
            ("log", "compile.main", "log"),
        ]);
        plan.Steps[2].Parameters.GetProperty("mode").GetString().ShouldBe("compiled");

        // Pure: the same input makes the same plan, byte for byte, and what is stored is what is read back.
        PipelinePlanner.Plan(input).Plan!.ToJson().ShouldBe(plan.ToJson());
        var read = RunPlan.Parse(plan.ToJson()).ShouldNotBeNull();
        read.Steps.Count.ShouldBe(3);
        read.Steps[2].DependsOn.ShouldBe(["fetch", "compile.main"]);
    }

    [Theory]
    [InlineData(true, "pipeline.compiler_unconfined")]
    [InlineData(false, "pipeline.compiler_unavailable")]
    public void Without_a_confined_compiler_the_commit_is_archived_and_not_compiled(bool available, string warning)
    {
        var plan = PipelinePlanner.Plan(PlannerInputFor(new CompilerState(available, Confined: false, TimeoutSeconds: 600))).Plan.ShouldNotBeNull();

        plan.Steps.Select(s => s.Id).ShouldBe(["fetch", "ingest"]);
        plan.Steps[1].Parameters.GetProperty("mode").GetString().ShouldBe("archive");
        plan.Steps[1].Inputs!.Select(i => i.Name).ShouldBe(["source"]);
        plan.Warnings.ShouldNotBeNull().Select(w => w.Code).ShouldBe([warning]);
    }

    [Fact]
    public void A_configuration_outside_the_repository_is_a_problem_not_a_plan()
    {
        var input = PlannerInputFor(new CompilerState(true, true, 600));
        var planned = PipelinePlanner.Plan(input with { Target = input.Target with { Thconfig = "../elsewhere/thconfig" } });

        planned.Plan.ShouldBeNull();
        planned.Problems.Select(p => p.Code).ShouldBe(["pipeline.definition_invalid"]);
    }

    [Fact]
    public void A_retry_from_a_step_the_plan_no_longer_has_is_planned_with_a_warning()
    {
        var input = PlannerInputFor(new CompilerState(true, true, 600)) with { RetryOf = Guid.NewGuid(), RetryFrom = "compile" };

        var plan = PipelinePlanner.Plan(input).Plan.ShouldNotBeNull();

        plan.Warnings.ShouldNotBeNull().Select(w => w.Code).ShouldBe(["pipeline.retry_step_gone"]);
        plan.Run.RetryFrom.ShouldBe("compile");
    }

    [Fact]
    public void The_import_carries_the_builds_settings_so_other_output_ids_are_another_reuse_key()
    {
        var input = PlannerInputFor(new CompilerState(true, true, 600));
        var plan = PipelinePlanner.Plan(input).Plan.ShouldNotBeNull();
        var ingest = plan.Steps.Single(s => s.Id == "ingest");
        ingest.Parameters.GetProperty("thconfig").GetString().ShouldBe("cave/thconfig");
        ingest.Parameters.GetProperty("scale").GetInt32().ShouldBe(500);
        ingest.Parameters.GetProperty("exports").EnumerateArray().Select(e => e.GetString()).ShouldBe(["lox", "plan-pdf"]);
        ingest.Parameters.GetProperty("outputIds").GetProperty("plan-pdf").GetString().ShouldBe("plan-pdf");
        RunPlan.Problems(plan, PipelineSteps.Find).ShouldBeEmpty();

        // The same files under other ids: the compile's outputs could be byte for byte the same,
        // so only the import's own parameters can tell the two apart.
        var renamed = input with { Target = input.Target with { OutputIds = new Dictionary<string, string> { ["plan-pdf"] = "plan" } } };
        var other = PipelinePlanner.Plan(renamed).Plan.ShouldNotBeNull();
        other.Steps.Single(s => s.Id == "ingest").ParamsHash.ShouldNotBe(ingest.ParamsHash);

        var archived = PipelinePlanner.Plan(PlannerInputFor(new CompilerState(false, false, 600))).Plan.ShouldNotBeNull();
        var archive = archived.Steps.Single(s => s.Id == "ingest").Parameters;
        archive.GetProperty("thconfig").GetString().ShouldBe("cave/thconfig");
        archive.GetProperty("scale").GetInt32().ShouldBe(500);
        archive.TryGetProperty("outputIds", out _).ShouldBeFalse();
        RunPlan.Problems(archived, PipelineSteps.Find).ShouldBeEmpty();
    }

    private static PlannerInput PlannerInputFor(CompilerState compiler)
    {
        var target = new PlannerTarget("main", "cave/thconfig", null, null, null);
        return new PlannerInput(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "refs/heads/main",
            "0123456789abcdef0123456789abcdef01234567",
            null,
            JsonSerializer.SerializeToElement(new Dictionary<string, string?> { ["ref"] = "refs/heads/main", ["commit"] = null }),
            target,
            new PipelineFileDefinition(1, "therion-project", PipelineDefinition.DefaultTemplate, [new PipelineTarget("main", "cave/thconfig", null, null)]).Hash(),
            PipelineDefinitionSource.Project,
            PipelineDefinition.DefaultTemplate,
            500,
            ["lox", "plan-pdf"],
            [],
            compiler,
            null,
            null);
    }

    [Fact]
    public void A_builds_options_are_read_by_an_uploads_run_as_its_own_and_by_the_build_as_its()
    {
        var run = Guid.NewGuid();
        var json = new RepositoryBuildOptions(true, ["lox"], 750, run, "abc", "cave/thconfig").ToJson();

        // The fields every upload's run reads have their usual names and meaning.
        using var document = JsonDocument.Parse(json);
        document.RootElement.GetProperty("compile").GetBoolean().ShouldBeTrue();
        document.RootElement.GetProperty("mapScale").GetInt32().ShouldBe(750);
        document.RootElement.GetProperty("outputs")[0].GetString().ShouldBe("lox");

        RepositoryBuildOptions.Read(json).ShouldBe(new RepositoryBuildOptions(true, ["lox"], 750, run, "abc", "cave/thconfig"), new BuildOptionsComparer());
        RepositoryBuildOptions.Read("""{"compile":true,"outputs":[],"mapScale":500}""").ShouldBeNull();
    }

    [Fact]
    public void A_repository_snapshot_is_claimed_only_from_a_build_and_only_as_a_tar_archive()
    {
        SurveySourceFormats.ClaimedKind(SurveySourceFormats.RepositorySnapshotName, SurveyOrigin.Therion)
            .ShouldBe(SurveySourceKind.RepositorySnapshot);
        SurveySourceFormats.ClaimedKind(SurveySourceFormats.RepositorySnapshotName, SurveyOrigin.TopoDroid).ShouldBeNull();
        SurveySourceFormats.ArchivableOnTheWeb(SurveySourceKind.RepositorySnapshot).ShouldBeFalse();
        SurveySourceFormats.AcceptedExtensions.ShouldNotContain(".tar");

        var header = new byte[512];
        "ustar"u8.CopyTo(header.AsSpan(257));
        SurveySourceFormats.ContentMatches(SurveySourceKind.RepositorySnapshot, header).ShouldBeTrue();
        SurveySourceFormats.ContentMatches(SurveySourceKind.RepositorySnapshot, new byte[512]).ShouldBeFalse();
        SurveySourceFormats.MediaTypeFor(SurveySourceKind.RepositorySnapshot).ShouldBe("application/x-tar");
    }

    private sealed class BuildOptionsComparer : IEqualityComparer<RepositoryBuildOptions>
    {
        public bool Equals(RepositoryBuildOptions? x, RepositoryBuildOptions? y) =>
            x is not null && y is not null && x.Compile == y.Compile && x.Outputs.SequenceEqual(y.Outputs)
            && x.MapScale == y.MapScale && x.PipelineRunId == y.PipelineRunId && x.Commit == y.Commit && x.Thconfig == y.Thconfig;

        public int GetHashCode(RepositoryBuildOptions obj) => obj.PipelineRunId.GetHashCode();
    }
}
