// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SilexGis.Domain.Pipelines.Workers;

/// <summary>
/// The build workers' protocol, version 1: its fixed names, its bounds and how its messages are
/// written. A worker calls the server and never the other way round.
/// </summary>
/// <remarks>
/// Every message has <c>protocol</c>. A receiver ignores members it does not know, so a member can be
/// added without raising the number; a change an older side would misread raises it. The documents a
/// message carries whole — a step's request, its result, its resources — are of the step contract,
/// whose schemas are closed. No message says anything about a cave, an account or a repository.
/// </remarks>
public static class WorkerProtocol
{
    /// <summary>The protocol this server and this worker speak.</summary>
    public const int Version = 1;

    /// <summary>The oldest protocol this server still answers.</summary>
    public const int MinVersion = 1;

    /// <summary>The header that carries the secret of the lease a task is held under.</summary>
    public const string LeaseHeader = "X-SilexGIS-Lease";

    /// <summary>
    /// The header a claim's answer carries the build's trace in, as a W3C trace context; absent when
    /// the build has none. The worker sends the same text back as <see cref="TraceParentHeader"/>.
    /// </summary>
    public const string TraceHeader = "traceresponse";

    /// <summary>The standard header a request names the trace it belongs to in.</summary>
    public const string TraceParentHeader = "traceparent";

    /// <summary>The header that carries an uploaded file's SHA-256, lower-case hex.</summary>
    public const string ContentHashHeader = "X-Content-SHA256";

    /// <summary>The most any message may be, unless said otherwise below.</summary>
    public const int MaxMessageBytes = 256 * 1024;

    public const int MaxHeartbeatBytes = 128 * 1024;

    public const int MaxCompleteBytes = 2 * 1024 * 1024;

    /// <summary>The most of an announcement that is kept, as JSON.</summary>
    public const int MaxAnnouncementBytes = 64 * 1024;

    /// <summary>The most log one heartbeat carries, in bytes of UTF-8, all its parts together.</summary>
    public const int MaxLogPieceBytes = 64 * 1024;

    /// <summary>The most uploads of one task open at once.</summary>
    public const int MaxOpenUploads = 2;

    /// <summary>The longest a claim may ask to be held.</summary>
    public const int MaxWaitSeconds = 60;

    // How far a worker has got with a task, as its heartbeats say.

    public const string PhaseFetching = "fetching";

    public const string PhaseRunning = "running";

    public const string PhaseUploading = "uploading";

    // What a heartbeat is answered.

    public const string ActionContinue = "continue";

    public const string ActionCancel = "cancel";

    /// <summary>The one reason a cancel gives today; a worker treats any reason alike.</summary>
    public const string ReasonCancelled = "cancelled";

    // Why a worker gives a task up.

    /// <summary>Not now: another attempt may do better.</summary>
    public const string FailTransient = "transient";

    /// <summary>It will not run the step on what it was given.</summary>
    public const string FailRefused = "refused";

    /// <summary>The step ended, and not everything it started could be confirmed ended.</summary>
    public const string FailUnsettled = "unsettled";

    /// <summary>The worker's own program went wrong.</summary>
    public const string FailCrashed = "crashed";

    // The two sides of a step's log, as a message names them.

    public const string StreamEngine = "engine";

    public const string StreamTool = "tool";

    // The codes the routes answer with. Stable: a worker acts on them.

    public const string Disabled = "pipeline_worker.disabled";

    public const string Unauthorized = "pipeline_worker.unauthorized";

    public const string InvalidMessage = "pipeline_worker.invalid_message";

    public const string ProtocolUnsupported = "pipeline_worker.protocol_unsupported";

    public const string TaskNotFound = "pipeline_worker.task_not_found";

    public const string NotHeld = "pipeline_worker.not_held";

    public const string InputNotListed = "pipeline_worker.input_not_listed";

    public const string OutputRefused = "pipeline_worker.output_refused";

    public const string OutputTooLarge = "pipeline_worker.output_too_large";

    public const string TooManyOutputs = "pipeline_worker.too_many_outputs";

    public const string TooManyUploads = "pipeline_worker.too_many_uploads";

