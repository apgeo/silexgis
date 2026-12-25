// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Entities;

/// <summary>
/// A machine somebody runs a build worker on, with the one token it calls the build-worker routes
/// with. The machine is its operator's: this application starts nothing on it and never reaches it —
/// the worker calls in, asks for a step of a build, downloads what the step reads, and sends back
/// what it wrote.
/// </summary>
/// <remarks>
/// <para>
/// What it is sent is a commit of a repository, which says where the cave is. So a worker is trusted
/// by two keys, both asked on the server at every claim and every download: the account in
/// <see cref="OperatorUserId"/> must be one that could download the same files itself, and for a cave
/// under location protection <see cref="ExactLocations"/> must be on as well.
/// </para>
/// <para>
/// The token exists in clear once, when it is issued; only its SHA-256 is kept. A worker is withdrawn
/// by stamping <see cref="RevokedAt"/>, never deleted: the record of what it was sent names it.
/// </para>
/// <para>
/// The acts of a person on this row are saved like any other change and get their change history.
/// What a worker's own calls write — <see cref="LastSeenAt"/>, <see cref="Software"/>,
/// <see cref="Protocol"/>, <see cref="Announcement"/>, <see cref="NotOffered"/> — is bookkeeping and
/// is written round the save.
/// </para>
/// </remarks>
public class PipelineWorker : IAuditable
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    /// <summary>The administrator's name for the machine, unique among the workers not withdrawn.</summary>
    public required string Name { get; set; }

    /// <summary>The first characters of the token, in clear.</summary>
    public required string TokenPrefix { get; set; }

    /// <summary>SHA-256 of the whole token text. The token itself is never stored.</summary>
    public required byte[] TokenHash { get; set; }

    /// <summary>What it may be offered: capabilities step types name, such as <c>therion</c>.</summary>
    public List<string> Capabilities { get; set; } = [];

    /// <summary>The account whose rights are the most this worker may be sent; null, it is offered nothing.</summary>
    public Guid? OperatorUserId { get; set; }

    /// <summary>Whether it may be offered builds of caves under location protection.</summary>
    public bool ExactLocations { get; set; }

    /// <summary>Who last changed <see cref="ExactLocations"/>: a fact kept after the account is gone.</summary>
    public Guid? ExactLocationsSetBy { get; set; }

    public DateTimeOffset? ExactLocationsSetAt { get; set; }

    /// <summary>Whether an administrator vouched that the machine runs the shipped set-up, unchanged.</summary>
    public bool SandboxAttested { get; set; }

    /// <summary>Who last changed <see cref="SandboxAttested"/>: a fact kept after the account is gone.</summary>
    public Guid? SandboxAttestedBy { get; set; }

    public DateTimeOffset? SandboxAttestedAt { get; set; }

    /// <summary>The administrator's words about the machine: which set-up, whose machine.</summary>
    public string? SandboxNote { get; set; }

    /// <summary>The machine is started when there is work, so its silence does not mean it is lost.</summary>
    public bool OnDemand { get; set; }

    /// <summary>The most tasks it holds at once, from 1 to <see cref="MaxConcurrentLimit"/>.</summary>
    public int MaxConcurrent { get; set; } = 1;

    /// <summary>Off, its token still signs it in and it is offered nothing.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Who issued the present token: the issuer at first, then whoever replaced it.</summary>
    public Guid TokenSetBy { get; set; }

    public DateTimeOffset TokenSetAt { get; set; }

    /// <summary>Who issued the worker: a fact kept after the account is gone.</summary>
    public Guid CreatedBy { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>When it was withdrawn, or null while its token opens the routes.</summary>
    public DateTimeOffset? RevokedAt { get; set; }

    /// <summary>When what it built was barred from standing in for a later build, or null while it may.</summary>
    public DateTimeOffset? ReuseStoppedAt { get; set; }

    /// <summary>Its last call, to the second, on the database's clock.</summary>
    public DateTimeOffset? LastSeenAt { get; set; }

    /// <summary>Its program and version, as its last check-in said.</summary>
    public string? Software { get; set; }

    /// <summary>The protocol it speaks, as its last check-in said.</summary>
    public int? Protocol { get; set; }

    /// <summary>Its last announcement, whole, as JSON.</summary>
    public string? Announcement { get; set; }

    /// <summary>Why its last claim left steps for others, as JSON: reasons with counts, never a cave or a repository. Null when it left none.</summary>
    public string? NotOffered { get; set; }

    public string AuditId => Id.ToString();

    /// <summary>The most <see cref="MaxConcurrent"/> may be.</summary>
    public const int MaxConcurrentLimit = 8;
}

