// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Scans;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Persistence.Configurations;

namespace SilexGis.Infrastructure.Scans;

/// <summary>One run of a scan's processing, as the process carrying it out holds it.</summary>
/// <param name="UploadId">The scan.</param>
/// <param name="JobId">The run's job in the queue: the same after a restart, another for every run asked for.</param>
/// <param name="Claim">The job's attempt count when this process took it. The queue raises it when it hands the job to somebody else.</param>
public sealed record ScanRun(Guid UploadId, long JobId, int Claim)
{
    public static ScanRun Of(Guid uploadId, ProcessingJob job) => new(uploadId, job.Id, job.Attempts);
}

/// <summary>
/// The run's job is no longer this process's: its lease ran out while it was still alive, and the
/// queue may have handed the job to another. What happens to the scan is the other's to say, so
/// nothing is stored, removed or recorded on the way out.
/// </summary>
public sealed class ScanRunTakenOverException(ScanRun run)
    : Exception($"Job {run.JobId} is no longer on attempt {run.Claim}, which this process was running.");

/// <summary>
/// Somebody asked for the run to stop. It is no failure of anything and is caught where the run is
/// ended as stopped; it is never one of the failures a wait lets pass.
/// </summary>
public sealed class ScanRunStoppedException(ScanRun run)
    : Exception($"The run of survey upload {run.UploadId} was asked to stop.");

/// <summary>Whether a run's next step could be handed to its worker.</summary>
public enum ScanStepTurn
{
    /// <summary>The step's row is there and the worker is the run's until it is closed.</summary>
    Opened,

    /// <summary>The worker has another scan's step.</summary>
    WorkerTaken,

    /// <summary>The step fits, but not beside what another scan's step is about to write.</summary>
    RoomTaken,
}

