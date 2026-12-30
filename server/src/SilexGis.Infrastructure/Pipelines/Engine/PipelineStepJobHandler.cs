// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Store;
using SilexGis.Infrastructure.Pipelines.Workers;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Infrastructure.Pipelines.Engine;

/// <summary>
/// Runs one step of a pipeline run: opens an attempt, refuses what cannot run, lays out the
/// attempt's folders, hands it to its runner, watches for a cancel and a timeout, judges how it
/// ended, and closes it — then the run is moved on in the same transaction as the close.
/// </summary>
/// <remarks>
/// <para>
/// The job's attempt is the step's attempt: the queue counts it, and the opening and the closing
/// are each fenced on it. A runner that outlives its lease finds, at its close, that the job is no
/// longer its own and writes nothing; its log lines and progress are fenced the same way.
/// </para>
/// <para>
/// Each transaction of a job is a scope of its own. The worker's context, which this handler is
/// resolved with, is touched only when the queue gives a job up (<see cref="AbandonedAsync"/>):
/// the worker saves that context after the handler returns, so anything left on it — a rolled-back
/// transaction's rows — would ride on that save.
/// </para>
/// <para>
/// Every attempt holds its step's fence (<see cref="StepFenceSql"/>) from before it is opened until
/// after it is closed. A second runner handed the same step — the job taken back from a runner
/// thought lost that still works — waits for the fence instead of opening an attempt beside the
/// first, and a holder whose fence is lost stops its attempt. The job's fence keeps a late runner's
/// rows out; this one keeps two attempts of one step from working at the same time at all, which is
/// what a step that writes on its own in this process needs.
/// </para>
/// <para>
/// A failed step is a finished job: the handler returns normally. It throws only for a host that is
/// stopping and for a failure in passing the queue will run again. An attempt that ended by itself,
/// with nothing of it running any more, is closed with its own code before its job is handed back;
/// any other is left open, and the next claim gives it time to settle and closes it lost.
/// </para>
/// </remarks>
public sealed class PipelineStepJobHandler(
    IServiceProvider services,
    IServiceScopeFactory scopes,
    IStepCatalogue catalogue,
    IEnumerable<IStepRunner> runners,
    StepRouter router,
    PipelineArtefactStore store,
    IOptions<PipelineOptions> options,
    IOptions<PipelineWorkerOptions> workers,
    IOptions<FilesOptions> files,
    IOptions<SurveyCompilerOptions> compilerOptions,
    StepFenceConnection fenceConnection,
    StepSeat seat,
    PipelineTelemetry telemetry,
    ILogger<PipelineStepJobHandler> logger,
    PipelineStepObserver? observer = null) : IProcessingJobHandler
{
    /// <summary>How often a running step's watcher looks for a cancel.</summary>
    public static readonly TimeSpan CancelPoll = TimeSpan.FromSeconds(2);

    /// <summary>Added to a step's own timeout before the engine stops waiting: the runner's own timeout fires first.</summary>
    public static readonly TimeSpan TimeoutGrace = TimeSpan.FromSeconds(30);

    public string Kind => ProcessingJobKinds.PipelineStep;

    private TimeSpan Grace => observer?.TimeoutGrace ?? TimeoutGrace;

    public bool RetriesPassingFailures => true;

    public async Task ExecuteAsync(ProcessingJob job, CancellationToken ct)
    {
        if (StepRunIdOf(job) is not { } stepRunId)
        {
            logger.LogWarning("Pipeline step job {JobId} names no step", job.Id);
            return;
        }

        // A cheap first look, unlocked: nothing is ever written from it. A job left over from a
        // state its step has left does nothing.
        Guid runId;
        TimeSpan longestHold;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var seen = await db.PipelineStepRuns.AsNoTracking()
                .Where(s => s.Id == stepRunId)
                .Select(s => new { s.PipelineRunId, s.Status, s.TimeoutSeconds, s.StepType })
                .SingleOrDefaultAsync(ct);
            if (seen is null || seen.Status is not (PipelineStatus.Queued or PipelineStatus.Running))
            {
                return;
            }

            var runStatus = await db.PipelineRuns.AsNoTracking().Where(r => r.Id == seen.PipelineRunId).Select(r => (PipelineStatus?)r.Status).SingleOrDefaultAsync(ct);
            if (runStatus is null || PipelineStates.IsTerminal(runStatus.Value))
            {
                return;
            }

            runId = seen.PipelineRunId;

            // The time an honest holder of the step can take: its own limit — the step's own setting
            // or else its type's, as the attempt would be opened with — and the engine's grace.
            var seconds = seen.TimeoutSeconds ?? (int)(catalogue.Find(seen.StepType)?.DefaultTimeout.TotalSeconds ?? 600);
            longestHold = LongestHold(TimeSpan.FromSeconds(seconds), Grace, observer?.FenceSettle ?? StepFenceSql.Settle, options.Value, runners, router.RemoteHold);
        }

        if (observer?.AfterRead is { } afterRead)
        {
            await afterRead(stepRunId);
        }

        // Taken before the attempt is opened: a second runner must not open an attempt — and so take
        // the step's row away from the first — while the first still works. Held until after the
        // close, whatever happens; disposing it ends its session, which lets it go.
        await using var fence = await HoldFenceAsync(stepRunId, longestHold, ct);
        await SettleAfterTakeOverAsync(job, stepRunId, ct);

        OpenedAttempt? opened;
        await using (var scope = scopes.CreateAsyncScope())
        {
            opened = await scope.ServiceProvider.GetRequiredService<PipelineEngine>().OpenAsync(job, stepRunId, runId, ct);
        }

        if (opened is null)
        {
            return;
        }

        using var span = telemetry.StepStarted(opened);
        var settings = options.Value;
        await using var log = new StepLogWriter(scopes, opened.StepRunId, job.Id, opened.Attempt, settings.MaxStepLogBytes, logger);
        await using var progress = new StepProgressWriter(scopes, opened.StepRunId, job.Id, opened.Attempt, logger);
        log.Start();
        progress.Start();
        var underWay = new AttemptUnderWay();
        var leftOpen = true;
        var hostStopping = false;
        try
        {
            AttemptClosing closing;
            try
            {
                closing = await RunAttemptAsync(opened, log, progress, underWay, fence.Lost, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                hostStopping = true;
                throw;
            }
            catch (Exception e) when (JobRetry.WillBeRetried(job, e, ct))
            {
                logger.LogWarning(e, "Pipeline step {StepRunId}, attempt {Attempt}, failed in passing", opened.StepRunId, opened.Attempt);
                if (e is StepTransientException { Code: PipelineFailureSentences.WorkerUnavailable })
                {
                    await progress.DisposeAsync();
                    await SayWaitingForWorkerAsync(opened, job, ct);
                }

                // With the fence gone, or something of the attempt perhaps still at work, it is not
                // this one's to say that the attempt is over.
                if (!underWay.MayStillRun && !fence.Lost.IsCancellationRequested)
                {
                    // Its log first: a step that ends with this takes no more lines.
                    await KeepLogAsync(log);
                    await HandBackAsync(job, opened, e, ct);
                }

                throw;
            }
            catch (StepTransientException e)
            {
                // A runner's "not now" on the last attempt the queue allows keeps its own code.
                logger.LogWarning(e, "Pipeline step {StepRunId} could not be run on its last attempt", opened.StepRunId);
                closing = AttemptClosing.Failed(e.Code);
            }
            catch (StepFolderException e)
            {
                log.Write(StepLogStreams.Engine, e.Message + "\n");
                closing = AttemptClosing.Failed(e.Code);
            }
            catch (PipelineStoreException e)
            {
                log.Write(StepLogStreams.Engine, e.Message + "\n");
                closing = AttemptClosing.Failed(e.Code);
            }
            catch (Exception e)
            {
                logger.LogError(e, "Pipeline step {StepRunId}, attempt {Attempt}, failed unexpectedly", opened.StepRunId, opened.Attempt);
                closing = AttemptClosing.Failed(PipelineFailureSentences.Unexpected);
            }

            await progress.DisposeAsync();
            await log.StopAsync();

            // Written while the step is still running, on a connection of its own: the close's
            // own flush rides on the close's transaction, and lines it took would be lost with it
            // if that rolled back.
            try
            {
                await log.FlushAsync(null, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogWarning(e, "Pipeline step {StepRunId}: the end of its log could not be written before its close", opened.StepRunId);
            }

            if (observer?.BeforeClose is { } beforeClose)
            {
                await beforeClose(opened.StepRunId);
            }

            await using (var scope = scopes.CreateAsyncScope())
            {
                if (await scope.ServiceProvider.GetRequiredService<PipelineEngine>().CloseAsync(job, opened, closing, log, ct))
                {
                    telemetry.StepEnded(span, opened, closing);
                }
            }

            leftOpen = false;
        }
        finally
        {
            if (leftOpen)
            {
                // The step is not over, whether or not its attempt is; what it wrote is kept.
                telemetry.StepNotOver(span, opened, hostStopping);
                await KeepLogAsync(log);
            }

            if (underWay is { Folders: { } kept, KeepFolders: true })
            {
                // Something the step started may still work there: what is in it may change between
                // a check and a delete, so it is left whole for the work directory's sweep, which
                // removes it once it is older than any step may run, or for the administrator.
                logger.LogWarning(
                    "Pipeline step {StepRunId}, attempt {Attempt}: its folder {Folder} is kept, since not everything it started was confirmed ended",
                    opened.StepRunId, opened.Attempt, kept.Root);
            }
            else if (underWay.Folders is { } folders && !hostStopping)
            {
                StepFolders.Delete(folders, logger);
            }
        }
    }

    public async Task AbandonedAsync(ProcessingJob job, CancellationToken ct)
    {
        if (StepRunIdOf(job) is not { } stepRunId)
        {
            return;
        }

        // The worker's own context and the sweep's transaction: the step's end commits with the
        // job's, or neither does.
        await services.GetRequiredService<PipelineEngine>().AbandonAsync(stepRunId, ct);
    }

    /// <summary>
    /// Holds the step's fence, waiting for it while another session holds it. Gives up — as the
    /// runner's "not now", which the queue tries again — only once the wait has lasted longer than an
    /// honest holder can take (<see cref="LongestHold"/>). The job's lease is kept meanwhile by
    /// the worker, as for any running handler.
    /// </summary>
    /// <remarks>
    /// A refusal is waited out here rather than answered by a retry because the queue's retries span
    /// two and a half minutes in all — shorter than many a step — and each one spends an attempt.
    /// </remarks>
    private async Task<StepFence> HoldFenceAsync(Guid stepRunId, TimeSpan longest, CancellationToken ct)
    {
        var poll = observer?.FencePoll ?? StepFenceSql.Poll;
        var waited = Stopwatch.StartNew();
        var said = false;
        while (true)
        {
            if (await StepFenceSql.TryHoldAsync(fenceConnection, stepRunId, observer?.FenceWatch, ct) is { } fence)
            {
                return fence;
            }

            observer?.FenceRefused?.Invoke(stepRunId);
            if (!said)
            {
                logger.LogInformation("Pipeline step {StepRunId} is held by another attempt; waiting for it to end", stepRunId);
                said = true;
            }

            if (waited.Elapsed > longest)
            {
                throw new StepTransientException(
                    PipelineFailureSentences.StepBusy,
                    $"Pipeline step {stepRunId} was held by another attempt for longer than an honest one can take.");
            }

            await Task.Delay(poll, ct);
        }
    }

    /// <summary>
    /// How long an honest holder of a step with this time limit can keep its fence: the limit and the
    /// engine's grace, which start only once the step has begun; before that, a compile's wait for a
    /// turn at the compiler and the settle a holder that took the step over waited before opening;
    /// after them, the grace a cancelled step is given before the engine stops waiting for it. A
    /// step that may go to another machine can wait for one before it waits for a turn here, be stopped
    /// through that runner, and take the transfers beside its limit (<paramref name="remote"/>, all
    /// zero when none can).
    /// </summary>
    /// <remarks>
    /// Any step is given both waits and the longest stop any runner can take: which
    /// runner a step goes to is known only once its attempt is opened, and waiting too little is the
    /// costly mistake — on the queue's last attempt the claimant gives up and the honest holder's work
    /// is thrown away with the step.
    /// </remarks>
    internal static TimeSpan LongestHold(
        TimeSpan timeLimit, TimeSpan grace, TimeSpan settle, PipelineOptions settings, IEnumerable<IStepRunner> localRunners,
        (TimeSpan Wait, TimeSpan Stop, TimeSpan Transfer) remote)
    {
        var longestStop = localRunners.Select(StopAllowanceOf).Aggregate(remote.Stop, Longer);
        return timeLimit + grace + remote.Transfer + remote.Wait + settings.EffectiveCompileQueueWait + settle + CancelGraceFor(settings, longestStop) + longestStop;
    }

    private static TimeSpan Longer(TimeSpan one, TimeSpan other) => one > other ? one : other;

    /// <summary>
    /// How long a step asked to stop is given before the engine stops waiting for it: the
    /// installation's grace, and never less than its runner's own stop takes — a runner that is still
    /// stopping the step as it means to is not given up on halfway.
    /// </summary>
    private static TimeSpan CancelGraceFor(PipelineOptions settings, TimeSpan stopAllowance)
    {
        var grace = settings.CancelGrace < TimeSpan.Zero ? TimeSpan.Zero : settings.CancelGrace;
        return Longer(grace, stopAllowance);
    }

    private static TimeSpan StopAllowanceOf(IStepRunner runner) =>
        runner.StopAllowance < TimeSpan.Zero ? TimeSpan.Zero : runner.StopAllowance;

    /// <summary>
    /// Whether an attempt the engine stopped waiting for ended settled, by the runner's own word:
    /// its end is waited for up to the runner's stop allowance, and it is settled only when it ended
    /// within it and did not say that something it started may still run. An end by an exception is
    /// an end — nothing of an in-process call goes on after it, and a runner that stops a process
    /// answers an unsettled stop as an outcome. Throws when the host stops meanwhile.
    /// </summary>
    private static async Task<bool> EndedSettledAsync(Task<StepLaunchOutcome> completion, TimeSpan allowance, CancellationToken ct)
    {
        try
        {
            await completion.WaitAsync(allowance, ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Not ended in time, or ended by throwing: told apart below.
        }

        ct.ThrowIfCancellationRequested();
        return completion.IsCompleted && !(completion.IsCompletedSuccessfully && completion.Result.Unsettled);
    }

    /// <summary>
    /// With the fence held: when the step still shows an earlier attempt that was opened and never
    /// closed, that attempt's runner did not let go of the fence by closing it, and may still be
    /// working — a database restart frees every fence at once. It is given the time to notice and
    /// stop before this attempt is opened.
    /// </summary>
    private async Task SettleAfterTakeOverAsync(ProcessingJob job, Guid stepRunId, CancellationToken ct)
    {
        bool leftOpen;
        await using (var scope = scopes.CreateAsyncScope())
        {
            leftOpen = await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().PipelineStepAttempts.AsNoTracking()
                .AnyAsync(a => a.PipelineStepRunId == stepRunId && a.Status == PipelineAttemptStatus.Running && a.Attempt < job.Attempts, ct);
        }

        if (leftOpen)
        {
            logger.LogInformation("Pipeline step {StepRunId} is taken over from an attempt left open; waiting for it to settle", stepRunId);
            await Task.Delay(observer?.FenceSettle ?? StepFenceSql.Settle, ct);
        }
    }

    private static StepTransientException FenceLost(OpenedAttempt opened) => new(
        PipelineFailureSentences.StepBusy,
        $"Pipeline step {opened.StepRunId}, attempt {opened.Attempt}, lost its fence while it ran: another attempt may be running.");

    /// <summary>
    /// The time the step's tools stamp their outputs with: the commit's, or the run's creation when
    /// the commit's cannot be used. Both are facts of the run, never the clock's, so every attempt
    /// of one run is given the same number.
    /// </summary>
    internal static long SourceDateEpochOf(OpenedAttempt opened) => CompileEpoch.For(opened.CommitTime, opened.RunCreatedAt);

    /// <summary>
    /// How a build worker failed the attempt before this one, read from that attempt's task. Not from
    /// the attempt's own row: that says lost of one whose process died, whatever its worker did, and
    /// carries a worker's own code where only that a worker gave the step up matters. Null when no
    /// worker had it and it was not for want of one that it ended.
    /// </summary>
    private async Task<string?> PreviousFailureAsync(OpenedAttempt opened, CancellationToken ct)
    {
        if (!workers.Value.Enabled || opened.Attempt <= 1)
        {
            return null;
        }

        await using var scope = scopes.CreateAsyncScope();
        return WorkerTaskClosings.FailureCode(await WorkerTasksSql.PreviousClosingAsync(
            scope.ServiceProvider.GetRequiredService<SilexGisDbContext>(), opened.StepRunId, opened.Attempt, ct));
    }

    /// <summary>
    /// Says on a step no worker took that it waits for one: until its next try its row reads
    /// "running", and nobody could tell why nothing happens. A row that cannot be written keeps
    /// what it says; the try after this one matters more.
    /// </summary>
    private async Task SayWaitingForWorkerAsync(OpenedAttempt opened, ProcessingJob job, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await PipelineRunsSql.ReportProgressAsync(
                scope.ServiceProvider.GetRequiredService<SilexGisDbContext>(), opened.StepRunId, job.Id, opened.Attempt,
                null, StepProgressCodes.Words(StepProgressCodes.WorkerWaiting), StepProgressCodes.WorkerWaiting, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "Pipeline step {StepRunId}: that it waits for a worker could not be written", opened.StepRunId);
        }
    }

    /// <summary>What the way out of an attempt needs to know of it, however it ended.</summary>
    private sealed class AttemptUnderWay
    {
        /// <summary>Its folders, once they are made.</summary>
        public StepFolderPaths? Folders { get; set; }

        /// <summary>
        /// The folder must be left as it is: something the step started may still run there — the
        /// runner said so, or did not end even after it was given its own stop's time.
        /// </summary>
        public bool KeepFolders { get; set; }

        /// <summary>
        /// Something of the attempt may still be at work: it was given to a runner, and the runner has
        /// not said that it is over. Set before the runner is asked, and taken back only on its word.
        /// </summary>
        public bool MayStillRun { get; set; }
    }

    /// <summary>
    /// Closes an attempt that ended by itself before its job goes back to the queue, so that the next
    /// one need not wait for it and the history says how it ended. One that cannot be closed is left
    /// open, as that of a process that died is.
    /// </summary>
    private async Task HandBackAsync(ProcessingJob job, OpenedAttempt opened, Exception failure, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<PipelineEngine>().HandBackAsync(
                job, opened, failure is StepTransientException { Code: var code } ? code : PipelineFailureSentences.Unexpected, ct);
        }
        catch (Exception e)
        {
            logger.LogWarning(
                e, "Pipeline step {StepRunId}, attempt {Attempt}: that it ended could not be written; it is left open", opened.StepRunId, opened.Attempt);
        }
    }

    private async Task<AttemptClosing> RunAttemptAsync(
        OpenedAttempt opened, StepLogWriter log, StepProgressWriter progress, AttemptUnderWay underWay, CancellationToken lost, CancellationToken ct)
    {
        var type = catalogue.Find(opened.StepType);
        if (type is null || type.Retired)
        {
            return AttemptClosing.Failed(PipelineFailureSentences.StepTypeUnknown);
        }

        var settings = options.Value;
        var sandbox = opened.PlanStep?.Sandbox ?? type.Sandbox;
        var limits = LimitsFor(opened.StepType, settings);
        var route = await router.RouteAsync(
            new StepRouteQuestion(
                StepRouter.FactsOf(
                    type, opened.RunId, opened.Placement, sandbox, opened.TimeoutSeconds, opened.Inputs.Sum(i => i.SizeBytes), limits.MaxOutputBytes),
                opened.Placement,
                opened.Attempt,
                await PreviousFailureAsync(opened, ct)),
            ct);
        if (route is not { Runner: { } runner, Capabilities: { } capabilities })
        {
            var code = route.FailureCode ?? PipelineFailureSentences.CapabilityMissing;
            log.Write(
                StepLogStreams.Engine,
                code == PipelineFailureSentences.CapabilityMissing
                    ? $"Nothing here runs steps placed on '{opened.Placement}'.\n"
                    : PipelineFailureSentences.For(code) + "\n");
            return route.Passing
                ? throw new StepTransientException(code, $"Pipeline step {opened.StepRunId}: nothing could take it now ({code}).")
                : AttemptClosing.Failed(code);
        }

        var unmet = SandboxRequirements.Unmet(sandbox, capabilities);
        if (unmet.Count > 0)
        {
            log.Write(StepLogStreams.Engine, $"The runner cannot hold the step to: {string.Join(", ", unmet)}.\n");
            return AttemptClosing.Failed(PipelineFailureSentences.RequirementRefused, runner.Name);
        }

        // The build's space limits, asked once: before its first step, never before a later one, so
        // a build that has compiled for ten minutes is not refused at its import. Older builds are
        // dropped to make room; only when that is not enough is the build refused.
        if (opened.PlanStep is null || opened.PlanStep.DependsOn.Count == 0)
        {
            await using var capScope = scopes.CreateAsyncScope();
            var room = await capScope.ServiceProvider.GetRequiredService<PipelineStoreCaps>()
                .MakeRoomAsync(capScope.ServiceProvider.GetRequiredService<SilexGisDbContext>(), opened.ProjectId, ct);
            if (room != StoreRoom.Enough)
            {
                log.Write(StepLogStreams.Engine, "The builds of this repository, or of all repositories, are at their space limit, and no older build can be removed.\n");
                return AttemptClosing.Failed(
                    room == StoreRoom.ProjectFull ? PipelineFailureSentences.ProjectStoreFull : PipelineFailureSentences.StoreFull, runner.Name);
            }
        }

        // Short of free space: a clean-up that frees space sooner than the daily one is queued, and
        // the queue tries the step again; on its last attempt it fails as the store being full.
        if ((observer?.FreeBytes ?? store.FreeBytes)() < settings.StoreMinFreeBytes)
        {
            log.Write(StepLogStreams.Engine, "There is too little free space beside the pipeline's store to start the step.\n");
            await using (var floorScope = scopes.CreateAsyncScope())
            {
                await PipelineRetentionHandler.QueueUrgentAsync(floorScope.ServiceProvider.GetRequiredService<SilexGisDbContext>(), ct);
            }

            throw new StepTransientException(
                PipelineFailureSentences.StoreFull, $"Pipeline step {opened.StepRunId}: too little free space beside the store to start it.");
        }

        var folders = StepFolders.Create(settings.WorkRoot(files.Value.Root), opened.AttemptId);
        underWay.Folders = folders;
        // A step given its inputs by reference reads the rows they are named by, and no file of
        // them is laid out for it.
        if (!type.InputsByReference)
        {
            await StepFolders.MaterialiseInputsAsync(folders, opened.Inputs, store, ct);
        }

        observer?.AfterInputs?.Invoke(opened.StepId, folders);
        StepFolders.AssertNoLinks(folders.Input);

        var request = new StepRequest(
            StepContract.RequestSchema,
            opened.AttemptId,
            opened.RunId,
            opened.StepId,
            opened.StepType,
            opened.Attempt,
            opened.PlanStep?.Parameters ?? FetchParameters(opened),
            opened.Inputs,
            opened.PlanStep?.Outputs ?? [.. type.Outputs.Select(p => new StepOutputSpec(p.Name, p.Kind, p.Many))],
            opened.TimeoutSeconds,
            sandbox,
            limits,
            SourceDateEpochOf(opened));
        await StepFolders.WriteRequestAsync(folders, request, ct);

        // Two sources of the engine's own beside the job's token, so the verdict can tell a timeout
        // from a cancel: a step that ignores a cancel ends cancelled after the grace, never timed out.
        // The timeout is armed only once the step has really begun: a compile that waits its turn at
        // the compiler does not spend its own time waiting. The fence's loss stops the step as a
        // user's stop would, and the attempt then ends as a failure in passing.
        using var timeout = new CancellationTokenSource();
        using var cancel = new CancellationTokenSource();
        using var stepCt = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token, cancel.Token, lost);
        if (route.Elsewhere)
        {
            // Waiting for a machine, and for what it does then, is nothing a step worker has to be kept for.
            seat.Leave();
        }

        StepExecution execution;
        underWay.MayStillRun = true;
        try
        {
            execution = await runner.DispatchAsync(new StepInvocation(request, folders, log, progress), stepCt.Token);
        }
        catch (StepTransientException)
        {
            // Its "not now": it started nothing. Any other way out of a dispatch says nothing of that.
            underWay.MayStillRun = false;
            throw;
        }
        catch (OperationCanceledException) when (lost.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw FenceLost(opened);
        }

        ArmWhenStarted(execution.Started, timeout, TimeSpan.FromSeconds(opened.TimeoutSeconds) + Grace + route.TransferAllowance);

        var cancelDelivered = false;
        using var watching = new CancellationTokenSource();
        var watcher = Task.Run(async () =>
        {
            try
            {
                while (!await CancelAskedAsync(opened.RunId, watching.Token))
                {
                    await Task.Delay(CancelPoll, watching.Token);
                }

                // A step that cannot be stopped midway is left to finish: no cancel is delivered to
                // it, and a real failure of it is never reported as cancelled.
                if (!opened.Cancellable)
                {
                    return;
                }

                Volatile.Write(ref cancelDelivered, true);
                try
                {
                    await runner.CancelAsync(execution, watching.Token);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    // The grace and the engine's own stop below still follow: a runner that could
                    // not be told is waited for no longer than one that was told and ignored it.
                    logger.LogWarning(e, "Pipeline step {StepRunId}: its runner could not be asked to stop", opened.StepRunId);
                }

                await Task.Delay(CancelGraceFor(settings, StopAllowanceOf(runner)), watching.Token);
                await cancel.CancelAsync();
            }
            catch (OperationCanceledException)
            {
            }
        });

        StepLaunchOutcome? outcome = null;
        try
        {
            outcome = await execution.Completion.WaitAsync(stepCt.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // The step did not end in time, or not within the grace of a cancel, or the fence was
            // lost: the engine stops waiting, and judges what it saw once it knows what becomes of
            // the folder (below).
        }
        finally
        {
            await watching.CancelAsync();
            await watcher;
            if (route.Elsewhere && ct.IsCancellationRequested)
            {
                // The application is stopping, and the step was offered to other machines: its runner
                // is taking the offer back, which the application waits for and does not end under.
                // Left to itself the offer would stay until the next start, for a worker to take up
                // in vain. Bounded by the time the runner says its stop takes.
                await Task.WhenAny(execution.Completion, Task.Delay(StopAllowanceOf(runner), CancellationToken.None));
            }

            if (execution.Completion.IsCompleted)
            {
                underWay.MayStillRun = execution.Completion is { IsCompletedSuccessfully: true, Result.Unsettled: true };
            }
        }

        // What becomes of the folder is decided from whether the runner finished, never from the
        // engine's own impatience: a step the engine stopped waiting for — its token is cancelled by
        // now, so its runner is stopping it — is given its runner's own stop's time to end, and its
        // folder is deleted afterwards only if it ended and said nothing of it may still run. One
        // that has not ended by then keeps its folder, for the work directory's sweep.
        var saidUnsettled = outcome?.Unsettled ?? false;
        var settled = outcome is not null
            ? !saidUnsettled
            : await EndedSettledAsync(execution.Completion, StopAllowanceOf(runner), ct);
        if (outcome is null && execution.Completion.IsCompletedSuccessfully)
        {
            saidUnsettled = execution.Completion.Result.Unsettled;
        }

        underWay.MayStillRun = !settled;
        if (!settled)
        {
            underWay.KeepFolders = true;
            log.Write(
                StepLogStreams.Engine,
                "Not everything this step started could be confirmed ended, so its folder is kept as it is for the administrator.\n");
        }

        if (lost.IsCancellationRequested)
        {
            // Whatever the step made is not taken: another attempt may have worked beside it. A host
            // that is stopping as well leaves the attempt open, as any stop does.
            ct.ThrowIfCancellationRequested();
            throw FenceLost(opened);
        }

        var delivered = Volatile.Read(ref cancelDelivered);
        var observation = outcome is null
            ? new LaunchObservation(StepExitCodes.NotSeen, timeout.IsCancellationRequested, delivered, saidUnsettled)
            : new LaunchObservation(outcome.ExitCode, outcome.TimedOut || timeout.IsCancellationRequested, delivered, saidUnsettled);
        var (reading, result) = outcome is null
            ? (ResultReading.Missing, null)
            : await StepFolders.ReadResultAsync(folders, opened.AttemptId, outcome.Result, ct);
        if (result?.Message is { Length: > 0 } message)
        {
            log.Write(StepLogStreams.Engine, Clip(message, StepContract.MaxLoggedMessageLength) + "\n");
        }

        var check = OutputCheck.Good;
        IReadOnlyList<StoredOutput> stored = [];
        if (reading == ResultReading.Valid && result!.Status == StepContract.StatusOk
            && observation.ExitCode == StepExitCodes.Ok && !observation.TimedOut)
        {
            var checking = await StepFolders.CheckAndStoreAsync(folders.Output, result, type.Outputs, limits, store, ct);
            check = checking.Check;
            stored = checking.Outputs;
            if (check.Problem is not null)
            {
                log.Write(StepLogStreams.Engine, check.Problem + "\n");
            }
        }

        var verdict = StepVerdict.Judge(observation, reading, result, check);

        // What the step used: the runner's measure, else what an unsettled step's folder is not read
        // for, else the step's own file; the close adds what the engine knows to whichever it is.
        var resources = outcome?.Resources
            ?? (!settled ? null : StepFolders.ReadResources(folders));
        if (outcome?.Resources is null && resources is not null)
        {
            logger.LogInformation("Pipeline step {StepRunId}: its figures are the ones the step wrote itself", opened.StepRunId);
        }

        return new AttemptClosing(
            verdict,
            observation,
            reading == ResultReading.Valid ? result : null,
            verdict.Status == PipelineAttemptStatus.Succeeded ? stored : [],
            outcome?.Worker ?? runner.Name,
            outcome?.WallSeconds ?? 0,
            resources,
            !settled);
    }

    /// <summary>Arms <paramref name="timeout"/> to fire <paramref name="after"/> from when the step has really begun.</summary>
    private static void ArmWhenStarted(Task started, CancellationTokenSource timeout, TimeSpan after)
    {
        if (started.IsCompleted)
        {
            timeout.CancelAfter(after);
            return;
        }

        _ = started.ContinueWith(
            static (_, state) =>
            {
                var (source, delay) = ((CancellationTokenSource, TimeSpan))state!;
                try
                {
                    source.CancelAfter(delay);
                }
                catch (ObjectDisposedException)
                {
                    // The attempt ended meanwhile.
                }
            },
            (timeout, after),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private async Task<bool> CancelAskedAsync(Guid runId, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<SilexGisDbContext>().PipelineRuns.AsNoTracking()
                .Where(r => r.Id == runId)
                .Select(r => r.CancelRequestedAt != null)
                .SingleOrDefaultAsync(ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // One missed look costs two seconds; the next one tries again.
            logger.LogWarning(e, "Pipeline run {RunId}: could not look for a cancel", runId);
            return false;
        }
    }

    private async Task KeepLogAsync(StepLogWriter log)
    {
        try
        {
            await log.StopAsync();
            using var bounded = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await log.FlushAsync(null, bounded.Token);
        }
        catch (Exception e)
        {
            logger.LogInformation(e, "The log of an attempt left open could not be written to its end");
        }
    }

    /// <summary>
    /// How much a step may write: a compile, what the installation lets its compiler write; any
    /// other step, a repository snapshot's bound with room for the archive's own headers.
    /// </summary>
    private StepLimits LimitsFor(string stepType, PipelineOptions settings)
    {
        if (stepType == PipelineSteps.TherionCompile)
        {
            var compiler = compilerOptions.Value;
            return new StepLimits(compiler.MaxOutputBytes, compiler.OutputFileCap, StepContract.MaxOutputFiles);
        }

        var bound = settings.MaxRepositoryBytes + StepLimits.SnapshotHeadroomBytes;
        return new StepLimits(bound, bound, StepContract.MaxOutputFiles);
    }

    /// <summary>The fetch's parameters before a plan exists: the run's ref and the commit it was asked for.</summary>
    private static JsonElement FetchParameters(OpenedAttempt opened) =>
        JsonSerializer.SerializeToElement(new Dictionary<string, string?> { ["ref"] = opened.Ref, ["commit"] = opened.Commit });

    private static Guid? StepRunIdOf(ProcessingJob job)
    {
        try
        {
            return JsonSerializer.Deserialize<PipelineStepPayload>(job.Payload, JsonSerializerOptions.Web) is { StepRunId: var id } && id != Guid.Empty
                ? id
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Clip(string text, int length) => text.Length <= length ? text : text[..length];
}