/// <summary>Where a step offered to build workers stands. Stored as smallint; append, never renumber.</summary>
public enum PipelineWorkerTaskState : short
{
    /// <summary>Waiting for a worker.</summary>
    Offered = 0,

    /// <summary>Held by a worker, under a lease.</summary>
    Claimed = 1,

    /// <summary>The worker said how it ended; the engine has not read it yet.</summary>
    Reported = 2,

    /// <summary>Over, however it ended (<see cref="PipelineWorkerTask.ClosedAs"/>): nothing a worker sends for it changes anything.</summary>
    Closed = 3,
}

/// <summary>
/// One attempt of a step, offered to build workers: what it needs, who holds it, what has arrived.
/// </summary>
/// <remarks>
/// It lives as long as its step. It names no cave: which caves a build feeds can change between the
/// offer and the claim, so the question of who may be sent it is asked from the run every time. Every
/// time in it is the database's.
/// </remarks>
public class PipelineWorkerTask
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    /// <summary>The attempt; one task to an attempt, so no attempt is ever offered twice.</summary>
    public Guid AttemptId { get; set; }

    public Guid StepRunId { get; set; }

    public Guid RunId { get; set; }

    public Guid ProjectId { get; set; }

    /// <summary>What a worker must offer to take it, such as <c>therion</c>.</summary>
    public required string Capability { get; set; }

    /// <summary>The step's type, <c>id@version</c>.</summary>
    public required string StepType { get; set; }

    public required string ResourceClass { get; set; }

    /// <summary>What the step is allowed, as JSON; null for a step that runs nothing of the repository's.</summary>
    public string? Sandbox { get; set; }

    /// <summary>Whether what the step is handed tells where the cave is, as its type says.</summary>
    public bool DisclosesLocation { get; set; }

    public int TimeoutSeconds { get; set; }

    /// <summary>The sizes of its inputs, together.</summary>
    public long InputBytes { get; set; }

    public long MaxOutputBytes { get; set; }

    public int MaxOutputFiles { get; set; }

    /// <summary>The step's inputs, as JSON: port, kind, path, hash and size of each. The files its holder may download, and no others.</summary>
    public required string Inputs { get; set; }

    /// <summary>How often each input was served to a worker, by its hash, as a JSON object.</summary>
    public string Downloads { get; set; } = "{}";

    public PipelineWorkerTaskState State { get; set; }

    /// <summary>How it ended (<see cref="Pipelines.Workers.WorkerTaskClosings"/>); null until it is closed.</summary>
    public string? ClosedAs { get; set; }

    /// <summary>The worker that claimed it.</summary>
    public Guid? WorkerId { get; set; }

    /// <summary>SHA-256 of the present lease's secret, which only the claim's answer held.</summary>
    public byte[]? LeaseHash { get; set; }

    public DateTimeOffset? LeaseExpiresAt { get; set; }

    /// <summary>The first call its holder made about it under the present lease; null when it has shown nothing since the claim, so it was sent nothing.</summary>
    public DateTimeOffset? FirstContactAt { get; set; }

    /// <summary>Whether any of the build's caves was under location protection when it was claimed.</summary>
    public bool? ProtectedAtClaim { get; set; }

    /// <summary>When a person stopped the build.</summary>
    public DateTimeOffset? CancelRequestedAt { get; set; }

    /// <summary>When its holder was first told so.</summary>
    public DateTimeOffset? CancelDeliveredAt { get; set; }

    /// <summary>What is in place in the attempt's outputs folder from its uploads.</summary>
    public long OutputBytes { get; set; }

    public int OutputFiles { get; set; }

    /// <summary>The bytes of each uploaded file in place, by path, as a JSON object.</summary>
    public string Outputs { get; set; } = "{}";

    /// <summary>What uploads under way have reserved of <see cref="MaxOutputBytes"/>.</summary>
    public long ReservedBytes { get; set; }

    public int UploadsOpen { get; set; }

    /// <summary>What the worker reported at the end, as JSON.</summary>
    public string? Outcome { get; set; }

    /// <summary>How much of the worker's log of the step has arrived.</summary>
    public long LogBytes { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? ClaimedAt { get; set; }

    public DateTimeOffset? ReportedAt { get; set; }

    public DateTimeOffset? ClosedAt { get; set; }
}
