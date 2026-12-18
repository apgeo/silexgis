// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Entities;

namespace SilexGis.Domain.Pipelines;

/// <summary>
/// The moves a run's and a step's status may make. Whatever writes a status asks here first and
/// refuses a move that is not listed, so a late or confused writer cannot bring an ended row back.
/// </summary>
/// <remarks>
/// Writing the status a row already has is not a move and is always allowed: opening a step's
/// attempt sets its run <see cref="PipelineStatus.Running"/> however many steps are opened. A
/// step's <c>Running → Running</c> is the one same-status write that means something — a new
/// attempt of a step whose earlier attempt was lost — and it is in the step's list.
/// </remarks>
public static class PipelineStates
{
    /// <summary>Whether a run or a step in <paramref name="status"/> has ended and never moves again.</summary>
    public static bool IsTerminal(PipelineStatus status) =>
        status is PipelineStatus.Succeeded or PipelineStatus.Failed or PipelineStatus.Skipped or PipelineStatus.Cancelled;

    /// <summary>Whether a run may go from <paramref name="from"/> to <paramref name="to"/>.</summary>
    public static bool MayMoveRun(PipelineStatus from, PipelineStatus to) =>
        from == to || (from, to) switch
        {
            // A run fails while queued when its first step is lost before it opened.
            (PipelineStatus.Queued, PipelineStatus.Running or PipelineStatus.Cancelled or PipelineStatus.Failed) => true,
            (PipelineStatus.Running, PipelineStatus.Succeeded or PipelineStatus.Failed or PipelineStatus.Cancelled) => true,
            _ => false,
        };

    /// <summary>Whether a step may go from <paramref name="from"/> to <paramref name="to"/>.</summary>
    public static bool MayMoveStep(PipelineStatus from, PipelineStatus to) =>
        from == to || (from, to) switch
        {
            // Succeeded straight from queued is a reuse; failed straight from queued is a step lost
            // before its first attempt opened.
            (PipelineStatus.Queued, PipelineStatus.Running or PipelineStatus.Succeeded or PipelineStatus.Skipped
                or PipelineStatus.Cancelled or PipelineStatus.Failed) => true,
            (PipelineStatus.Running, PipelineStatus.Succeeded or PipelineStatus.Failed or PipelineStatus.Cancelled) => true,
            _ => false,
        };

    /// <summary>Throws when a run may not make the move; for the code that writes it.</summary>
    public static void EnsureRunMove(PipelineStatus from, PipelineStatus to)
    {
        if (!MayMoveRun(from, to))
        {
            throw new InvalidOperationException($"A pipeline run may not go from {from} to {to}.");
        }
    }

    /// <summary>Throws when a step may not make the move; for the code that writes it.</summary>
    public static void EnsureStepMove(PipelineStatus from, PipelineStatus to)
    {
        if (!MayMoveStep(from, to))
        {
            throw new InvalidOperationException($"A pipeline step may not go from {from} to {to}.");
        }
    }
}