/// <summary>
/// Every write of <see cref="ScanStepRun"/>, and with each the rule that only the process holding
/// the run's job makes it.
/// </summary>
/// <remarks>
/// <para>
/// A run can be carried out by two processes one after the other — the application is updated while
/// a worker tiles — and for a moment by two at once: a process whose lease ran out while the
/// database was out of reach is still alive when another takes the job up. Both then look at the
/// same job directory. So whatever ends a step, stores what it made or removes its directory first
/// makes sure that the job is still on the attempt this process claimed, and where rows are
/// written does so holding the job's row, which the queue needs to hand it on.
/// </para>
/// <para>
/// Rows are written by direct statements and never tracked: a failure is recorded on a context that
/// may still hold products added and not saved, and those must not ride along.
/// </para>
/// </remarks>
public sealed class ScanStepRuns(
    SilexGisDbContext db, ScanWorkerHandoff handoff, TimeProvider clock, ILogger<ScanStepRuns> logger)
{
    /// <summary>
    /// Tries a step is given in one run when the worker is stopped in it: the first and one more. A
    /// step that takes its worker down for lack of memory would otherwise do so for as many hours
    /// as it was allowed.
    /// </summary>
    public const int MaxAttempts = 2;

    /// <summary>
    /// Readies the hand-off directories for a run: a step another run of this scan left open is
    /// closed as lost, and every job directory of the scan but the one this run left open itself is
    /// called off and removed — an earlier run's, or one an application without these rows left.
    /// </summary>
    public async Task BeginRunAsync(ScanRun run, CancellationToken ct)
    {
        await RequireOursAsync(run, ct);
        var open = await db.ScanStepRuns.AsNoTracking()
            .Where(r => r.SurveyUploadId == run.UploadId && r.Status == ScanStepRunStatus.Running)
            .ToListAsync(ct);
        var kept = open.FirstOrDefault(r => r.JobId == run.JobId)?.Directory;
        foreach (var directory in handoff.JobDirectoriesOf(run.UploadId))
        {
            if (!string.Equals(Path.GetFileName(directory), kept, StringComparison.Ordinal))
            {
                await handoff.DiscardAsync(directory, ct);
            }
        }

        if (open.Any(r => r.JobId != run.JobId))
        {
            var now = clock.GetUtcNow();
            await db.ScanStepRuns
                .Where(r => r.SurveyUploadId == run.UploadId && r.JobId != run.JobId && r.Status == ScanStepRunStatus.Running)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.Status, ScanStepRunStatus.Lost)
                    .SetProperty(r => r.FinishedAt, now), ct);
        }
    }

    /// <summary>
    /// The step's job this same run left with the worker, when it is still the job the step needs:
    /// the same parameters, the same inputs in the same order, and its request in place. Null when
    /// there is none, and the step is then done afresh.
    /// </summary>
    public async Task<ScanStepRun?> LeftOpenAsync(ScanRun run, ScanRecipeStep step, Guid[] inputIds, CancellationToken ct)
    {
        var open = await db.ScanStepRuns.AsNoTracking().FirstOrDefaultAsync(
            r => r.SurveyUploadId == run.UploadId && r.JobId == run.JobId && r.Status == ScanStepRunStatus.Running && r.StepId == step.StepId, ct);
        return open is { Directory: { } directory }
            && open.ParamsHash == step.ParamsHash
            && open.InputArtifactIds.SequenceEqual(inputIds)
            && handoff.WasIssued(handoff.JobDirectory(step.StepId, directory))
                ? open
                : null;
    }

    /// <summary>
    /// Whether this same run has done the step already with these parameters and inputs, before the
    /// application was restarted. Such a step is not done twice even when the run was asked to do it
    /// again.
    /// </summary>
    public async Task<bool> DoneAsync(ScanRun run, ScanRecipeStep step, Guid[] inputIds, CancellationToken ct)
    {
        var done = await db.ScanStepRuns.AsNoTracking()
            .Where(r => r.SurveyUploadId == run.UploadId && r.JobId == run.JobId && r.StepId == step.StepId
                && r.ParamsHash == step.ParamsHash && r.Status == ScanStepRunStatus.Succeeded)
            .Select(r => r.InputArtifactIds)
            .ToListAsync(ct);
        return done.Any(ids => ids.SequenceEqual(inputIds));
    }

    /// <summary>
    /// Which try at the step the next one is: one more than the times the worker was stopped in it
    /// during this run. Read from the rows, so a restart between two tries does not grant another.
    /// </summary>
    public async Task<int> NextAttemptAsync(ScanRun run, string stepId, CancellationToken ct) =>
        1 + await db.ScanStepRuns.CountAsync(
            r => r.SurveyUploadId == run.UploadId && r.JobId == run.JobId && r.StepId == stepId
                && r.Status == ScanStepRunStatus.Failed && r.ErrorCode == SurveyPipelineFailures.WorkerInterrupted, ct);

    /// <summary>Records that the step's earlier products were kept, once per run however often the run is taken up.</summary>
    public async Task KeptAsync(ScanRun run, ScanRecipeStep step, Guid[] inputIds, CancellationToken ct)
    {
        if (await db.ScanStepRuns.AnyAsync(
                r => r.SurveyUploadId == run.UploadId && r.JobId == run.JobId && r.StepId == step.StepId
                    && (r.Status == ScanStepRunStatus.Kept || r.Status == ScanStepRunStatus.Succeeded), ct))
        {
            return;
        }

        var row = Row(run, step, inputIds, attempt: 1);
        row.Status = ScanStepRunStatus.Kept;
        row.FinishedAt = row.IssuedAt;
        await AddAsync(run, row, ct);
    }

    /// <summary>Opens a step the application does itself: no directory, no time limit.</summary>
    public async Task<ScanStepRun> OpenOwnAsync(ScanRun run, ScanRecipeStep step, Guid[] inputIds, CancellationToken ct)
    {
        var row = Row(run, step, inputIds, attempt: 1);
        await AddAsync(run, row, ct);
        return row;
    }

    /// <summary>
    /// The row of a step a worker is to do, not written yet: <see cref="TryOpenAsync"/> writes it when
    /// its turn has come. Its job directory is named for the row, so a worker slow to let go of a job
    /// that was called off cannot write its answer into the directory of the next one.
    /// </summary>
    public ScanStepRun Plan(ScanRun run, ScanRecipeStep step, Guid[] inputIds, int attempt, ScanStepNeed need)
    {
        var row = Row(run, step, inputIds, attempt);
        // The end of the id and not its beginning: an id starts with the time it was made, and two
        // tries made within a minute of each other start alike.
        row.Directory = $"{run.UploadId:N}-{step.StepId.Replace('.', '-')}-{row.Id.ToString("N")[^8..]}";
        row.Worker = handoff.WorkerFor(step.StepId);
        row.EstimatedStoreBytes = need.OutputBytes;
        row.EstimatedWorkerBytes = need.WorkerBytes;
        return row;
    }

    /// <summary>
    /// Opens a planned step when no other scan's step has its worker and it fits beside what theirs
    /// are about to write. Otherwise nothing is written and the run asks again later: a run that
    /// waits holds no worker and no room, so the one it waits for never waits for it.
    /// </summary>
    /// <param name="run">The run.</param>
    /// <param name="planned">The step's row, the same one however often it is tried.</param>
    /// <param name="fits">
    /// Whether the step fits beside the steps given, of other scans. It throws when it does not fit
    /// even without them: there is then nothing to wait for.
    /// </param>
    /// <param name="ct">The host's stopping.</param>
    public async Task<ScanStepTurn> TryOpenAsync(
        ScanRun run, ScanStepRun planned, Func<IReadOnlyList<ScanStepRun>, CancellationToken, Task<bool>> fits, CancellationToken ct)
    {
        var turn = ScanStepTurn.Opened;
        List<ScanStepRun> others = [];
        try
        {
            await HeldAsync(
                run,
                async token =>
                {
                    await ScanRunsSql.HoldTurnAsync(db, token);
                    var open = await db.ScanStepRuns.AsNoTracking()
                        .Where(r => r.Status == ScanStepRunStatus.Running && r.Directory != null)
                        .ToListAsync(token);
                    if (open.Any(r => r.Id == planned.Id))
                    {
                        // Written by an earlier try whose answer the database never got to give.
                        return;
                    }

                    others = open.FindAll(r => r.SurveyUploadId != run.UploadId);
                    turn = others.Exists(r => r.Worker is null || r.Worker == planned.Worker) ? ScanStepTurn.WorkerTaken
                        : await fits(others, token) ? ScanStepTurn.Opened
                        : ScanStepTurn.RoomTaken;
                    if (turn == ScanStepTurn.Opened)
                    {
                        planned.IssuedAt = clock.GetUtcNow();
                        db.ScanStepRuns.Add(planned);
                        await db.SaveChangesAsync(token);
                    }
                },
                ct);
        }
        finally
        {
            db.Entry(planned).State = EntityState.Detached;
        }

        // A step left open by a run that is over is nobody's to close but the sweep's, and while
        // every worker of the queue is on a run that waits, none of them sweeps.
        if (turn != ScanStepTurn.Opened && (await InHandAsync(others, ct)).Count < others.Select(r => r.JobId).Distinct().Count())
        {
            await SweepAsync(ct);
        }

        return turn;
    }

    /// <summary>Makes the job directory of a step that was opened.</summary>
    public Task<string> BeginAsync(ScanStepRun row, CancellationToken ct) => handoff.BeginAsync(row.StepId, row.Directory!, ct);

    /// <summary>
    /// Starts the step's time limit, just before its request is left for the worker: copying a
    /// recording of many gigabytes in is not the worker's time.
    /// </summary>
    public async Task<DateTimeOffset> IssuingAsync(ScanRun run, ScanStepRun row, TimeSpan limit, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var deadline = now + limit;
        await HeldAsync(
            run,
            token => db.ScanStepRuns.Where(r => r.Id == row.Id && r.Status == ScanStepRunStatus.Running)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.IssuedAt, now)
                    .SetProperty(r => r.DeadlineAt, deadline), token),
            ct);
        row.IssuedAt = now;
        row.DeadlineAt = deadline;
        return deadline;
    }

    /// <summary>
    /// Closes a step as done together with everything the context holds unsaved — what the step
    /// found, on the scan — so there is no moment at which the step counts as done and what it
    /// found is not there. Until this, a restart does the storing again.
    /// </summary>
    /// <param name="first">Writes to make in the same transaction before the row is closed.</param>
    public Task SucceedAsync(
        ScanRun run, ScanStepRun row, ScanJobResult? result, CancellationToken ct, Func<CancellationToken, Task>? first = null) =>
        HeldAsync(
            run,
            async token =>
            {
                await (first?.Invoke(token) ?? Task.CompletedTask);
                await CloseAsync(row, ScanStepRunStatus.Succeeded, null, result, token);
                await db.SaveChangesAsync(token);
            },
            ct);

    /// <summary>Closes a step that failed, under its code, and removes its job directory.</summary>
    public async Task FailAsync(ScanRun run, ScanStepRun row, string code, ScanJobResult? result, CancellationToken ct)
    {
        await HeldAsync(run, token => CloseAsync(row, ScanStepRunStatus.Failed, code, result, token), ct);
        Forget(row);
    }

    /// <summary>
    /// Ends whatever step the run still has open, calling its job off: the run has ended, or the
    /// step it left behind is not the one it needs now.
    /// </summary>
    /// <param name="run">The run.</param>
    /// <param name="ending">How the step ended: lost, stopped, or failed.</param>
    /// <param name="failure">The code the run failed with, when it did.</param>
    /// <param name="ct">The host's stopping.</param>
    public async Task DropOpenAsync(ScanRun run, ScanStepRunStatus ending, string? failure, CancellationToken ct)
    {
        var open = await db.ScanStepRuns.AsNoTracking()
            .Where(r => r.SurveyUploadId == run.UploadId && r.JobId == run.JobId && r.Status == ScanStepRunStatus.Running)
            .ToListAsync(ct);
        foreach (var row in open)
        {
            // Asked before the directory is touched: another process may be waiting on it by now.
            await RequireOursAsync(run, ct);
            if (row.Directory is { } directory)
            {
                await handoff.DiscardAsync(handoff.JobDirectory(row.StepId, directory), ct);
            }

            await HeldAsync(run, token => CloseAsync(row, ending, failure, null, token), ct);
        }
    }

    /// <summary>
    /// Closes the step a run given up by the queue left open. Its directory stays: this is written
    /// in the queue's own sweep, which has no time to wait for a worker, and the scan's next run
    /// removes it.
    /// </summary>
    public static Task LoseAsync(SilexGisDbContext db, Guid uploadId, long jobId, DateTimeOffset now, CancellationToken ct) =>
        db.ScanStepRuns
            .Where(r => r.SurveyUploadId == uploadId && r.JobId == jobId && r.Status == ScanStepRunStatus.Running)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Status, ScanStepRunStatus.Lost)
                .SetProperty(r => r.FinishedAt, now), ct);

    /// <summary>
    /// Clears up what runs that are over left behind: a step still open whose job is neither queued
    /// nor running is called off and closed as lost, and a job directory nothing wants any more is
    /// called off and removed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A run normally does this itself, and the scan's next run does it for one that was lost. This
    /// is for the scan nobody runs again, whose recording of many gigabytes would lie in the hand-off
    /// directory for good, and which may have been deleted since.
    /// </para>
    /// <para>
    /// What is there is listed before the rows are read, and the rows before the jobs. A step's row
    /// is written before its directory is made and its job is claimed before either, so whatever is
    /// started while this looks is either not on the list or has its row, and its job, by the time
    /// they are read. A directory is spared when an open step names it; and, whatever the rows say,
    /// while a run of its scan is under way — an application from before these rows were kept makes
    /// directories that no row names, and may still be storing what is in one.
    /// </para>
    /// </remarks>
    public async Task SweepAsync(CancellationToken ct)
    {
        var directories = handoff.AllJobDirectories();
        var open = await db.ScanStepRuns.AsNoTracking()
            .Where(r => r.Status == ScanStepRunStatus.Running)
            .ToListAsync(ct);
        if (directories.Count == 0 && open.Count == 0)
        {
            return;
        }

        var inHand = await InHandAsync(open, ct);
        var closed = 0;
        foreach (var row in open.Where(r => !inHand.Contains(r.JobId)))
        {
            if (row.Directory is { } directory)
            {
                await handoff.DiscardAsync(handoff.JobDirectory(row.StepId, directory), ct);
            }

            var now = clock.GetUtcNow();
            closed += await db.ScanStepRuns
                .Where(r => r.Id == row.Id && r.Status == ScanStepRunStatus.Running)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.Status, ScanStepRunStatus.Lost)
                    .SetProperty(r => r.FinishedAt, now), ct);
        }

        var wanted = open.Where(r => inHand.Contains(r.JobId) && r.Directory is not null)
            .Select(r => r.Directory!)
            .ToHashSet(StringComparer.Ordinal);
        var removed = 0;
        foreach (var (uploadId, directory) in directories)
        {
            // Whether a run is under way is asked for each: calling a job off can take a while, and
            // an answer from before the last one was called off would be an old one.
            if (wanted.Contains(Path.GetFileName(directory)) || !Directory.Exists(directory)
                || (await UnderWayAsync(ct)).Contains(uploadId))
            {
                continue;
            }

            await handoff.DiscardAsync(directory, ct);
            removed += Directory.Exists(directory) ? 0 : 1;
        }

        if (closed + removed > 0)
        {
            logger.LogInformation(
                "Cleared up after scan runs that are over: {Closed} step(s) closed, {Removed} job director(ies) removed", closed, removed);
        }
    }

    /// <summary>Which of the steps' jobs the queue still has in hand: waiting in it, or running.</summary>
    private Task<List<long>> InHandAsync(IEnumerable<ScanStepRun> rows, CancellationToken ct)
    {
        var jobIds = rows.Select(r => r.JobId).Distinct().ToList();
        return db.ProcessingJobs.AsNoTracking()
            .Where(j => jobIds.Contains(j.Id)
                && (j.Status == ProcessingJobStatus.Queued || j.Status == ProcessingJobStatus.Running))
            .Select(j => j.Id)
            .ToListAsync(ct);
    }

    /// <summary>The scans a run of which is being carried out by some process now.</summary>
    private async Task<HashSet<Guid>> UnderWayAsync(CancellationToken ct)
    {
        var running = await db.ProcessingJobs.AsNoTracking()
            .Where(j => (j.Kind == ProcessingJobKinds.PointCloudPipeline || j.Kind == ProcessingJobKinds.SurveyUploadPipeline)
                && j.Status == ProcessingJobStatus.Running)
            .ToListAsync(ct);
        return [.. running
            .Select(AbandonedJob.PayloadOf<SurveyUploadPipelinePayload>)
            .OfType<SurveyUploadPipelinePayload>()
            .Select(p => p.SurveyUploadId)];
    }

    /// <summary>Removes a closed step's job directory.</summary>
    public void Forget(ScanStepRun row)
    {
        if (row.Directory is { } directory)
        {
            handoff.Forget(handoff.JobDirectory(row.StepId, directory));
        }
    }

    /// <summary>
    /// Makes writes in one transaction that holds the run's job row, refusing when the job is no
    /// longer this process's. The queue hands a job on by writing that row, so a run is not handed
    /// on in the middle of this, and nothing here lands after it was.
    /// </summary>
    public async Task HeldAsync(ScanRun run, Func<CancellationToken, Task> writes, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await JobsSql.HoldIfStillOursAsync(db, run.JobId, run.Claim, ct))
        {
            throw new ScanRunTakenOverException(run);
        }

        await writes(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>Whether the run's job is still on the attempt this process claimed.</summary>
    public Task<bool> StillOursAsync(ScanRun run, CancellationToken ct) =>
        db.ProcessingJobs.AsNoTracking().AnyAsync(
            j => j.Id == run.JobId && j.Attempts == run.Claim && j.Status == ProcessingJobStatus.Running, ct);

    /// <summary>Throws when the run's job is no longer this process's.</summary>
    public async Task RequireOursAsync(ScanRun run, CancellationToken ct)
    {
        if (!await StillOursAsync(run, ct))
        {
            throw new ScanRunTakenOverException(run);
        }
    }

    /// <summary>
    /// Throws when the run is not to go on: its job is another's, or somebody asked for it to stop.
    /// Whose job it is comes first, because a run taken over is the other's to stop.
    /// </summary>
    public async Task RequireGoingOnAsync(ScanRun run, CancellationToken ct)
    {
        await RequireOursAsync(run, ct);
        if (await db.SurveyUploads.AsNoTracking().AnyAsync(u => u.Id == run.UploadId && u.StopRequestedAt != null, ct))
        {
            throw new ScanRunStoppedException(run);
        }
    }

    private ScanStepRun Row(ScanRun run, ScanRecipeStep step, Guid[] inputIds, int attempt) => new()
    {
        SurveyUploadId = run.UploadId,
        JobId = run.JobId,
        StepId = step.StepId,
        Attempt = attempt,
        ParamsHash = step.ParamsHash,
        InputArtifactIds = inputIds,
        IssuedAt = clock.GetUtcNow(),
    };

    private async Task AddAsync(ScanRun run, ScanStepRun row, CancellationToken ct)
    {
        db.ScanStepRuns.Add(row);
        try
        {
            await HeldAsync(run, token => db.SaveChangesAsync(token), ct);
        }
        finally
        {
            db.Entry(row).State = EntityState.Detached;
        }
    }

    private async Task CloseAsync(ScanStepRun row, ScanStepRunStatus status, string? code, ScanJobResult? result, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var tool = Cut(result?.Tool);
        var version = Cut(result?.ToolVersion);
        // A job its worker was stopped in is answered by the worker started after it, which did none
        // of the work and measured only its own look at the directory.
        var measured = result is { Status: ScanJobStatus.Interrupted } ? null : result?.Seconds;
        var seconds = Believable(measured, now - row.IssuedAt);
        var error = code is { Length: > ScanStepRunConfiguration.ErrorCodeLength } ? code[..ScanStepRunConfiguration.ErrorCodeLength] : code;
        var closed = await db.ScanStepRuns
            .Where(r => r.Id == row.Id && r.Status == ScanStepRunStatus.Running)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Status, status)
                .SetProperty(r => r.FinishedAt, now)
                .SetProperty(r => r.Tool, tool)
                .SetProperty(r => r.ToolVersion, version)
                .SetProperty(r => r.Seconds, seconds)
                .SetProperty(r => r.ErrorCode, error), ct);
        if (closed == 0)
        {
            logger.LogWarning("Step {StepId} of survey upload {UploadId} was already closed", row.StepId, row.SurveyUploadId);
        }
    }

    private static string? Cut(string? text) =>
        string.IsNullOrEmpty(text) ? null
        : text.Length <= ScanStepRunConfiguration.ToolLength ? text
        : text[..ScanStepRunConfiguration.ToolLength];

    // What the worker says it took is shown to people, so it is kept only when it can be so. The
    // two clocks are the same machine's; the time since the request is the most it can have been.
    private static double? Believable(double? seconds, TimeSpan since) =>
        seconds is { } s && double.IsFinite(s) && s >= 0 && s <= since.TotalSeconds ? s : null;
}
