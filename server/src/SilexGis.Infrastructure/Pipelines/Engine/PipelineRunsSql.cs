// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Engine;

/// <summary>A step whose job ended, or never existed, while the step was left open.</summary>
public sealed record OrphanedStep(Guid StepRunId, Guid RunId);

/// <summary>
/// Raw SQL for pipeline runs and their steps (raw SQL lives only in *Sql.cs files): the run lock
/// every write of a run or its steps is made under, the reuse lookup, progress, the orphan search
/// and retention.
/// </summary>
public static class PipelineRunsSql
{
    /// <summary>
    /// Locks a run's row for the rest of the caller's transaction, and says whether the run exists.
    /// Every write of a run and of its steps is made behind this, after the rows are read again: two
    /// steps of one run ending together are put one after the other here.
    /// </summary>
    /// <remarks>Must be called inside a transaction; outside one the lock ends with the statement.</remarks>
    public static async Task<bool> LockAsync(SilexGisDbContext db, Guid runId, CancellationToken ct)
    {
        await using var command = await CommandAsync(db, ct, needsTransaction: true);
        command.CommandText = "SELECT 1 FROM pipeline_runs WHERE id = @id FOR UPDATE";
        command.Parameters.Add(new NpgsqlParameter("id", runId));
        return await command.ExecuteScalarAsync(ct) is not null;
    }

    /// <summary>
    /// Locks a step's row for the rest of the caller's transaction. Taken after the run's lock by the
    /// open of an attempt, so the log's length it reads is not moved on under it by a late append.
    /// </summary>
    public static async Task LockStepAsync(SilexGisDbContext db, Guid stepRunId, CancellationToken ct)
    {
        await using var command = await CommandAsync(db, ct, needsTransaction: true);
        command.CommandText = "SELECT 1 FROM pipeline_step_runs WHERE id = @id FOR UPDATE";
        command.Parameters.Add(new NpgsqlParameter("id", stepRunId));
        await command.ExecuteScalarAsync(ct);
    }

    /// <summary>
    /// The succeeded steps of the project's runs with <paramref name="reuseKey"/>, newest first: the
    /// candidates to stand in for a step about to run. Each is held with a share lock for the
    /// rest of the caller's transaction, so retention cannot delete its run before the link the
    /// reuse is about to write commits, nor can its key be taken away while a copy of it is being
    /// written: whoever stops the reuse of a withdrawn worker's results waits for that copy, and
    /// finds it. A candidate retention is deleting at that moment is skipped, not waited for: the
    /// engine holds its run's lock while it looks, and retention's cascade can want that run's row,
    /// so waiting could deadlock the two.
    /// </summary>
    public static async Task<IReadOnlyList<Guid>> FindReusableAsync(
        SilexGisDbContext db, Guid projectId, string reuseKey, CancellationToken ct)
    {
        await using var command = await CommandAsync(db, ct, needsTransaction: true);
        command.CommandText = """
            SELECT s.id FROM pipeline_step_runs s
            JOIN pipeline_runs r ON r.id = s.pipeline_run_id
            WHERE r.pipeline_project_id = @project AND s.status = 2 AND s.reuse_key = @key
            ORDER BY s.finished_at DESC NULLS LAST, s.id DESC
            LIMIT 20
            FOR SHARE OF s SKIP LOCKED
            """;
        command.Parameters.Add(new NpgsqlParameter("project", projectId));
        command.Parameters.Add(new NpgsqlParameter("key", reuseKey));
        var found = new List<Guid>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            found.Add(reader.GetGuid(0));
        }

