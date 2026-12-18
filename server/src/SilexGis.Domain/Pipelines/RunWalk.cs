// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Entities;

namespace SilexGis.Domain.Pipelines;

/// <summary>One step as the walk needs it.</summary>
/// <param name="Id">The step's id in the plan.</param>
/// <param name="Status">Where it stands.</param>
/// <param name="Enqueued">Whether a job was queued for it — a queued step that is waiting for others and one whose job is waiting are both <see cref="PipelineStatus.Queued"/>.</param>
public sealed record StepSnapshot(string Id, PipelineStatus Status, bool Enqueued);

/// <summary>What to do next with a run.</summary>
/// <param name="Start">Steps whose dependencies have all succeeded and that are not yet enqueued, in plan order.</param>
/// <param name="Skip">Steps that will never run because a step failed.</param>
/// <param name="Cancel">Steps that will never run because the run was asked to stop.</param>
/// <param name="RunEnds">The run's final status, or null while it goes on.</param>
public sealed record WalkDecision(
    IReadOnlyList<string> Start, IReadOnlyList<string> Skip, IReadOnlyList<string> Cancel, PipelineStatus? RunEnds);

/// <summary>
/// The order a run's steps are taken in, and when it ends — decided from the plan and the steps'
/// statuses alone, so every executor of a plan decides it the same way.
/// </summary>
public static class RunWalk
{
    /// <summary>
    /// What happens next. Total and pure: it never looks at a clock or a queue, and the same
    /// statuses always give the same decision.
    /// </summary>
    /// <remarks>
    /// Fail fast: once a step has failed nothing new starts, every queued step is skipped, and steps
    /// already running are left to finish. A run asked to stop cancels every queued step the same
    /// way. A step skipped or cancelled while its job was queued keeps its job, which finds nothing
    /// to do when it is claimed; that job does not hold the run open.
    /// </remarks>
    /// <exception cref="InvalidOperationException">A step of the plan has no snapshot.</exception>
    public static WalkDecision Next(RunPlan plan, IReadOnlyDictionary<string, StepSnapshot> steps, bool cancelRequested)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(steps);
        var statuses = new Dictionary<string, PipelineStatus>(StringComparer.Ordinal);
        foreach (var step in plan.Steps)
        {
            if (!steps.TryGetValue(step.Id, out var snapshot))
            {
                throw new InvalidOperationException($"The step '{step.Id}' of the plan has no snapshot to walk.");
            }

            statuses[step.Id] = snapshot.Status;
        }

        var queued = plan.Steps.Where(s => statuses[s.Id] == PipelineStatus.Queued).Select(s => s.Id).ToList();
        List<string> start = [];
        List<string> skip = [];
        List<string> cancel = [];
        if (cancelRequested)
        {
            cancel = queued;
        }
        else if (statuses.Values.Any(s => s == PipelineStatus.Failed))
        {
            skip = queued;
        }
        else
        {
            start = plan.Steps
                .Where(s => statuses[s.Id] == PipelineStatus.Queued && !steps[s.Id].Enqueued)
                .Where(s => s.DependsOn.All(d => statuses[d] == PipelineStatus.Succeeded))
                .Select(s => s.Id)
                .ToList();
        }

        foreach (var id in skip)
        {
            statuses[id] = PipelineStatus.Skipped;
        }

        foreach (var id in cancel)
        {
            statuses[id] = PipelineStatus.Cancelled;
        }

        PipelineStatus? ends =
            statuses.Values.Any(s => s is PipelineStatus.Queued or PipelineStatus.Running) ? null
            : statuses.Values.Any(s => s == PipelineStatus.Failed) ? PipelineStatus.Failed
            : statuses.Values.All(s => s == PipelineStatus.Succeeded) ? PipelineStatus.Succeeded
            : PipelineStatus.Cancelled;

        return new WalkDecision(start, skip, cancel, ends);
    }

    /// <summary>
    /// Whether a step of a retry may take an earlier result in place of running: not the step the
    /// retry starts from, and nothing that depends on it. Every step of a run that is not a retry may.
    /// </summary>
    public static bool MayReuse(RunPlan plan, string? retryFrom, string stepId)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (retryFrom is null)
        {
            return true;
        }

        if (plan.Steps.All(s => s.Id != retryFrom))
        {
            // The step retried from is not in this plan (the definition changed in between): nothing
            // can be said about what came before it, so nothing is reused.
            return false;
        }

        return stepId != retryFrom && !Descendants(plan, retryFrom).Contains(stepId);
    }

    /// <summary>The steps that depend on <paramref name="stepId"/>, directly or not.</summary>
    public static IReadOnlySet<string> Descendants(RunPlan plan, string stepId)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var found = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<string>([stepId]);
        while (pending.TryDequeue(out var current))
        {
            foreach (var step in plan.Steps.Where(s => s.DependsOn.Contains(current)))
            {
                if (found.Add(step.Id))
                {
                    pending.Enqueue(step.Id);
                }
            }
        }

        return found;
    }
}
