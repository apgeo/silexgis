// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Engine;

namespace SilexGis.Infrastructure.Pipelines.Runners;

/// <summary>
/// Runs the steps that live inside the application — fetching a commit, importing a build — each in
/// a scope of its own, acting for whoever asked for the build.
/// </summary>
/// <remarks>
/// <para>
/// The result is handed back as an object, never through <c>out/result.json</c>, so nothing the step
/// leaves in its folder can stand in for it. How the call ended becomes an exit code the engine's
/// verdict reads like any runner's: a refusal of what the step was given is 65, a defect 70 with the
/// whole of it in the server's log and none of it in the step's, a timeout 124.
/// </para>
/// <para>
/// A runner's "not now" (<see cref="StepTransientException"/>) and a passing database failure are
/// thrown on, so the queue tries the attempt again; so is a stop of the host.
/// </para>
/// </remarks>
public sealed class InProcessStepRunner(IServiceScopeFactory scopes, ILogger<InProcessStepRunner> logger) : IStepRunner
{
    public const string WorkerName = "in-process";

    private readonly ConcurrentDictionary<Guid, (CancellationTokenSource Cancel, StepFolderPaths Folders)> running = new();

    public string Name => WorkerName;

    /// <summary>
    /// A step here ends with its token: what it waits on is a database, a file or a git process
    /// started with the same token, each given up at once when asked. The time is the git process's
    /// to be ended and the call's to unwind, on a busy machine.
    /// </summary>
    public TimeSpan StopAllowance => TimeSpan.FromSeconds(10);

    // Nothing of the repository runs here: the in-process steps read and copy, never execute.
    public RunnerCapabilities Capabilities { get; } = new(
        CancelStep: true,
        LiveLogs: true,
        NetworkIsolation: false,
        ResourceLimits: false,
        Confined: false,
        PerJobIsolation: false,
        ResourceMetrics: false,
        RunnerCapabilities.CopyInputs,
        long.MaxValue,
        long.MaxValue,
        ToolVersion: null);

    public bool Serves(string placement) => placement == StepPlacements.Api;

    public Task<StepExecution> DispatchAsync(StepInvocation step, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var request = step.Request;
        var cancel = new CancellationTokenSource();
        running[request.AttemptId] = (cancel, step.Folders);
        var completion = Task.Run(async () =>
        {
            try
            {
                return await RunAsync(step, cancel.Token, ct);
            }
            finally
            {
                running.TryRemove(request.AttemptId, out _);
                cancel.Dispose();
            }
        }, CancellationToken.None);
        return Task.FromResult(new StepExecution(request.AttemptId, completion));
    }

    public Task CancelAsync(StepExecution execution, CancellationToken ct)
    {
        if (running.TryGetValue(execution.AttemptId, out var attempt))
        {
            StepFolders.MarkCancelled(attempt.Folders);
            try
            {
                attempt.Cancel.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Ended meanwhile.
            }
        }

        return Task.CompletedTask;
    }

    private async Task<StepLaunchOutcome> RunAsync(StepInvocation step, CancellationToken cancelled, CancellationToken aborted)
    {
        var request = step.Request;
        var clock = Stopwatch.StartNew();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(request.TimeoutSeconds));
        using var stopped = CancellationTokenSource.CreateLinkedTokenSource(aborted, timeout.Token);

        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var apiStep = services.GetServices<IApiStep>().FirstOrDefault(s => s.Type == request.Type);
        if (apiStep is null)
        {
            step.Log.Write(StepLogStreams.Engine, $"Nothing in this application runs a step of type '{request.Type}'.\n");
            return Outcome(StepExitCodes.RefusedInput, false, Result(request, StepContract.StatusRefused, PipelineFailureSentences.CapabilityMissing), clock);
        }

        var db = services.GetRequiredService<SilexGisDbContext>();
        var owner = await (
            from run in db.PipelineRuns.AsNoTracking()
            join project in db.PipelineProjects.AsNoTracking() on run.PipelineProjectId equals project.Id
            where run.Id == request.RunId
            select new { project.Id, project.CaveFeatureId, run.RequestedBy, project.OwnerUserId })
            .SingleOrDefaultAsync(stopped.Token);
        if (owner is null)
        {
            return Outcome(StepExitCodes.Crashed, false, null, clock);
        }

        // Whatever the step writes is the job's work, done for the account that asked for the build
        // or, for a build the watch started, the account that owns the project.
        var changes = services.GetRequiredService<IChangeContext>();
        changes.Begin(ChangeSource.Job);
        var actor = owner.RequestedBy ?? owner.OwnerUserId;
        changes.ActFor(actor);

        var context = new ApiStepContext(
            request, step.Folders, step.Log, step.Progress, owner.Id, owner.CaveFeatureId, actor, cancelled);
        try
        {
            var result = await apiStep.ExecuteAsync(context, stopped.Token);
            var exit = result.Status switch
            {
                StepContract.StatusOk or StepContract.StatusCancelled => StepExitCodes.Ok,
                StepContract.StatusRefused => StepExitCodes.RefusedInput,
                _ => 1,
            };
            return Outcome(exit, false, result, clock);
        }
        catch (ApiStepRefusal e)
        {
            step.Log.Write(StepLogStreams.Engine, e.Message + "\n");
            return Outcome(StepExitCodes.RefusedInput, false, Result(request, StepContract.StatusRefused, e.Code), clock);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !aborted.IsCancellationRequested)
        {
            return Outcome(StepExitCodes.TimedOut, true, null, clock);
        }
        catch (OperationCanceledException) when (cancelled.IsCancellationRequested && !aborted.IsCancellationRequested)
        {
            return Outcome(StepExitCodes.Ok, false, Result(request, StepContract.StatusCancelled, null), clock);
        }
        catch (Exception e) when (e is StepTransientException || JobRetry.IsPassing(e) || aborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            logger.LogError(e, "Pipeline step {StepId} of run {RunId} failed unexpectedly", request.StepId, request.RunId);
            return Outcome(StepExitCodes.Crashed, false, null, clock);
        }
    }

    private static StepResult Result(StepRequest request, string status, string? code) =>
        new(StepContract.ResultSchema, request.AttemptId, status, code, null, [], null, null);

    private static StepLaunchOutcome Outcome(int exit, bool timedOut, StepResult? result, Stopwatch clock) =>
        new(exit, timedOut, result, WorkerName, null, clock.Elapsed.TotalSeconds);
}
