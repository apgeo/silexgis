// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Json;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests.Support;

/// <summary>What a scripted step does when the in-memory runner runs it.</summary>
public delegate Task<StepLaunchOutcome> InMemoryStepScript(InMemoryStepCall call);

/// <summary>
/// A runner that runs steps as scripts a test hands it, per step id, in this process: succeed with
/// given files, fail with an exit code, write a result for another attempt or none, name a file
/// that is not there or not what it says, plant a link or a FIFO in <c>out/</c>, block until
/// cancelled, ignore a cancel, throw a transient failure, report a tool version or none.
/// </summary>
/// <remarks>Its capabilities are whatever the test sets, so a requirement it cannot meet can be staged.</remarks>
public sealed class InMemoryStepRunner(params string[] placements) : IStepRunner
{
    public const string WorkerName = "in-memory";

    private readonly ConcurrentDictionary<Guid, (CancellationTokenSource Cancel, StepFolderPaths Folders)> attempts = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource> started = new(StringComparer.Ordinal);

    public string Name => WorkerName;

    public RunnerCapabilities Capabilities { get; set; } = Holding(toolVersion: null);

    /// <summary>How long it says its own stop of a step can take; none unless the test says so.</summary>
    public TimeSpan StopAllowance { get; set; } = TimeSpan.Zero;

    /// <summary>The script per step id; a step without one succeeds with one file per output port.</summary>
    public ConcurrentDictionary<string, InMemoryStepScript> Scripts { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Per step id, how long after its dispatch the step says it has really begun, as a runner that
    /// waits for a turn first does. A step without one begins when it is dispatched, and its
    /// execution says nothing of when it began.
    /// </summary>
    public ConcurrentDictionary<string, TimeSpan> StartAfter { get; } = new(StringComparer.Ordinal);

    /// <summary>When set, what asking a step to stop throws, as a runner that cannot be reached does.</summary>
    public Exception? CancelFails { get; set; }

    /// <summary>Per step id, what dispatching it throws, as a runner whose answer was lost does.</summary>
    public ConcurrentDictionary<string, Exception> DispatchFails { get; } = new(StringComparer.Ordinal);

    /// <summary>Every dispatch, in order: the step and its attempt.</summary>
    public ConcurrentQueue<(string StepId, int Attempt)> Dispatched { get; } = new();

    /// <summary>Capabilities that hold a step to anything a profile can ask.</summary>
    public static RunnerCapabilities Holding(string? toolVersion) =>
        new(CancelStep: true, LiveLogs: true, NetworkIsolation: true, ResourceLimits: true, Confined: true, PerJobIsolation: true,
            ResourceMetrics: false, RunnerCapabilities.CopyInputs, long.MaxValue, long.MaxValue, toolVersion);

    public bool Serves(string placement) => placements.Contains(placement, StringComparer.Ordinal);

    /// <summary>Completes once the step <paramref name="stepId"/> has started running, on any attempt.</summary>
    public Task WhenStarted(string stepId) => Started(stepId).Task;

    public Task<StepExecution> DispatchAsync(StepInvocation step, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var request = step.Request;
        Dispatched.Enqueue((request.StepId, request.Attempt));
        if (DispatchFails.TryGetValue(request.StepId, out var failure))
        {
            throw failure;
        }

        var cancel = new CancellationTokenSource();
        attempts[request.AttemptId] = (cancel, step.Folders);
        var script = Scripts.GetValueOrDefault(request.StepId) ?? InMemoryScripts.Succeed();
        var call = new InMemoryStepCall(step, cancel.Token, ct);
        var clock = Stopwatch.StartNew();
        var completion = Task.Run(async () =>
        {
            Started(request.StepId).TrySetResult();
            var outcome = await script(call);
            return outcome with { WallSeconds = clock.Elapsed.TotalSeconds };
        });
        Task? begun = StartAfter.TryGetValue(request.StepId, out var after) ? Task.Delay(after, CancellationToken.None) : null;
        return Task.FromResult(new StepExecution(request.AttemptId, completion, begun));
    }

    public Task CancelAsync(StepExecution execution, CancellationToken ct)
    {
        if (CancelFails is { } failure)
        {
            throw failure;
        }

        if (attempts.TryGetValue(execution.AttemptId, out var attempt))
        {
            StepFolders.MarkCancelled(attempt.Folders);
            attempt.Cancel.Cancel();
        }

        return Task.CompletedTask;
    }

    private TaskCompletionSource Started(string stepId) =>
        started.GetOrAdd(stepId, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
}

/// <summary>One call of a scripted step: its request and folders, and helpers to write what a step writes.</summary>
public sealed class InMemoryStepCall(StepInvocation invocation, CancellationToken cancelled, CancellationToken aborted)
{
    public StepInvocation Invocation => invocation;

    public StepRequest Request => invocation.Request;

    public StepFolderPaths Folders => invocation.Folders;

    /// <summary>Cancelled when a cancel was delivered to the attempt.</summary>
    public CancellationToken Cancelled => cancelled;

    /// <summary>Cancelled when the executor gave the attempt up (its timeout, or the cancel's grace ran out).</summary>
    public CancellationToken Aborted => aborted;

    /// <summary>Writes a file into <c>out/</c> and answers how a result names it.</summary>
    public StepResultOutput Write(string port, string path, byte[] content, string? outputId = null)
    {
        var full = Path.Combine([Folders.Output, .. path.Split('/')]);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, content);
        return new StepResultOutput(port, path, Convert.ToHexStringLower(SHA256.HashData(content)), content.Length, outputId);
    }

    /// <summary>One file per output port the request lists, its content made of the step, the port and every input's hash.</summary>
    public IReadOnlyList<StepResultOutput> WriteDefaultOutputs() =>
        [.. Request.Outputs.Select(o => Write(o.Name, $"{o.Name}.txt", DefaultContent(o.Name)))];

    public byte[] DefaultContent(string port)
    {
        var inputs = string.Join(',', Request.Inputs.OrderBy(i => i.Port, StringComparer.Ordinal).ThenBy(i => i.Path, StringComparer.Ordinal)
            .Select(i => $"{i.Port}:{i.Path}:{i.Sha256}"));
        return Encoding.UTF8.GetBytes($"{Request.StepId}/{port}/{CanonicalJson.Hash(Request.Parameters)}/{inputs}");
    }

    public StepResult Result(
        string status, IReadOnlyList<StepResultOutput> outputs, string? errorCode = null, string? message = null, StepTool? tool = null, Guid? attemptId = null) =>
        new(StepContract.ResultSchema, attemptId ?? Request.AttemptId, status, errorCode, message, outputs, tool, null);

    /// <summary>Writes <c>out/result.json</c> as a step does: to <c>result.json.part</c>, then renamed.</summary>
    public void WriteResult(StepResult result)
    {
        var part = Path.Combine(Folders.Output, StepContract.ResultPartFile);
        File.WriteAllText(part, StepContract.ToJson(result));
        File.Move(part, Path.Combine(Folders.Output, StepContract.ResultFile), overwrite: true);
    }

    public StepLaunchOutcome Exit(int code, string? toolVersion = null) =>
        new(code, TimedOut: false, Result: null, InMemoryStepRunner.WorkerName, toolVersion, WallSeconds: 0);
}

/// <summary>The scripts a test hands <see cref="InMemoryStepRunner"/>.</summary>
public static class InMemoryScripts
{
    /// <summary>One file per output port, an <c>ok</c> result, exit 0; the tool named when a version is given.</summary>
    public static InMemoryStepScript Succeed(string? toolVersion = null) => call =>
    {
        call.Invocation.Log.Write(StepLogStreams.Tool, $"{call.Request.StepId} ran\n");
        var tool = toolVersion is null ? null : new StepTool("test-tool", toolVersion);
        call.WriteResult(call.Result(StepContract.StatusOk, call.WriteDefaultOutputs(), tool: tool));
        return Task.FromResult(call.Exit(StepExitCodes.Ok, toolVersion));
    };

