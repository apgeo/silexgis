// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Pipelines.Workers;

/// <summary>
/// Why a worker is not offered a task, in the order the questions are asked: the first that applies
/// is the answer.
/// </summary>
public enum WorkerRefusal
{
    None,

    /// <summary>The worker is switched off, or withdrawn.</summary>
    Disabled,

    /// <summary>Its record does not list what the step asks for.</summary>
    CapabilityNotAllowed,

    /// <summary>It did not say it can run the step's type at this version.</summary>
    StepTypeNotAnnounced,

    /// <summary>Its own settings would cut the step short: its time, its inputs or its outputs.</summary>
    LimitsTooSmall,

    /// <summary>The step needs a sandbox and nobody vouched for the machine's.</summary>
    SandboxNotAttested,

    /// <summary>The step needs a sandbox and the machine says it does not have it.</summary>
    SandboxUnmet,

    /// <summary>It has no operator, or its operator's account may not sign in.</summary>
    OperatorMissing,

    /// <summary>Its operator could not download the build's files.</summary>
    OperatorMayNotHold,

    /// <summary>A cave of the build is under location protection and the worker may not have those.</summary>
    ExactLocationsOff,

    /// <summary>It holds as many tasks as it may.</summary>
    Busy,
}

/// <summary>The stable codes of <see cref="WorkerRefusal"/>, and which of them a worker may be told.</summary>
public static class WorkerRefusals
{
    private static readonly Dictionary<WorkerRefusal, string> Codes = new()
    {
        [WorkerRefusal.Disabled] = "disabled",
        [WorkerRefusal.CapabilityNotAllowed] = "capability_not_allowed",
        [WorkerRefusal.StepTypeNotAnnounced] = "step_type_not_announced",
        [WorkerRefusal.LimitsTooSmall] = "limits_too_small",
        [WorkerRefusal.SandboxNotAttested] = "sandbox_not_attested",
        [WorkerRefusal.SandboxUnmet] = "sandbox_unmet",
        [WorkerRefusal.OperatorMissing] = "operator_missing",
        [WorkerRefusal.OperatorMayNotHold] = "operator_may_not_hold",
        [WorkerRefusal.ExactLocationsOff] = "exact_locations_off",
        [WorkerRefusal.Busy] = "busy",
    };

    /// <summary>Every code, in the order the questions are asked.</summary>
    public static IReadOnlyList<string> All { get; } = [.. Codes.OrderBy(c => c.Key).Select(c => c.Value)];

    /// <summary>The code of a refusal; null for <see cref="WorkerRefusal.None"/>.</summary>
    public static string? Code(WorkerRefusal refusal) => Codes.GetValueOrDefault(refusal);

    /// <summary>
    /// Whether the refusal is about the worker itself, so that the worker may be told it. One about a
    /// build says that a build it may not have is waiting, and is counted for the administrators only.
    /// </summary>
    public static bool IsAboutTheWorker(WorkerRefusal refusal) => refusal
        is WorkerRefusal.Disabled
        or WorkerRefusal.CapabilityNotAllowed
        or WorkerRefusal.StepTypeNotAnnounced
        or WorkerRefusal.SandboxNotAttested
        or WorkerRefusal.SandboxUnmet
        or WorkerRefusal.OperatorMissing;
}

/// <summary>What a worker's record says that decides what it may be offered.</summary>
/// <param name="Enabled">It is switched on and not withdrawn.</param>
/// <param name="Capabilities">What it may be offered.</param>
/// <param name="SandboxAttested">An administrator vouched for the machine's set-up.</param>
/// <param name="HasOperator">An account answers for it.</param>
public sealed record WorkerFacts(bool Enabled, IReadOnlyCollection<string> Capabilities, bool SandboxAttested, bool HasOperator);

