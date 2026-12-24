// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace SilexGis.Domain.Pipelines;

/// <summary>
/// What a step is told when it starts: <c>ctl/request.json</c> in its attempt's folder, written by
/// the engine last, through a temporary name.
/// </summary>
/// <param name="Schema"><see cref="StepContract.RequestSchema"/>.</param>
/// <param name="AttemptId">The attempt; the result must name it.</param>
/// <param name="RunId">The run.</param>
/// <param name="StepId">The step's id in the plan.</param>
/// <param name="Type">The step's type, <c>id@version</c>.</param>
/// <param name="Attempt">The attempt's number, from 1.</param>
/// <param name="Parameters">The plan's parameters for the step.</param>
/// <param name="Inputs">Every input file, under <c>in/</c>.</param>
/// <param name="Outputs">The output ports the step may write.</param>
/// <param name="TimeoutSeconds">How long it may run.</param>
/// <param name="Sandbox">What it is allowed, when its type runs anything of the repository's.</param>
/// <param name="Limits">How much it may write.</param>
/// <param name="SourceDateEpoch">
/// The time tools stamp their outputs with, in Unix seconds: the commit's, or the run's creation when
/// the commit's cannot be used. The engine always sets it, the same for every attempt of a run.
/// </param>
public sealed record StepRequest(
    string Schema,
    Guid AttemptId,
    Guid RunId,
    string StepId,
    string Type,
    int Attempt,
    JsonElement Parameters,
    IReadOnlyList<StepRequestInput> Inputs,
    IReadOnlyList<StepOutputSpec> Outputs,
    int TimeoutSeconds,
    StepSandbox? Sandbox,
    StepLimits Limits,
    long? SourceDateEpoch);

/// <summary>One input file of a step.</summary>
/// <param name="Port">The input port it is given on.</param>
/// <param name="Kind">What it holds (<see cref="ArtefactKinds"/>).</param>
/// <param name="Path">Its path relative to <c>in/&lt;port&gt;/</c>.</param>
/// <param name="Sha256">Its content's hash.</param>
/// <param name="SizeBytes">Its size.</param>
public sealed record StepRequestInput(string Port, string Kind, string Path, string Sha256, long SizeBytes);

/// <summary>How much a step may write: one file, all of them together, and how many.</summary>
public sealed record StepLimits(long MaxOutputBytes, long MaxOutputFileBytes, int MaxOutputFiles)
{
    /// <summary>What a repository's snapshot may take beside its files' own bytes: the archive's headers.</summary>
    public const long SnapshotHeadroomBytes = 16L * 1024 * 1024;
}

/// <summary>
/// What a step says of how it ended: <c>out/result.json</c>, written by the step last, by renaming
/// <c>result.json.part</c> — or handed back as an object by a runner that holds it as one.
/// </summary>
/// <param name="Schema"><see cref="StepContract.ResultSchema"/>.</param>
/// <param name="AttemptId">The attempt it is the result of.</param>
/// <param name="Status"><c>ok</c>, <c>failed</c>, <c>refused</c> or <c>cancelled</c>.</param>
/// <param name="ErrorCode">A stable code for why it did not end well; taken only when it is of the codes' form.</param>
/// <param name="Message">The step's own words; written to the step's log, never shown as the step's error.</param>
/// <param name="Outputs">Every file it wrote that is an output, under <c>out/</c>.</param>
/// <param name="Tool">The tool it ran and its version.</param>
/// <param name="Data">Anything else it reports, as an object.</param>
public sealed record StepResult(
    string Schema,
    Guid AttemptId,
    string Status,
    string? ErrorCode,
    string? Message,
    IReadOnlyList<StepResultOutput> Outputs,
    StepTool? Tool,
    JsonElement? Data);

/// <summary>One output file a result names.</summary>
/// <param name="Port">The output port it is written on.</param>
/// <param name="Path">Its path relative to <c>out/</c>, in normal form.</param>
/// <param name="Sha256">Its content's hash, as the step computed it; the engine computes its own and compares.</param>
/// <param name="SizeBytes">Its size, as the step counted it.</param>
/// <param name="OutputId">The output it is, by the pipeline file's id for it.</param>
public sealed record StepResultOutput(string Port, string Path, string Sha256, long SizeBytes, string? OutputId = null);

/// <summary>A tool and its version, such as <c>therion</c> and <c>6.3.4</c>.</summary>
/// <param name="Name">The tool.</param>
/// <param name="Version">Its version.</param>
/// <param name="Environment">
/// A fingerprint of the programs the tool runs besides itself, where the runner knows one: two
/// results of one tool version made among different programs are not the same result.
/// </param>
public sealed record StepTool(string Name, string Version, string? Environment = null);

/// <summary>How far a step has got; reported through <see cref="IProgress{T}"/>, an object, not a file.</summary>
/// <param name="AttemptId">The attempt.</param>
/// <param name="Fraction">How far, from 0 to 1.</param>
/// <param name="Message">The English words for the stage.</param>
/// <param name="At">When.</param>
/// <param name="Code">The stage, from <see cref="StepProgressCodes"/>; the client words it in the reader's language.</param>
public sealed record StepProgress(Guid AttemptId, double? Fraction, string? Message, DateTimeOffset At, string? Code = null);

