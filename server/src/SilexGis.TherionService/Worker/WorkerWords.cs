// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Pipelines.Workers;

namespace SilexGis.TherionService.Worker;

/// <summary>What the protocol's codes mean to whoever set this machine up, and what to do about them.</summary>
public static class WorkerWords
{
    /// <summary>A reason a server gives for offering a worker nothing, in words; a code this program does not know is given as it is.</summary>
    public static string Of(string? reason)
    {
        foreach (var refusal in Enum.GetValues<WorkerRefusal>())
        {
            if (reason is not null && WorkerRefusals.Code(refusal) == reason)
            {
                return Of(refusal);
            }
        }

        return reason is { Length: <= 100 } && reason.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')
            ? $"the server gave the reason {reason}, which this worker's version does not know."
            : "the server gave no reason.";
    }

    public static string Of(WorkerRefusal refusal) => refusal switch
    {
        WorkerRefusal.None => "nothing speaks against it.",
        WorkerRefusal.Disabled => "the worker is switched off on the server, or was withdrawn.",
        WorkerRefusal.CapabilityNotAllowed => "its record on the server does not allow it; an administrator sets what a worker may do.",
        WorkerRefusal.StepTypeNotAnnounced => "it cannot run the step's version, or has no compiler; a worker is updated together with its server.",
        WorkerRefusal.LimitsTooSmall => "its limits are smaller than the server's; raise them here to the server's values.",
        WorkerRefusal.SandboxNotAttested => "no administrator has said that this machine runs the shipped set-up; that is said on the server's page of workers.",
        WorkerRefusal.SandboxUnmet => "it does not confine its compiles: run the compile service in a container beside the worker, or install bubblewrap.",
        WorkerRefusal.OperatorMissing => "nobody answers for it: an administrator names its operator on the server.",
        WorkerRefusal.OperatorMayNotHold => "its operator may not download the build's files.",
        WorkerRefusal.ExactLocationsOff => "it may not have builds of caves whose location is protected.",
        WorkerRefusal.Busy => "it holds as many tasks as it may.",
        _ => "the reason is not known.",
    };
}