        return found;
    }

    /// <summary>
    /// Records how far a running step says it has got — only while the step and its job
    /// <paramref name="jobId"/> are still running on <paramref name="attempt"/>, so a late runner's
    /// progress is dropped, also in the moment between the next attempt's claim and its open.
    /// </summary>
    public static async Task ReportProgressAsync(
        SilexGisDbContext db, Guid stepRunId, long jobId, int attempt, double? fraction, string? message, string? code, CancellationToken ct)
    {
        await using var command = await CommandAsync(db, ct);
        command.CommandText = """
            UPDATE pipeline_step_runs
            SET progress_fraction = @fraction, progress_message = @message, progress_code = @code, progress_at = now()
            WHERE id = @id AND attempt = @attempt AND status = 1
              AND EXISTS (SELECT 1 FROM processing_jobs WHERE id = @job AND status = 1 AND attempts = @attempt)
            """;
        command.Parameters.Add(new NpgsqlParameter("id", stepRunId));
        command.Parameters.Add(new NpgsqlParameter("job", jobId));
        command.Parameters.Add(new NpgsqlParameter("attempt", attempt));
        command.Parameters.Add(new NpgsqlParameter("fraction", NpgsqlDbType.Real) { Value = fraction is { } f ? (float)f : DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("message", NpgsqlDbType.Varchar) { Value = (object?)message ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("code", NpgsqlDbType.Varchar) { Value = (object?)code ?? DBNull.Value });
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// The steps of runs that have not ended which are running, or queued with a job, while their
    /// job does not exist or ended more than <paramref name="ended"/> ago: steps nothing will ever
    /// close, because the handler that held them threw on its last attempt.
    /// </summary>
    /// <remarks>
    /// A step's job is found by its payload (a jsonb column), the only place the queue names the step.
    /// Nothing indexes that, and finished jobs are never pruned, so each open step costs a look over
    /// the lane's jobs on every sweep; a job column on the step row would make it a join.
    /// </remarks>
    public static async Task<IReadOnlyList<OrphanedStep>> FindOrphanedStepsAsync(
        SilexGisDbContext db, TimeSpan ended, CancellationToken ct)
    {
        await using var command = await CommandAsync(db, ct);
        command.CommandText = """
            SELECT s.id, s.pipeline_run_id FROM pipeline_step_runs s
            JOIN pipeline_runs r ON r.id = s.pipeline_run_id
            WHERE r.status IN (0, 1)
              AND (s.status = 1 OR (s.status = 0 AND s.enqueued_at IS NOT NULL))
              AND NOT EXISTS (
                  SELECT 1 FROM processing_jobs j
                  WHERE j.kind = @kind AND j.payload->>'stepRunId' = s.id::text
                    AND (j.status IN (0, 1) OR j.completed_at IS NULL OR j.completed_at > now() - @ended))
            ORDER BY s.pipeline_run_id, s.position
            """;
        command.Parameters.Add(new NpgsqlParameter("kind", ProcessingJobKinds.PipelineStep));
        command.Parameters.Add(new NpgsqlParameter("ended", NpgsqlDbType.Interval) { Value = ended });
        var found = new List<OrphanedStep>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            found.Add(new OrphanedStep(reader.GetGuid(0), reader.GetGuid(1)));
        }

        return found;
    }

    /// <summary>
    /// Deletes each project's ended runs beyond the newest <paramref name="keep"/>, with their steps,
    /// attempts, logs and artefact rows (by cascade); answers how many runs went. Trials are counted
    /// among themselves, <see cref="TrialsKept"/> of them at most: somebody who tries scales or a join
    /// over and over pushes out their own trials, and never a build of the repository. A kept run, and a run
    /// of a held release (<see cref="Releases.PipelineReleasesSql.Held"/>), is never deleted, and
    /// counts among the newest like any other. A run a newer run retried loses only that
    /// link, and a step another run reused loses only its link.
    /// </summary>
    /// <remarks>
    /// The deleted row itself is held to "ended and not kept", not only the ranking that chose it:
    /// under read committed, a row another transaction keeps after this statement's snapshot is
    /// checked again when its lock is taken, against the outer condition alone. So a build kept
    /// while the statement waits for its row is spared by the statement, whatever lock its caller holds.
    /// </remarks>
    public static async Task<int> DeleteRunsBeyondAsync(SilexGisDbContext db, int keep, CancellationToken ct, int maxShareDays = 0)
    {
        await using var command = await CommandAsync(db, ct);
        command.CommandText = $"""
            DELETE FROM pipeline_runs
            WHERE status IN (2, 3, 5) AND kept_at IS NULL
              AND NOT {Releases.PipelineReleasesSql.Held("pipeline_runs.release_id", maxShareDays)}
              AND id IN (
                SELECT id FROM (
                    SELECT id, kept_at, {Trial} AS trial, row_number() OVER (
                        PARTITION BY pipeline_project_id, {Trial} ORDER BY created_at DESC, id DESC) AS n
                    FROM pipeline_runs
                    WHERE status IN (2, 3, 5)) ranked
                WHERE n > (CASE WHEN trial THEN least(@keep, {TrialsKept}) ELSE @keep END) AND kept_at IS NULL)
            """;
        command.Parameters.Add(new NpgsqlParameter("keep", Math.Max(0, keep)));
        return await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>The most ended trials a project keeps by count, whatever it keeps of its ordinary builds.</summary>
    internal const int TrialsKept = 10;

    /// <summary>Whether a run is a trial of a scale or of a join, over the columns of <c>pipeline_runs</c>.</summary>
    internal const string Trial = "(trial_scale IS NOT NULL OR join_trial)";

    internal static async Task<DbCommand> CommandAsync(SilexGisDbContext db, CancellationToken ct, bool needsTransaction = false)
    {
        var connection = db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync(ct);
        }

        var command = connection.CreateCommand();
        var transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        if (needsTransaction && transaction is null)
        {
            await command.DisposeAsync();
            throw new InvalidOperationException("A pipeline run's lock needs a transaction.");
        }

        command.Transaction = transaction;
        return command;
    }
}
