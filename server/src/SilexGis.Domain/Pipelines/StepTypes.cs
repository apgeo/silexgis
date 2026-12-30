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

    /// <summary>
    /// Whether what the step is handed tells exactly where a cave is, as a repository's commit does
    /// with its fixed points. Asked before a step of a protected cave leaves this server: a type
    /// that says no may go where one that says yes may not. True unless a type says otherwise.
    /// </summary>
    bool DisclosesExactLocation => true;

    /// <summary>Named by old runs only; never planned, never dispatched.</summary>
    bool Retired => false;

    /// <summary>
    /// Whether it is given its inputs as the rows that name them rather than as files: the engine
    /// copies none of them into its folder, and its reuse key names each input file with the step
    /// that made it. For a step that records what earlier steps made and reads none of it whole —
    /// several of which may give one port files of the same names, one per target.
    /// </summary>
    bool InputsByReference => false;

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

    /// <summary>What a build's checks found, as <c>silexgis/check-report@1</c>.</summary>
    public const string QualityReport = "quality.report";

    /// <summary>The one file a step the definition adds makes.</summary>
    public const string StepFile = "step.file";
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
        new ReleaseRecordStepType(),
        new JoinApplyStepType(),
        new QualityCheckStepType(),
        new FilesBundleStepType(),
        new SurveyLoopsStepType(),
        new RunShellStepType(),
        new RetiredStepType("git.fetch", 1, "Fetch the commit", StepPlacements.Api),
        new RetiredStepType("therion.compile", 1, "Compile with Therion", StepPlacements.TherionWorker),
        new RetiredStepType("ingest.upload", 1, "Import as a survey version", StepPlacements.Api),
        new RetiredStepType("therion.compile", 2, "Compile with Therion", StepPlacements.TherionWorker),
        new RetiredStepType("ingest.upload", 2, "Import as a survey version", StepPlacements.Api),
        new RetiredStepType("therion.compile", 3, "Compile with Therion", StepPlacements.TherionWorker),
        new RetiredStepType("ingest.upload", 3, "Import as a survey version", StepPlacements.Api),
        new RetiredStepType("ingest.archive", 1, "Archive as a survey version", StepPlacements.Api),
        new RetiredStepType("therion.compile", 4, "Compile with Therion", StepPlacements.TherionWorker),
    ];

    private static readonly Dictionary<string, IStepType> ByName =
        All.ToDictionary(StepTypeName.Of, StringComparer.Ordinal);

    /// <summary>The type named <c>id@version</c>, retired or not; null for a name no type has.</summary>
    public static IStepType? Find(string typeAtVersion) => ByName.GetValueOrDefault(typeAtVersion);

    public const string GitFetch = "git.fetch@2";

    public const string TherionInputs = "therion.inputs@1";

    public const string TherionCompile = "therion.compile@5";

    public const string ReleaseRecord = "release.record@1";

    public const string JoinApply = "join.apply@1";

    /// <summary>The checks of a build: its log and its model held to the limits the definition gives.</summary>
    public const string QualityCheck = "quality.check@1";

    /// <summary>One ZIP of a target's files, for a definition that adds the step.</summary>
    public const string FilesBundle = "files.bundle@1";

    /// <summary>A table of a target's closed loops, for a definition that adds the step.</summary>
    public const string SurveyLoops = "survey.loops@1";

    /// <summary>Commands in an image the operator chose, for a definition that adds the step.</summary>
    public const string RunShell = "run.shell@1";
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

/// <summary>
/// <c>therion.compile@5</c>: unpack the snapshot, write the build's configuration around the
/// repository's own — keeping that configuration's own exports when asked — compile, and take the
/// files of those exports asked for as outputs of their own. A shapefile export, which Therion writes
/// as a folder of files, is one output: an archive of them.
/// </summary>
/// <remarks>
/// Its reuse key holds the list of what the build reads and not the snapshot: a commit that
/// changes only files the build does not read compiles nothing. Whether the configuration's own
/// exports are kept, and which of their files are taken, are parameters, so in the key.
/// </remarks>
internal sealed class TherionCompileStepType : IStepType
{
    public string Id => "therion.compile";