    public const string ChecksumMismatch = "pipeline_worker.checksum_mismatch";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // A number written as text is not the number the schema asks for.
        NumberHandling = JsonNumberHandling.Strict,
        // The names the schemas ask about and no others, each at most once: read more loosely than it
        // is checked, a message could say one thing to the schema and another to the server.
        PropertyNameCaseInsensitive = false,
        AllowDuplicateProperties = false,
    };

    /// <summary>Whether this server answers a message of protocol <paramref name="protocol"/>.</summary>
    public static bool Speaks(int protocol) => protocol is >= MinVersion and <= Version;

    /// <summary>A message as its JSON text; members with no value are left out.</summary>
    public static string ToJson<T>(T message)
        where T : class => JsonSerializer.Serialize(message, message.GetType(), Json);

    /// <summary>How a message's text is taken apart for its schema: as <see cref="Parse{T}"/> reads it, a name given twice is no message.</summary>
    public static JsonDocumentOptions DocumentOptions => new() { AllowDuplicateProperties = false };

    /// <summary>A message from its JSON text; null when it is not one. The schema is checked apart from this.</summary>
    public static T? Parse<T>(string json)
        where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// An announcement as it was kept, read back; null when it cannot be read or a part of it is
    /// missing, which counts as none. It passed its schema before it was kept, and what is decided on
    /// it, every repository's builds among them, does not rest on that.
    /// </summary>
    public static WorkerAnnouncement? ParseKeptAnnouncement(string? json) =>
        json is not null
        && Parse<WorkerAnnouncement>(json) is
        {
            Software: not null, Capabilities: { } capabilities, Steps: { } steps, Runner.InputProtection: not null,
        } announcement
        && capabilities.All(c => c is not null)
        && steps.All(s => s is { Type: not null })
            ? announcement
            : null;
}

/// <summary>What a worker says of itself at each check-in and each claim.</summary>
/// <param name="Protocol">The protocol it speaks.</param>
/// <param name="Software">Its program and version, such as <c>silexgis-worker 0.1.0</c>.</param>
/// <param name="Capabilities">What it can do, such as <c>therion</c>.</param>
/// <param name="Steps">The step types it can run, version for version.</param>
/// <param name="Runner">What its runner can hold a step to, as the runner reports it.</param>
/// <param name="FreeDiskBytes">Free space where it works. Kept for its administrator to see; nothing is decided by it.</param>
/// <param name="Once">It takes one task and leaves.</param>
public record WorkerAnnouncement(
    int Protocol,
    string Software,
    IReadOnlyList<string> Capabilities,
    IReadOnlyList<WorkerStepSupport> Steps,
    WorkerRunnerReport Runner,
    long? FreeDiskBytes = null,
    bool Once = false);

/// <summary>One step type a worker can run.</summary>
/// <param name="Type"><c>id@version</c>.</param>
/// <param name="ToolVersion">The version of the tool it would run, one half of the reuse key's tool entry.</param>
/// <param name="ToolEnvironment">The fingerprint of the programs beside the tool, the other half.</param>
/// <param name="TimeoutSeconds">
/// The longest time limit of a step of this type the worker can honour whole. For a compile that is
/// its compiler's own limit and <see cref="PipelinePlanner.CompileAllowance"/> beside it, as a plan's
/// limit for a compile is made — not the compiler's limit alone.
/// </param>
public sealed record WorkerStepSupport(string Type, string? ToolVersion, string? ToolEnvironment, int TimeoutSeconds)
{
    /// <summary>The <c>tool</c> entry a reuse key made on this worker would have; null when it named no tool.</summary>
    [JsonIgnore]
    public string? ToolEntry => StepReuse.ToolEntry(ToolVersion, ToolEnvironment);
}

/// <summary>What a worker's runner says it can hold a step to: <see cref="RunnerCapabilities"/> without its tool.</summary>
public sealed record WorkerRunnerReport(
    bool CancelStep,
    bool LiveLogs,
    bool NetworkIsolation,
    bool ResourceLimits,
    bool Confined,
    bool PerJobIsolation,
    bool ResourceMetrics,
    string InputProtection,
    long MaxInputBytes,
    long MaxOutputBytes)
{
    public static WorkerRunnerReport Of(RunnerCapabilities runner)
    {
        ArgumentNullException.ThrowIfNull(runner);
        return new WorkerRunnerReport(
            runner.CancelStep, runner.LiveLogs, runner.NetworkIsolation, runner.ResourceLimits, runner.Confined,
            runner.PerJobIsolation, runner.ResourceMetrics, runner.InputProtection, runner.MaxInputBytes, runner.MaxOutputBytes);
    }

    /// <summary>The report as a runner's capabilities, naming no tool.</summary>
    public RunnerCapabilities ToCapabilities() => new(
        CancelStep, LiveLogs, NetworkIsolation, ResourceLimits, Confined, PerJobIsolation, ResourceMetrics,
        InputProtection, MaxInputBytes, MaxOutputBytes, ToolVersion: null);
}