/// <summary>What a task is that decides who may be offered it.</summary>
/// <param name="RunId">The build: which caves it feeds is read from its rows at every question, never remembered here.</param>
/// <param name="Capability">What it asks of a worker.</param>
/// <param name="StepType">The step's type, <c>id@version</c>.</param>
/// <param name="Sandbox">What the step is allowed; null for one that runs nothing of the repository's.</param>
/// <param name="DisclosesLocation">Whether what the step is handed tells where the cave is.</param>
/// <param name="TimeoutSeconds">The step's time limit.</param>
/// <param name="InputBytes">Its inputs' sizes, together; 0 when they are not known yet.</param>
/// <param name="MaxOutputBytes">The most it may write; 0 when it is not known yet.</param>
public sealed record WorkerTaskFacts(
    Guid RunId,
    string Capability,
    string StepType,
    StepSandbox? Sandbox,
    bool DisclosesLocation,
    int TimeoutSeconds,
    long InputBytes,
    long MaxOutputBytes);

/// <summary>
/// The part of "may this worker be sent this task" that needs no database: what its record allows,
/// what it announced, and what of that is believed. What its operator may see is asked elsewhere, and
/// after this.
/// </summary>
public static class WorkerOffer
{
    /// <summary>
    /// What a worker can be held to: every promise about isolation counts only under an
    /// administrator's statement that the machine runs the shipped set-up, because the server cannot
    /// check any of them. A report without the statement keeps what it says of anything else.
    /// </summary>
    public static RunnerCapabilities Effective(WorkerRunnerReport reported, bool attested)
    {
        ArgumentNullException.ThrowIfNull(reported);
        var capabilities = reported.ToCapabilities();
        return attested
            ? capabilities
            : capabilities with { Confined = false, NetworkIsolation = false, PerJobIsolation = false, ResourceLimits = false };
    }

    /// <summary>
    /// The first reason, in the order of <see cref="WorkerRefusal"/> up to
    /// <see cref="WorkerRefusal.OperatorMissing"/>, for which <paramref name="worker"/> is not offered
    /// <paramref name="task"/>; <see cref="WorkerRefusal.None"/> when nothing here speaks against it.
    /// </summary>
    /// <param name="worker">The worker's record.</param>
    /// <param name="announcement">What it last announced; null when it never called, which is no announcement of anything.</param>
    /// <param name="task">The task.</param>
    public static WorkerRefusal Refusal(WorkerFacts worker, WorkerAnnouncement? announcement, WorkerTaskFacts task)
    {
        ArgumentNullException.ThrowIfNull(worker);
        ArgumentNullException.ThrowIfNull(task);
        if (!worker.Enabled)
        {
            return WorkerRefusal.Disabled;
        }

        if (!worker.Capabilities.Contains(task.Capability, StringComparer.Ordinal))
        {
            return WorkerRefusal.CapabilityNotAllowed;
        }

        var support = announcement?.Capabilities.Contains(task.Capability, StringComparer.Ordinal) == true
            ? announcement.Steps.FirstOrDefault(s => s.Type == task.StepType)
            : null;
        if (announcement is null || support is null)
        {
            return WorkerRefusal.StepTypeNotAnnounced;
        }

        if (support.TimeoutSeconds < task.TimeoutSeconds
            // The announced figure bounds a repository's files; their archive has headers beside them.
            || announcement.Runner.MaxInputBytes < task.InputBytes - StepLimits.SnapshotHeadroomBytes
            || announcement.Runner.MaxOutputBytes < task.MaxOutputBytes)
        {
            return WorkerRefusal.LimitsTooSmall;
        }

        if (SandboxRequirements.Unmet(task.Sandbox, Effective(announcement.Runner, worker.SandboxAttested)).Count > 0)
        {
            return worker.SandboxAttested ? WorkerRefusal.SandboxUnmet : WorkerRefusal.SandboxNotAttested;
        }

        return worker.HasOperator ? WorkerRefusal.None : WorkerRefusal.OperatorMissing;
    }