    public int Version => 5;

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

/// <summary>
/// <c>release.record@1</c>: a build's result recorded as a release of its link — the files every
/// target's compile made, named by their hashes, with what the definition asks of each — and
/// nothing written to a cave.
/// </summary>
/// <remarks>
/// Not cancellable: the release, its manifest and the run's pointer to it are written together.
/// Its key holds what the compiles made and the parameters, not the snapshot, so a commit that
/// changes nothing a target reads records nothing new and points at the release that stands. In
/// archive mode it has only the snapshot to be keyed on, and each new commit is a new release.
/// </remarks>
internal sealed class ReleaseRecordStepType : IStepType
{
    public string Id => "release.record";

    public int Version => 1;

    public string DisplayName => "Record the release";

    public string Placement => StepPlacements.Api;

    public IReadOnlyList<StepPort> Inputs { get; } =
    [
        new("snapshot", ArtefactKinds.GitSnapshot, Optional: true),
        new("outputs", ArtefactKinds.TherionOutput, Many: true, Optional: true),
        new("log", ArtefactKinds.TherionLog, Many: true, Optional: true),

        // Given only by a plan with checks, so a build without any is keyed as it always was.
        new("checks", ArtefactKinds.QualityReport, Optional: true),
        new("files", ArtefactKinds.StepFile, Many: true, Optional: true),
    ];

    public IReadOnlyList<StepPort> Outputs { get; } = [];

    public string ParameterSchemaJson => StepParameterSchemas.ReleaseRecord;

    public string ResourceClass => StepResourceClasses.Small;

    public TimeSpan DefaultTimeout => TimeSpan.FromMinutes(10);

    public bool Cancellable => false;

    public bool Reusable => true;

    public bool ReuseIncludesToolVersion => false;

    // A release records the compiler that made its files; the same files from another compiler
    // version are another release, not the old one again.
    public bool ReuseIncludesInputToolVersions => true;

    // It reads the compiles' rows and each log from the store; every target's compile writes a log
    // of the same name, so its inputs could not even be laid out side by side as files.
    public bool InputsByReference => true;

    public StepSandbox? Sandbox => null;
}

/// <summary>
/// <c>quality.check@1</c>: judges a build by what its compiles left — each one's log and model —
/// against the limits of the definition's checks. A check that fails does not fail the step: the
/// build stands, its release says what was found, and it is not published by itself.
/// </summary>
internal sealed class QualityCheckStepType : IStepType
{
    public string Id => "quality.check";

    public int Version => 1;

    public string DisplayName => "Check the build";

    public string Placement => StepPlacements.Api;

    public IReadOnlyList<StepPort> Inputs { get; } =
    [
        new("outputs", ArtefactKinds.TherionOutput, Many: true, Optional: true),
        new("log", ArtefactKinds.TherionLog, Many: true, Optional: true),
    ];

    public IReadOnlyList<StepPort> Outputs { get; } = [new("report", ArtefactKinds.QualityReport)];

    public string ParameterSchemaJson => StepParameterSchemas.QualityCheck;

    public string ResourceClass => StepResourceClasses.Small;

    public TimeSpan DefaultTimeout => TimeSpan.FromMinutes(10);

    public bool Cancellable => true;

    // It costs little, and what it writes is what the release is keyed on.
    public bool Reusable => false;

    public bool ReuseIncludesToolVersion => false;

    // Every target's log has the same name, as the record step's inputs have.
    public bool InputsByReference => true;

    public StepSandbox? Sandbox => null;
}

/// <summary><c>files.bundle@1</c>: one ZIP of a target's outputs and of the files of earlier steps.</summary>
internal sealed class FilesBundleStepType : IStepType
{
    public string Id => Steps.ExtraSteps.Bundle;

    public int Version => 1;

    public string DisplayName => "Bundle the files";

