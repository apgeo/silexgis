// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using System.Text.RegularExpressions;
using SilexGis.Domain.Surveys;

namespace SilexGis.Domain.Pipelines;

/// <summary>Where a step runs: inside the application, or on a worker offering a capability.</summary>
public static class StepPlacements
{
    public const string Api = "api";

    public const string TherionWorker = "worker:therion";

    private const string WorkerPrefix = "worker:";

    /// <summary>The capability a placement asks of a worker — <c>therion</c> for <c>worker:therion</c> — or null for <c>api</c>.</summary>
    public static string? CapabilityOf(string placement) =>
        placement.StartsWith(WorkerPrefix, StringComparison.Ordinal) && placement.Length > WorkerPrefix.Length
            ? placement[WorkerPrefix.Length..]
            : null;
}

/// <summary>How much of a machine a step is expected to take.</summary>
public static class StepResourceClasses
{
    /// <summary>Seconds, little memory.</summary>
    public const string Small = "small";

    /// <summary>Minutes, up to the compiler's memory cap.</summary>
    public const string Medium = "medium";

    /// <summary>Reserved.</summary>
    public const string Large = "large";

    /// <summary>Reserved.</summary>
    public const string Gpu = "gpu";
}

/// <summary>One named input or output of a step type.</summary>
/// <param name="Name">The port's name, unique among the type's inputs or among its outputs.</param>
/// <param name="Kind">What it carries (<see cref="ArtefactKinds"/>); an input takes only an output of the same kind.</param>
/// <param name="Many">The port carries any number of files, not one.</param>
/// <param name="Optional">A step may run without it (an input), or end without writing it (an output).</param>
/// <param name="InKey">
/// Whether an input port's files are part of the step's reuse key. False only for a port whose
/// files the step is handed but whose bearing on the result another input already states: the
/// commit's snapshot for a compile keyed on the list of what the build reads.
/// </param>
public sealed record StepPort(string Name, string Kind, bool Many = false, bool Optional = false, bool InKey = true);

/// <summary>What a step is allowed while it runs, and what its runner must be able to hold it to.</summary>
/// <param name="Network">Whether it may reach the network: <c>none</c> or <c>egress</c>.</param>
/// <param name="Inputs">How it sees its inputs: <c>read-only</c>.</param>
/// <param name="Isolation">How far it is fenced off: null, <c>confined</c> (it can reach nothing but what it is given) or <c>per-job</c> (not even another job's files on the same runner).</param>
public sealed record StepSandbox(string Network, string Inputs, string? Isolation = null)
{
    public const string NoNetwork = "none";

    public const string Egress = "egress";

    public const string ReadOnlyInputs = "read-only";

    public const string Confined = "confined";

    public const string PerJob = "per-job";
}

/// <summary>
/// A unit of a pipeline: what it takes, what it makes, where it runs and what its parameters may
/// be. A definition, not a run. Listed in <see cref="PipelineSteps.All"/>; never discovered or loaded.
/// </summary>
public interface IStepType
{
    /// <summary><c>tool.verb</c>, lower case: <c>therion.compile</c>.</summary>
    string Id { get; }

    /// <summary>Raised when parameters, ports or meaning change.</summary>
    int Version { get; }

    /// <summary>English; the client translates by <see cref="Id"/>.</summary>
    string DisplayName { get; }

    /// <summary>Where it runs (<see cref="StepPlacements"/>).</summary>
    string Placement { get; }

    IReadOnlyList<StepPort> Inputs { get; }

    IReadOnlyList<StepPort> Outputs { get; }

    /// <summary>JSON Schema 2020-12 of the parameters, an object with <c>additionalProperties: false</c>.</summary>
    string ParameterSchemaJson { get; }

    /// <summary><see cref="StepResourceClasses"/>.</summary>
    string ResourceClass { get; }

    /// <summary>The timeout a plan gives the step when nothing about the installation says otherwise.</summary>
    TimeSpan DefaultTimeout { get; }

