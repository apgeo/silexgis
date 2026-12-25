// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Concurrent;
using SilexGis.Domain.Pipelines;

namespace SilexGis.Infrastructure.Pipelines.Workers;

/// <summary>
/// Where what a worker says of a step goes while the step waits here for it: the attempt's log and
/// its progress, by the attempt.
/// </summary>
/// <remarks>
/// Only those, and only in this process. After a restart, or in a second process, an attempt is not
/// in it: what the worker says of it is then dropped, and the step loses nothing else. Nothing a step
/// could not be ended without may be kept here.
/// </remarks>
public sealed class WorkerStepSinks
{
    private readonly ConcurrentDictionary<Guid, StepInvocation> steps = new();

    /// <summary>Takes in what is said of the invocation's attempt until the answer is disposed.</summary>
    public IDisposable Open(StepInvocation step)
    {
        ArgumentNullException.ThrowIfNull(step);
        var attemptId = step.Request.AttemptId;
        steps[attemptId] = step;
        return new Opened(this, attemptId);
    }

    /// <summary>The step this process waits for under that attempt; null when it waits for none.</summary>
    public StepInvocation? Find(Guid attemptId) => steps.GetValueOrDefault(attemptId);

    public void Write(Guid attemptId, int stream, string text)
    {
        if (steps.TryGetValue(attemptId, out var step))
        {
            step.Log.Write(stream, text);
        }
    }

    public void Report(StepProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        if (steps.TryGetValue(progress.AttemptId, out var step))
        {
            step.Progress.Report(progress);
        }
    }

    private sealed class Opened(WorkerStepSinks sinks, Guid attemptId) : IDisposable
    {
        public void Dispose() => sinks.steps.TryRemove(attemptId, out _);
    }
}