    /// <summary>A <c>failed</c> result with the code given, and the exit code given.</summary>
    public static InMemoryStepScript Fail(int exitCode = 1, string? errorCode = null, string? message = null) => call =>
    {
        call.Invocation.Log.Write(StepLogStreams.Tool, "it went wrong\n");
        call.WriteResult(call.Result(StepContract.StatusFailed, [], errorCode, message));
        return Task.FromResult(call.Exit(exitCode));
    };

    /// <summary>Every output written and an <c>ok</c> result, and yet a non-zero exit.</summary>
    public static InMemoryStepScript OkResultButExit(int exitCode) => call =>
    {
        call.WriteResult(call.Result(StepContract.StatusOk, call.WriteDefaultOutputs()));
        return Task.FromResult(call.Exit(exitCode));
    };

    /// <summary>Every output written and exit 0, with no result at all.</summary>
    public static InMemoryStepScript NoResult() => call =>
    {
        call.WriteDefaultOutputs();
        return Task.FromResult(call.Exit(StepExitCodes.Ok));
    };

    /// <summary>A well-formed <c>ok</c> result naming another attempt.</summary>
    public static InMemoryStepScript ResultForAnotherAttempt() => call =>
    {
        call.WriteResult(call.Result(StepContract.StatusOk, call.WriteDefaultOutputs(), attemptId: Guid.NewGuid()));
        return Task.FromResult(call.Exit(StepExitCodes.Ok));
    };

    /// <summary>An <c>ok</c> result whose outputs are changed by <paramref name="change"/> before it is written.</summary>
    public static InMemoryStepScript Misreport(Func<InMemoryStepCall, IReadOnlyList<StepResultOutput>, IReadOnlyList<StepResultOutput>> change) => call =>
    {
        var outputs = change(call, call.WriteDefaultOutputs());
        call.WriteResult(call.Result(StepContract.StatusOk, outputs));
        return Task.FromResult(call.Exit(StepExitCodes.Ok));
    };

    /// <summary>
    /// Runs until a cancel is delivered, then notes whether the cancel marker was in <c>ctl/</c>, and
    /// ends as a stopped step does: a <c>cancelled</c> result and a non-zero exit.
    /// </summary>
    public static InMemoryStepScript BlockUntilCancelled(Action<bool>? markerSeen = null) => async call =>
    {
        call.Invocation.Log.Write(StepLogStreams.Tool, "waiting\n");
        try
        {
            await Task.Delay(Timeout.Infinite, call.Cancelled);
        }
        catch (OperationCanceledException)
        {
        }

        markerSeen?.Invoke(StepFolders.IsCancelMarked(call.Folders));
        call.WriteResult(call.Result(StepContract.StatusCancelled, []));
        return call.Exit(130);
    };

    /// <summary>Ignores every cancel and every token, and ends only when <paramref name="release"/> does.</summary>
    public static InMemoryStepScript IgnoreCancellation(Task release) => async call =>
    {
        await release;
        return call.Exit(StepExitCodes.Ok);
    };

    /// <summary>The first <paramref name="times"/> attempts write a line and say "not now"; later ones run <paramref name="then"/>.</summary>
    public static InMemoryStepScript Transient(int times, InMemoryStepScript then, string code = "test.not_now") => call =>
    {
        if (call.Request.Attempt <= times)
        {
            call.Invocation.Log.Write(StepLogStreams.Tool, $"attempt {call.Request.Attempt} could not start\n");
            throw new StepTransientException(code, "The test runner says not now.");
        }

        return then(call);
    };