    /// <summary>Whether it can be stopped midway without leaving a half-written record.</summary>
    bool Cancellable { get; }

    /// <summary>Whether an equal earlier result may stand in for running it.</summary>
    bool Reusable { get; }

    /// <summary>Whether the runner's tool version is part of the reuse key.</summary>
    bool ReuseIncludesToolVersion { get; }

    /// <summary>
    /// Whether the tool versions of the steps it takes inputs from are part of the reuse key: for a
    /// step that records which tool made what it was given, so a reused result never names an older
    /// tool than the one that made this run's inputs.
    /// </summary>
    bool ReuseIncludesInputToolVersions => false;

    /// <summary>What it is allowed; null for a step that runs nothing of the repository's.</summary>
    StepSandbox? Sandbox { get; }

    /// <summary>Named by old runs only; never planned, never dispatched.</summary>
    bool Retired => false;

    /// <summary>
    /// The output ports whose files a later run of the same key is compared on: when two runs of
    /// equal keys made different files there, the step is not repeatable, which the run notes.
    /// </summary>
    IReadOnlyList<string> CanaryPorts => [];
}

/// <summary>The <c>id@version</c> name a plan and a step row give a step type.</summary>
public static partial class StepTypeName
{
    public static string Of(IStepType type) => $"{type.Id}@{type.Version}";

    /// <summary>Splits <c>id@version</c>; false for anything that is not one.</summary>
    public static bool TryParse(string? name, out string id, out int version)
    {
        id = string.Empty;
        version = 0;
        if (name is null || !Pattern().IsMatch(name))
        {
            return false;
        }

        var at = name.LastIndexOf('@');
        id = name[..at];
        version = int.Parse(name.AsSpan(at + 1), System.Globalization.CultureInfo.InvariantCulture);
        return true;
    }