    public string Placement => StepPlacements.Api;

    public IReadOnlyList<StepPort> Inputs { get; } =
    [
        new("outputs", ArtefactKinds.TherionOutput, Many: true, Optional: true),
        new("files", ArtefactKinds.StepFile, Many: true, Optional: true),
    ];

    public IReadOnlyList<StepPort> Outputs { get; } = [new("file", ArtefactKinds.StepFile)];

    public string ParameterSchemaJson => StepParameterSchemas.FilesBundle;

    public string ResourceClass => StepResourceClasses.Small;

    public TimeSpan DefaultTimeout => TimeSpan.FromMinutes(15);

    public bool Cancellable => true;

    // The same files give the same bytes, so an earlier bundle of them stands in.
    public bool Reusable => true;

    public bool ReuseIncludesToolVersion => false;

    public bool InputsByReference => true;

    public StepSandbox? Sandbox => null;
}

/// <summary><c>survey.loops@1</c>: a table of the closed loops a target's log lists, with their errors.</summary>
internal sealed class SurveyLoopsStepType : IStepType
{
    public string Id => Steps.ExtraSteps.Loops;

    public int Version => 1;

    public string DisplayName => "List the loops";

    public string Placement => StepPlacements.Api;

    public IReadOnlyList<StepPort> Inputs { get; } = [new("log", ArtefactKinds.TherionLog)];

    public IReadOnlyList<StepPort> Outputs { get; } = [new("file", ArtefactKinds.StepFile)];

    public string ParameterSchemaJson => StepParameterSchemas.SurveyLoops;

    public string ResourceClass => StepResourceClasses.Small;

    public TimeSpan DefaultTimeout => TimeSpan.FromMinutes(5);

    public bool Cancellable => true;

    // The same log gives the same bytes.
    public bool Reusable => true;

    public bool ReuseIncludesToolVersion => false;

    public bool InputsByReference => true;

    public StepSandbox? Sandbox => null;
}

/// <summary><c>run.shell@1</c>: commands in an image the operator chose, over a target's outputs and the files of earlier steps.</summary>
/// <remarks>
/// Placed on the application itself, which hands the commands to the command runner beside it: no
/// machine of anybody else's is ever sent them.
/// </remarks>
internal sealed class RunShellStepType : IStepType
{
    public string Id => Steps.ExtraSteps.Shell;

    public int Version => 1;

    public string DisplayName => "Run commands";

    public string Placement => StepPlacements.Api;

    public IReadOnlyList<StepPort> Inputs { get; } =
    [
        new("outputs", ArtefactKinds.TherionOutput, Many: true, Optional: true),
        new("files", ArtefactKinds.StepFile, Many: true, Optional: true),
    ];

    public IReadOnlyList<StepPort> Outputs { get; } = [new("file", ArtefactKinds.StepFile)];

    public string ParameterSchemaJson => StepParameterSchemas.RunShell;

    public string ResourceClass => StepResourceClasses.Small;

    // Its turn behind other repositories' commands included.
    public TimeSpan DefaultTimeout => TimeSpan.FromHours(3);

    public bool Cancellable => true;

    // Nobody can tell what commands depend on, and each run asks again whether they are allowed.
    public bool Reusable => false;

    public bool ReuseIncludesToolVersion => false;

    public bool InputsByReference => true;

    public StepSandbox? Sandbox => null;
}

/// <summary>
/// <c>join.apply@1</c>: the commit with a join's changed files in it, as one more snapshot of the same
/// kind, so that whatever reads or compiles a commit takes it unchanged.
/// </summary>
/// <remarks>
/// Its parameters name the join and the hash of its files, never a file or a station. Not reusable:
/// it copies files and is done in seconds, and what follows it is keyed on what it made.
/// </remarks>
internal sealed class JoinApplyStepType : IStepType
{
    public string Id => "join.apply";

    public int Version => 1;

    public string DisplayName => "Put the join into the commit";

    public string Placement => StepPlacements.Api;

