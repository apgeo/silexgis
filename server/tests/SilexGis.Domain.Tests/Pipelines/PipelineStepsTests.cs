// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Shouldly;
using SilexGis.Domain.Pipelines;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>The catalogue of step types this version knows.</summary>
public class PipelineStepsTests
{
    [Fact]
    public void Every_type_has_a_unique_name_and_a_valid_one()
    {
        var names = PipelineSteps.All.Select(StepTypeName.Of).ToList();
        names.ShouldBeUnique();
        names.ShouldBe([
            "git.fetch@2", "therion.inputs@1", "therion.compile@5", "release.record@1", "join.apply@1", "quality.check@1", "files.bundle@1", "survey.loops@1", "run.shell@1",
            "git.fetch@1", "therion.compile@1", "ingest.upload@1", "therion.compile@2", "ingest.upload@2", "therion.compile@3",
            "ingest.upload@3", "ingest.archive@1", "therion.compile@4",
        ]);
        names.Where(n => !StepTypeName.TryParse(n, out _, out _)).ShouldBeEmpty();
        foreach (var type in PipelineSteps.All)
        {
            PipelineSteps.Find(StepTypeName.Of(type)).ShouldBeSameAs(type);
            new PipelineStepCatalogue().Find(StepTypeName.Of(type)).ShouldBeSameAs(type);
        }

        PipelineSteps.Find("therion.compile@9").ShouldBeNull();
    }

    [Fact]
    public void Every_type_says_that_what_it_is_handed_tells_where_the_cave_is()
    {
        // Each is handed the commit, or files made from it. A type that says otherwise lets a step of
        // a protected cave go to a machine nobody trusted with where it is: it names itself here,
        // with why.
        PipelineSteps.All.Where(t => !t.DisclosesExactLocation).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("result.json", true)]
    [InlineData("Result.JSON", true)]
    [InlineData("result.json.part", true)]
    [InlineData("resources.json", true)]
    [InlineData("progress.json", true)]
    [InlineData("progress.json/a.txt", true)]
    [InlineData("files/result.json", false)]
    [InlineData("result.json.txt", false)]
    [InlineData("therion.log", false)]
    [InlineData("config/silexgis-build.thconfig", false)]
    public void The_names_the_engine_reads_from_an_attempts_outputs_are_known_wherever_they_would_be_read(string path, bool engines) =>
        StepContract.IsEngineFile(path).ShouldBe(engines);

    [Fact]
    public void Every_parameter_schema_is_an_object_schema_that_refuses_members_it_does_not_name()
    {
        foreach (var type in PipelineSteps.All)
        {
            using var schema = JsonDocument.Parse(type.ParameterSchemaJson);
            schema.RootElement.GetProperty("type").GetString().ShouldBe("object", type.Id);
            schema.RootElement.GetProperty("additionalProperties").GetBoolean().ShouldBeFalse(type.Id);
        }
    }

    [Fact]
    public void Retired_types_are_the_earlier_versions_and_only_they_are_retired()
    {
        PipelineSteps.All.Where(t => t.Retired).Select(StepTypeName.Of)
            .ShouldBe([
                "git.fetch@1", "therion.compile@1", "ingest.upload@1", "therion.compile@2", "ingest.upload@2", "therion.compile@3",
                "ingest.upload@3", "ingest.archive@1", "therion.compile@4",
            ]);
        PipelineSteps.All.Where(t => !t.Retired).Select(StepTypeName.Of)
            .ShouldBe([PipelineSteps.GitFetch, PipelineSteps.TherionInputs, PipelineSteps.TherionCompile, PipelineSteps.ReleaseRecord, PipelineSteps.JoinApply, PipelineSteps.QualityCheck,
                PipelineSteps.FilesBundle, PipelineSteps.SurveyLoops, PipelineSteps.RunShell]);
        PipelineSteps.All.Where(t => t.Retired).ShouldAllBe(t => t.Inputs.Count == 0 && t.Outputs.Count == 0 && !t.Reusable);
    }