/// <summary>What a check-in is answered.</summary>
/// <param name="Protocol">The protocol the answer is in.</param>
/// <param name="ProtocolMin">The oldest the server speaks.</param>
/// <param name="ProtocolMax">The newest the server speaks.</param>
/// <param name="Server">The server's program and version.</param>
/// <param name="Worker">The worker's own record, as far as it concerns the machine.</param>
/// <param name="Offers">For each of its capabilities, whether anything can be offered at all.</param>
/// <param name="LeaseSeconds">How long a claimed task stays its worker's without a heartbeat.</param>
/// <param name="HeartbeatSeconds">How often to send one.</param>
/// <param name="ClaimHoldSeconds">The longest a claim is held open.</param>
public sealed record WorkerHelloAnswer(
    int Protocol,
    int ProtocolMin,
    int ProtocolMax,
    string Server,
    WorkerSelf Worker,
    IReadOnlyList<WorkerCapabilityOffer> Offers,
    int LeaseSeconds,
    int HeartbeatSeconds,
    int ClaimHoldSeconds);

/// <summary>What a worker is told of its own record.</summary>
public sealed record WorkerSelf(string Name, IReadOnlyList<string> Capabilities, int MaxConcurrent, bool OnDemand);

/// <summary>Whether a worker can be offered steps of a capability at all, and why not.</summary>
/// <param name="Capability">The capability.</param>
/// <param name="Offered">Whether it can.</param>
/// <param name="Reason">Why not, as a code of <see cref="WorkerRefusals"/> — only ever one about the worker itself.</param>
public sealed record WorkerCapabilityOffer(string Capability, bool Offered, string? Reason = null);

/// <summary>A claim: the announcement again, and how long the worker would wait for a task.</summary>
public sealed record WorkerClaim(
    int Protocol,
    string Software,
    IReadOnlyList<string> Capabilities,
    IReadOnlyList<WorkerStepSupport> Steps,
    WorkerRunnerReport Runner,
    int WaitSeconds,
    long? FreeDiskBytes = null,
    bool Once = false)
    : WorkerAnnouncement(Protocol, Software, Capabilities, Steps, Runner, FreeDiskBytes, Once)
{
    /// <summary>The announcement in it, which is what is kept.</summary>
    public WorkerAnnouncement Announcement() => new(Protocol, Software, Capabilities, Steps, Runner, FreeDiskBytes, Once);
}

/// <summary>What a claim is answered when there is a task for the worker; with none, the answer is empty.</summary>
public sealed record WorkerClaimAnswer(int Protocol, WorkerTaskOffer Task);

/// <summary>A task, as its holder is given it.</summary>
/// <param name="Id">The task.</param>
/// <param name="Lease">The lease's secret, sent with every call about the task and never told again.</param>
/// <param name="LeaseSeconds">How long the lease lasts without a heartbeat.</param>
/// <param name="HeartbeatSeconds">How often to send one.</param>
/// <param name="Capability">What it asks of the worker.</param>
/// <param name="StepType">The step's type, one the worker announced.</param>
/// <param name="Request">The step's request, as the engine wrote it.</param>
/// <param name="Inputs">The files to download before the step starts.</param>
public sealed record WorkerTaskOffer(
    Guid Id,
    string Lease,
    int LeaseSeconds,
    int HeartbeatSeconds,
    string Capability,
    string StepType,
    JsonElement Request,
    IReadOnlyList<WorkerTaskInput> Inputs)
{
    /// <summary>
    /// The build's trace, when it has one, for the holder to send back with every call about the
    /// task. Beside the message rather than in it — it travels as <see cref="WorkerProtocol.TraceHeader"/> —
    /// so a worker that knows nothing of it is not disturbed.
    /// </summary>
    [JsonIgnore]
    public string? TraceParent { get; init; }
}