    /// <summary>Writes the lines to the tool's log, then runs <paramref name="then"/>.</summary>
    public static InMemoryStepScript Log(IReadOnlyList<string> lines, InMemoryStepScript then) => call =>
    {
        foreach (var line in lines)
        {
            call.Invocation.Log.Write(StepLogStreams.Tool, line);
        }

        return then(call);
    };
}

/// <summary>A plan source that answers whatever plan the test makes for the run.</summary>
public sealed class FixedPlanSource(Func<PipelineRun, RunPlan> plan) : IRunPlanSource
{
    public Task<PlannerResult> PlanAsync(PipelineRun run, PipelineProject project, PipelineStepRun fetch, CancellationToken ct) =>
        Task.FromResult(new PlannerResult(plan(run), []));
}

/// <summary>A catalogue of the types a test lists.</summary>
public sealed class ListedStepCatalogue(params IStepType[] types) : IStepCatalogue
{
    public IReadOnlyList<IStepType> All => types;

    public IStepType? Find(string typeAtVersion) => types.FirstOrDefault(t => StepTypeName.Of(t) == typeAtVersion);
}

/// <summary>
/// An executor of run plans that keeps its rows in memory and runs one step at a time, built from
/// the same Domain rules the queue executor uses — the walk, the verdict, the reuse key, the state
/// table — and the same trusted-side code for an attempt's folder. It exists so the executor
/// conformance suite has a second executor to hold to the same behaviour as the queue's: what both
/// pass is a property of the plan and the step contract, not of the queue.
/// </summary>
/// <remarks>
/// Its shape follows the queue executor's: a run starts with its fetch step alone and is planned
/// when the fetch has succeeded; each runnable step is a job, claimed, opened as an attempt, run,
/// judged and closed; every close and every cancel advances the run under one lock. Transient
/// failures are retried as the queue retries a job, up to three attempts.
/// </remarks>
public sealed class InMemoryExecutor
{
    public const int MaxAttempts = 3;

    private readonly IStepCatalogue catalogue;
    private readonly IRunPlanSource plans;
    private readonly IReadOnlyList<IStepRunner> runners;
    private readonly PipelineArtefactStore store;
    private readonly string workRoot;
    private readonly SemaphoreSlim runLock = new(1, 1);
    private readonly object logGate = new();
    private readonly Queue<MemoryJob> jobs = new();
    private readonly List<MemoryRun> runs = [];
    private readonly List<MemoryStep> steps = [];
    private readonly List<MemoryAttempt> attempts = [];
    private readonly List<MemoryArtefact> artefacts = [];
    private readonly List<MemoryLogChunk> logs = [];
    private readonly Dictionary<Guid, PipelineProject> projects = [];

    public InMemoryExecutor(
        IStepCatalogue catalogue, IRunPlanSource plans, IReadOnlyList<IStepRunner> runners, PipelineArtefactStore store, string workRoot)
    {
        this.catalogue = catalogue;
        this.plans = plans;
        this.runners = runners;
        this.store = store;
        this.workRoot = workRoot;
    }