    public IReadOnlyList<StepPort> Inputs { get; } = [new("source", ArtefactKinds.GitSnapshot)];

    public IReadOnlyList<StepPort> Outputs { get; } = [new("source", ArtefactKinds.GitSnapshot)];

    public string ParameterSchemaJson => StepParameterSchemas.JoinApply;

    public string ResourceClass => StepResourceClasses.Small;

    public TimeSpan DefaultTimeout => TimeSpan.FromMinutes(10);

    public bool Cancellable => true;

    public bool Reusable => false;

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

    // The build's settings, as the compile takes them and a release records them. Declared before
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
    // Empty for a target that names only files of its own exports and takes nothing of the catalogue.
    private static readonly Dictionary<string, object> ExportsProperty = new()
    {
        ["type"] = "array",
        ["minItems"] = 0,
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
    // An output's id: a name the file gives it, or the catalogue's name of an output it leaves unnamed.
    private static readonly Dictionary<string, object> OutputIdProperty = new()
    {
        ["anyOf"] = new object[]
        {
            TargetIdProperty,
            new Dictionary<string, object> { ["enum"] = SurveyOutputs.Catalogue.ToArray() },
        },
    };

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

    // The files of the configuration's own exports taken as outputs: each by its id, at its path
    // relative to the repository's root.
    private static readonly Dictionary<string, object> TakeProperty = new()
    {
        ["type"] = "array",
        ["maxItems"] = 32,
        ["items"] = new Dictionary<string, object>
        {
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["required"] = new[] { "id", "path" },
            ["properties"] = new Dictionary<string, object>
            {
                ["id"] = TargetIdProperty,
                ["path"] = ThconfigProperty,
            },
        },
    };

    // What publishing an output does, resolved: where it goes, under what title, whether a model
    // asks for the cave's current mark, how a plan is also laid on the map.
    private static readonly Dictionary<string, object> ResolvedPublishProperty = new()
    {
        ["type"] = "object",
        ["additionalProperties"] = false,
        ["required"] = new[] { "to", "current" },
        ["properties"] = new Dictionary<string, object>
        {
            ["to"] = new Dictionary<string, object>
            {
                ["enum"] = new[]
                {
                    Publishing.PublishDefaults.None, Publishing.PublishDefaults.Model, Publishing.PublishDefaults.Document,
                    Publishing.PublishDefaults.VectorLayer, Publishing.PublishDefaults.Data,
                },
            },
            ["title"] = new Dictionary<string, object> { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = 200 },
            ["current"] = new Dictionary<string, object> { ["type"] = "boolean" },
            ["placement"] = new Dictionary<string, object>
            {
                ["enum"] = new[] { Publishing.PublishDefaults.PlacementManual },
            },
            // For the survey's data: which kinds are read, every kind given.
            ["bind"] = new Dictionary<string, object>
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["required"] = new[] { "persons", "sessions", "entrances", "leads" },
                ["properties"] = new[] { "persons", "sessions", "entrances", "leads" }.ToDictionary(
                    k => k, _ => (object)new Dictionary<string, object> { ["enum"] = new[] { PipelineDataBind.Off, PipelineDataBind.Review } }),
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
        ["required"] = new[] { "target", "thconfig", "scale", "exports", "outputIds", "ownExports", "take" },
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
            // True: the configuration's own export commands are kept rather than turned into comments.
            ["ownExports"] = new Dictionary<string, object> { ["type"] = "boolean" },
            ["take"] = TakeProperty,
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
            // True: the copy of the configuration keeps its own exports. Absent: they are comments.
            ["ownExports"] = new Dictionary<string, object> { ["type"] = "boolean" },
        },
    });