/// <summary>The fixed names and bounds of the step contract.</summary>
public static partial class StepContract
{
    public const string RequestSchema = "silexgis/step-request@1";

    public const string ResultSchema = "silexgis/step-result@1";

    public const string StatusOk = "ok";

    public const string StatusFailed = "failed";

    public const string StatusRefused = "refused";

    public const string StatusCancelled = "cancelled";

    public const string ControlFolder = "ctl";

    public const string InputFolder = "in";

    public const string OutputFolder = "out";

    public const string WorkFolder = "work";

    public const string RequestFile = "request.json";

    public const string ResultFile = "result.json";

    public const string ResultPartFile = "result.json.part";

    public const string CancelFile = "cancel";

    public const string ResourcesSchema = "silexgis/step-resources@1";

    /// <summary>What a step that runs out of process and has no launcher may write into <c>out/</c>, by renaming <c>resources.json.part</c>.</summary>
    public const string ResourcesFile = "resources.json";

    public const string ResourcesPartFile = "resources.json.part";

    /// <summary>The most of <c>resources.json</c> that is read; a larger one is not read at all.</summary>
    public const int MaxResourcesBytes = 16 * 1024;

    public const string ProgressSchema = "silexgis/step-progress@1";

    /// <summary>Where a step that runs out of process says how far it has got: in <c>out/</c>, by renaming <see cref="ProgressPartFile"/>.</summary>
    public const string ProgressFile = "progress.json";

    public const string ProgressPartFile = "progress.json.part";

    /// <summary>The most of <c>progress.json</c> that is read; a larger one is not read at all.</summary>
    public const int MaxProgressBytes = 4096;

    /// <summary>The most of <c>result.json</c> the engine reads; a larger one is unreadable.</summary>
    public const int MaxResultBytes = 1024 * 1024;

    /// <summary>The most of a result's <c>data</c>, serialised, that is stored; more is an invalid result.</summary>
    public const int MaxDataBytes = 256 * 1024;

    /// <summary>The most output files one step may name: what fits in the result's read bound.</summary>
    public const int MaxOutputFiles = 2000;

    /// <summary>The most of a result's message written to the step's log.</summary>
    public const int MaxLoggedMessageLength = 1000;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string ToJson(StepRequest request) => JsonSerializer.Serialize(request, Json);

    public static string ToJson(StepResult result) => JsonSerializer.Serialize(result, Json);

    public static string ToJson(StepResourceSummary summary) => JsonSerializer.Serialize(summary, Json);

    public static string ToJson(StepProgressFile progress) => JsonSerializer.Serialize(progress, Json);

    /// <summary>A resource summary from its JSON text; null when it is not one. The schema is checked apart from this.</summary>
    public static StepResourceSummary? ParseResources(string json)
    {
        try
        {
            var summary = JsonSerializer.Deserialize<StepResourceSummary>(json, Json);
            return summary is { Schema: not null, Source: not null } ? summary : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>A progress file from its JSON text; null when it is not one. The schema is checked apart from this.</summary>
    public static StepProgressFile? ParseProgress(string json)
    {
        try
        {
            var progress = JsonSerializer.Deserialize<StepProgressFile>(json, Json);
            return progress is { Schema: not null } ? progress : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>A result from its JSON text; null when it is not one. The schema is checked apart from this.</summary>
    public static StepResult? ParseResult(string json)
    {
        try
        {
            var result = JsonSerializer.Deserialize<StepResult>(json, Json);
            return result is { Schema: not null, Status: not null, Outputs: not null } ? result with { Data = result.Data?.Clone() } : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>A request from its JSON text; null when it is not one.</summary>
    public static StepRequest? ParseRequest(string json)
    {
        try
        {
            var request = JsonSerializer.Deserialize<StepRequest>(json, Json);
            return request is { Schema: not null, Inputs: not null, Outputs: not null, Limits: not null }
                ? request with { Parameters = request.Parameters.Clone() }
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether a path relative to <c>out/</c> is one of the files the engine reads there itself — the
    /// result, the resources, the progress, and the names each is written under first — or lies in a
    /// folder of such a name, which would keep the file from being written. Whatever the case: some
    /// file systems do not tell <c>Result.json</c> from <c>result.json</c>.
    /// </summary>
    /// <remarks>
    /// For what arrives from another machine and is put into <c>out/</c> by the application: an
    /// uploaded output of such a name would be read as the engine's own file.
    /// </remarks>
    public static bool IsEngineFile(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var end = path.IndexOf('/', StringComparison.Ordinal);
        var first = end < 0 ? path : path[..end];
        return EngineFiles.Contains(first, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Every name <see cref="IsEngineFile"/> knows.</summary>
    public static IReadOnlyList<string> EngineFiles { get; } =
        [ResultFile, ResultPartFile, ResourcesFile, ResourcesPartFile, ProgressFile, ProgressPartFile];

    /// <summary>Whether a code a step gave is of the form SilexGIS's codes have, so it may be stored as the step's.</summary>
    public static bool IsUsableErrorCode(string? code) =>
        code is { Length: > 0 and <= 100 } && ErrorCodePattern().IsMatch(code);

    [GeneratedRegex("^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*)+\\z", RegexOptions.CultureInvariant)]
    private static partial Regex ErrorCodePattern();
}