/// <summary>One file a task's holder downloads.</summary>
/// <param name="Port">The input port.</param>
/// <param name="Path">Where it goes, relative to the attempt's folder: <c>in/&lt;port&gt;/&lt;path&gt;</c>.</param>
/// <param name="Sha256">Its hash, which is also its address.</param>
/// <param name="Bytes">Its size.</param>
public sealed record WorkerTaskInput(string Port, string Path, string Sha256, long Bytes)
{
    /// <summary>An input of a step's request, placed in the attempt's folder.</summary>
    public static WorkerTaskInput For(StepRequestInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return new WorkerTaskInput(
            input.Port, $"{StepContract.InputFolder}/{input.Port}/{input.Path}", input.Sha256, input.SizeBytes);
    }
}

/// <summary>A sign of life of a task's holder, which renews its lease.</summary>
/// <param name="Protocol">The protocol.</param>
/// <param name="Phase">How far it has got: one of the protocol's three phases.</param>
/// <param name="Progress">How far the step has got, when it says.</param>
/// <param name="Log">The next piece of the step's log, when there is one.</param>
public sealed record WorkerHeartbeat(int Protocol, string Phase, WorkerProgress? Progress = null, WorkerLogPiece? Log = null);

/// <summary>How far a step has got, as its runner said; a code outside <see cref="StepProgressCodes"/> is dropped.</summary>
public sealed record WorkerProgress(double? Fraction, string? Code);

/// <summary>A piece of a step's log.</summary>
/// <param name="Offset">How many bytes of this task's log the worker sent before this piece.</param>
/// <param name="Parts">The text, in order, each part with the side that wrote it.</param>
public sealed record WorkerLogPiece(long Offset, IReadOnlyList<WorkerLogPart> Parts)
{
    /// <summary>
    /// How long the piece is, as <see cref="Offset"/> counts: the UTF-8 bytes of its texts. Both sides
    /// count with this, so the next piece's offset is this one's and its length.
    /// </summary>
    [JsonIgnore]
    public int ByteCount => Parts.Sum(p => Encoding.UTF8.GetByteCount(p.Text));
}

/// <summary>Consecutive text of one side of a step's log.</summary>
/// <param name="Stream"><see cref="WorkerProtocol.StreamEngine"/> or <see cref="WorkerProtocol.StreamTool"/>.</param>
/// <param name="Text">The text, as written.</param>
public sealed record WorkerLogPart(string Stream, string Text);

/// <summary>What a heartbeat is answered: go on, or stop the step and send nothing more for it.</summary>
public sealed record WorkerHeartbeatAnswer(
    int Protocol, string Action, string? Reason = null, int? LeaseSeconds = null, long? LogBytes = null);

/// <summary>What an upload is answered once its file is in place.</summary>
public sealed record WorkerOutputAnswer(int Protocol, string Path, string Sha256, long Bytes);

/// <summary>The step ended and everything it wrote has been uploaded.</summary>
/// <param name="Protocol">The protocol.</param>
/// <param name="ExitCode">Its exit code (<see cref="StepExitCodes"/>).</param>
/// <param name="TimedOut">The worker's runner stopped it for time.</param>
/// <param name="WallSeconds">How long it ran.</param>
/// <param name="Result">The step's result, whole; null when it left none. The engine judges it, as every step's.</param>
/// <param name="Resources">What the runner measured, as the step contract writes it.</param>
public sealed record WorkerComplete(
    int Protocol, int ExitCode, bool TimedOut, double WallSeconds, JsonElement? Result = null, JsonElement? Resources = null);

/// <summary>The worker could not run the step.</summary>
/// <param name="Protocol">The protocol.</param>
/// <param name="Reason">One of the protocol's four reasons.</param>
/// <param name="Code">A stable code, when the runner gave one.</param>
/// <param name="Message">The worker's own words, for the step's log only.</param>
public sealed record WorkerFail(int Protocol, string Reason, string? Code = null, string? Message = null);

/// <summary>An answer that says no more than that the message was taken.</summary>
public sealed record WorkerAcknowledgement(int Protocol);

/// <summary>How many steps wait that the worker could claim now, by capability: what a launcher asks before it starts a machine.</summary>
public sealed record WorkerWaitingAnswer(int Protocol, IReadOnlyList<WorkerWaiting> Waiting);

public sealed record WorkerWaiting(string Capability, int Count);