    // The definition's checks as they were asked for. Each kind of finding a check counts is taken
    // from the catalogue, so the schema cannot drift from it.
    private static readonly Dictionary<string, object> ChecksProperty = new()
    {
        ["type"] = "array",
        ["minItems"] = 1,
        ["maxItems"] = Checks.PipelineChecks.MaxChecks,
        ["items"] = new Dictionary<string, object>
        {
            ["oneOf"] = Checks.PipelineChecks.Kinds.Select(check => (object)new Dictionary<string, object>
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["required"] = new[] { "uses" },
                ["properties"] = new Dictionary<string, object>
                {
                    ["uses"] = new Dictionary<string, object> { ["const"] = check.Key },
                    ["target"] = TargetIdProperty,
                    ["failOn"] = LimitsProperty(check.Value),
                    ["warnOn"] = LimitsProperty(check.Value),
                },
            }).ToArray(),
        },
    };

    private static Dictionary<string, object> LimitsProperty(IReadOnlyList<string> kinds) => new()
    {
        ["type"] = "object",
        ["additionalProperties"] = false,
        ["properties"] = kinds.ToDictionary(k => k, _ => (object)new Dictionary<string, object> { ["type"] = "number", ["minimum"] = 0 }),
    };

    public static readonly string QualityCheck = Write(new Dictionary<string, object>
    {
        ["$schema"] = Draft,
        ["type"] = "object",
        ["additionalProperties"] = false,
        ["required"] = new[] { "checks", "targets" },
        ["properties"] = new Dictionary<string, object>
        {
            ["checks"] = ChecksProperty,
            ["targets"] = new Dictionary<string, object>
            {
                ["type"] = "array", ["minItems"] = 1, ["maxItems"] = PipelineFileLimits.MostTargets, ["items"] = TargetIdProperty,
            },
        },
    });

    private static readonly Dictionary<string, object> StepFileProperty = new()
    {
        ["type"] = "string", ["minLength"] = 1, ["maxLength"] = 100,
        ["pattern"] = "^" + Steps.ExtraSteps.Folder + "[a-z][a-z0-9-]*\\.[a-z0-9]{1,8}" + PipelineNames.EndOfText,
    };

    // Without a list of outputs, every output of the target is given.
    public static readonly string FilesBundle = Write(new Dictionary<string, object>
    {
        ["$schema"] = Draft,
        ["type"] = "object",
        ["additionalProperties"] = false,
        ["required"] = new[] { "target", "file" },
        ["properties"] = new Dictionary<string, object>
        {
            ["target"] = TargetIdProperty,
            ["file"] = StepFileProperty,
            ["outputs"] = new Dictionary<string, object> { ["type"] = "array", ["maxItems"] = 32, ["items"] = OutputIdProperty },
        },
    });

    public static readonly string RunShell = Write(new Dictionary<string, object>
    {
        ["$schema"] = Draft,
        ["type"] = "object",
        ["additionalProperties"] = false,
        ["required"] = new[] { "target", "file", "image", "script" },
        ["properties"] = new Dictionary<string, object>
        {
            ["target"] = TargetIdProperty,
            ["file"] = StepFileProperty,
            ["outputs"] = new Dictionary<string, object> { ["type"] = "array", ["maxItems"] = 32, ["items"] = OutputIdProperty },
            ["image"] = TargetIdProperty,
            ["script"] = new Dictionary<string, object> { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = Steps.ExtraSteps.MaxScript },
            ["seconds"] = new Dictionary<string, object> { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = Steps.ExtraSteps.MaxSeconds },
        },
    });

    public static readonly string SurveyLoops = Write(new Dictionary<string, object>
    {
        ["$schema"] = Draft,
        ["type"] = "object",
        ["additionalProperties"] = false,
        ["required"] = new[] { "target", "file" },
        ["properties"] = new Dictionary<string, object> { ["target"] = TargetIdProperty, ["file"] = StepFileProperty },
    });

