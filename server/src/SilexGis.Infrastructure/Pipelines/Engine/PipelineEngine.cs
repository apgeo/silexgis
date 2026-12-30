// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Notifications;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Events;
using SilexGis.Infrastructure.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines.Releases;
using SilexGis.Infrastructure.Pipelines.Store;
using SilexGis.Infrastructure.Pipelines.Workers;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Infrastructure.Pipelines.Engine;

/// <summary>An attempt the step job opened: what the rest of the job needs of its step and run, read under the run's lock.</summary>
/// <remarks>
/// <c>TraceParent</c> is the build's trace, when it has one; <c>Waited</c> is how long the step stood in
/// the queue, told for its first attempt only: a later one waits for the pause before a retry.
/// </remarks>
public sealed record OpenedAttempt(
    Guid AttemptId,
    int Attempt,
    Guid StepRunId,
    string StepId,
    string StepType,
    string Placement,
    int TimeoutSeconds,
    bool Cancellable,
    Guid RunId,
    Guid ProjectId,
    Guid CaveFeatureId,
    Guid? RequestedBy,
    string Ref,
    string? Commit,
    DateTimeOffset? CommitTime,
    RunPlanStep? PlanStep,
    IReadOnlyList<StepRequestInput> Inputs,
    DateTimeOffset RunCreatedAt,
    string? TraceParent = null,
    TimeSpan? Waited = null);

/// <summary>How an attempt is closed: the verdict and what the launcher and the step said.</summary>
/// <param name="Verdict">The attempt's ending.</param>
/// <param name="Observation">What the launcher saw; null for an attempt refused before dispatch.</param>
/// <param name="Result">The step's result, when it left a valid one.</param>
/// <param name="Stored">The outputs checked and stored, when it succeeded.</param>
/// <param name="Worker">The runner that ran it, or would have.</param>
/// <param name="WallSeconds">How long it ran.</param>
/// <param name="Resources">
/// What is known of what it used: the runner's measure, else what the step wrote itself, else
/// nothing; the close completes it with what the engine knows.
/// </param>
/// <param name="Unsettled">Something the step started may still run in its folder, which is therefore kept.</param>
public sealed record AttemptClosing(
    StepVerdict Verdict,
    LaunchObservation? Observation,
    StepResult? Result,
    IReadOnlyList<StoredOutput> Stored,
    string? Worker,
    double WallSeconds,
    StepResourceSummary? Resources = null,
    bool Unsettled = false)
{
    /// <summary>An attempt that ended failed with <paramref name="code"/> without a launch to speak of.</summary>
    public static AttemptClosing Failed(string code, string? worker = null) =>
        new(new StepVerdict(PipelineAttemptStatus.Failed, code, PipelineFailureSentences.For(code)), null, null, [], worker, 0);
}

