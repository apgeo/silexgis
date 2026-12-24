// SPDX-License-Identifier: AGPL-3.0-or-later
using Npgsql;
using NpgsqlTypes;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Workers;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Engine;

namespace SilexGis.Infrastructure.Pipelines.Workers;

/// <summary>
/// Raw SQL for build workers and the tasks they hold (raw SQL lives only in *Sql.cs files). Every
/// time is the database's.
/// </summary>
public static class WorkerTasksSql
{
    /// <summary>
    /// Locks a worker's row for the rest of the caller's transaction, and says whether there is one
    /// that is not withdrawn. Every act on a worker is decided behind this, on the row read after it:
    /// two administrators' changes are put one after the other, so the question whether the caller
    /// may keep the worker is never answered from a row somebody is changing.
    /// </summary>
    public static async Task<bool> LockWorkerAsync(SilexGisDbContext db, Guid workerId, CancellationToken ct)
    {
        await using var command = await PipelineRunsSql.CommandAsync(db, ct, needsTransaction: true);
        command.CommandText = "SELECT revoked_at IS NULL FROM pipeline_workers WHERE id = @id FOR UPDATE";
        command.Parameters.Add(new NpgsqlParameter("id", workerId));
        return await command.ExecuteScalarAsync(ct) is true;
    }

    /// <summary>The workers not withdrawn that called within <paramref name="within"/>.</summary>
    public static async Task<IReadOnlySet<Guid>> OnlineAsync(SilexGisDbContext db, TimeSpan within, CancellationToken ct)
    {
        await using var command = await PipelineRunsSql.CommandAsync(db, ct);
        command.CommandText = "SELECT id FROM pipeline_workers WHERE revoked_at IS NULL AND last_seen_at >= now() - @within";
        command.Parameters.Add(new NpgsqlParameter("within", within));
        var online = new HashSet<Guid>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            online.Add(reader.GetGuid(0));
        }

        return online;
    }

    /// <summary>Keeps what a worker said of itself, and that it called.</summary>
    public static async Task CheckedInAsync(
        SilexGisDbContext db, Guid workerId, string software, int protocol, string announcement, CancellationToken ct)
    {
        await using var command = await PipelineRunsSql.CommandAsync(db, ct);
        command.CommandText = """
            UPDATE pipeline_workers
            SET last_seen_at = now(), software = @software, protocol = @protocol, announcement = @announcement
            WHERE id = @id
            """;
        command.Parameters.Add(new NpgsqlParameter("id", workerId));
        command.Parameters.Add(new NpgsqlParameter("software", software));
        command.Parameters.Add(new NpgsqlParameter("protocol", protocol));
        command.Parameters.Add(new NpgsqlParameter("announcement", NpgsqlDbType.Jsonb) { Value = announcement });
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Keeps that a worker called, unless that was kept within <paramref name="resolution"/>.</summary>
    public static async Task SeenAsync(SilexGisDbContext db, Guid workerId, TimeSpan resolution, CancellationToken ct)
    {
        await using var command = await PipelineRunsSql.CommandAsync(db, ct);
        command.CommandText = """
            UPDATE pipeline_workers SET last_seen_at = now()
            WHERE id = @id AND (last_seen_at IS NULL OR last_seen_at < now() - @resolution)
            """;
        command.Parameters.Add(new NpgsqlParameter("id", workerId));
        command.Parameters.Add(new NpgsqlParameter("resolution", resolution));
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Takes back every task a withdrawn worker holds, one it has reported among them: what a machine
    /// said before it was withdrawn and the engine has not read yet is not read. The step then runs
    /// again as after any failure in passing.
    /// </summary>
    public static async Task<int> CloseHeldAsync(SilexGisDbContext db, Guid workerId, CancellationToken ct)
    {
        await using var command = await PipelineRunsSql.CommandAsync(db, ct);
        command.CommandText = """
            UPDATE pipeline_worker_tasks SET state = @closed, closed_as = @withdrawn, closed_at = now()
            WHERE worker_id = @worker AND state IN (@claimed, @reported)
            """;
        command.Parameters.Add(new NpgsqlParameter("worker", workerId));
        command.Parameters.Add(new NpgsqlParameter("withdrawn", WorkerTaskClosings.Withdrawn));
        command.Parameters.Add(new NpgsqlParameter("claimed", (short)PipelineWorkerTaskState.Claimed));
        command.Parameters.Add(new NpgsqlParameter("reported", (short)PipelineWorkerTaskState.Reported));
        command.Parameters.Add(new NpgsqlParameter("closed", (short)PipelineWorkerTaskState.Closed));
        return await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Stops what a worker built from standing in for a later build's step: the reuse key of every
    /// step it ran goes, and of every step that took such a step's result over. The results stay
    /// where they are.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A step that took an earlier result over keeps the same key, names no worker, and is found
    /// before the older one: with only the worker's own steps cleared, its result would go on being
    /// reused out of the first build that reused it. So the copies are followed, however many deep.
    /// </para>
    /// <para>
    /// A copy whose source was deleted with its build no longer says whose result it is. Its key goes
    /// too, whoever made it: that costs one compile, and keeping it could keep the result this is
    /// asked to stop.
    /// </para>
    /// </remarks>
    public static async Task<int> StopReusingAsync(SilexGisDbContext db, Guid workerId, CancellationToken ct)
    {
        await using var command = await PipelineRunsSql.CommandAsync(db, ct);
        command.CommandText = """
            WITH RECURSIVE built AS (
                SELECT id FROM pipeline_step_runs
                WHERE worker LIKE 'worker:%' AND right(worker, @length) = @suffix
                UNION
                SELECT copy.id FROM pipeline_step_runs copy JOIN built ON copy.reused_from_step_run_id = built.id)
            UPDATE pipeline_step_runs step SET reuse_key = NULL
            WHERE step.reuse_key IS NOT NULL
              AND (step.id IN (SELECT id FROM built)
                   OR (step.reused AND step.reused_from_step_run_id IS NULL AND step.placement LIKE 'worker:%'))
            """;
        command.Parameters.Add(new NpgsqlParameter("length", WorkerStepName.SuffixLength));
        command.Parameters.Add(new NpgsqlParameter("suffix", WorkerStepName.Suffix(workerId)));
        return await command.ExecuteNonQueryAsync(ct);
    }
}