    /// <summary>How long a step that was asked to stop is given before the executor stops waiting for it.</summary>
    public TimeSpan CancelGrace { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>How often a running step's watcher looks for a cancel.</summary>
    public TimeSpan CancelPoll { get; init; } = TimeSpan.FromMilliseconds(20);

    /// <summary>Added to a step's own timeout before the executor stops waiting for it.</summary>
    public TimeSpan TimeoutGrace { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>The most bytes one step's log keeps.</summary>
    public long MaxStepLogBytes { get; init; } = 8 * 1024 * 1024;

    public StepLimits Limits { get; init; } = new(64L * 1024 * 1024, 16L * 1024 * 1024, StepContract.MaxOutputFiles);

    /// <summary>Called with an attempt's folders once its inputs are in place, before they are checked; a test plants things there.</summary>
    public Action<string, StepFolderPaths>? AfterInputs { get; init; }

    /// <summary>Every folder an attempt was given, so a test can look at what is left.</summary>
    public ConcurrentQueue<StepFolderPaths> FoldersMade { get; } = new();

    public void AddProject(PipelineProject project) => projects[project.Id] = project;

    /// <summary>Starts a run as the queue executor's builds start: the run, its fetch step, and the fetch's job.</summary>
    public async Task<Guid> StartAsync(Guid projectId, string gitRef, string? commit, Guid? retryOf = null, string? retryFrom = null)
    {
        await runLock.WaitAsync();
        try
        {
            var run = new MemoryRun(new PipelineRun
            {
                PipelineProjectId = projectId,
                Ref = gitRef,
                CommitSha = commit,
                Trigger = retryOf is null ? PipelineTrigger.Manual : PipelineTrigger.Retry,
                CreatedAt = DateTimeOffset.UtcNow,
            })
            {
                RetryOf = retryOf,
                RetryFrom = retryFrom,
            };
            runs.Add(run);
            var fetchType = catalogue.Find(PipelineSteps.GitFetch)
                ?? throw new InvalidOperationException("The catalogue has no fetch step type.");
            var fetch = new MemoryStep(new PipelineStepRun
            {
                PipelineRunId = run.Row.Id,
                StepId = "fetch",
                StepType = PipelineSteps.GitFetch,
                Position = 0,
                ParamsHash = CanonicalJson.Hash(FetchParameters(run.Row)),
            })
            {
                Placement = fetchType.Placement,
                Cancellable = fetchType.Cancellable,
                TimeoutSeconds = (int)fetchType.DefaultTimeout.TotalSeconds,
                EnqueuedAt = DateTimeOffset.UtcNow,
            };
            steps.Add(fetch);
            jobs.Enqueue(new MemoryJob(fetch.Row.Id));
            return run.Row.Id;
        }
        finally
        {
            runLock.Release();
        }
    }

    /// <summary>A retry: a new run of the same commit, from a step or from where the old run stopped.</summary>
    public async Task<Guid> RetryAsync(Guid runId, string? fromStep)
    {
        MemoryRun old;
        await runLock.WaitAsync();
        try
        {
            old = runs.Single(r => r.Row.Id == runId);
            if (fromStep is null)
            {
                var stopped = steps.Where(s => s.Row.PipelineRunId == runId && s.Row.Status is PipelineStatus.Failed or PipelineStatus.Cancelled)
                    .OrderBy(s => s.Row.Position).FirstOrDefault()
                    ?? throw new InvalidOperationException("Nothing failed or was cancelled in that run.");
                fromStep = stopped.Row.StepId;
            }
        }
        finally
        {
            runLock.Release();
        }

        return await StartAsync(old.Row.PipelineProjectId, old.Row.Ref, old.Row.CommitSha, runId, fromStep);
    }

    /// <summary>Runs queued jobs, one at a time, until none is left.</summary>
    public async Task DrainAsync(CancellationToken ct)
    {
        while (true)
        {
            MemoryJob? job;
            await runLock.WaitAsync(ct);
            try
            {
                jobs.TryDequeue(out job);
            }
            finally
            {
                runLock.Release();
            }

            if (job is null)
            {
                return;
            }

            job.Attempts++;
            await RunJobAsync(job, ct);
        }
    }

    /// <summary>Hands the job that last ran a step to the executor again, with the same attempt count: a repeated claim.</summary>
    public Task ClaimAgainAsync(Guid stepRunId, CancellationToken ct) =>
        RunJobAsync(new MemoryJob(stepRunId) { Attempts = steps.Single(s => s.Row.Id == stepRunId).Row.Attempt }, ct);

    /// <summary>Asks a run to stop; false when it has ended.</summary>
    public async Task<bool> RequestCancelAsync(Guid runId)
    {
        await runLock.WaitAsync();
        try
        {
            var run = runs.Single(r => r.Row.Id == runId);
            if (PipelineStates.IsTerminal(run.Row.Status))
            {
                return false;
            }

            run.CancelRequestedAt ??= DateTimeOffset.UtcNow;
            await AdvanceAsync(run, CancellationToken.None);
            return true;
        }
        finally
        {
            runLock.Release();
        }
    }

    public MemoryRun Run(Guid runId) => runs.Single(r => r.Row.Id == runId);

    public IReadOnlyList<MemoryStep> StepsOf(Guid runId) =>
        [.. steps.Where(s => s.Row.PipelineRunId == runId).OrderBy(s => s.Row.Position)];

    public IReadOnlyList<MemoryAttempt> AttemptsOf(Guid stepRunId) =>
        [.. attempts.Where(a => a.StepRunId == stepRunId).OrderBy(a => a.Attempt)];

    public IReadOnlyList<MemoryArtefact> ArtefactsOf(Guid runId) =>
        [.. artefacts.Where(a => a.RunId == runId)];

    /// <summary>A step's log from <paramref name="offset"/>: at most <paramref name="limit"/> chunks, in order.</summary>
    public IReadOnlyList<MemoryLogChunk> ReadLog(Guid stepRunId, long offset, int limit)
    {
        lock (logGate)
        {
            return [.. logs.Where(l => l.StepRunId == stepRunId && l.ByteOffset >= offset).OrderBy(l => l.ByteOffset).Take(limit)];
        }
    }

    private async Task RunJobAsync(MemoryJob job, CancellationToken ct)
    {
        var step = steps.SingleOrDefault(s => s.Row.Id == job.StepRunId);
        var run = step is null ? null : runs.Single(r => r.Row.Id == step.Row.PipelineRunId);

        // A job left over from a state the step has left does nothing.
        if (step is null || run is null
            || step.Row.Status is not (PipelineStatus.Queued or PipelineStatus.Running)
            || PipelineStates.IsTerminal(run.Row.Status))
        {
            return;
        }

        var attempt = await OpenAsync(job, run, step);
        if (attempt is null)
        {
            return;
        }

        try
        {
            var verdict = await RunAttemptAsync(run, step, attempt, ct);
            await CloseAsync(run, step, attempt, verdict, ct);
        }
        catch (StepTransientException e) when (job.Attempts < MaxAttempts)
        {
            // Put back, as the queue does with a passing failure, the attempt closed with its own code.
            await runLock.WaitAsync(ct);
            try
            {
                attempt.Status = PipelineAttemptStatus.Failed;
                attempt.ErrorCode = e.Code;
                attempt.ErrorMessage = PipelineFailureSentences.For(e.Code);
                attempt.FinishedAt = DateTimeOffset.UtcNow;
                jobs.Enqueue(job);
            }
            finally
            {
                runLock.Release();
            }
        }
        catch (StepTransientException e)
        {
            await CloseAsync(run, step, attempt, Failure(e.Code), ct);
        }
        catch (StepFolderException e)
        {
            await CloseAsync(run, step, attempt, Failure(e.Code), ct);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            await CloseAsync(run, step, attempt, Failure(PipelineFailureSentences.Unexpected), ct);
        }
    }

    private async Task<MemoryAttempt?> OpenAsync(MemoryJob job, MemoryRun run, MemoryStep step)
    {
        await runLock.WaitAsync();
        try
        {
            // The last case is a repeated claim of the attempt already open: it is not opened twice.
            if (PipelineStates.IsTerminal(run.Row.Status)
                || step.Row.Status is not (PipelineStatus.Queued or PipelineStatus.Running)
                || (step.Row.Status == PipelineStatus.Running && step.Row.Attempt >= job.Attempts))
            {
                return null;
            }

            CloseLostAttempt(step);
            if (run.CancelRequestedAt is not null)
            {
                Move(step, PipelineStatus.Cancelled);
                step.Row.FinishedAt = DateTimeOffset.UtcNow;
                await AdvanceAsync(run, CancellationToken.None);
                return null;
            }

            var attempt = new MemoryAttempt(Guid.CreateVersion7(), step.Row.Id, job.Attempts)
            {
                LogOffset = step.LogBytes,
                StartedAt = DateTimeOffset.UtcNow,
            };
            attempts.Add(attempt);
            Move(step, PipelineStatus.Running);
            step.Row.Attempt = job.Attempts;
            step.Row.StartedAt ??= DateTimeOffset.UtcNow;
            step.Row.ErrorCode = null;
            step.ErrorMessage = null;
            Move(run, PipelineStatus.Running);
            run.Row.StartedAt ??= DateTimeOffset.UtcNow;
            return attempt;
        }
        finally
        {
            runLock.Release();
        }
    }

    private async Task<StepVerdictWithResult> RunAttemptAsync(
        MemoryRun run, MemoryStep step, MemoryAttempt attempt, CancellationToken ct)
    {
        var type = catalogue.Find(step.Row.StepType);
        if (type is null || type.Retired)
        {
            return Failure(PipelineFailureSentences.StepTypeUnknown);
        }

        var runner = runners.FirstOrDefault(r => r.Serves(step.Placement));
        if (runner is null)
        {
            return Failure(PipelineFailureSentences.CapabilityMissing);
        }

        var planStep = run.Plan?.Steps.Single(s => s.Id == step.Row.StepId);
        var sandbox = planStep?.Sandbox ?? type.Sandbox;
        var log = new MemoryLogSink(this, step, attempt.Attempt);
        var unmet = SandboxRequirements.Unmet(sandbox, runner.Capabilities);
        if (unmet.Count > 0)
        {
            log.Write(StepLogStreams.Engine, $"The runner cannot hold the step to: {string.Join(", ", unmet)}.\n");
            return Failure(PipelineFailureSentences.RequirementRefused);
        }

        var folders = StepFolders.Create(workRoot, attempt.Id);
        FoldersMade.Enqueue(folders);
        try
        {
            return await DispatchAndJudgeAsync(run, step, attempt, type, runner, planStep, sandbox, log, folders, ct);
        }
        finally
        {
            StepFolders.Delete(folders);
        }
    }

    private async Task<StepVerdictWithResult> DispatchAndJudgeAsync(
        MemoryRun run,
        MemoryStep step,
        MemoryAttempt attempt,
        IStepType type,
        IStepRunner runner,
        RunPlanStep? planStep,
        StepSandbox? sandbox,
        MemoryLogSink log,
        StepFolderPaths folders,
        CancellationToken ct)
    {
        var inputs = InputsOf(run, step);
        await StepFolders.MaterialiseInputsAsync(folders, inputs, store, ct);
        AfterInputs?.Invoke(step.Row.StepId, folders);
        StepFolders.AssertNoLinks(folders.Input);

        var request = new StepRequest(
            StepContract.RequestSchema,
            attempt.Id,
            run.Row.Id,
            step.Row.StepId,
            step.Row.StepType,
            attempt.Attempt,
            planStep?.Parameters ?? FetchParameters(run.Row),
            inputs,
            planStep?.Outputs ?? [.. type.Outputs.Select(p => new StepOutputSpec(p.Name, p.Kind, p.Many))],
            step.TimeoutSeconds,
            sandbox,
            Limits,
            run.CommitTime?.ToUnixTimeSeconds());
        await StepFolders.WriteRequestAsync(folders, request, ct);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(step.TimeoutSeconds) + TimeoutGrace);
        using var cancel = new CancellationTokenSource();
        using var stepCt = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token, cancel.Token);
        var progress = new Progress<StepProgress>(_ => { });
        var execution = await runner.DispatchAsync(new StepInvocation(request, folders, log, progress), stepCt.Token);

        var cancelDelivered = false;
        using var watching = new CancellationTokenSource();
        var watcher = Task.Run(async () =>
        {
            try
            {
                while (run.CancelRequestedAt is null)
                {
                    await Task.Delay(CancelPoll, watching.Token);
                }

                if (!step.Cancellable)
                {
                    return;
                }

                // Delivered from this moment: a step that dies of the cancel is judged cancelled.
                cancelDelivered = true;
                await runner.CancelAsync(execution, CancellationToken.None);
                await Task.Delay(CancelGrace, watching.Token);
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
            // The step did not end in time: the executor stops waiting and judges what it saw.
        }
        finally
        {
            await watching.CancelAsync();
            await watcher;
        }

        var observation = outcome is null
            ? new LaunchObservation(StepExitCodes.NotSeen, timeout.IsCancellationRequested, cancelDelivered)
            : new LaunchObservation(outcome.ExitCode, outcome.TimedOut || timeout.IsCancellationRequested, cancelDelivered);
        var (reading, result) = outcome is null
            ? (ResultReading.Missing, null)
            : await StepFolders.ReadResultAsync(folders, attempt.Id, outcome.Result, ct);
        if (result?.Message is { Length: > 0 } message)
        {
            log.Write(StepLogStreams.Engine, message.Length <= StepContract.MaxLoggedMessageLength ? message : message[..StepContract.MaxLoggedMessageLength]);
        }

        var check = OutputCheck.Good;
        IReadOnlyList<StoredOutput> stored = [];
        if (reading == ResultReading.Valid && result!.Status == StepContract.StatusOk && observation.ExitCode == StepExitCodes.Ok && !observation.TimedOut)
        {
            var checking = await StepFolders.CheckAndStoreAsync(folders.Output, result, type.Outputs, Limits, store, ct);
            check = checking.Check;
            stored = checking.Outputs;
            if (check.Problem is not null)
            {
                log.Write(StepLogStreams.Engine, check.Problem + "\n");
            }
        }

        var verdict = StepVerdict.Judge(observation, reading, result, check);
        return new StepVerdictWithResult(verdict, observation, result, stored, outcome?.Worker ?? runner.Name);
    }

    private async Task CloseAsync(MemoryRun run, MemoryStep step, MemoryAttempt attempt, StepVerdictWithResult closing, CancellationToken ct)
    {
        await runLock.WaitAsync(ct);
        try
        {
            // Nothing is written for an attempt the step has left.
            if (PipelineStates.IsTerminal(run.Row.Status) || step.Row.Status != PipelineStatus.Running || step.Row.Attempt != attempt.Attempt)
            {
                return;
            }

            var verdict = closing.Verdict;
            var now = DateTimeOffset.UtcNow;
            attempt.Status = verdict.Status;
            attempt.ExitCode = closing.Observation?.ExitCode;
            attempt.TimedOut = closing.Observation?.TimedOut ?? false;
            attempt.ErrorCode = verdict.ErrorCode;
            attempt.ErrorMessage = verdict.Message;
            attempt.Worker = closing.Worker;
            attempt.FinishedAt = now;

            Move(step, verdict.Status switch
            {
                PipelineAttemptStatus.Succeeded => PipelineStatus.Succeeded,
                PipelineAttemptStatus.Cancelled => PipelineStatus.Cancelled,
                _ => PipelineStatus.Failed,
            });
            step.Row.ExitCode = closing.Observation?.ExitCode;
            step.Row.ErrorCode = verdict.ErrorCode;
            step.ErrorMessage = verdict.Message;
            step.Row.Worker = closing.Worker;
            step.Row.ToolVersion = closing.Result?.Tool?.Version;
            step.ResultData = closing.Result?.Data;
            step.Row.FinishedAt = now;

            var type = catalogue.Find(step.Row.StepType);
            step.ReuseKey = type is { Reusable: true } && step.InputHashes is not null
                && (!type.ReuseIncludesToolVersion || closing.Result?.Tool?.Version is not null)
                ? StepReuse.Key(step.Row.StepType, step.Row.ParamsHash!, step.InputHashes, type.ReuseIncludesToolVersion ? closing.Result?.Tool?.Version : null)
                : null;

            if (verdict.Status == PipelineAttemptStatus.Succeeded)
            {
                foreach (var output in closing.Stored)
                {
                    artefacts.Add(new MemoryArtefact(
                        Guid.CreateVersion7(), run.Row.Id, step.Row.Id, output.Port, output.Kind, output.Path, output.Sha256, output.SizeBytes, output.OutputId));
                }

                if (step.Row.StepId == "fetch" && closing.Result?.Data is { ValueKind: JsonValueKind.Object } data)
                {
                    if (data.TryGetProperty("commit", out var commit) && commit.ValueKind == JsonValueKind.String)
                    {
                        run.Row.CommitSha = commit.GetString();
                    }
                }
            }

            await AdvanceAsync(run, ct);
        }
        finally
        {
            runLock.Release();
        }
    }

    /// <summary>The advance: plans the run when its fetch has succeeded, then walks it until nothing changes. Called under the run lock.</summary>
    private async Task AdvanceAsync(MemoryRun run, CancellationToken ct)
    {
        if (PipelineStates.IsTerminal(run.Row.Status))
        {
            return;
        }

        if (run.Plan is null)
        {
            var fetch = StepsOf(run.Row.Id).Single();
            if (run.CancelRequestedAt is not null && fetch.Row.Status == PipelineStatus.Queued)
            {
                // Nothing runs yet: the run ends at once, as a cancel of any run whose steps are all queued does.
                Move(fetch, PipelineStatus.Cancelled);
            }

            switch (fetch.Row.Status)
            {
                case PipelineStatus.Queued or PipelineStatus.Running:
                    return;
                case PipelineStatus.Failed:
                    End(run, PipelineStatus.Failed, fetch.Row.ErrorCode, fetch.ErrorMessage);
                    return;
                case PipelineStatus.Cancelled or PipelineStatus.Skipped:
                    End(run, PipelineStatus.Cancelled, null, null);
                    return;
            }

            if (!await PlanAsync(run, fetch, ct))
            {
                return;
            }
        }

        var plan = run.Plan!;
        while (true)
        {
            var mine = StepsOf(run.Row.Id).ToDictionary(s => s.Row.StepId, StringComparer.Ordinal);
            var decision = RunWalk.Next(
                plan,
                mine.ToDictionary(s => s.Key, s => new StepSnapshot(s.Key, s.Value.Row.Status, s.Value.EnqueuedAt is not null), StringComparer.Ordinal),
                run.CancelRequestedAt is not null);
            var changed = false;
            foreach (var id in decision.Skip)
            {
                Move(mine[id], PipelineStatus.Skipped);
                changed = true;
            }

            foreach (var id in decision.Cancel)
            {
                Move(mine[id], PipelineStatus.Cancelled);
                changed = true;
            }

            foreach (var id in decision.Start)
            {
                changed = true;
                var step = mine[id];
                var type = catalogue.Find(step.Row.StepType);
                step.InputHashes = InputHashes(run, plan.Steps.Single(s => s.Id == id), type);
                var runner = runners.FirstOrDefault(r => r.Serves(step.Placement));
                var tool = runner?.Capabilities.ToolVersion;
                string? key = null;
                if (type is { Reusable: true, Retired: false } && (!type.ReuseIncludesToolVersion || tool is not null))
                {
                    key = StepReuse.Key(step.Row.StepType, step.Row.ParamsHash!, step.InputHashes, type.ReuseIncludesToolVersion ? tool : null);
                }

                step.ReuseKey = key;
                var source = key is not null && RunWalk.MayReuse(plan, run.RetryFrom, id) ? FindReusable(run.Row.PipelineProjectId, key) : null;
                if (source is not null)
                {
                    var now = DateTimeOffset.UtcNow;
                    Move(step, PipelineStatus.Succeeded);
                    step.ReusedFrom = source.Row.Id;
                    step.Row.StartedAt = step.Row.FinishedAt = now;
                    step.Row.ToolVersion = source.Row.ToolVersion;
                    step.ResultData = source.ResultData;
                    foreach (var artefact in artefacts.Where(a => a.StepRunId == source.Row.Id).ToList())
                    {
                        artefacts.Add(artefact with { Id = Guid.CreateVersion7(), RunId = run.Row.Id, StepRunId = step.Row.Id });
                        store.Touch(artefact.Sha256);
                    }
                }
                else
                {
                    step.EnqueuedAt = DateTimeOffset.UtcNow;
                    jobs.Enqueue(new MemoryJob(step.Row.Id));
                }
            }

            if (decision.RunEnds is { } ends)
            {
                var failed = ends == PipelineStatus.Failed
                    ? StepsOf(run.Row.Id).Where(s => s.Row.Status == PipelineStatus.Failed).MinBy(s => s.Row.Position)
                    : null;
                End(run, ends, failed?.Row.ErrorCode, failed?.ErrorMessage);
                return;
            }

            if (!changed)
            {
                return;
            }
        }
    }

    private async Task<bool> PlanAsync(MemoryRun run, MemoryStep fetch, CancellationToken ct)
    {
        PlannerResult planned;
        try
        {
            planned = await plans.PlanAsync(run.Row, projects.GetValueOrDefault(run.Row.PipelineProjectId) ?? new PipelineProject
            {
                Id = run.Row.PipelineProjectId,
                Name = "invented",
                RepositoryUrl = "https://git.example.invalid/invented.git",
                Branch = "main",
                Definition = "{}",
            }, fetch.Row, ct);
        }
        catch (Exception)
        {
            End(run, PipelineStatus.Failed, PipelineFailureSentences.PlanInvalid, PipelineFailureSentences.For(PipelineFailureSentences.PlanInvalid));
            return false;
        }

        if (planned.Problems.Count > 0 || planned.Plan is null)
        {
            var first = planned.Problems.FirstOrDefault();
            run.Problems = planned.Problems;
            End(run, PipelineStatus.Failed, first?.Code ?? PipelineFailureSentences.PlanInvalid, PipelineFailureSentences.For(first?.Code ?? PipelineFailureSentences.PlanInvalid));
            return false;
        }

        var plan = planned.Plan;
        var problems = PipelineSchemaValidation.PlanProblems(plan, catalogue);
        var planFetch = plan.Steps.FirstOrDefault(s => s.Id == "fetch");
        if (problems.Count > 0 || planFetch is null || planFetch.Type != fetch.Row.StepType)
        {
            End(run, PipelineStatus.Failed, PipelineFailureSentences.PlanInvalid, PipelineFailureSentences.For(PipelineFailureSentences.PlanInvalid));
            return false;
        }

        run.Plan = plan;
        run.Row.Plan = plan.ToJson();
        run.Row.PlanSchema = plan.Schema;
        var position = 1;
        foreach (var next in plan.Steps.Where(s => s.Id != "fetch"))
        {
            steps.Add(new MemoryStep(new PipelineStepRun
            {
                PipelineRunId = run.Row.Id,
                StepId = next.Id,
                StepType = next.Type,
                Position = position++,
                DependsOn = [.. next.DependsOn],
                ParamsHash = next.ParamsHash,
            })
            {
                Placement = next.Placement,
                Cancellable = next.Cancellable,
                TimeoutSeconds = next.Resources!.TimeoutSeconds,
                TargetId = next.Target,
            });
        }

        return true;
    }

    /// <summary>Every input file of a step, from the artefact rows of the steps it takes from.</summary>
    private List<StepRequestInput> InputsOf(MemoryRun run, MemoryStep step)
    {
        var planStep = run.Plan?.Steps.SingleOrDefault(s => s.Id == step.Row.StepId);
        if (planStep?.Inputs is null)
        {
            return [];
        }

        var mine = StepsOf(run.Row.Id).ToDictionary(s => s.Row.StepId, StringComparer.Ordinal);
        return
        [
            .. planStep.Inputs.SelectMany(input => artefacts
                .Where(a => a.StepRunId == mine[input.Step].Row.Id && a.Port == input.Output)
                .OrderBy(a => a.Path, StringComparer.Ordinal)
                .Select(a => new StepRequestInput(input.Name, a.Kind, a.Path, a.Sha256, a.SizeBytes))),
        ];
    }

    private Dictionary<string, IReadOnlyList<string>> InputHashes(MemoryRun run, RunPlanStep planStep, IStepType? type)
    {
        var mine = StepsOf(run.Row.Id).ToDictionary(s => s.Row.StepId, StringComparer.Ordinal);
        var byPort = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var input in planStep.Inputs ?? [])
        {
            var entries = artefacts
                .Where(a => a.StepRunId == mine[input.Step].Row.Id && a.Port == input.Output)
                .Select(a => StepReuse.InputEntry(a.Path, a.Sha256))
                .ToList();
            if (entries.Count == 0)
            {
                continue;
            }

            if (!byPort.TryGetValue(input.Name, out var list))
            {
                byPort[input.Name] = list = [];
            }

            list.AddRange(entries);
        }

        // A required port that resolves to nothing is a defect of the advance, never a key over nothing.
        foreach (var port in type?.Inputs.Where(p => !p.Optional) ?? [])
        {
            if (!byPort.ContainsKey(port.Name))
            {
                throw new InvalidOperationException($"The step '{planStep.Id}' is runnable with nothing on its required input '{port.Name}'.");
            }
        }

        return byPort.ToDictionary(p => p.Key, p => (IReadOnlyList<string>)p.Value, StringComparer.Ordinal);
    }

    private MemoryStep? FindReusable(Guid projectId, string key)
    {
        var projectRuns = runs.Where(r => r.Row.PipelineProjectId == projectId).Select(r => r.Row.Id).ToHashSet();
        return steps
            .Where(s => projectRuns.Contains(s.Row.PipelineRunId) && s.Row.Status == PipelineStatus.Succeeded && s.ReuseKey == key)
            .Where(s => artefacts.Where(a => a.StepRunId == s.Row.Id).All(a => store.Exists(a.Sha256)))
            .OrderByDescending(s => s.Row.FinishedAt)
            .FirstOrDefault();
    }

    private void CloseLostAttempt(MemoryStep step)
    {
        foreach (var open in attempts.Where(a => a.StepRunId == step.Row.Id && a.Status == PipelineAttemptStatus.Running))
        {
            open.Status = PipelineAttemptStatus.Lost;
            open.ErrorCode = PipelineFailureSentences.StepLost;
            open.ErrorMessage = PipelineFailureSentences.For(PipelineFailureSentences.StepLost);
            open.FinishedAt = DateTimeOffset.UtcNow;
        }
    }

    internal void AppendLog(MemoryStep step, int attempt, int stream, string text)
    {
        lock (logGate)
        {
            // Fenced on the attempt: a line of an attempt the step has left is dropped.
            if (step.Row.Status != PipelineStatus.Running || step.Row.Attempt != attempt || text.Length == 0)
            {
                return;
            }

            var bytes = Encoding.UTF8.GetByteCount(text);
            if (step.LogBytes + bytes > MaxStepLogBytes)
            {
                if (!step.LogTruncated)
                {
                    const string cut = "[the log was cut here]\n";
                    logs.Add(new MemoryLogChunk(step.Row.Id, attempt, StepLogStreams.Engine, step.LogBytes, cut));
                    step.LogBytes += Encoding.UTF8.GetByteCount(cut);
                    step.LogTruncated = true;
                }

                return;
            }

            logs.Add(new MemoryLogChunk(step.Row.Id, attempt, stream, step.LogBytes, text));
            step.LogBytes += bytes;
        }
    }

    private static void Move(MemoryStep step, PipelineStatus to)
    {
        PipelineStates.EnsureStepMove(step.Row.Status, to);
        step.Row.Status = to;
        if (PipelineStates.IsTerminal(to))
        {
            step.Row.FinishedAt ??= DateTimeOffset.UtcNow;
        }
    }

    private static void Move(MemoryRun run, PipelineStatus to)
    {
        PipelineStates.EnsureRunMove(run.Row.Status, to);
        run.Row.Status = to;
    }

    private static void End(MemoryRun run, PipelineStatus status, string? code, string? message)
    {
        Move(run, status);
        run.Row.FinishedAt = DateTimeOffset.UtcNow;
        if (status == PipelineStatus.Failed)
        {
            run.Row.ErrorCode = code;
            run.Row.ErrorMessage = message;
        }
    }

    private static JsonElement FetchParameters(PipelineRun run) =>
        JsonSerializer.SerializeToElement(new Dictionary<string, string?> { ["ref"] = run.Ref, ["commit"] = run.CommitSha });

    private static StepVerdictWithResult Failure(string code) =>
        new(new StepVerdict(PipelineAttemptStatus.Failed, code, PipelineFailureSentences.For(code)), null, null, [], InMemoryStepRunner.WorkerName);

    private sealed class MemoryLogSink(InMemoryExecutor owner, MemoryStep step, int attempt) : IStepLogSink
    {
        public void Write(int stream, string text) => owner.AppendLog(step, attempt, stream, text);
    }

    private sealed record StepVerdictWithResult(
        StepVerdict Verdict, LaunchObservation? Observation, StepResult? Result, IReadOnlyList<StoredOutput> Stored, string Worker);
}

/// <summary>A run as the in-memory executor keeps it: the row, and what the row will hold once its columns exist.</summary>
public sealed class MemoryRun(PipelineRun row)
{
    public PipelineRun Row { get; } = row;

