// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Store;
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
/// A failed step is a finished job: the handler returns normally. It throws only for a host that is
/// stopping and for a failure in passing the queue will run again; the attempt left open is then
/// closed lost by the next claim.
/// </para>
/// </remarks>
public sealed class PipelineStepJobHandler(
    IServiceProvider services,
    IServiceScopeFactory scopes,
    IStepCatalogue catalogue,
    IEnumerable<IStepRunner> runners,
    PipelineArtefactStore store,
    IOptions<PipelineOptions> options,
    IOptions<FilesOptions> files,
    IOptions<SurveyCompilerOptions> compilerOptions,
    ILogger<PipelineStepJobHandler> logger,
    PipelineStepObserver? observer = null) : IProcessingJobHandler
{
    /// <summary>How often a running step's watcher looks for a cancel.</summary>
    public static readonly TimeSpan CancelPoll = TimeSpan.FromSeconds(2);

    /// <summary>Added to a step's own timeout before the engine stops waiting: the runner's own timeout fires first.</summary>
    public static readonly TimeSpan TimeoutGrace = TimeSpan.FromSeconds(30);

    private const long SnapshotHeadroom = 16L * 1024 * 1024;

    private readonly IReadOnlyList<IStepRunner> runnerList = [.. runners];

    public string Kind => ProcessingJobKinds.PipelineStep;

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
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var seen = await db.PipelineStepRuns.AsNoTracking()
                .Where(s => s.Id == stepRunId)
                .Select(s => new { s.PipelineRunId, s.Status })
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
        }

        if (observer?.AfterRead is { } afterRead)
        {
            await afterRead(stepRunId);
        }

        OpenedAttempt? opened;
        await using (var scope = scopes.CreateAsyncScope())
        {
            opened = await scope.ServiceProvider.GetRequiredService<PipelineEngine>().OpenAsync(job, stepRunId, runId, ct);
        }

        if (opened is null)
        {
            return;
        }

        var settings = options.Value;
        await using var log = new StepLogWriter(scopes, opened.StepRunId, job.Id, opened.Attempt, settings.MaxStepLogBytes, logger);
        await using var progress = new StepProgressWriter(scopes, opened.StepRunId, job.Id, opened.Attempt, logger);
        log.Start();
        progress.Start();
        StepFolderPaths? folders = null;
        var leftOpen = true;
        var hostStopping = false;
        try
        {
            AttemptClosing closing;
            try
            {
                closing = await RunAttemptAsync(opened, log, progress, made => folders = made, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                hostStopping = true;
                throw;
            }
            catch (Exception e) when (JobRetry.WillBeRetried(job, e, ct))
            {
                logger.LogWarning(e, "Pipeline step {StepRunId}, attempt {Attempt}, failed in passing", opened.StepRunId, opened.Attempt);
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
                await scope.ServiceProvider.GetRequiredService<PipelineEngine>().CloseAsync(job, opened, closing, log, ct);
            }

            leftOpen = false;
        }
        finally
        {
            if (leftOpen)
            {
                // The attempt stays open for the next claim to close lost; what it wrote is kept.
                await KeepLogAsync(log);
            }

            if (folders is not null && !hostStopping)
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

    private async Task<AttemptClosing> RunAttemptAsync(
        OpenedAttempt opened, StepLogWriter log, StepProgressWriter progress, Action<StepFolderPaths> made, CancellationToken ct)
    {
        var type = catalogue.Find(opened.StepType);
        if (type is null || type.Retired)
        {
            return AttemptClosing.Failed(PipelineFailureSentences.StepTypeUnknown);
        }

        var runner = runnerList.FirstOrDefault(r => r.Serves(opened.Placement));
        if (runner is null)
        {
            log.Write(StepLogStreams.Engine, $"Nothing here runs steps placed on '{opened.Placement}'.\n");
            return AttemptClosing.Failed(PipelineFailureSentences.CapabilityMissing);
        }

        var sandbox = opened.PlanStep?.Sandbox ?? type.Sandbox;
        var unmet = SandboxRequirements.Unmet(sandbox, runner.Capabilities);
        if (unmet.Count > 0)
        {
            log.Write(StepLogStreams.Engine, $"The runner cannot hold the step to: {string.Join(", ", unmet)}.\n");
            return AttemptClosing.Failed(PipelineFailureSentences.RequirementRefused, runner.Name);
        }

        var settings = options.Value;
        if (store.FreeBytes() < settings.StoreMinFreeBytes)
        {
            log.Write(StepLogStreams.Engine, "There is too little free space beside the pipeline's store to start the step.\n");
            return AttemptClosing.Failed(PipelineFailureSentences.StoreFull, runner.Name);
        }

        var folders = StepFolders.Create(settings.WorkRoot(files.Value.Root), opened.AttemptId);
        made(folders);
        await StepFolders.MaterialiseInputsAsync(folders, opened.Inputs, store, ct);
        observer?.AfterInputs?.Invoke(opened.StepId, folders);
        StepFolders.AssertNoLinks(folders.Input);

        var limits = LimitsFor(opened.StepType, settings);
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
            opened.CommitTime?.ToUnixTimeSeconds());
        await StepFolders.WriteRequestAsync(folders, request, ct);

        // Two sources of the engine's own beside the job's token, so the verdict can tell a timeout
        // from a cancel: a step that ignores a cancel ends cancelled after the grace, never timed out.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(opened.TimeoutSeconds) + TimeoutGrace);
        using var cancel = new CancellationTokenSource();
        using var stepCt = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token, cancel.Token);
        var execution = await runner.DispatchAsync(new StepInvocation(request, folders, log, progress), stepCt.Token);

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

                await Task.Delay(settings.CancelGrace, watching.Token);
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
            // The step did not end in time, or not within the grace of a cancel: the engine stops
            // waiting and judges what it saw. An in-process call goes on in the background; its
            // folder is deleted under it and it holds no fence, so nothing of it is written.
        }
        finally
        {
            await watching.CancelAsync();
            await watcher;
        }

        var delivered = Volatile.Read(ref cancelDelivered);
        var observation = outcome is null
            ? new LaunchObservation(StepExitCodes.NotSeen, timeout.IsCancellationRequested, delivered)
            : new LaunchObservation(outcome.ExitCode, outcome.TimedOut || timeout.IsCancellationRequested, delivered);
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
        return new AttemptClosing(
            verdict,
            observation,
            reading == ResultReading.Valid ? result : null,
            verdict.Status == PipelineAttemptStatus.Succeeded ? stored : [],
            outcome?.Worker ?? runner.Name,
            outcome?.WallSeconds ?? 0);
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

        var bound = settings.MaxRepositoryBytes + SnapshotHeadroom;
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
