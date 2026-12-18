// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using SilexGis.Domain.Json;
using SilexGis.Domain.Pipelines;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>Step types and plans made up for the engine's rules: a diamond of the tests' own types after the real fetch.</summary>
internal static class PlanFixtures
{
    public const string Placement = "worker:test";

    public const string Blob = "test.blob";

    public const string Commit = "0123456789abcdef0123456789abcdef01234567";

    public static IStepType Fetch { get; } = PipelineSteps.Find(PipelineSteps.GitFetch)!;

    public static TestStepType Make { get; } = new("test.make", [new StepPort("source", ArtefactKinds.GitSnapshot)]);

    public static TestStepType Join { get; } = new("test.join", [new StepPort("left", Blob), new StepPort("right", Blob)]);

    public static TestStepType Sandboxed { get; } = new(
        "test.sandboxed", [new StepPort("source", ArtefactKinds.GitSnapshot)], new StepSandbox("none", "read-only", "confined"));

    public static IStepType? Find(string name) =>
        new[] { Fetch, Make, Join, Sandboxed }.FirstOrDefault(t => StepTypeName.Of(t) == name) ?? PipelineSteps.Find(name);

    /// <summary><c>fetch</c> feeds <c>a</c> and <c>b</c>, which feed <c>c</c>.</summary>
    public static RunPlan Diamond() => Plan(
        Step("fetch", Fetch, [], [], new Dictionary<string, object?> { ["ref"] = "refs/heads/main", ["commit"] = Commit }),
        Step("a", Make, ["fetch"], [new("source", "fetch", "source")]),
        Step("b", Make, ["fetch"], [new("source", "fetch", "source")]),
        Step("c", Join, ["a", "b"], [new("left", "a", "out"), new("right", "b", "out")]));

    public static RunPlan Plan(params RunPlanStep[] steps) => new(
        RunPlan.CurrentSchema,
        new RunPlanIdentity(Guid.CreateVersion7(), "refs/heads/main", Commit, new string('d', 64), Id: Guid.CreateVersion7(),
            Kind: PipelineDefinition.TherionProjectKind, DefinitionSource: "project"),
        steps);

    public static RunPlanStep Step(
        string id, IStepType type, IReadOnlyList<string> dependsOn, IReadOnlyList<StepInputRef> inputs, Dictionary<string, object?>? parameters = null)
    {
        var element = JsonSerializer.SerializeToElement(parameters ?? new Dictionary<string, object?> { ["step"] = id });
        return new RunPlanStep(
            id,
            StepTypeName.Of(type),
            dependsOn,
            type.Placement,
            element,
            type.Sandbox,
            CanonicalJson.Hash(element),
            new StepRunnerSpec(StepRunnerSpec.Service, StepPlacements.CapabilityOf(type.Placement)),
            inputs,
            [.. type.Outputs.Select(p => new StepOutputSpec(p.Name, p.Kind, p.Many))],
            new StepResources(type.ResourceClass, 60),
            type.Cancellable);
    }

    internal sealed class TestStepType(string id, IReadOnlyList<StepPort> inputs, StepSandbox? sandbox = null) : IStepType
    {
        public string Id => id;

        public int Version => 1;

        public string DisplayName => id;

        public string Placement => PlanFixtures.Placement;

        public IReadOnlyList<StepPort> Inputs => inputs;

        public IReadOnlyList<StepPort> Outputs { get; } = [new("out", Blob)];

        public string ParameterSchemaJson => """{"type":"object","additionalProperties":false}""";

        public string ResourceClass => StepResourceClasses.Small;

        public TimeSpan DefaultTimeout => TimeSpan.FromMinutes(1);

        public bool Cancellable => true;

        public bool Reusable => true;

        public bool ReuseIncludesToolVersion { get; init; }

        public StepSandbox? Sandbox => sandbox;
    }
}