    public RunPlan? Plan { get; set; }

    public Guid? RetryOf { get; init; }

    public string? RetryFrom { get; init; }

    public DateTimeOffset? CommitTime { get; set; }

    public DateTimeOffset? CancelRequestedAt { get; set; }

    public IReadOnlyList<PipelineProblem> Problems { get; set; } = [];
}

/// <summary>A step as the in-memory executor keeps it.</summary>
public sealed class MemoryStep(PipelineStepRun row)
{
    public PipelineStepRun Row { get; } = row;

    public required string Placement { get; init; }

    public bool Cancellable { get; init; }

    public int TimeoutSeconds { get; init; }

    public string? TargetId { get; init; }

    public DateTimeOffset? EnqueuedAt { get; set; }

    public IReadOnlyDictionary<string, IReadOnlyList<string>>? InputHashes { get; set; }

    public string? ReuseKey { get; set; }

    public Guid? ReusedFrom { get; set; }

    public string? ErrorMessage { get; set; }

    public JsonElement? ResultData { get; set; }

    public long LogBytes { get; set; }

    public bool LogTruncated { get; set; }
}

/// <summary>One attempt of a step.</summary>
public sealed class MemoryAttempt(Guid id, Guid stepRunId, int attempt)
{
    public Guid Id { get; } = id;

    public Guid StepRunId { get; } = stepRunId;

    public int Attempt { get; } = attempt;

    public PipelineAttemptStatus Status { get; set; } = PipelineAttemptStatus.Running;

    public string? Worker { get; set; }

    public int? ExitCode { get; set; }

    public bool TimedOut { get; set; }

    public string? ErrorCode { get; set; }

    public string? ErrorMessage { get; set; }

    public long LogOffset { get; init; }

    public DateTimeOffset StartedAt { get; init; }

    public DateTimeOffset? FinishedAt { get; set; }
}

public sealed record MemoryArtefact(
    Guid Id, Guid RunId, Guid StepRunId, string Port, string Kind, string Path, string Sha256, long SizeBytes, string? OutputId);

public sealed record MemoryLogChunk(Guid StepRunId, int Attempt, int Stream, long ByteOffset, string Content);

public sealed class MemoryJob(Guid stepRunId)
{
    public Guid StepRunId { get; } = stepRunId;

    public int Attempts { get; set; }
}