    [GeneratedRegex("^[a-z][a-z0-9]*(\\.[a-z][a-z0-9-]*)+@[1-9][0-9]{0,3}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}

/// <summary>What an artefact holds; an input port takes only an output of the same kind.</summary>
public static class ArtefactKinds
{
    /// <summary>One tar of a commit, as <c>git archive</c> wrote it.</summary>
    public const string GitSnapshot = "git.snapshot";

    /// <summary>The commit's <c>silexgis.pipeline.yaml</c>.</summary>
    public const string PipelineFile = "pipeline.file";

    /// <summary>The build's generated configuration, written by the compile runner.</summary>
    public const string TherionConfig = "therion.config";

    /// <summary>One file Therion wrote.</summary>
    public const string TherionOutput = "therion.output";

    public const string TherionLog = "therion.log";

    /// <summary>The list of every file a Therion build reads, with its hash (<c>silexgis/therion-inputs@1</c>).</summary>
    public const string TherionInputs = "therion.inputs";
}

/// <summary>
/// Every step type this version knows, the live ones and the retired ones old runs name.
/// Defined in code and listed, never discovered.
/// </summary>
public static class PipelineSteps
{
    /// <summary>The catalogue, in a fixed order: the live types, then the retired ones.</summary>
    public static IReadOnlyList<IStepType> All { get; } =
    [
        new GitFetchStepType(),
        new TherionInputsStepType(),
        new TherionCompileStepType(),
        new IngestUploadStepType(),
        new IngestArchiveStepType(),
        new RetiredStepType("git.fetch", 1, "Fetch the commit", StepPlacements.Api),
        new RetiredStepType("therion.compile", 1, "Compile with Therion", StepPlacements.TherionWorker),
        new RetiredStepType("ingest.upload", 1, "Import as a survey version", StepPlacements.Api),
        new RetiredStepType("therion.compile", 2, "Compile with Therion", StepPlacements.TherionWorker),
        new RetiredStepType("ingest.upload", 2, "Import as a survey version", StepPlacements.Api),
    ];

    private static readonly Dictionary<string, IStepType> ByName =
        All.ToDictionary(StepTypeName.Of, StringComparer.Ordinal);

    /// <summary>The type named <c>id@version</c>, retired or not; null for a name no type has.</summary>
    public static IStepType? Find(string typeAtVersion) => ByName.GetValueOrDefault(typeAtVersion);

    public const string GitFetch = "git.fetch@2";

    public const string TherionInputs = "therion.inputs@1";

    public const string TherionCompile = "therion.compile@3";

    public const string IngestUpload = "ingest.upload@3";

    public const string IngestArchive = "ingest.archive@1";
}

/// <summary>
/// The seam through which the engine, the step job and the plan's checks look step types up.
/// Production: <see cref="PipelineStepCatalogue"/>; the executor tests: a list of types of their own.
/// </summary>
public interface IStepCatalogue
{
    IReadOnlyList<IStepType> All { get; }

    IStepType? Find(string typeAtVersion);
}

/// <summary>The catalogue of <see cref="PipelineSteps"/>.</summary>
public sealed class PipelineStepCatalogue : IStepCatalogue
{
    public IReadOnlyList<IStepType> All => PipelineSteps.All;

    public IStepType? Find(string typeAtVersion) => PipelineSteps.Find(typeAtVersion);
}

/// <summary><c>git.fetch@2</c>: the commit's files as one tar, and its pipeline file when it has one.</summary>
/// <remarks>
/// Not reusable through a reuse key: with no commit named, a key would say nothing about what was
/// fetched. The step short-cuts itself instead, naming the stored snapshot of a commit it has
/// already fetched.
/// </remarks>
internal sealed class GitFetchStepType : IStepType
{
    public string Id => "git.fetch";

    public int Version => 2;

    public string DisplayName => "Fetch the commit";

    public string Placement => StepPlacements.Api;

    public IReadOnlyList<StepPort> Inputs { get; } = [];

    public IReadOnlyList<StepPort> Outputs { get; } =
    [
        new("source", ArtefactKinds.GitSnapshot),
        new("definition", ArtefactKinds.PipelineFile, Optional: true),
    ];

    public string ParameterSchemaJson => StepParameterSchemas.GitFetch;

    public string ResourceClass => StepResourceClasses.Small;

    // Twice the default git timeout: the head is read and then the commit fetched, each bounded by it.
    public TimeSpan DefaultTimeout => TimeSpan.FromMinutes(10);

    public bool Cancellable => true;

    public bool Reusable => false;

    public bool ReuseIncludesToolVersion => false;

    public StepSandbox? Sandbox => null;
}

/// <summary>
/// <c>therion.inputs@1</c>: the list of every file the build reads, found by reading what the
/// configuration mentions, with each file's hash — what the compile's reuse key is made of.
/// </summary>
/// <remarks>
/// Not reusable, so it runs on every build: a list kept from an earlier build would carry the
/// reading rules of the version that wrote it. It runs nothing of the repository's and only reads
/// text, so it needs no sandbox.
/// </remarks>
internal sealed class TherionInputsStepType : IStepType
{
    public string Id => "therion.inputs";

    public int Version => 1;

    public string DisplayName => "Find what the build reads";

    public string Placement => StepPlacements.Api;

    public IReadOnlyList<StepPort> Inputs { get; } = [new("source", ArtefactKinds.GitSnapshot)];

    public IReadOnlyList<StepPort> Outputs { get; } = [new("inputs", ArtefactKinds.TherionInputs)];

    public string ParameterSchemaJson => StepParameterSchemas.TherionInputs;

    public string ResourceClass => StepResourceClasses.Small;

    public TimeSpan DefaultTimeout => TimeSpan.FromMinutes(10);

    public bool Cancellable => true;

    public bool Reusable => false;

    public bool ReuseIncludesToolVersion => false;

    public StepSandbox? Sandbox => null;
}

/// <summary><c>therion.compile@3</c>: unpack the snapshot, write the build's configuration around the repository's own, compile.</summary>
/// <remarks>
/// Its reuse key holds the list of what the build reads and not the snapshot: a commit that
/// changes only files the build does not read compiles nothing.
/// </remarks>
internal sealed class TherionCompileStepType : IStepType
{
    public string Id => "therion.compile";

    public int Version => 3;

    public string DisplayName => "Compile with Therion";

    public string Placement => StepPlacements.TherionWorker;

    public IReadOnlyList<StepPort> Inputs { get; } =
    [
        new("source", ArtefactKinds.GitSnapshot, InKey: false),
        new("inputs", ArtefactKinds.TherionInputs),
    ];

    public IReadOnlyList<string> CanaryPorts { get; } = ["outputs"];

    public IReadOnlyList<StepPort> Outputs { get; } =
    [
        new("config", ArtefactKinds.TherionConfig),
        new("outputs", ArtefactKinds.TherionOutput, Many: true),
        new("log", ArtefactKinds.TherionLog, Optional: true),
    ];

    public string ParameterSchemaJson => StepParameterSchemas.TherionCompile;

    public string ResourceClass => StepResourceClasses.Medium;

    // The compiler's default timeout and the room the step needs beside it to unpack, write the
    // configuration and outlast the compiler client's own deadline; a plan gives the installation's.
    public TimeSpan DefaultTimeout => TimeSpan.FromSeconds(600 + 480);

    public bool Cancellable => true;

    public bool Reusable => true;

    public bool ReuseIncludesToolVersion => true;

    public StepSandbox? Sandbox { get; } = new(StepSandbox.NoNetwork, StepSandbox.ReadOnlyInputs, StepSandbox.Confined);
}

/// <summary><c>ingest.upload@3</c>: a compiled build as the next version of the project's survey.</summary>
/// <remarks>
/// Not cancellable: the import writes a survey version in several saves, and stopping between them
/// would leave a half-written one. Its key holds what the build read and what the compile made,
/// not the snapshot, so a commit that changes nothing the build reads imports nothing — as long as
/// the version the earlier import made is still the survey's newest.
/// </remarks>
internal sealed class IngestUploadStepType : IStepType
{
    public string Id => "ingest.upload";

    public int Version => 3;

    public string DisplayName => "Import as a survey version";

    public string Placement => StepPlacements.Api;

    public IReadOnlyList<StepPort> Inputs { get; } =
    [
        new("source", ArtefactKinds.GitSnapshot, InKey: false),
        new("inputs", ArtefactKinds.TherionInputs),
        new("config", ArtefactKinds.TherionConfig, Optional: true),
        new("outputs", ArtefactKinds.TherionOutput, Many: true, Optional: true),
        new("log", ArtefactKinds.TherionLog, Optional: true),
    ];

    public IReadOnlyList<StepPort> Outputs { get; } = [];

    public string ParameterSchemaJson => StepParameterSchemas.IngestUpload;

    public string ResourceClass => StepResourceClasses.Small;

    public TimeSpan DefaultTimeout => TimeSpan.FromMinutes(10);

    public bool Cancellable => false;

    public bool Reusable => true;

    public bool ReuseIncludesToolVersion => false;

    // The version records the compiler that made it; the same outputs from another compiler
    // version are another version, not a reuse of the old one.
    public bool ReuseIncludesInputToolVersions => true;

    public StepSandbox? Sandbox => null;
}

/// <summary>
/// <c>ingest.archive@1</c>: a build this installation cannot compile, archived as the next version
/// of the project's survey.
/// </summary>
/// <remarks>
/// A type of its own because it has nothing but the snapshot to be keyed on: without a compiler
/// there is no list of what the build reads, and the configuration may not even be there. So the
/// snapshot is in its key, and each new commit is a new version.
/// </remarks>
internal sealed class IngestArchiveStepType : IStepType
{
    public string Id => "ingest.archive";

    public int Version => 1;

    public string DisplayName => "Archive as a survey version";

    public string Placement => StepPlacements.Api;

    public IReadOnlyList<StepPort> Inputs { get; } = [new("source", ArtefactKinds.GitSnapshot)];

    public IReadOnlyList<StepPort> Outputs { get; } = [];

    public string ParameterSchemaJson => StepParameterSchemas.IngestArchive;

    public string ResourceClass => StepResourceClasses.Small;

    public TimeSpan DefaultTimeout => TimeSpan.FromMinutes(10);

    public bool Cancellable => false;

    public bool Reusable => true;

    public bool ReuseIncludesToolVersion => false;

    public StepSandbox? Sandbox => null;
}

/// <summary>A type an earlier plan format named. Kept so old runs can be listed with a name; never planned or run.</summary>
internal sealed class RetiredStepType(string id, int version, string displayName, string placement) : IStepType
{
    public string Id => id;

    public int Version => version;

    public string DisplayName => displayName;

    public string Placement => placement;

    public IReadOnlyList<StepPort> Inputs { get; } = [];

    public IReadOnlyList<StepPort> Outputs { get; } = [];

    public string ParameterSchemaJson => StepParameterSchemas.Retired;

    public string ResourceClass => StepResourceClasses.Small;

    public TimeSpan DefaultTimeout => TimeSpan.Zero;

    public bool Cancellable => false;

    public bool Reusable => false;

    public bool ReuseIncludesToolVersion => false;

    public StepSandbox? Sandbox => null;

    public bool Retired => true;
}

/// <summary>The parameter schemas of the catalogue's types, as JSON Schema 2020-12 text.</summary>
internal static class StepParameterSchemas
{
    private const string Draft = "https://json-schema.org/draft/2020-12/schema";

    private const string Commit = "^([0-9a-f]{40}|[0-9a-f]{64})" + PipelineNames.EndOfText;

    // The build's settings, as the compile takes them and the import records them. Declared before
    // the schemas that use them: static fields are set in the order they are written.
    private static readonly Dictionary<string, object> ThconfigProperty = new()
    {
        ["type"] = "string", ["minLength"] = 1, ["maxLength"] = PipelineDefinition.MaxPathLength,
    };

    private static readonly Dictionary<string, object> ScaleProperty = new()
    {
        ["type"] = "integer", ["minimum"] = PipelineDefinition.MinScale, ["maximum"] = PipelineDefinition.MaxScale,
    };

    // The export names are written from the catalogue itself, so the schema cannot drift from it.
    private static readonly Dictionary<string, object> ExportsProperty = new()
    {
        ["type"] = "array",
        ["minItems"] = 1,
        ["maxItems"] = 32,
        ["uniqueItems"] = true,
        ["items"] = new Dictionary<string, object> { ["enum"] = SurveyOutputs.Catalogue.ToArray() },
    };

    // A target's id is a name of the pipeline file's one grammar.
    private static readonly Dictionary<string, object> TargetIdProperty = new()
    {
        ["type"] = "string", ["minLength"] = 1, ["maxLength"] = PipelineNames.MaxLength, ["pattern"] = PipelineNames.Pattern,
    };

    // An output's id is a name, or the catalogue name of an export the file gave by its short name.
    private static readonly Dictionary<string, object> OutputIdsProperty = new()
    {
        ["type"] = "object",
        ["propertyNames"] = new Dictionary<string, object> { ["enum"] = SurveyOutputs.Catalogue.ToArray() },
        ["additionalProperties"] = new Dictionary<string, object>
        {
            ["anyOf"] = new object[]
            {
                new Dictionary<string, object>
                {
                    ["type"] = "string", ["minLength"] = 1, ["maxLength"] = PipelineNames.MaxLength, ["pattern"] = PipelineNames.Pattern,
                },
                new Dictionary<string, object> { ["enum"] = SurveyOutputs.Catalogue.ToArray() },
            },
        },
    };

    public static readonly string GitFetch = Write(new Dictionary<string, object>
    {
        ["$schema"] = Draft,
        ["type"] = "object",
        ["additionalProperties"] = false,
        ["required"] = new[] { "ref" },
        ["properties"] = new Dictionary<string, object>
        {
            ["ref"] = new Dictionary<string, object> { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = 300 },
            // Absent or null: build the branch's head.
            ["commit"] = new Dictionary<string, object> { ["type"] = new[] { "string", "null" }, ["pattern"] = Commit },
        },
    });

    public static readonly string TherionCompile = Write(new Dictionary<string, object>
    {
        ["$schema"] = Draft,
        ["type"] = "object",
        ["additionalProperties"] = false,
        ["required"] = new[] { "target", "thconfig", "scale", "exports", "outputIds" },
        ["properties"] = new Dictionary<string, object>
        {
            ["target"] = TargetIdProperty,
            ["thconfig"] = ThconfigProperty,
            ["scale"] = ScaleProperty,
            // False: the scale is the installation's default, and the project's own layout's
            // scale is drawn at instead when its configuration has one. Absent: given.
            ["scaleGiven"] = new Dictionary<string, object> { ["type"] = "boolean" },
            ["exports"] = ExportsProperty,
            ["outputIds"] = OutputIdsProperty,
        },
    });

    // Everything the reader is given that shapes the two configurations a build writes, so two
    // builds that differ only there never share a list.
    public static readonly string TherionInputs = Write(new Dictionary<string, object>
    {
        ["$schema"] = Draft,
        ["type"] = "object",
        ["additionalProperties"] = false,
        ["required"] = new[] { "thconfig", "scale", "scaleGiven", "exports" },
        ["properties"] = new Dictionary<string, object>
        {
            ["thconfig"] = ThconfigProperty,
            ["scale"] = ScaleProperty,
            ["scaleGiven"] = new Dictionary<string, object> { ["type"] = "boolean" },
            ["exports"] = ExportsProperty,
            // True: the build is keyed on the whole commit whatever the reading finds, so every
            // commit compiles and makes a version.
            ["everyCommit"] = new Dictionary<string, object> { ["type"] = "boolean" },
        },
    });

    public static readonly string IngestUpload = Write(new Dictionary<string, object>
    {
        ["$schema"] = Draft,
        ["type"] = "object",
        ["additionalProperties"] = false,
        ["required"] = new[] { "into", "mode", "thconfig", "scale", "exports", "outputIds" },
        ["properties"] = new Dictionary<string, object>
        {
            ["into"] = new Dictionary<string, object> { ["const"] = "survey-upload" },
            ["mode"] = new Dictionary<string, object> { ["const"] = "compiled" },
            ["target"] = new Dictionary<string, object>
            {
                ["anyOf"] = new object[] { new Dictionary<string, object> { ["type"] = "null" }, TargetIdProperty },
            },
            ["thconfig"] = ThconfigProperty,
            ["scale"] = ScaleProperty,
            ["exports"] = ExportsProperty,
            ["outputIds"] = OutputIdsProperty,
        },
    });

    // The version an archive makes records the configuration and the scale the project names,
    // though nothing is compiled with them.
    public static readonly string IngestArchive = Write(new Dictionary<string, object>
    {
        ["$schema"] = Draft,
        ["type"] = "object",
        ["additionalProperties"] = false,
        ["required"] = new[] { "into", "mode" },
        ["properties"] = new Dictionary<string, object>
        {
            ["into"] = new Dictionary<string, object> { ["const"] = "survey-upload" },
            ["mode"] = new Dictionary<string, object> { ["const"] = "archive" },
            ["target"] = new Dictionary<string, object>
            {
                ["anyOf"] = new object[] { new Dictionary<string, object> { ["type"] = "null" }, TargetIdProperty },
            },
            ["thconfig"] = ThconfigProperty,
            ["scale"] = ScaleProperty,
        },
    });

    // A retired type is never planned, so nothing is ever valid against its schema.
    public static readonly string Retired = Write(new Dictionary<string, object>
    {
        ["$schema"] = Draft,
        ["type"] = "object",
        ["additionalProperties"] = false,
        ["maxProperties"] = 0,
    });

    private static string Write(Dictionary<string, object> schema) => JsonSerializer.Serialize(schema);
}
