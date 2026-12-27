// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Workers;

namespace SilexGis.Infrastructure.Pipelines.Runners;

/// <summary>How long a step this server can run itself is offered to build workers first.</summary>
/// <param name="Wait">The longest the offer stands.</param>
/// <param name="AnyoneFree">Whether a worker that may have the step is there and has room for it now; once none is, the offer is taken back.</param>
public sealed record OfferTerms(TimeSpan Wait, Func<CancellationToken, Task<bool>> AnyoneFree);

/// <summary>
/// No worker began a step that was on offer, and none can any more: nothing of it was sent to anybody
/// and nothing was put into its folder, so another runner may be given the same attempt.
/// </summary>
public sealed class StepNotTakenException()
    : StepTransientException(PipelineFailureSentences.WorkerUnavailable, "No worker ran the step: none took it while it was on offer.");

/// <summary>
/// Runs a step on a build worker: it offers the step as a task, watches the task's row until a
/// worker has ended it, or is given up, and answers as any runner does. What the worker wrote lies
/// in the attempt's folder by then, put there by the routes the worker calls.
/// </summary>
/// <remarks>
/// <para>
/// It is an <see cref="IStepRunner"/> and is not registered as one: it is not a runner of this
/// installation, serves no placement of its own accord, and only the router hands it a step.
/// </para>
/// <para>
/// <b>However a watch ends, its task is closed first.</b> Whatever puts a file into the attempt's
/// folder looks at the task's row behind the same lock, so once the step has ended here no request of
/// a worker can reach the folder, and the engine reads and deletes it as it would a local step's.
/// When the database will not have the close, the ending says that the step may not be settled, and
/// the folder is left alone.
/// </para>
/// <para>
/// Nothing a step could not be ended without is kept here: the row is all there is, and a step this
/// process forgot is taken back by the sweep.
/// </para>
/// </remarks>
/// <param name="watchEvery">How often a task's row is looked at; a second unless a test cannot wait for that.</param>
public sealed class RemoteWorkerStepRunner(
    IServiceScopeFactory scopes,
    WorkerStepSinks sinks,
    IStepCatalogue catalogue,
    IOptions<PipelineWorkerOptions> options,
    TimeProvider clock,
    ILogger<RemoteWorkerStepRunner> logger,
    TimeSpan? watchEvery = null) : IStepRunner
{
    /// <summary>How long the closing of a task may take before the step's end is told without it.</summary>
    private static readonly TimeSpan CloseDeadline = TimeSpan.FromSeconds(5);

    private readonly TimeSpan watchInterval = watchEvery ?? TimeSpan.FromSeconds(1);

    public string Name => "remote-worker";

    /// <summary>
    /// The close's own deadline and a margin. How long the worker takes to stop is not in it: once
    /// the task is closed nothing the worker does can reach the attempt's folder.
    /// </summary>
    public TimeSpan StopAllowance => CloseDeadline + TimeSpan.FromSeconds(3);

    /// <summary>
    /// What can be said of every worker, which is nothing about its isolation. A step is held to what
    /// the router found the workers that may take it to offer, never to this.
    /// </summary>
    public RunnerCapabilities Capabilities { get; } = new(
        CancelStep: true, LiveLogs: false, NetworkIsolation: false, ResourceLimits: false, Confined: false, PerJobIsolation: false,
        ResourceMetrics: false, RunnerCapabilities.CopyInputs, MaxInputBytes: 0, MaxOutputBytes: 0, ToolVersion: null);

    public bool Serves(string placement) => options.Value.Enabled && StepPlacements.CapabilityOf(placement) is not null;

    /// <summary>Offers the step for as long as the installation lets one attempt wait for a worker.</summary>
    public Task<StepExecution> DispatchAsync(StepInvocation step, CancellationToken ct) => OfferAsync(step, null, ct);

    /// <summary>
    /// Offers the step on <paramref name="terms"/>, for a caller that has another runner for it: its
    /// completion then throws <see cref="StepNotTakenException"/> when no worker began it. With none,
    /// as <see cref="DispatchAsync"/>.
    /// </summary>
    public async Task<StepExecution> OfferAsync(StepInvocation step, OfferTerms? terms, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(step);
        ct.ThrowIfCancellationRequested();

        // Before the task is there: an upload never makes a folder, so that one of an attempt whose
        // folder was deleted cannot bring it back.
        Directory.CreateDirectory(StepFolders.PartsOf(step.Folders));
        var listening = sinks.Open(step);

        // Said before a worker can know of the step: the claim says that it was taken, and is not said over.
        Waiting(step);
        Guid taskId;
        try
        {
            taskId = await AddTaskAsync(step.Request, ct);
        }
        catch
        {
            listening.Dispose();
            throw;
        }

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completion = Task.Run(async () =>
        {
            using (listening)
            {
                return await RunAsync(step, taskId, terms, started, ct);
            }
        }, CancellationToken.None);
        return new StepExecution(step.Request.AttemptId, completion, started.Task);
    }

    public async Task CancelAsync(StepExecution execution, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(execution);
        if (sinks.Find(execution.AttemptId) is { } step)
        {
            StepFolders.MarkCancelled(step.Folders);
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await WorkerTasksSql.AskToStopAsync(db, execution.AttemptId, ct);
    }

    private async Task<Guid> AddTaskAsync(StepRequest request, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var step = await db.PipelineStepRuns.AsNoTracking()
            .Where(s => s.PipelineRunId == request.RunId && s.StepId == request.StepId)
            .Join(db.PipelineRuns, s => s.PipelineRunId, r => r.Id, (s, r) => new { s.Id, s.Placement, r.PipelineProjectId })
            .FirstOrDefaultAsync(ct)
            ?? throw NotNow("the step is gone");
        var type = catalogue.Find(request.Type);
        if (type is null || StepPlacements.CapabilityOf(step.Placement ?? type.Placement) is not { } capability)
        {
            throw NotNow($"no worker runs a step of type {request.Type}");
        }

        var task = new PipelineWorkerTask
        {
            AttemptId = request.AttemptId,
            StepRunId = step.Id,
            RunId = request.RunId,
            ProjectId = step.PipelineProjectId,
            Capability = capability,
            StepType = request.Type,
            ResourceClass = type.ResourceClass,
            Sandbox = WorkerDownloads.WriteSandbox(request.Sandbox),
            DisclosesLocation = type.DisclosesExactLocation,
            TimeoutSeconds = request.TimeoutSeconds,
            InputBytes = request.Inputs.Sum(i => i.SizeBytes),
            MaxOutputBytes = request.Limits.MaxOutputBytes,
            MaxOutputFiles = request.Limits.MaxOutputFiles,
            Inputs = WorkerTasks.WriteInputs(request.Inputs),
            State = PipelineWorkerTaskState.Offered,
        };
        db.PipelineWorkerTasks.Add(task);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            // An attempt is offered once. A second dispatch of one is a defect, and the first one's
            // task is not this one's to watch.
            throw NotNow("the attempt has a task already", e);
        }

        return task.Id;
    }

    /// <summary>How a watch ended: what the engine is answered, one of the first two.</summary>
    /// <param name="Outcome">The step's outcome.</param>
    /// <param name="Failure">Why there is none.</param>
    /// <param name="Unclosed">The database would not have the task closed.</param>
    private sealed record Ending(StepLaunchOutcome? Outcome, Exception? Failure, bool Unclosed = false);

    private async Task<StepLaunchOutcome> RunAsync(
        StepInvocation step, Guid taskId, OfferTerms? terms, TaskCompletionSource started, CancellationToken ct)
    {
        Ending ending;
        try
        {
            ending = await WatchAsync(step, taskId, terms, started, ct);
        }
        catch (Exception e)
        {
            ending = new Ending(null, e);
        }

        // Closed already on every way out but the engine's own: it stopped waiting, or something
        // here went wrong.
        if (ending.Unclosed
            || !await WithinDeadlineAsync((db, deadline) => WorkerTasksSql.CloseAsync(db, taskId, WorkerTaskClosings.Withdrawn, deadline)))
        {
            logger.LogWarning("The task of step attempt {AttemptId} could not be closed; its folder is left as it is", step.Request.AttemptId);
            return new StepLaunchOutcome(StepExitCodes.NotSeen, false, null, Name, null, 0, Unsettled: true);
        }

        return ending.Outcome ?? throw ending.Failure!;
    }

    private async Task<Ending> WatchAsync(
        StepInvocation step, Guid taskId, OfferTerms? terms, TaskCompletionSource started, CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var over = await LookAsync(step, taskId, terms, started, ct);
            if (over is not null)
            {
                return over;
            }

            await Task.Delay(watchInterval, clock, ct);
        }
    }

    /// <summary>One look at the task: what it calls for is done, and null says to go on watching.</summary>
    private async Task<Ending?> LookAsync(
        StepInvocation step, Guid taskId, OfferTerms? terms, TaskCompletionSource started, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var seen = await WorkerTasksSql.LookAsync(db, taskId, terms?.Wait ?? options.Value.OfferWait, ct);
            if (seen is null)
            {
                return Over(NotNow("its task is gone"));
            }

            if (seen.Contacted)
            {
                started.TrySetResult();
            }

            switch (seen.State)
            {
                case PipelineWorkerTaskState.Offered when seen.CancelRequested:
                    return await EndAsync(taskId, seen, WorkerTaskClosings.Cancelled, () => Stopped(step, seen));
                case PipelineWorkerTaskState.Offered when terms is not null && (seen.OfferedTooLong || !await terms.AnyoneFree(ct)):
                    // Closed only while it is still on offer: a worker that claims it in this moment has it.
                    return await EndAsync(taskId, seen, WorkerTaskClosings.Unclaimed, () => Over(new StepNotTakenException()));
                case PipelineWorkerTaskState.Claimed when terms is not null && seen is { LeaseOver: true, Contacted: false, OfferedTooLong: true }:
                    // Its holder was sent nothing, and under a lease that is over it is sent nothing any more.
                    return await EndAsync(taskId, seen, WorkerTaskClosings.Unclaimed, () => Over(new StepNotTakenException()));
                case PipelineWorkerTaskState.Offered when seen.OfferedTooLong:
                    return await EndAsync(taskId, seen, WorkerTaskClosings.Unclaimed, () => Over(NotNow("no worker took it in time")));
                case PipelineWorkerTaskState.Claimed when seen.CancelRequested && (seen.CancelDelivered || seen.LeaseOver):
                    return await EndAsync(taskId, seen, WorkerTaskClosings.Cancelled, () => Stopped(step, seen));
                case PipelineWorkerTaskState.Claimed when seen is { LeaseOver: true, Contacted: false, OfferedTooLong: false }:
                    if (await WorkerTasksSql.PutBackAsync(db, taskId, ct))
                    {
                        Waiting(step);
                    }

                    return null;
                case PipelineWorkerTaskState.Claimed when seen.LeaseOver:
                    return await EndAsync(taskId, seen, WorkerTaskClosings.Expired, () => Over(new StepTransientException(
                        PipelineFailureSentences.WorkerLost, "The worker that ran the step stopped answering.")));
                case PipelineWorkerTaskState.Reported:
                    var said = seen.Outcome is { } json ? WorkerProtocol.Parse<WorkerOutcome>(json) : null;
                    return await EndAsync(
                        taskId, seen, said is { GaveUp: null } ? WorkerTaskClosings.Completed : WorkerTaskClosings.Failed, () => Reported(step, seen, said));
                case PipelineWorkerTaskState.Closed:
                    return Over(NotNow("its task was taken back"));
                default:
                    return null;
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // One missed look costs a second: what the row says is still there at the next.
            logger.LogWarning(e, "The task of step attempt {AttemptId} could not be looked at", step.Request.AttemptId);
            return null;
        }
    }

    /// <summary>
    /// Closes the task as it was seen and answers <paramref name="ending"/>; null when it has moved on
    /// since, for another look.
    /// </summary>
    private async Task<Ending?> EndAsync(Guid taskId, WorkerTaskLook seen, string closing, Func<Ending> ending)
    {
        var closed = false;
        return !await WithinDeadlineAsync(async (db, deadline) => closed = await WorkerTasksSql.CloseFromAsync(db, taskId, seen.State, closing, deadline))
            ? new Ending(null, null, Unclosed: true)
            : closed ? ending() : null;
    }

    /// <summary>What a worker's report is to the engine.</summary>
    private static Ending Reported(StepInvocation step, WorkerTaskLook seen, WorkerOutcome? said)
    {
        var worker = seen.Worker!;
        switch (said)
        {
            case { GaveUp: null }:
                // The result is the file its report put in place, read and judged like any step's.
                return Over(new StepLaunchOutcome(
                    said.ExitCode, said.TimedOut, null, worker, null, said.WallSeconds,
                    said.Resources is { } measured ? StepContract.ParseResources(measured.GetRawText()) : null));
            case { GaveUp: WorkerProtocol.FailTransient }:
                return Over(new StepTransientException(
                    WorkerFailureCodes.OfTransient(said.Code), "The worker could not run the step now."));
            case { GaveUp: WorkerProtocol.FailUnsettled }:
                // Settled here: what may still run is on the worker, and this folder holds only what
                // the server put into it.
                return Over(new StepLaunchOutcome(
                    1, false, Result(step, StepContract.StatusFailed, PipelineFailureSentences.CompileUnsettled), worker, null, said.WallSeconds));
            default:
                // It would not run the step, or went wrong itself. Its own words are in the step's log.
                return Over(new StepLaunchOutcome(
                    StepExitCodes.Crashed, false, Result(step, StepContract.StatusFailed, PipelineFailureSentences.WorkerRefused), worker, null, 0));
        }
    }

    /// <summary>A step that was stopped, as a runner of this server answers one.</summary>
    private Ending Stopped(StepInvocation step, WorkerTaskLook seen) =>
        Over(new StepLaunchOutcome(StepExitCodes.Ok, false, Result(step, StepContract.StatusCancelled, null), seen.Worker ?? Name, null, 0));

    private static StepResult Result(StepInvocation step, string status, string? code) =>
        new(StepContract.ResultSchema, step.Request.AttemptId, status, code, null, [], null, null);

    private static Ending Over(StepLaunchOutcome outcome) => new(outcome, null);

    private static Ending Over(Exception failure) => new(null, failure);

    private static StepTransientException NotNow(string why, Exception? inner = null) =>
        new(PipelineFailureSentences.WorkerUnavailable, $"No worker ran the step: {why}.", inner);

    private void Waiting(StepInvocation step) => step.Progress.Report(new StepProgress(
        step.Request.AttemptId, null, StepProgressCodes.Words(StepProgressCodes.WorkerWaiting), clock.GetUtcNow(), StepProgressCodes.WorkerWaiting));

    /// <summary>Does something to the task on a connection of its own, again and again until the deadline; false when it could not be done.</summary>
    private async Task<bool> WithinDeadlineAsync(Func<SilexGisDbContext, CancellationToken, Task> act)
    {
        using var deadline = new CancellationTokenSource(CloseDeadline);
        while (true)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await act(scope.ServiceProvider.GetRequiredService<SilexGisDbContext>(), deadline.Token);
                return true;
            }
            catch (Exception e)
            {
                if (deadline.IsCancellationRequested)
                {
                    logger.LogWarning(e, "A build worker's task could not be closed in time");
                    return false;
                }

                await Task.WhenAny(Task.Delay(watchInterval, deadline.Token));
            }
        }
    }
}
