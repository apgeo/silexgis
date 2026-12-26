// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Scans;

/// <summary>Raw SQL of the scans' runs: which one starts next, and whose turn it is with a worker.</summary>
public static class ScanRunsSql
{
    private const long StartLockKey = 0x5343414e_52554e01L; // "SCANRUN" + 1

    private const long TurnLockKey = 0x5343414e_52554e02L; // "SCANRUN" + 2

    /// <summary>
    /// Claims the next run of a scan, or answers null when none may start now. A run that left a
    /// step with a worker goes before every other and is always let in; another only while fewer than
    /// <paramref name="atOnce"/> runs are under way, and never while a run of the same scan is.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A run is under way while its job is Running, whether or not the process that ran it is still
    /// there, and while it waits in the queue with a step open. Counting those is what keeps a run
    /// that lost its application from being shut out: a run started in its place could need the very
    /// worker that is still busy with the lost one's step, and would hold the last free loop while
    /// it waited for it.
    /// </para>
    /// <para>
    /// Two runs of one scan arise when it is run again before the job of the run before has ended.
    /// The later one waits; when its turn comes the upload says whether there is anything to do.
    /// </para>
    /// <para>
    /// "How many are under way" followed by "take one" is a read then a write, so claims are made one
    /// at a time, over every process of the application. The lock is taken by a statement of its own:
    /// the claim must see what the claim before it committed.
    /// </para>
    /// </remarks>
    public static async Task<long?> ClaimNextAsync(SilexGisDbContext db, int atOnce, TimeSpan lease, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock({0})", [StartLockKey], ct);
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = transaction.GetDbTransaction();
        command.CommandText = """
            UPDATE processing_jobs
            SET status = 1, started_at = now(), attempts = attempts + 1, not_before = NULL,
                progress_done = NULL, progress_total = NULL, lease_expires_at = now() + @lease
            WHERE id = (
                WITH lane AS (
                    SELECT j.id, j.status, j.not_before, j.payload->>'surveyUploadId' AS scan,
                           EXISTS (SELECT 1 FROM scan_step_runs r WHERE r.job_id = j.id AND r.status = 0) AS begun
                    FROM processing_jobs j
                    WHERE j.kind = ANY(@kinds) AND j.status IN (0, 1))
                SELECT q.id
                FROM processing_jobs q JOIN lane ON lane.id = q.id
                WHERE q.status = 0
                  AND (q.not_before IS NULL OR q.not_before <= now())
                  AND (lane.begun OR (SELECT count(*) FROM lane u WHERE u.status = 1 OR u.begun) < @atOnce)
                  AND NOT EXISTS (SELECT 1 FROM lane u WHERE u.status = 1 AND u.scan = lane.scan)
                ORDER BY lane.begun DESC, q.id
                LIMIT 1
                FOR UPDATE OF q SKIP LOCKED)
            RETURNING id
            """;
        command.Parameters.Add(new NpgsqlParameter("kinds", NpgsqlDbType.Array | NpgsqlDbType.Text)
        {
            Value = ProcessingJobKinds.ScanLane.ToArray(),
        });
        command.Parameters.Add(new NpgsqlParameter("atOnce", NpgsqlDbType.Integer) { Value = atOnce });
        command.Parameters.Add(new NpgsqlParameter("lease", NpgsqlDbType.Interval) { Value = lease });
        var id = await command.ExecuteScalarAsync(ct) as long?;
        await transaction.CommitAsync(ct);
        return id;
    }

    /// <summary>
    /// Holds every other run's look at whether its next step may be handed over, until this
    /// transaction ends: two runs asking at once would both find the worker, or the room, free.
    /// </summary>
    public static Task HoldTurnAsync(SilexGisDbContext db, CancellationToken ct) =>
        db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock({0})", [TurnLockKey], ct);
}
