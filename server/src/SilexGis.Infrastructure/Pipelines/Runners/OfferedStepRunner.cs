// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Pipelines;

namespace SilexGis.Infrastructure.Pipelines.Runners;

/// <summary>
/// Runs a step that a build worker and this server could both run, with a worker preferred: it is
/// offered to the workers for a while, and run here, in the same attempt, when none takes it.
/// </summary>
/// <remarks>
/// <para>
/// <b>Never in two places.</b> The step is started here only once its offer was taken back unclaimed,
/// or claimed by a worker that never showed itself and whose lease has run out: no worker was sent
/// anything of it, none can ask for it any more, and the attempt's folders are as they were laid out.
/// A step a worker did begin and failed is not run again here; that is the queue's to decide.
/// </para>
/// <para>One of these is made for each attempt.</para>
/// </remarks>
/// <param name="workers">The runner that offers it to the workers.</param>
/// <param name="here">This server's own runner for the step.</param>
/// <param name="terms">How long the offer stands.</param>
public sealed class OfferedStepRunner(RemoteWorkerStepRunner workers, IStepRunner here, OfferTerms terms) : IStepRunner
{
    private readonly Lock gate = new();
    private (IStepRunner Runner, StepExecution Execution)? now;
    private bool stopped;

    /// <summary>The side that has the step.</summary>
    public string Name
    {
        get
        {
            lock (gate)
            {
                return (now?.Runner ?? workers).Name;
            }
        }
    }

    /// <summary>What the step is held to on this server; what the workers offer is the route's to say.</summary>
    public RunnerCapabilities Capabilities => here.Capabilities;

    public TimeSpan StopAllowance => workers.StopAllowance > here.StopAllowance ? workers.StopAllowance : here.StopAllowance;

    public bool Serves(string placement) => here.Serves(placement);

    public async Task<StepExecution> DispatchAsync(StepInvocation step, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(step);
        var offered = await workers.OfferAsync(step, terms, ct);
        lock (gate)
        {
            now = (workers, offered);
        }

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        BeginsWith(offered, started);
        return new StepExecution(step.Request.AttemptId, Task.Run(() => RunAsync(step, offered, started, ct), CancellationToken.None), started.Task);
    }

    public Task CancelAsync(StepExecution execution, CancellationToken ct)
    {
        (IStepRunner Runner, StepExecution Execution)? holder;
        lock (gate)
        {
            stopped = true;
            holder = now;
        }

        return holder is { } has ? has.Runner.CancelAsync(has.Execution, ct) : Task.CompletedTask;
    }

    private async Task<StepLaunchOutcome> RunAsync(
        StepInvocation step, StepExecution offered, TaskCompletionSource started, CancellationToken ct)
    {
        try
        {
            return await offered.Completion;
        }
        catch (StepNotTakenException) when (SandboxRequirements.Unmet(step.Request.Sandbox, here.Capabilities).Count == 0)
        {
            // Goes on below. A step this server cannot hold to its sandbox goes back to the queue
            // instead, and is refused by the usual look before its next attempt.
        }

        lock (gate)
        {
            if (stopped)
            {
                return new StepLaunchOutcome(
                    StepExitCodes.Ok,
                    false,
                    new StepResult(StepContract.ResultSchema, step.Request.AttemptId, StepContract.StatusCancelled, null, null, [], null, null),
                    here.Name,
                    null,
                    0);
            }
        }

        step.Log.Write(StepLogStreams.Engine, "No build worker took the step, so it runs on this server.\n");
        var own = await here.DispatchAsync(step, ct);
        BeginsWith(own, started);
        bool late;
        lock (gate)
        {
            now = (here, own);
            late = stopped;
        }

        if (late)
        {
            // Asked for between the look above and here, when this side did not have the step yet.
            await here.CancelAsync(own, ct);
        }

        return await own.Completion;
    }

    /// <summary>The step begins when the side that has it says so; an offer nobody takes never does.</summary>
    private static void BeginsWith(StepExecution side, TaskCompletionSource started) =>
        _ = side.Started.ContinueWith(
            _ => started.TrySetResult(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
}