    [Fact]
    public void The_compile_is_keyed_on_what_the_build_reads_and_the_release_on_the_compiles_files_and_their_compiler()
    {
        var compile = PipelineSteps.Find(PipelineSteps.TherionCompile)!;
        compile.Inputs.Select(p => (p.Name, p.Kind, p.InKey))
            .ShouldBe([("source", ArtefactKinds.GitSnapshot, false), ("inputs", ArtefactKinds.TherionInputs, true)]);
        compile.CanaryPorts.ShouldBe(["outputs"]);

        var release = PipelineSteps.Find(PipelineSteps.ReleaseRecord)!;
        release.Inputs.Select(p => (p.Name, p.Kind, p.Optional))
            .ShouldBe([("snapshot", ArtefactKinds.GitSnapshot, true), ("outputs", ArtefactKinds.TherionOutput, true), ("log", ArtefactKinds.TherionLog, true),
                ("checks", ArtefactKinds.QualityReport, true), ("files", ArtefactKinds.StepFile, true)]);
        release.Inputs.ShouldAllBe(p => p.InKey);
        release.Outputs.ShouldBeEmpty();
        (release.ReuseIncludesToolVersion, release.ReuseIncludesInputToolVersions, release.InputsByReference).ShouldBe((false, true, true));
        release.CanaryPorts.ShouldBeEmpty();
    }

    [Fact]
    public void The_checks_run_on_every_build_inside_the_application_over_the_compiles_files()
    {
        var checks = PipelineSteps.Find(PipelineSteps.QualityCheck)!;
        (checks.Placement, checks.Reusable, checks.InputsByReference, checks.Sandbox).ShouldBe((StepPlacements.Api, false, true, (StepSandbox?)null));
        checks.Inputs.Select(p => (p.Name, p.Kind)).ShouldBe([("outputs", ArtefactKinds.TherionOutput), ("log", ArtefactKinds.TherionLog)]);
        checks.Outputs.Select(p => (p.Name, p.Kind, p.Many)).ShouldBe([("report", ArtefactKinds.QualityReport, false)]);
    }

    [Fact]
    public void The_steps_a_definition_can_add_run_inside_the_application_and_make_one_file()
    {
        foreach (var (name, inputs) in new[] { (PipelineSteps.FilesBundle, new[] { "outputs", "files" }), (PipelineSteps.SurveyLoops, ["log"]) })
        {
            var type = PipelineSteps.Find(name)!;
            (type.Placement, type.Sandbox, type.InputsByReference).ShouldBe((StepPlacements.Api, (StepSandbox?)null, true), name);
            type.Inputs.Select(p => p.Name).ShouldBe(inputs, name);
            type.Outputs.Select(p => (p.Name, p.Kind, p.Many)).ShouldBe([("file", ArtefactKinds.StepFile, false)], name);
        }
    }

    [Fact]
    public void The_reading_of_what_a_build_reads_runs_on_every_build_inside_the_application()
    {
        var inputs = PipelineSteps.Find(PipelineSteps.TherionInputs)!;
        (inputs.Placement, inputs.Reusable, inputs.Cancellable, inputs.Sandbox, inputs.ReuseIncludesToolVersion)
            .ShouldBe((StepPlacements.Api, false, true, (StepSandbox?)null, false));
        inputs.DefaultTimeout.ShouldBe(TimeSpan.FromMinutes(10));
        inputs.Inputs.Select(p => (p.Name, p.Kind)).ShouldBe([("source", ArtefactKinds.GitSnapshot)]);
        inputs.Outputs.Select(p => (p.Name, p.Kind, p.Many)).ShouldBe([("inputs", ArtefactKinds.TherionInputs, false)]);
    }

    [Fact]
    public void The_live_types_are_placed_sized_and_sandboxed_as_the_build_needs()
    {
        var compile = PipelineSteps.Find(PipelineSteps.TherionCompile)!;
        compile.Placement.ShouldBe(StepPlacements.TherionWorker);
        compile.Sandbox.ShouldBe(new StepSandbox("none", "read-only", "confined"));
        compile.ReuseIncludesToolVersion.ShouldBeTrue();
        compile.Inputs.Select(p => p.Name).ShouldBe(["source", "inputs"]);
        compile.Outputs.Select(p => (p.Name, p.Many, p.Optional)).ShouldBe([("config", false, false), ("outputs", true, false), ("log", false, true)]);

        var fetch = PipelineSteps.Find(PipelineSteps.GitFetch)!;
        (fetch.Placement, fetch.Reusable, fetch.Cancellable, fetch.Sandbox).ShouldBe((StepPlacements.Api, false, true, (StepSandbox?)null));

        var release = PipelineSteps.Find(PipelineSteps.ReleaseRecord)!;
        (release.Placement, release.Reusable, release.Cancellable, release.Sandbox).ShouldBe((StepPlacements.Api, true, false, (StepSandbox?)null));
        compile.InputsByReference.ShouldBeFalse();
    }