    /// <summary>What workers can be asked for: the capabilities the step types that are planned today name.</summary>
    public static IReadOnlyList<string> KnownCapabilities { get; } =
        [.. Planned.Select(s => s.Capability).Distinct(StringComparer.Ordinal)];

    /// <summary>
    /// For each capability of a worker, allowed or announced, whether it can be offered any step at
    /// all, and if not why: always a reason about the worker itself, so that the worker may be told.
    /// Whether some build waits for it, or is kept from it, is not said.
    /// </summary>
    public static IReadOnlyList<WorkerCapabilityOffer> Offers(WorkerFacts worker, WorkerAnnouncement? announcement)
    {
        ArgumentNullException.ThrowIfNull(worker);
        return
        [
            .. worker.Capabilities.Concat(announcement?.Capabilities ?? [])
                .Distinct(StringComparer.Ordinal)
                .Take(MaxOffers)
                .Select(capability => Offer(worker, announcement, capability)),
        ];
    }

    /// <summary>The most capabilities an answer speaks of, as its schema bounds them.</summary>
    private const int MaxOffers = 16;

    private static IEnumerable<(string Capability, IStepType Type)> Planned =>
        from type in PipelineSteps.All
        where !type.Retired
        let capability = StepPlacements.CapabilityOf(type.Placement)
        where capability is not null
        select (capability, type);

    private static WorkerCapabilityOffer Offer(WorkerFacts worker, WorkerAnnouncement? announcement, string capability)
    {
        // A step of no size and no length: what a worker's own limits would cut short is a build's
        // matter, and never a reason given here.
        var refusals = Planned.Where(p => p.Capability == capability)
            .Select(p => Refusal(worker, announcement, new WorkerTaskFacts(
                Guid.Empty, capability, StepTypeName.Of(p.Type), p.Type.Sandbox, p.Type.DisclosesExactLocation, 0, 0, 0)))
            .ToList();
        if (refusals.Contains(WorkerRefusal.None))
        {
            return new WorkerCapabilityOffer(capability, Offered: true);
        }

        // Several types of one capability: the one that got furthest says what is left to put right.
        // A capability no step asks for has none, and is not one this worker is let have.
        var reason = refusals.Count > 0 ? refusals.Max() : WorkerRefusal.CapabilityNotAllowed;
        return new WorkerCapabilityOffer(capability, Offered: false, WorkerRefusals.Code(reason));
    }
}

/// <summary>How a task ended, as its row says, and what that means to the attempt after it.</summary>
public static class WorkerTaskClosings
{
    /// <summary>The worker reported an ending and the engine took it.</summary>
    public const string Completed = "completed";

    /// <summary>The worker gave it up.</summary>
    public const string Failed = "failed";

    /// <summary>A person stopped the build.</summary>
    public const string Cancelled = "cancelled";

    /// <summary>Its holder went quiet and the lease ran out.</summary>
    public const string Expired = "expired";

    /// <summary>The server took it back.</summary>
    public const string Withdrawn = "withdrawn";

    /// <summary>No worker claimed it in time.</summary>
    public const string Unclaimed = "unclaimed";

    public static IReadOnlyList<string> All { get; } = [Completed, Failed, Cancelled, Expired, Withdrawn, Unclaimed];

    /// <summary>
    /// The code an attempt ends with in passing when its task ended so, for the decision where the
    /// next attempt runs; null when the ending says nothing against sending the step to a worker again.
    /// Read from the task because the attempt's own row need not say it: one whose process died is
    /// stamped as lost when the step is next claimed, and one a worker gave up has the worker's code.
    /// </summary>
    public static string? FailureCode(string? closedAs) => closedAs switch
    {
        Expired => PipelineFailureSentences.WorkerLost,
        Unclaimed or Failed => PipelineFailureSentences.WorkerUnavailable,
        _ => null,
    };
}