/// <summary>
/// The queue executor of run plans: moves a run on whenever one of its steps changes, opens and
/// closes a step's attempts for the step job, stops runs, and fails the steps a lost runner left.
/// What it decides about order and outcome it asks the Domain's walk, verdict and reuse key.
/// </summary>
/// <remarks>
/// <para>
/// Lock order is the job row, then the run row, everywhere. A run and every one of its steps are
/// written only after the run's row is locked (<see cref="PipelineRunsSql.LockAsync"/>) and the
/// rows are read again under that lock; a running step is in addition written only behind its job's
/// fence, or by the sweep that has just failed that job, or by the orphan sweep for a step whose job
/// is gone. Nothing is ever written from a read made before the lock.
/// </para>
/// <para>
/// The engine works on its scope's context, so each of the step job's transactions is a scope of
/// its own. It is resolved in the worker's scope only to give a job up from inside the sweep's
/// transaction.
/// </para>
/// </remarks>
public sealed partial class PipelineEngine(
    SilexGisDbContext db,
    IStepCatalogue catalogue,
    IRunPlanSource plans,
    StepRouter router,
    IEnumerable<IApiStep> apiSteps,
    PipelineArtefactStore store,
    IServiceScopeFactory scopes,
    PipelineAudience audience,
    IOptions<PipelineOptions> options,
    IOptions<PipelineWorkerOptions> workers,
    TimeProvider clock,
    PipelineTelemetry telemetry,
    ILogger<PipelineEngine> logger)
{
    /// <summary>
    /// What the transaction under way will have made true, told to the telemetry once it has
    /// committed: a build whose end was rolled back has not ended, and is not counted as if it had.
    /// </summary>
    private readonly List<Action> toTell = [];

    /// <summary>The id of the step every run starts with, before it has a plan.</summary>
    public const string FetchStepId = PipelinePlanner.FetchStepId;

    /// <summary>The step whose result names the release a build recorded or found standing.</summary>
    public const string ReleaseStepId = PipelinePlanner.ReleaseStepId;

    /// <summary>How long a step's job must have ended, with the step left open, before the step is failed as lost.</summary>
    public static readonly TimeSpan OrphanAfter = TimeSpan.FromSeconds(60);

    private const int MaxProblems = 50;

    /// <summary>The step a build that could not be planned is said to have failed at.</summary>
    private const string PlanningStepName = "plan";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The context this engine works on.</summary>
    public SilexGisDbContext Db => db;

    /// <summary>This installation's own runner that serves <paramref name="placement"/> now; null when none does.</summary>
    public IStepRunner? RunnerFor(string placement) => router.LocalRunner(placement);

    /// <summary>
    /// Moves a run on: plans it once its fetch has succeeded, then walks it — skipping, cancelling,
    /// reusing and queueing steps — until nothing changes, and ends it when the walk says so.
    /// </summary>
    /// <remarks>
    /// Runs inside the caller's transaction, on the engine's context, after the caller has saved:
    /// it reads what the steps before have stored from the database, never from what is only tracked.
    /// It saves after every pass that wrote rows and never commits. Run twice with nothing changed
    /// in between, the second run changes nothing.
    /// </remarks>
    public Task AdvanceAsync(Guid runId, CancellationToken ct) => AdvanceAsync(runId, finalAttempt: true, ct);

    /// <param name="runId">The run to move on.</param>
    /// <param name="finalAttempt">
    /// Whether nothing will run this advance again if it throws: false only for the close of a step
    /// whose job the queue will take again after a failure in passing. A plan that cannot be made on
    /// the final attempt fails the run rather than the fetch that succeeded.
    /// </param>
    /// <param name="ct">Stops the advance.</param>
    private async Task AdvanceAsync(Guid runId, bool finalAttempt, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("A run is moved on only inside a transaction.");
        }

        if (!await PipelineRunsSql.LockAsync(db, runId, ct))
        {
            return;
        }

        var run = await db.PipelineRuns.SingleAsync(r => r.Id == runId, ct);
        if (PipelineStates.IsTerminal(run.Status))
        {
            return;
        }

        var steps = await db.PipelineStepRuns.Where(s => s.PipelineRunId == runId).OrderBy(s => s.Position).ToListAsync(ct);
        RunPlan plan;
        if (run.Plan is null)
        {
            var fetch = steps.SingleOrDefault(s => s.StepId == FetchStepId)
                ?? throw new InvalidOperationException($"The run {runId} has no plan and no fetch step.");

            // A cancel of a run whose fetch has not started ends the fetch at once, as it ends every
            // queued step of a planned run: nothing is running that has to be waited for.
            if (run.CancelRequestedAt is not null && fetch.Status == PipelineStatus.Queued)
            {
                MoveStep(fetch, PipelineStatus.Cancelled);
                await db.SaveChangesAsync(ct);
            }

            switch (fetch.Status)
            {
                case PipelineStatus.Queued or PipelineStatus.Running:
                    return;
                case PipelineStatus.Failed:
                    await EndAsync(run, PipelineStatus.Failed, steps, ct);
                    return;
                case PipelineStatus.Cancelled or PipelineStatus.Skipped:
                    await EndAsync(run, PipelineStatus.Cancelled, steps, ct);
                    return;
            }

            if (await PlanAsync(run, fetch, steps, finalAttempt, ct) is not { } planned)
            {
                return;
            }

            plan = planned;
        }
        else if (RunPlan.Parse(run.Plan) is { IsExecutable: true } stored)
        {
            plan = stored;
        }
        else
        {
            // A plan of the first format is history: listed, never executed. A run still active
            // with one — or with a plan that no longer reads — would hold its project for good once
            // nothing of it is left to end, so it is failed then.
            if (!steps.Any(s => s.Status is PipelineStatus.Queued or PipelineStatus.Running))
            {
                logger.LogError("Pipeline run {RunId} is active with a plan that cannot be executed", runId);
                await FailPlanAsync(run, PipelineFailureSentences.PlanInvalid, ct);
            }

            return;
        }

        while (true)
        {
            var byId = steps.ToDictionary(s => s.StepId, StringComparer.Ordinal);
            var decision = RunWalk.Next(
                plan,
                byId.ToDictionary(s => s.Key, s => new StepSnapshot(s.Key, s.Value.Status, s.Value.EnqueuedAt is not null), StringComparer.Ordinal),
                run.CancelRequestedAt is not null);
            var changed = false;
            foreach (var id in decision.Skip)
            {
                MoveStep(byId[id], PipelineStatus.Skipped);
                changed = true;
            }

            foreach (var id in decision.Cancel)
            {
                MoveStep(byId[id], PipelineStatus.Cancelled);
                changed = true;
            }

            foreach (var id in decision.Start)
            {
                await StartStepAsync(run, plan, byId[id], byId, ct);
                changed = true;
            }

            if (changed)
            {
                await db.SaveChangesAsync(ct);
            }

            if (decision.RunEnds is { } ends)
            {
                await EndAsync(run, ends, steps, ct);
                return;
            }

            if (!changed)
            {
                return;
            }
        }
    }

    /// <summary>
    /// Asks a run to stop, in one transaction of its own: every step that is queued, or waits in the
    /// queue for its next attempt, is cancelled at once, and the run ends at once when nothing of it is
    /// running. False when the run has ended or is gone.
    /// </summary>
    public async Task<bool> RequestCancelAsync(Guid runId, Guid? by, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await PipelineRunsSql.LockAsync(db, runId, ct))
        {
            return false;
        }

        var run = await db.PipelineRuns.SingleAsync(r => r.Id == runId, ct);
        await db.Entry(run).ReloadAsync(ct);

        // The walk below decides from step rows; any this context tracked from before the lock —
        // a caller's own read for its access check — are read again, or the walk could cancel a
        // step that has since started.
        foreach (var entry in db.ChangeTracker.Entries<PipelineStepRun>().Where(e => e.Entity.PipelineRunId == runId).ToList())
        {
            await entry.ReloadAsync(ct);
        }

        if (PipelineStates.IsTerminal(run.Status))
        {
            return false;
        }

        if (run.CancelRequestedAt is null)
        {
            run.CancelRequestedAt = clock.GetUtcNow();
            run.CancelRequestedBy = by;
            await db.SaveChangesAsync(ct);
        }

        // A running step whose attempt is closed was handed back to the queue: nobody works on it,
        // and an attempt is opened only under the lock held here. Its job finds it ended.
        var waiting = await db.PipelineStepRuns
            .Where(s => s.PipelineRunId == runId && s.Status == PipelineStatus.Running
                && db.PipelineStepAttempts.Any(a => a.PipelineStepRunId == s.Id && a.Attempt == s.Attempt && a.Status != PipelineAttemptStatus.Running))
            .ToListAsync(ct);
        if (waiting.Count > 0)
        {
            waiting.ForEach(s => MoveStep(s, PipelineStatus.Cancelled));
            await db.SaveChangesAsync(ct);
        }

        await AdvanceAsync(runId, ct);
        await transaction.CommitAsync(ct);
        Tell();
        return true;
    }

    /// <summary>
    /// Opens an attempt of the step a job names, in one transaction: behind the job's fence, under the
    /// run's lock, from rows read again under it. Null when there is nothing to run — the job is no
    /// longer this runner's, the run or the step has moved on, or the run was asked to stop, in which
    /// case the step is cancelled here and the run moved on.
    /// </summary>
    public async Task<OpenedAttempt?> OpenAsync(ProcessingJob job, Guid stepRunId, Guid runId, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await JobsSql.HoldIfStillOursAsync(db, job.Id, job.Attempts, ct))
        {
            await transaction.RollbackAsync(ct);
            return null;
        }

        if (!await PipelineRunsSql.LockAsync(db, runId, ct))
        {
            await transaction.CommitAsync(ct);
            return null;
        }

        // The step's row too, before its log's length is read for the attempt's offset: a late
        // runner's append moves that length on, and must land before the read or after the commit.
        await PipelineRunsSql.LockStepAsync(db, stepRunId, ct);
        var run = await db.PipelineRuns.SingleAsync(r => r.Id == runId, ct);
        var step = await db.PipelineStepRuns.SingleOrDefaultAsync(s => s.Id == stepRunId && s.PipelineRunId == runId, ct);
        if (step is null
            || PipelineStates.IsTerminal(run.Status)
            || step.Status is not (PipelineStatus.Queued or PipelineStatus.Running)
            || (step.Status == PipelineStatus.Running && step.Attempt >= job.Attempts))
        {
            // The last case is a repeated claim of the attempt already open: it is not opened twice.
            await transaction.CommitAsync(ct);
            return null;
        }

        var now = clock.GetUtcNow();
        await CloseOpenAttemptsLostAsync(step.Id, now, ct);
        if (run.CancelRequestedAt is not null)
        {
            // A claim after the run was asked to stop — a job put back or taken back while the step
            // was running, or queued before the cancel. No runner holds the step: this claim is the
            // proof. A step that cannot be stopped midway would otherwise run to its end.
            MoveStep(step, PipelineStatus.Cancelled);
            await db.SaveChangesAsync(ct);
            await AdvanceAsync(runId, ct);
            await transaction.CommitAsync(ct);
            Tell();
            return null;
        }

        var attempt = new PipelineStepAttempt
        {
            PipelineStepRunId = step.Id,
            Attempt = job.Attempts,
            Status = PipelineAttemptStatus.Running,
            LogOffset = step.LogBytes,
            StartedAt = now,
        };
        db.PipelineStepAttempts.Add(attempt);
        MoveStep(step, PipelineStatus.Running);
        step.Attempt = job.Attempts;
        step.StartedAt ??= now;
        step.FinishedAt = null;
        step.ExitCode = null;
        step.ErrorCode = null;
        step.ErrorMessage = null;
        step.ProgressFraction = null;
        step.ProgressMessage = null;
        step.ProgressCode = null;
        step.ProgressAt = null;
        MoveRun(run, PipelineStatus.Running);
        run.StartedAt ??= now;

        var plan = run.Plan is null ? null : RunPlan.Parse(run.Plan);
        var planStep = plan?.Steps.SingleOrDefault(s => s.Id == step.StepId);
        var inputs = planStep is null ? [] : await InputsAsync(runId, planStep, ct);
        var caveFeatureId = await db.PipelineProjects.Where(p => p.Id == run.PipelineProjectId).Select(p => p.CaveFeatureId).SingleAsync(ct);
        var type = catalogue.Find(step.StepType);

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new OpenedAttempt(
            attempt.Id,
            attempt.Attempt,
            step.Id,
            step.StepId,
            step.StepType,
            step.Placement ?? type?.Placement ?? StepPlacements.Api,
            step.TimeoutSeconds ?? (int)(type?.DefaultTimeout.TotalSeconds ?? 600),
            step.Cancellable,
            run.Id,
            run.PipelineProjectId,
            caveFeatureId,
            run.RequestedBy,
            run.Ref,
            run.CommitSha,
            run.CommitTime,
            planStep,
            inputs,
            run.CreatedAt,
            run.TraceParent,
            attempt.Attempt == 1 && step.EnqueuedAt is { } enqueued && now >= enqueued ? now - enqueued : null);
    }

    /// <summary>
    /// Closes an attempt, in one transaction: behind the job's fence, under the run's lock, and only
    /// while the step is still running on this attempt — otherwise nothing is written. Writes the
    /// attempt's end, the step's outcome and, when it succeeded, its artefacts; flushes the log on the
    /// same transaction; then moves the run on. False when nothing was written.
    /// </summary>
    public async Task<bool> CloseAsync(ProcessingJob job, OpenedAttempt opened, AttemptClosing closing, StepLogWriter? log, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await JobsSql.HoldIfStillOursAsync(db, job.Id, job.Attempts, ct))
        {
            await transaction.RollbackAsync(ct);
            return false;
        }

        if (!await PipelineRunsSql.LockAsync(db, opened.RunId, ct))
        {
            await transaction.CommitAsync(ct);
            return false;
        }

        var run = await db.PipelineRuns.SingleAsync(r => r.Id == opened.RunId, ct);
        var step = await db.PipelineStepRuns.SingleOrDefaultAsync(s => s.Id == opened.StepRunId, ct);
        if (step is null
            || PipelineStates.IsTerminal(run.Status)
            || step.Status != PipelineStatus.Running
            || step.Attempt != opened.Attempt)
        {
            await transaction.CommitAsync(ct);
            return false;
        }

        var verdict = closing.Verdict;
        var reuseKey = StoredReuseKey(step, closing.Result);
        if (reuseKey is not null && closing.Worker is { } ranOn && await WorkerTasksSql.WithdrawnAsync(db, ranOn, ct))
        {
            // Its machine stopped being trusted while the result was on its way: the build keeps it,
            // and no later build is given it.
            reuseKey = null;
        }

        var data = closing.Result?.Data is { ValueKind: JsonValueKind.Object } given ? JsonNode.Parse(given.GetRawText())!.AsObject() : null;

        // The member is the engine's: what a step wrote there is not kept.
        data?.Remove(PipelineRunNotes.EngineMember);
        if (verdict.Status == PipelineAttemptStatus.Succeeded && reuseKey is not null
            && await DeterminismAsync(run, step, reuseKey, closing.Stored, log, ct) is { } determinism)
        {
            data ??= [];
            data[PipelineRunNotes.EngineMember] = new JsonObject { ["determinism"] = determinism };
        }

        if (log is not null)
        {
            await log.FlushAsync(db, ct);
        }

        var now = clock.GetUtcNow();
        var outputBytes = closing.Stored.Sum(o => o.SizeBytes);
        var resources = closing.Observation is { } observation
            ? StepContract.ToJson(ResourcesAtClose(closing.Resources, observation, closing.WallSeconds, outputBytes))
            : null;
        var attempt = await db.PipelineStepAttempts.SingleAsync(a => a.Id == opened.AttemptId, ct);
        attempt.Status = verdict.Status;
        attempt.ExitCode = closing.Observation?.ExitCode;
        attempt.TimedOut = closing.Observation?.TimedOut ?? false;
        attempt.ErrorCode = verdict.ErrorCode;
        attempt.ErrorMessage = verdict.Message;
        attempt.Worker = closing.Worker;
        attempt.Resources = resources;
        attempt.FinishedAt = now;

        MoveStep(step, verdict.Status switch
        {
            PipelineAttemptStatus.Succeeded => PipelineStatus.Succeeded,
            PipelineAttemptStatus.Cancelled => PipelineStatus.Cancelled,
            _ => PipelineStatus.Failed,
        });
        step.ExitCode = closing.Observation?.ExitCode;
        step.ErrorCode = verdict.ErrorCode;
        step.ErrorMessage = verdict.Message;
        step.Worker = closing.Worker;
        step.ToolVersion = closing.Result?.Tool?.Version;
        step.ToolEnvironment = closing.Result?.Tool?.Environment;
        step.Resources = resources;
        step.ResultData = data?.ToJsonString();
        step.FinishedAt = now;
        step.ReuseKey = reuseKey;

        if (verdict.Status == PipelineAttemptStatus.Succeeded)
        {
            foreach (var output in closing.Stored)
            {
                db.PipelineArtefacts.Add(new PipelineArtefact
                {
                    PipelineRunId = run.Id,
                    PipelineStepRunId = step.Id,
                    Port = output.Port,
                    Kind = output.Kind,
                    Path = output.Path,
                    Sha256 = output.Sha256,
                    SizeBytes = output.SizeBytes,
                    TargetId = step.TargetId,
                    OutputId = output.OutputId,
                    CreatedAt = now,
                });
            }
        }

        await db.SaveChangesAsync(ct);
        await AdvanceAsync(run.Id, finalAttempt: job.Attempts >= JobRetry.MaxAttempts, ct);
        await transaction.CommitAsync(ct);
        Tell();
        return true;
    }

    /// <summary>
    /// Closes an attempt that failed in passing and of which nothing runs any more, in one
    /// transaction, behind the job's fence and under the run's lock, and only while the step is still
    /// running on it. The step stays running, for the attempt the queue will open next — unless the run
    /// was asked to stop, which nothing has to be waited for any more. False when nothing was written.
    /// </summary>
    /// <remarks>
    /// A step that is running with its attempt closed is therefore one that waits in the queue, and
    /// nothing else: the closing of an attempt that ends its step moves the step with it.
    /// </remarks>
    public async Task<bool> HandBackAsync(ProcessingJob job, OpenedAttempt opened, string code, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(opened);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await JobsSql.HoldIfStillOursAsync(db, job.Id, job.Attempts, ct) || !await PipelineRunsSql.LockAsync(db, opened.RunId, ct))
        {
            return false;
        }

        var run = await db.PipelineRuns.SingleAsync(r => r.Id == opened.RunId, ct);
        var step = await db.PipelineStepRuns.SingleOrDefaultAsync(s => s.Id == opened.StepRunId, ct);
        var attempt = await db.PipelineStepAttempts.SingleOrDefaultAsync(a => a.Id == opened.AttemptId, ct);
        if (step is null || attempt is not { Status: PipelineAttemptStatus.Running }
            || PipelineStates.IsTerminal(run.Status)
            || step.Status != PipelineStatus.Running
            || step.Attempt != opened.Attempt)
        {
            return false;
        }

        attempt.Status = PipelineAttemptStatus.Failed;
        attempt.ErrorCode = code;
        attempt.ErrorMessage = PipelineFailureSentences.For(code);
        attempt.FinishedAt = clock.GetUtcNow();
        if (workers.Value.Enabled)
        {
            // Its runner closed its task; one whose offer failed half-way may have left it standing.
            await WorkerTasksSql.CloseOfStepAsync(db, step.Id, ct);
        }

        if (run.CancelRequestedAt is not null)
        {
            MoveStep(step, PipelineStatus.Cancelled);
        }

        await db.SaveChangesAsync(ct);
        if (run.CancelRequestedAt is not null)
        {
            await AdvanceAsync(run.Id, ct);
        }

        await transaction.CommitAsync(ct);
        Tell();
        return true;
    }

    /// <summary>
    /// For a step whose type names canary ports: the newest other succeeded step of the project with
    /// the same key, from a run of the same commit time, compared with this one on those ports as
    /// sets of path and hash. Null when there is none to compare with. Nothing fails on a
    /// difference; the step's data records it and the build is noted.
    /// </summary>
    /// <remarks>
    /// Equal keys mean equal inputs, so equal outputs are owed — except where a tool stamps its
    /// outputs with a time, which is the commit's: a run of another commit time may differ honestly
    /// and is not compared. A reused step is not compared either: its outputs are copies of a step
    /// of another run, whose commit time may be another.
    /// </remarks>
    private async Task<JsonObject?> DeterminismAsync(
        PipelineRun run, PipelineStepRun step, string key, IReadOnlyList<StoredOutput> stored, StepLogWriter? log, CancellationToken ct)
    {
        var type = catalogue.Find(step.StepType);
        if (type is not { CanaryPorts.Count: > 0 } || run.CommitTime is not { } commitTime)
        {
            return null;
        }

        var ports = type.CanaryPorts.ToHashSet(StringComparer.Ordinal);
        foreach (var candidateId in await PipelineRunsSql.FindReusableAsync(db, run.PipelineProjectId, key, ct))
        {
            if (candidateId == step.Id)
            {
                continue;
            }

            var sameTime = await (
                from candidate in db.PipelineStepRuns.AsNoTracking()
                join other in db.PipelineRuns.AsNoTracking() on candidate.PipelineRunId equals other.Id
                where candidate.Id == candidateId && !candidate.Reused && other.CommitTime == commitTime
                select candidate.Id).AnyAsync(ct);
            if (!sameTime)
            {
                continue;
            }

            var earlier = (await db.PipelineArtefacts.AsNoTracking()
                    .Where(a => a.PipelineStepRunId == candidateId)
                    .Select(a => new { a.Port, a.Path, a.Sha256 })
                    .ToListAsync(ct))
                .Where(a => ports.Contains(a.Port))
                .Select(a => (a.Path, a.Sha256))
                .ToHashSet();
            var now = stored.Where(o => ports.Contains(o.Port)).Select(o => (o.Path, o.Sha256)).ToHashSet();
            var differing = now.Select(o => o.Path).Concat(earlier.Select(e => e.Path))
                .Distinct(StringComparer.Ordinal)
                .Where(path => now.Where(o => o.Path == path).Select(o => o.Sha256).Order(StringComparer.Ordinal)
                    .SequenceEqual(earlier.Where(e => e.Path == path).Select(e => e.Sha256).Order(StringComparer.Ordinal)) is false)
                .Order(StringComparer.Ordinal)
                .ToList();
            if (differing.Count > 0)
            {
                var named = string.Join(", ", differing.Take(5));
                log?.Write(StepLogStreams.Engine, $"Compiling the same files again gave {differing.Count} different output(s), among them: {named}.\n");
                logger.LogWarning(
                    "Pipeline step {StepRunId} made {Count} output(s) other than the equal step {Earlier} did: {Paths}",
                    step.Id, differing.Count, candidateId, named);
            }

            return new JsonObject
            {
                ["comparedWith"] = candidateId.ToString(),
                ["compared"] = now.Select(o => o.Path).Concat(earlier.Select(e => e.Path)).Distinct(StringComparer.Ordinal).Count(),
                ["differing"] = differing.Count,
            };
        }

        return null;
    }

    /// <summary>
    /// Gives a step up whose job the queue gave up on its last attempt: on the sweep's context and
    /// inside its transaction, under the run's lock. Nothing when the step or its run has ended — a
    /// crash between the step's commit and the job's outcome leaves exactly that — or is gone.
    /// </summary>
    public async Task AbandonAsync(Guid stepRunId, CancellationToken ct)
    {
        var runId = await db.PipelineStepRuns.AsNoTracking().Where(s => s.Id == stepRunId).Select(s => (Guid?)s.PipelineRunId).SingleOrDefaultAsync(ct);
        if (runId is null || !await PipelineRunsSql.LockAsync(db, runId.Value, ct))
        {
            return;
        }

        await FailLostAsync(runId.Value, stepRunId, ct);

        // The transaction is the caller's, and its commit is not seen from here. It has nothing left
        // to do but end the job; were it to fail, one lost build would be counted twice.
        Tell();
    }

    /// <summary>
    /// Fails the steps that a handler left open when it threw on its last attempt — a step running
    /// or queued whose job is gone or ended a while ago — each in a transaction of its own, and moves
    /// their runs on. Without this a run would stay active for good and hold its project to it.
    /// </summary>
    public async Task<int> SweepOrphansAsync(CancellationToken ct)
    {
        var orphans = await PipelineRunsSql.FindOrphanedStepsAsync(db, OrphanAfter, ct);
        var failed = 0;
        foreach (var orphan in orphans)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var engine = scope.ServiceProvider.GetRequiredService<PipelineEngine>();
                if (await engine.FailOrphanAsync(orphan, ct))
                {
                    failed++;
                }
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                logger.LogError(e, "Pipeline step {StepRunId}, left open by its job, could not be failed", orphan.StepRunId);
            }
        }

        if (failed > 0)
        {
            logger.LogWarning("Failed {Count} pipeline step(s) whose job ended while they were still open", failed);
        }

        return failed;
    }

    private async Task<bool> FailOrphanAsync(OrphanedStep orphan, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await PipelineRunsSql.LockAsync(db, orphan.RunId, ct))
        {
            return false;
        }

        var failed = await FailLostAsync(orphan.RunId, orphan.StepRunId, ct);
        await transaction.CommitAsync(ct);
        Tell();
        return failed;
    }

    /// <summary>
    /// Under the run's lock: a step still open is failed as lost, its open attempt closed lost, and the
    /// run moved on — but only when nobody is inside it. A step whose fence is held has a runner still
    /// working on it, whatever its job says; it is left for a later sweep.
    /// </summary>
    private async Task<bool> FailLostAsync(Guid runId, Guid stepRunId, CancellationToken ct)
    {
        var run = await db.PipelineRuns.SingleOrDefaultAsync(r => r.Id == runId, ct);
        var step = await db.PipelineStepRuns.SingleOrDefaultAsync(s => s.Id == stepRunId, ct);
        if (run is null || step is null || PipelineStates.IsTerminal(run.Status) || PipelineStates.IsTerminal(step.Status))
        {
            return false;
        }

        // Taken in this transaction's form, so a claimant cannot open the step under the failing either.
        if (!await StepFenceSql.TryTakeForSweepAsync(db, stepRunId, ct))
        {
            logger.LogDebug("Pipeline step {StepRunId} is not failed from outside: an attempt of it still holds its fence", stepRunId);
            return false;
        }

        await db.Entry(run).ReloadAsync(ct);
        await db.Entry(step).ReloadAsync(ct);
        if (PipelineStates.IsTerminal(run.Status) || PipelineStates.IsTerminal(step.Status))
        {
            return false;
        }

        var now = clock.GetUtcNow();
        await CloseOpenAttemptsLostAsync(step.Id, now, ct);
        MoveStep(step, PipelineStatus.Failed);
        step.ErrorCode = PipelineFailureSentences.StepLost;
        step.ErrorMessage = PipelineFailureSentences.For(PipelineFailureSentences.StepLost);
        step.FinishedAt = now;
        toTell.Add(() => telemetry.StepLost(step.StepType));
        await db.SaveChangesAsync(ct);
        await AdvanceAsync(runId, ct);
        return true;
    }

    private async Task CloseOpenAttemptsLostAsync(Guid stepRunId, DateTimeOffset now, CancellationToken ct)
    {
        var open = await db.PipelineStepAttempts
            .Where(a => a.PipelineStepRunId == stepRunId && a.Status == PipelineAttemptStatus.Running)
            .ToListAsync(ct);
        foreach (var attempt in open)
        {
            attempt.Status = PipelineAttemptStatus.Lost;
            attempt.ErrorCode = PipelineFailureSentences.StepLost;
            attempt.ErrorMessage = PipelineFailureSentences.For(PipelineFailureSentences.StepLost);
            attempt.FinishedAt = now;
        }

        if (open.Count > 0 && workers.Value.Enabled)
        {
            await WorkerTasksSql.CloseOfStepAsync(db, stepRunId, ct);
        }
    }

    /// <summary>Plans a run whose fetch has succeeded; null when it could not be planned, the run then ended failed.</summary>
    private async Task<RunPlan?> PlanAsync(
        PipelineRun run, PipelineStepRun fetch, List<PipelineStepRun> steps, bool finalAttempt, CancellationToken ct)
    {
        var asked = run.CommitSha;
        TakeFetchResult(run, fetch);
        var project = await db.PipelineProjects.SingleAsync(p => p.Id == run.PipelineProjectId, ct);

        // A planner query that fails aborts the transaction, and so does a plan whose rows the
        // database refuses; back at this point the run's failure can still be written on it.
        const string BeforePlanning = "before_planning";
        var transaction = db.Database.CurrentTransaction!;
        await transaction.CreateSavepointAsync(BeforePlanning, ct);
        var addedBefore = AddedEntities();
        PlannerResult planned;
        try
        {
            planned = await plans.PlanAsync(run, project, fetch, ct);
        }
        catch (Exception e) when (!(e is OperationCanceledException && ct.IsCancellationRequested) && (finalAttempt || !JobRetry.IsPassing(e)))
        {
            // A defect, a value the planner cannot read, or a failure in passing that nothing will
            // try again: the run fails, the good fetch stays good.
            logger.LogError(e, "Pipeline run {RunId} could not be planned", run.Id);
            await transaction.RollbackToSavepointAsync(BeforePlanning, ct);
            ForgetPlanning(run, addedBefore);
            await FailPlanAsync(run, PipelineFailureSentences.PlanInvalid, ct);
            return null;
        }

        if (planned.Problems.Count > 0 || planned.Plan is null)
        {
            var first = planned.Problems.FirstOrDefault();
            if (planned.Problems.Count > 0)
            {
                run.Problems = JsonSerializer.Serialize(planned.Problems.Take(MaxProblems), Json);
            }

            await FailPlanAsync(run, first?.Code ?? PipelineFailureSentences.PlanInvalid, ct);
            return null;
        }

        var plan = planned.Plan;
        var problems = PipelineSchemaValidation.PlanProblems(plan, catalogue);
        var planFetch = plan.Steps.FirstOrDefault(s => s.Id == FetchStepId);
        if (problems.Count > 0 || planFetch is null || planFetch.Type != fetch.StepType || !plan.IsExecutable)
        {
            logger.LogError(
                "Pipeline run {RunId}: the planner made a plan that does not check: {Problems}",
                run.Id, string.Join("; ", problems.Take(5)));
            await FailPlanAsync(run, PipelineFailureSentences.PlanInvalid, ct);
            return null;
        }

        try
        {
            // Whom the link tells and what its surveys are held against is what its newest definition
            // names, so a build of its own branch that says what the branch has now writes them; a trial,
            // or a retry of the commit it was asked for, says nothing new of the branch. Neither allows
            // anything: an address is allowed by a person, and naming a scan opens it to nobody.
            if (!run.IsTrial
                && string.Equals(run.Ref, GitRemote.RefOf(project.Branch), StringComparison.Ordinal)
                && !(run.Trigger == PipelineTrigger.Retry && string.Equals(asked, run.CommitSha, StringComparison.Ordinal)))
            {
                if (planned.Wiring is { } wiring)
                {
                    LinkWiring.Planned(db, project, wiring.Build, wiring.Publish);
                }

                if (planned.Scans is { } scans)
                {
                    await ProjectScans.PlannedAsync(db, project, scans, ct);
                }
            }

            await StorePlanAsync(run, project, plan, steps, asked, ct);
        }
        catch (Exception e) when (!(e is OperationCanceledException && ct.IsCancellationRequested) && (finalAttempt || !JobRetry.IsPassing(e)))
        {
            // A plan the checks passed and the database refuses — a value wider than its column, a
            // constraint the checks do not know — would otherwise roll the fetch's close back with
            // it and leave the run running with nothing left to end it.
            logger.LogError(e, "Pipeline run {RunId}: its plan could not be stored", run.Id);
            await transaction.RollbackToSavepointAsync(BeforePlanning, ct);
            ForgetPlanning(run, addedBefore);
            await FailPlanAsync(run, PipelineFailureSentences.PlanInvalid, ct);
            return null;
        }

        return plan;
    }

    /// <summary>Writes a checked plan on its run and adds a row for each of its steps but the fetch.</summary>
    /// <param name="asked">The commit the run was queued for, before its fetch said what it built.</param>
    private async Task StorePlanAsync(
        PipelineRun run, PipelineProject project, RunPlan plan, List<PipelineStepRun> steps, string? asked, CancellationToken ct)
    {
        run.Plan = plan.ToJson();
        run.PlanSchema = plan.Schema;
        run.DefinitionHash = plan.Run.DefinitionHash;
        run.DefinitionSource = plan.Run.DefinitionSource switch
        {
            "repository" => PipelineDefinitionSource.Repository,
            "project" => PipelineDefinitionSource.Project,
            _ => null,
        };

        // The caves the build is held to for good, whatever the link covers later: its own cave and
        // every cave a binding names when it is planned, in the bin or not, whatever targets the plan
        // builds — the build keeps the repository's snapshot, which holds them all. A release copies them.
        // A trial of a join holds the joined survey as well, so it is held to that one's cave too.
        run.CoveredCaves = [.. await PipelineCaves.HeldByBuildAsync(db, project, ct)];
        if (run.JoinTrial)
        {
            var joined = await (
                from tried in db.PipelineJoins
                join upload in db.SurveyUploads on tried.SurveyUploadId equals upload.Id
                where tried.Id == run.JoinId
                select upload.CaveFeatureId).ToListAsync(ct);
            run.CoveredCaves = [.. run.CoveredCaves.Union(joined.DefaultIfEmpty(PipelineCaves.GoneCave))];
        }

        // The project's row is written under the run's lock, so this takes the run's row and then
        // the project's; a delete of the project or its cave takes them the other way. The two
        // meeting in the same instant deadlock and the database aborts one; for a close that is a
        // failure in passing, and the step's job runs again. Rare enough not to order around.
        // A retry that built again the commit it was asked for saw nothing new of the branch; the
        // project may have seen a later commit since, and must not be moved back to this one, or
        // the next look would build the later one again as if it were new.
        // A trial builds a commit somebody chose, not what the branch has: it says nothing new of it.
        if (run.CommitSha is not null && !run.IsTrial
            && !(run.Trigger == PipelineTrigger.Retry && string.Equals(asked, run.CommitSha, StringComparison.Ordinal)))
        {
            project.LastSeenCommit = run.CommitSha;
        }

        var position = 1;
        var added = new List<PipelineStepRun>();
        foreach (var next in plan.Steps.Where(s => s.Id != FetchStepId))
        {
            var step = new PipelineStepRun
            {
                PipelineRunId = run.Id,
                StepId = next.Id,
                StepType = next.Type,
                Position = position++,
                DependsOn = [.. next.DependsOn],
                ParamsHash = next.ParamsHash,
                Placement = next.Placement,
                TargetId = next.Target,
                ResourceClass = next.Resources?.Class,
                TimeoutSeconds = next.Resources?.TimeoutSeconds,
                Cancellable = next.Cancellable,
            };
            db.PipelineStepRuns.Add(step);
            added.Add(step);
        }

        await db.SaveChangesAsync(ct);
        steps.AddRange(added);
    }

    /// <summary>The entities the context is about to insert.</summary>
    private HashSet<object> AddedEntities() =>
        db.ChangeTracker.Entries().Where(e => e.State == EntityState.Added).Select(e => e.Entity).ToHashSet(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// After a rollback to the point before planning: the context forgets what planning added and
    /// changed, so the run's failure is saved alone. The run keeps what its fetch told it and loses
    /// whatever of a plan was put on it.
    /// </summary>
    private void ForgetPlanning(PipelineRun run, HashSet<object> addedBefore)
    {
        foreach (var entry in db.ChangeTracker.Entries().ToList())
        {
            if (ReferenceEquals(entry.Entity, run))
            {
                foreach (var name in new[] { nameof(PipelineRun.Plan), nameof(PipelineRun.PlanSchema), nameof(PipelineRun.DefinitionHash), nameof(PipelineRun.DefinitionSource) })
                {
                    var property = entry.Property(name);
                    property.CurrentValue = property.OriginalValue;
                }
            }
            else if (entry.State == EntityState.Added && !addedBefore.Contains(entry.Entity))
            {
                entry.State = EntityState.Detached;
            }
            else if (entry.State is EntityState.Modified or EntityState.Deleted)
            {
                entry.CurrentValues.SetValues(entry.OriginalValues);
                entry.State = EntityState.Unchanged;
            }
        }
    }

    private async Task FailPlanAsync(PipelineRun run, string code, CancellationToken ct)
    {
        MoveRun(run, PipelineStatus.Failed);
        run.FinishedAt = clock.GetUtcNow();
        run.ErrorCode = code;
        run.ErrorMessage = PipelineFailureSentences.For(code);
        await QueueFailureNoticeAsync(run, PlanningStepName, ct);
        await TellEndAsync(run, ct);
        await db.SaveChangesAsync(ct);
        toTell.Add(() => telemetry.RunEnded(run));
    }

    /// <summary>Tells the telemetry what the transaction that has just committed made true.</summary>
    private void Tell()
    {
        toTell.ForEach(tell => tell());
        toTell.Clear();
    }

    /// <summary>
    /// Adds the build's end to the outbox for the addresses its link tells, in the transaction the
    /// build ends in. The link's row is read here once, by its key: neither end holds it.
    /// </summary>
    private async Task TellEndAsync(PipelineRun run, CancellationToken ct)
    {
        if (await db.PipelineProjects.FindAsync([run.PipelineProjectId], ct) is { } project)
        {
            await PipelineEventWriter.RunFinishedAsync(db, project, run, options.Value.WebhookDeliveryOn, ct);
        }
    }

    /// <summary>
    /// Tells whoever asked for a build — or, for one the watch started, the link's owner, in whose
    /// name it ran — that it failed, once, with the step it failed at and a link to the cave. A build refused for
    /// want of space says so instead, and the full administrators are told as well. A cancelled build
    /// tells nobody: somebody asked for it to stop. Added to the context for the caller's save, so
    /// the notice commits with the run's end or not at all.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The requester is not told when their account no longer exists. A build's requester is not
    /// held by a key — the link's owner is, and cannot be deleted while it owns the link — so a
    /// requester's account can be deleted while their builds stay; a notice addressed to it would
    /// then be refused by the notifications' key to the accounts, and with it the save that ends
    /// the run — the run would stay open for good and hold its repository, and the sweep that fails
    /// lost steps would meet the same refusal.
    /// </para>
    /// <para>
    /// Nor is the account told when it may no longer see the cave's survey — read the cave and see
    /// its exact position (<see cref="PipelineAudience"/>): the notice names the repository and says
    /// the cave has builds. It was allowed to ask for the build, or owns the link, but the cave can
    /// be protected or its grant withdrawn while the build runs. The notice points at the cave as a
    /// placed cave, so the inbox asks the same again when it is opened. The full administrators told
    /// of a refused build are told as the ones who can make room, whatever the cave's survey.
    /// </para>
    /// </remarks>
    private async Task QueueFailureNoticeAsync(PipelineRun run, string stepName, CancellationToken ct)
    {
        var project = await db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == run.PipelineProjectId, ct);
        var recipient = run.RequestedBy ?? project.OwnerUserId;
        var cave = await db.Features.AsNoTracking().FirstOrDefaultAsync(f => f.Id == project.CaveFeatureId, ct);
        var recipientTold = cave is not null
            && await db.Users.AsNoTracking().AnyAsync(u => u.Id == recipient, ct)
            && await audience.MayBeToldAsync(recipient, project, cave, run.CoveredCaves, ct) is not null;
        var refused = run.ErrorCode is PipelineFailureSentences.ProjectStoreFull or PipelineFailureSentences.StoreFull;
        if (!recipientTold && !refused)
        {
            logger.LogInformation(
                "Pipeline run {RunId} failed; the account to tell is gone or may no longer see the cave's survey, so nobody is told", run.Id);
            return;
        }

        var placeholders = new Dictionary<string, string>
        {
            ["projectName"] = project.Name,
            ["caveName"] = cave?.Name ?? string.Empty,
            ["url"] = $"/caves/{project.CaveFeatureId}",
        };
        if (!refused && run.JoinTrial)
        {
            QueueJoinTrialNotice(run, project, recipient, placeholders);
            return;
        }

        if (!refused)
        {
            placeholders["stepName"] = stepName;
            PipelineAudience.Enqueue(
                db,
                recipient,
                NotificationCategory.JobCompleted,
                MessageTemplateCatalog.NotifyPipelineRunFailed,
                placeholders,
                project.CaveFeatureId);
            return;
        }

        // Refused for want of space: a limit only an administrator can raise, so the full
        // administrators hear of it as well as whoever asked. Each is told once, and the notice
        // points at the cave as a placed cave, so a reader who can no longer place it is not shown it.
        var told = new HashSet<Guid>();
        if (recipientTold)
        {
            told.Add(recipient);
            PipelineAudience.Enqueue(
                db,
                recipient,
                NotificationCategory.JobCompleted,
                MessageTemplateCatalog.NotifyPipelineRunStoreFull,
                placeholders,
                project.CaveFeatureId);
        }

        foreach (var administrator in await FullAdministrators.LiveMemberIdsAsync(db, ct))
        {
            if (told.Add(administrator))
            {
                PipelineAudience.Enqueue(
                    db,
                    administrator,
                    NotificationCategory.StorageAlert,
                    MessageTemplateCatalog.NotifyPipelineRunStoreFull,
                    placeholders,
                    project.CaveFeatureId);
            }
        }
    }

    /// <summary>
    /// Tells whoever tries joining a survey that the trial has ended well, when they may still be told
    /// about the repository and see every cave the trial covered. One that failed is told of by
    /// <see cref="QueueFailureNoticeAsync"/>, with the same words: they say that it ended, and the
    /// join's page how.
    /// </summary>
    private async Task QueueJoinTrialEndedAsync(PipelineRun run, CancellationToken ct)
    {
        var project = await db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == run.PipelineProjectId, ct);
        var cave = await db.Features.AsNoTracking().FirstOrDefaultAsync(f => f.Id == project.CaveFeatureId, ct);
        if (run.RequestedBy is { } recipient && cave is not null
            && await db.Users.AsNoTracking().AnyAsync(u => u.Id == recipient, ct)
            && await audience.MayBeToldAsync(recipient, project, cave, run.CoveredCaves, ct) is not null)
        {
            QueueJoinTrialNotice(run, project, recipient, new Dictionary<string, string> { ["projectName"] = project.Name, ["caveName"] = cave.Name ?? string.Empty });
        }
    }

    private void QueueJoinTrialNotice(PipelineRun run, PipelineProject project, Guid recipient, Dictionary<string, string> placeholders)
    {
        placeholders["url"] = $"/pipelines/joins/{run.JoinId}";
        PipelineAudience.Enqueue(
            db, recipient, NotificationCategory.JobCompleted, MessageTemplateCatalog.NotifyPipelineJoinTrialEnded, placeholders, project.CaveFeatureId);
    }

    /// <summary>The commit and its time as the fetch found them: what was built, whatever was asked for.</summary>
    private static void TakeFetchResult(PipelineRun run, PipelineStepRun fetch)
    {
        if (fetch.ResultData is null)
        {
            return;
        }

        using var data = JsonDocument.Parse(fetch.ResultData);
        if (data.RootElement.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (data.RootElement.TryGetProperty("commit", out var commit) && commit.ValueKind == JsonValueKind.String
            && commit.GetString() is { } sha && CommitPattern().IsMatch(sha))
        {
            run.CommitSha = sha;
        }

        if (data.RootElement.TryGetProperty("commitTime", out var time) && time.ValueKind == JsonValueKind.String
            && time.TryGetDateTimeOffset(out var at))
        {
            run.CommitTime = at;
        }
    }

    /// <summary>A step every dependency of which has succeeded: reused when an equal earlier result may stand in, else queued.</summary>
    private async Task StartStepAsync(
        PipelineRun run, RunPlan plan, PipelineStepRun step, Dictionary<string, PipelineStepRun> byId, CancellationToken ct)
    {
        var planStep = plan.Steps.Single(s => s.Id == step.StepId);
        var type = catalogue.Find(step.StepType);
        var hashes = await InputHashesAsync(planStep, type, byId, ct);
        step.InputHashes = JsonSerializer.Serialize(hashes, Json);

        // For a type whose result depends on its tool, a tool version not known now means no key and
        // no lookup: a key made without it would match a result of another version.
        string? key = null;
        if (type is { Reusable: true, Retired: false } && step.ParamsHash is not null)
        {
            var tool = type.ReuseIncludesToolVersion ? await ToolEntryAsync(run, planStep, step, type, ct) : null;
            if (!type.ReuseIncludesToolVersion || tool is not null)
            {
                key = StepReuse.Key(step.StepType, step.ParamsHash, hashes, tool);
            }
        }

        step.ReuseKey = key;
        var now = clock.GetUtcNow();
        if (key is not null && RunWalk.MayReuse(plan, run.RetryFromStep, step.StepId)
            && await FindSourceAsync(run.PipelineProjectId, key, step, type!, ct) is { } source)
        {
            MoveStep(step, PipelineStatus.Succeeded);
            step.Reused = true;
            step.ReusedFromStepRunId = source.Step.Id;
            step.StartedAt = now;
            step.FinishedAt = now;
            step.ToolVersion = source.Step.ToolVersion;
            step.ToolEnvironment = source.Step.ToolEnvironment;
            step.ResultData = WithoutEngineData(source.Step.ResultData);
            toTell.Add(() => telemetry.StepReused(run.TraceParent, step.StepType, now));
            foreach (var artefact in source.Artefacts)
            {
                db.PipelineArtefacts.Add(new PipelineArtefact
                {
                    PipelineRunId = run.Id,
                    PipelineStepRunId = step.Id,
                    Port = artefact.Port,
                    Kind = artefact.Kind,
                    Path = artefact.Path,
                    Sha256 = artefact.Sha256,
                    SizeBytes = artefact.SizeBytes,
                    TargetId = artefact.TargetId,
                    OutputId = artefact.OutputId,
                    CreatedAt = now,
                });
            }

            return;
        }

        step.EnqueuedAt = now;
        db.ProcessingJobs.Add(StepJob(step.Id));
    }

    /// <summary>The tool a step would be run with now, as its reuse key names it; null when that is not known.</summary>
    private Task<string?> ToolEntryAsync(PipelineRun run, RunPlanStep planStep, PipelineStepRun step, IStepType type, CancellationToken ct)
    {
        var placement = step.Placement ?? type.Placement;
        return router.ToolEntryAsync(
            StepRouter.FactsOf(type, run.Id, placement, planStep.Sandbox, step.TimeoutSeconds ?? (int)type.DefaultTimeout.TotalSeconds),
            placement,
            ct);
    }

    /// <summary>The job that runs one step.</summary>
    public static ProcessingJob StepJob(Guid stepRunId) => new()
    {
        Kind = ProcessingJobKinds.PipelineStep,
        Payload = JsonSerializer.Serialize(new PipelineStepPayload(stepRunId), Json),
    };

    private async Task<(PipelineStepRun Step, List<PipelineArtefact> Artefacts)?> FindSourceAsync(
        Guid projectId, string key, PipelineStepRun step, IStepType type, CancellationToken ct)
    {
        foreach (var candidateId in await PipelineRunsSql.FindReusableAsync(db, projectId, key, ct))
        {
            if (candidateId == step.Id)
            {
                continue;
            }

            var candidate = await db.PipelineStepRuns.AsNoTracking().SingleAsync(s => s.Id == candidateId, ct);
            var artefacts = await db.PipelineArtefacts.AsNoTracking().Where(a => a.PipelineStepRunId == candidateId).ToListAsync(ct);
            // Each file is made young here, so the collector cannot take it between this and the
            // commit of the rows that will name it; a file found already gone was taken between
            // the lookup and now, and the candidate is passed over.
            if (!artefacts.All(a => store.Touch(a.Sha256)))
            {
                continue;
            }

            if ((step.Placement ?? type.Placement) == StepPlacements.Api
                && apiSteps.FirstOrDefault(s => s.Type == step.StepType) is { } apiStep)
            {
                using var data = JsonDocument.Parse(candidate.ResultData ?? "{}");
                if (!await apiStep.StillHoldsAsync(data.RootElement.Clone(), ct))
                {
                    continue;
                }
            }

            return (candidate, artefacts);
        }

        return null;
    }

    /// <summary>
    /// Each input port's files as <c>path:sha256</c>, from the saved artefact rows of the steps the
    /// step takes from, and for a type whose key includes them the tool versions of those steps. A
    /// required port that resolves to nothing is a defect of the advance, never a key made over
    /// nothing.
    /// </summary>
    private async Task<Dictionary<string, IReadOnlyList<string>>> InputHashesAsync(
        RunPlanStep planStep, IStepType? type, Dictionary<string, PipelineStepRun> byId, CancellationToken ct)
    {
        var byPort = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var outOfKey = (type?.Inputs ?? []).Where(p => !p.InKey).Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var input in planStep.Inputs ?? [])
        {
            // A port out of the key is handed to the step and stated by another input.
            if (outOfKey.Contains(input.Name))
            {
                continue;
            }

            var from = byId[input.Step].Id;
            var entries = await db.PipelineArtefacts.AsNoTracking()
                .Where(a => a.PipelineStepRunId == from && a.Port == input.Output)
                .Select(a => new { a.Path, a.Sha256 })
                .ToListAsync(ct);
            if (entries.Count == 0)
            {
                continue;
            }

            if (!byPort.TryGetValue(input.Name, out var list))
            {
                byPort[input.Name] = list = [];
            }

            // A step given its inputs by reference may take one port from several steps whose files
            // share names, one per target: each file is named with the step that made it, so files
            // that moved from one target to another make another key.
            var byStep = type?.InputsByReference == true;
            list.AddRange(entries.Select(e => StepReuse.InputEntry(byStep ? $"{input.Step}/{e.Path}" : e.Path, e.Sha256)));
        }

        if (type?.ReuseIncludesInputToolVersions == true)
        {
            byPort[StepReuse.InputToolsMember] = [.. (planStep.Inputs ?? [])
                .Select(i => i.Step)
                .Distinct(StringComparer.Ordinal)
                .Select(step => StepReuse.InputToolEntry(step, byId[step].ToolVersion))];
        }

        foreach (var port in type?.Inputs.Where(p => !p.Optional && p.InKey) ?? [])
        {
            if (!byPort.ContainsKey(port.Name))
            {
                throw new InvalidOperationException(
                    $"The step '{planStep.Id}' became runnable with nothing on its required input '{port.Name}'.");
            }
        }

        return byPort.ToDictionary(p => p.Key, p => (IReadOnlyList<string>)[.. p.Value.Order(StringComparer.Ordinal)], StringComparer.Ordinal);
    }

    /// <summary>Every input file of a step, from the artefact rows of the steps it takes from.</summary>
    private async Task<IReadOnlyList<StepRequestInput>> InputsAsync(Guid runId, RunPlanStep planStep, CancellationToken ct)
    {
        if (planStep.Inputs is not { Count: > 0 } inputs)
        {
            return [];
        }

        var stepIds = await db.PipelineStepRuns.AsNoTracking()
            .Where(s => s.PipelineRunId == runId)
            .Select(s => new { s.Id, s.StepId })
            .ToDictionaryAsync(s => s.StepId, s => s.Id, StringComparer.Ordinal, ct);
        var found = new List<StepRequestInput>();
        foreach (var input in inputs)
        {
            var from = stepIds[input.Step];
            var rows = await db.PipelineArtefacts.AsNoTracking()
                .Where(a => a.PipelineStepRunId == from && a.Port == input.Output)
                .OrderBy(a => a.Path)
                .ToListAsync(ct);
            found.AddRange(rows.Select(a => new StepRequestInput(input.Name, a.Kind, a.Path, a.Sha256, a.SizeBytes)));
        }

        return found;
    }

    /// <summary>
    /// The reuse key kept on a step that ran: for a type whose key includes its tool, computed with
    /// the version the result reported, and none when it reported none; none either for a result
    /// that may not stand in for a later one (<see cref="StepReuse.Keeps"/>).
    /// </summary>

    /// <summary>
    /// A step's resource summary as it is stored: what the runner or the step said, or an empty one
    /// of the runner's, with three members always the trusted side's — the bytes stored, the exit code
    /// the launcher saw, and the time when the summary has none. A summary of the runner's own says
    /// what ended the step when the engine knows it: its time limit, or a stop delivered to it.
    /// </summary>
    internal static StepResourceSummary ResourcesAtClose(
        StepResourceSummary? said, LaunchObservation observation, double wallSeconds, long outputBytes)
    {
        var summary = said ?? (StepResourceSummary.Empty(StepResourceSummary.SourceRunner) with
        {
            KilledBy = observation.TimedOut ? StepResourceSummary.KilledByTimeout
                : observation.CancelRequested ? StepResourceSummary.KilledByCancel
                : null,
        });
        return summary with
        {
            OutputBytes = outputBytes,
            WallMs = summary.WallMs ?? (long)Math.Round(Math.Max(wallSeconds, 0) * 1000),
            ExitCode = observation.ExitCode,
        };
    }

    private string? StoredReuseKey(PipelineStepRun step, StepResult? result)
    {
        var type = catalogue.Find(step.StepType);
        if (type is not { Reusable: true } || step.ParamsHash is null || step.InputHashes is null || !StepReuse.Keeps(result?.Data))
        {
            return null;
        }

        var tool = type.ReuseIncludesToolVersion ? StepReuse.ToolEntry(result?.Tool?.Version, result?.Tool?.Environment) : null;
        if (type.ReuseIncludesToolVersion && tool is null)
        {
            return null;
        }

        var hashes = JsonSerializer.Deserialize<Dictionary<string, List<string>>>(step.InputHashes, Json) ?? [];
        return StepReuse.Key(
            step.StepType,
            step.ParamsHash,
            hashes.ToDictionary(p => p.Key, p => (IReadOnlyList<string>)p.Value, StringComparer.Ordinal),
            tool);
    }

    /// <summary>
    /// A reused step's data without what the engine found of the step it was copied from: that
    /// comparison was of the earlier step, not of this one.
    /// </summary>
    private static string? WithoutEngineData(string? data)
    {
        if (data is null || JsonNode.Parse(data) is not JsonObject members || !members.ContainsKey(PipelineRunNotes.EngineMember))
        {
            return data;
        }

        members.Remove(PipelineRunNotes.EngineMember);
        return members.ToJsonString();
    }

    private async Task EndAsync(PipelineRun run, PipelineStatus status, List<PipelineStepRun> steps, CancellationToken ct)
    {
        MoveRun(run, status);
        run.FinishedAt = clock.GetUtcNow();
        // The release the build recorded, or found standing: the record step's result, whether it
        // ran or was taken from an earlier build — a reused step's result is copied onto it.
        if (status == PipelineStatus.Succeeded && run.ReleaseId is null
            && steps.FirstOrDefault(s => s.StepId == ReleaseStepId)?.ResultData is { } data)
        {
            using var document = JsonDocument.Parse(data);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("releaseId", out var release)
                && release.ValueKind == JsonValueKind.String
                && release.TryGetGuid(out var releaseId))
            {
                run.ReleaseId = releaseId;
            }
        }

        string? code = null;
        if (status == PipelineStatus.Failed)
        {
            var failed = steps.Where(s => s.Status == PipelineStatus.Failed).MinBy(s => s.Position);
            code = failed?.ErrorCode ?? PipelineFailureSentences.StepFailed;
            run.ErrorCode = code;
            run.ErrorMessage = PipelineFailureSentences.For(code);
            await QueueFailureNoticeAsync(run, failed?.StepId ?? FetchStepId, ct);
        }
        else if (status == PipelineStatus.Succeeded && run.JoinTrial)
        {
            await QueueJoinTrialEndedAsync(run, ct);
        }

        // A build planned before builds recorded releases may have started a survey version in its
        // import step, which is no longer run and fails as a retired type. Nothing else will end that
        // version, and its own "run again" would refuse for good as already running, so a run that
        // ends without succeeding ends its version too, in the same transaction, unless it ended.
        if (status != PipelineStatus.Succeeded && run.SurveyUploadId is { } version)
        {
            var reason = code ?? PipelineFailureSentences.RunCancelled;
            await SurveyUploadWrites.GiveUpAsync(db, version, reason, PipelineFailureSentences.For(reason), ct);
        }

        // A build that ended with a release hands it on in the same transaction: whatever follows a
        // release — publishing it, telling people — is a job of its own, so the build has ended by then
        // and nothing that follow-up does can hold it open or fail it.
        ReleaseFollowUps.Queue(db, run);
        await TellEndAsync(run, ct);
        await db.SaveChangesAsync(ct);
        toTell.Add(() => telemetry.RunEnded(run));
    }

    private void MoveStep(PipelineStepRun step, PipelineStatus to)
    {
        PipelineStates.EnsureStepMove(step.Status, to);
        step.Status = to;
        if (PipelineStates.IsTerminal(to))
        {
            step.FinishedAt ??= clock.GetUtcNow();
        }
    }

    private static void MoveRun(PipelineRun run, PipelineStatus to)
    {
        PipelineStates.EnsureRunMove(run.Status, to);
        run.Status = to;
    }

    [GeneratedRegex("^([0-9a-f]{40}|[0-9a-f]{64})\\z", RegexOptions.CultureInvariant)]
    private static partial Regex CommitPattern();
}

/// <summary>The payload of a <c>pipeline-step</c> job.</summary>
public sealed record PipelineStepPayload(Guid StepRunId);