    // The stages of the definition, which the release keeps: a later file cannot change what an
    // earlier release was asked.
    private static readonly Dictionary<string, object> StagesProperty = new()
    {
        ["type"] = "array",
        ["minItems"] = 1,
        ["maxItems"] = Stages.StageRules.MaxStages,
        ["items"] = new Dictionary<string, object>
        {
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["required"] = new[] { "id", "who", "checks", "needs" },
            ["properties"] = new Dictionary<string, object>
            {
                ["id"] = TargetIdProperty,
                ["title"] = new Dictionary<string, object> { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = 80 },
                ["who"] = new Dictionary<string, object> { ["enum"] = new[] { Stages.StageRules.WhoPublish, Stages.StageRules.WhoBuild } },
                ["checks"] = new Dictionary<string, object> { ["enum"] = new[] { Stages.StageRules.ChecksPassed, Stages.StageRules.ChecksAny } },
                ["needs"] = new Dictionary<string, object> { ["type"] = "array", ["maxItems"] = 32, ["items"] = TargetIdProperty },
            },
        },
    };

    // A release records each target as it was built and what publishing each of its outputs does.
    public static readonly string ReleaseRecord = Write(new Dictionary<string, object>
    {
        ["$schema"] = Draft,
        ["type"] = "object",
        ["additionalProperties"] = false,
        ["required"] = new[] { "mode", "targets" },
        ["properties"] = new Dictionary<string, object>
        {
            ["mode"] = new Dictionary<string, object> { ["enum"] = new[] { "compiled", "archive" } },
            // Only for a build that was not compiled: the checks it asked for and that could not be made.
            ["checks"] = ChecksProperty,
            ["stages"] = StagesProperty,
            ["targets"] = new Dictionary<string, object>
            {
                ["type"] = "array",
                ["minItems"] = 1,
                ["maxItems"] = PipelineFileLimits.MostTargets,
                ["items"] = new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["additionalProperties"] = false,
                    ["required"] = new[] { "id", "thconfig", "scale", "outputs", "caveRecord" },
                    ["properties"] = new Dictionary<string, object>
                    {
                        ["id"] = TargetIdProperty,
                        ["thconfig"] = ThconfigProperty,
                        ["scale"] = ScaleProperty,
                        ["outputs"] = new Dictionary<string, object>
                        {
                            ["type"] = "array",
                            ["maxItems"] = 64 + Steps.ExtraSteps.MaxSteps,
                            ["items"] = new Dictionary<string, object>
                            {
                                ["type"] = "object",
                                ["additionalProperties"] = false,
                                ["required"] = new[] { "id", "publish" },
                                ["properties"] = new Dictionary<string, object>
                                {
                                    ["id"] = OutputIdProperty,
                                    ["export"] = new Dictionary<string, object> { ["enum"] = SurveyOutputs.Catalogue.ToArray() },
                                    ["fromThconfig"] = ThconfigProperty,
                                    // Made by the step of that name, after the compile.
                                    ["step"] = TargetIdProperty,
                                    ["publish"] = ResolvedPublishProperty,
                                },
                            },
                        },
                        ["caveRecord"] = new Dictionary<string, object>
                        {
                            ["type"] = "object",
                            ["additionalProperties"] = false,
                            ["required"] = new[] { "length", "depth" },
                            ["properties"] = new Dictionary<string, object>
                            {
                                ["length"] = new Dictionary<string, object> { ["enum"] = new[] { PipelineCaveRecord.Keep, PipelineCaveRecord.Update } },
                                ["depth"] = new Dictionary<string, object> { ["enum"] = new[] { PipelineCaveRecord.Keep, PipelineCaveRecord.Update } },
                            },
                        },
                    },
                },
            },
        },
    });

    public static readonly string JoinApply = Write(new Dictionary<string, object>
    {
        ["$schema"] = Draft,
        ["type"] = "object",
        ["additionalProperties"] = false,
        ["required"] = new[] { "join", "changeSet" },
        ["properties"] = new Dictionary<string, object>
        {
            ["join"] = new Dictionary<string, object> { ["type"] = "string", ["format"] = "uuid" },
            ["changeSet"] = new Dictionary<string, object> { ["type"] = "string", ["pattern"] = "^[0-9a-f]{64}" + PipelineNames.EndOfText },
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
