// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Pipelines.Workers;

/// <summary>The stable codes the administrators' routes of build workers refuse with.</summary>
public static class WorkerAdminCodes
{
    public const string NotFound = "pipeline_worker.not_found";

    public const string NameTaken = "pipeline_worker.name_taken";

    /// <summary>No step of any build asks for it.</summary>
    public const string CapabilityUnknown = "pipeline_worker.capability_unknown";

    /// <summary>The operator named is not an account that may sign in.</summary>
    public const string OperatorUnknown = "pipeline_worker.operator_unknown";

    /// <summary>The operator is, or would be, somebody other than the caller, who is not a full administrator.</summary>
    public const string OperatorForbidden = "pipeline_worker.operator_forbidden";

    /// <summary>The worker may be sent caves under location protection, or would be, and the caller is not a full administrator.</summary>
    public const string ExactLocationsForbidden = "pipeline_worker.exact_locations_forbidden";
}

/// <summary>
/// Which build workers an administrator of the settings may keep: the one rule behind issuing one,
/// changing it, and giving it a new token.
/// </summary>
/// <remarks>
/// <para>
/// A worker is sent what its operator could download, and builds of protected caves when it is let
/// have them. That trust is held by whoever holds the token, not by whoever set it up: an
/// administrator who could ask for a new token of somebody else's machine could run the worker
/// program with it and be sent what that somebody may see and they may not. So one rule is asked of
/// a worker as it is and, for a change, as it would become: whoever is not a full administrator
/// keeps only workers that answer for themselves and may not have protected caves.
/// </para>
/// <para>
/// Taking trust away — switching a worker off, withdrawing it — is not asked here: whoever may
/// change the settings may always do it.
/// </para>
/// </remarks>
public static class WorkerKeeping
{
    /// <summary>
    /// Why the caller may not issue, change or give a new token to a worker with this operator and
    /// this switch, as a code of <see cref="WorkerAdminCodes"/>; null when they may. The switch is
    /// asked first, whoever the operator is.
    /// </summary>
    public static string? Refusal(bool isFullAdmin, Guid callerId, Guid? operatorUserId, bool exactLocations) =>
        isFullAdmin ? null
        : exactLocations ? WorkerAdminCodes.ExactLocationsForbidden
        : operatorUserId != callerId ? WorkerAdminCodes.OperatorForbidden
        : null;
}

/// <summary>
/// How a build step's row says which worker ran it: <c>worker:&lt;name&gt;#&lt;suffix&gt;</c>. The
/// row outlives the task, and a name can be edited, and given to another machine once its worker is
/// withdrawn; the suffix says which worker it was all the same.
/// </summary>
public static class WorkerStepName
{
    public const string Prefix = "worker:";

    /// <summary>How many characters <see cref="Suffix"/> has, the mark before the digits among them.</summary>
    public const int SuffixLength = 9;

    /// <summary>
    /// The mark and the <b>last</b> eight hex digits of the worker's id. Not the first: an id starts
    /// with the time it was made, so two workers issued within a minute of each other share those.
    /// </summary>
    public static string Suffix(Guid workerId) => "#" + workerId.ToString("N")[^8..];

    public static string Of(string name, Guid workerId) => Prefix + name + Suffix(workerId);

    /// <summary>
    /// The worker's name alone, as <see cref="Of"/> wrote it, for whoever reads the build; null for
    /// anything else a step's row may hold, such as a runner of this installation. Taken from both
    /// ends: a name may hold either mark itself.
    /// </summary>
    public static string? NameOf(string? stepWorker) =>
        stepWorker is not null
        && stepWorker.Length > Prefix.Length + SuffixLength
        && stepWorker.StartsWith(Prefix, StringComparison.Ordinal)
        && stepWorker[^SuffixLength] == '#'
        && stepWorker.AsSpan()[^(SuffixLength - 1)..].IndexOfAnyExcept("0123456789abcdef") < 0
            ? stepWorker[Prefix.Length..^SuffixLength]
            : null;
}

/// <summary>Why a worker's last claim left steps for others: a reason and how many, never a cave or a repository.</summary>
/// <param name="Reason">A code of <see cref="WorkerRefusals"/>.</param>
/// <param name="Count">How many steps.</param>
public sealed record WorkerNotOffered(string Reason, int Count);