    [Theory]
    [InlineData("therion.compile@3", true, "therion.compile", 3)]
    [InlineData("a.b-c@9999", true, "a.b-c", 9999)]
    [InlineData("therion.compile@0", false, "", 0)]
    [InlineData("therion.compile@10000", false, "", 0)]
    [InlineData("therion@2", false, "", 0)]
    [InlineData("Therion.compile@2", false, "", 0)]
    [InlineData("therion.compile", false, "", 0)]
    [InlineData(null, false, "", 0)]
    public void A_type_name_is_split_only_when_it_is_of_the_form(string? name, bool parsed, string id, int version)
    {
        StepTypeName.TryParse(name, out var readId, out var readVersion).ShouldBe(parsed);
        (readId, readVersion).ShouldBe((id, version));
    }

    [Theory]
    [InlineData("api", null)]
    [InlineData("worker:therion", "therion")]
    [InlineData("worker:", null)]
    public void A_placement_names_the_capability_it_asks_of_a_worker(string placement, string? capability) =>
        StepPlacements.CapabilityOf(placement).ShouldBe(capability);
}

/// <summary>What a sandbox profile asks of a runner, each requirement against each capability.</summary>
public class SandboxRequirementsTests
{
    private static RunnerCapabilities All(string protection = "copy") =>
        new(true, true, NetworkIsolation: true, ResourceLimits: true, Confined: true, PerJobIsolation: true, false, protection, 0, 0, null);

    [Fact]
    public void No_profile_asks_nothing() =>
        SandboxRequirements.Unmet(null, All() with { NetworkIsolation = false, Confined = false, InputProtection = "none" }).ShouldBeEmpty();

    [Fact]
    public void No_network_needs_network_isolation()
    {
        var profile = new StepSandbox("none", "read-only");
        SandboxRequirements.Unmet(profile, All()).ShouldBeEmpty();
        SandboxRequirements.Unmet(profile, All() with { NetworkIsolation = false }).ShouldBe(["no network"]);
        SandboxRequirements.Unmet(new StepSandbox("egress", "read-only"), All() with { NetworkIsolation = false }).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("copy")]
    [InlineData("bind")]
    public void Read_only_inputs_are_met_by_either_protection(string protection) =>
        SandboxRequirements.Unmet(new StepSandbox("egress", "read-only"), All(protection)).ShouldBeEmpty();

    [Fact]
    public void Confinement_needs_confinement_and_resource_limits_and_per_job_isolation_needs_both_and_more()
    {
        var confined = new StepSandbox("egress", "read-only", "confined");
        SandboxRequirements.Unmet(confined, All() with { PerJobIsolation = false }).ShouldBeEmpty();
        SandboxRequirements.Unmet(confined, All() with { Confined = false }).ShouldBe(["confinement"]);
        SandboxRequirements.Unmet(confined, All() with { ResourceLimits = false }).ShouldBe(["resource limits"]);

        var perJob = new StepSandbox("egress", "read-only", "per-job");
        SandboxRequirements.Unmet(perJob, All()).ShouldBeEmpty();
        SandboxRequirements.Unmet(perJob, All() with { PerJobIsolation = false }).ShouldBe(["isolation from other jobs"]);
        SandboxRequirements.Unmet(perJob, All() with { Confined = false, PerJobIsolation = false })
            .ShouldBe(["confinement", "isolation from other jobs"]);
    }

    [Fact]
    public void The_compile_steps_profile_is_met_by_a_confined_compiler_without_per_job_isolation()
    {
        var compile = PipelineSteps.Find(PipelineSteps.TherionCompile)!.Sandbox;
        SandboxRequirements.Unmet(compile, All() with { PerJobIsolation = false }).ShouldBeEmpty();
        SandboxRequirements.Unmet(compile, All() with { Confined = false, NetworkIsolation = false, ResourceLimits = false })
            .ShouldBe(["no network", "confinement", "resource limits"]);
    }
}
