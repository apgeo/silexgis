// SPDX-License-Identifier: AGPL-3.0-or-later
using Npgsql;
using NpgsqlTypes;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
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
    /// <para>
    /// A result being stored at this moment is not in it. The close of its step asks
    /// <see cref="WithdrawnAsync"/> first, which waits for a withdrawal under way.
    /// </para>
    /// </remarks>
    public static async Task<int> StopReusingAsync(SilexGisDbContext db, Guid workerId, CancellationToken ct)
    {
        // Again until nothing is left. A build that is copying a result just now holds the step it
        // copies (PipelineRunsSql.FindReusableAsync), so the update waits for it — and saw none of
        // the copy it waited for: the next look does.
        var stopped = 0;
        while (await StopReusingOnceAsync(db, workerId, ct) is > 0 and var some)
        {
            stopped += some;
        }

        return stopped;
    }

    private static async Task<int> StopReusingOnceAsync(SilexGisDbContext db, Guid workerId, CancellationToken ct)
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

    /// <summary>
    /// Whether the worker a step's row would name as <paramref name="stepWorker"/> has been withdrawn;
    /// false for a runner that is no worker. A withdrawal under way is waited for, and one that comes
    /// after waits for the caller's transaction, so what that transaction stores is either seen by
    /// the withdrawal or stored knowing of it.
    /// </summary>
    public static async Task<bool> WithdrawnAsync(SilexGisDbContext db, string stepWorker, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(stepWorker);
        if (!stepWorker.StartsWith(WorkerStepName.Prefix, StringComparison.Ordinal) || stepWorker.Length < WorkerStepName.SuffixLength)
        {
            return false;
        }

        await using var command = await PipelineRunsSql.CommandAsync(db, ct, needsTransaction: true);
        command.CommandText = """
            SELECT revoked_at IS NOT NULL FROM pipeline_workers
            WHERE '#' || right(replace(id::text, '-', ''), @digits) = @suffix FOR KEY SHARE
            """;
        command.Parameters.Add(new NpgsqlParameter("digits", WorkerStepName.SuffixLength - 1));
        command.Parameters.Add(new NpgsqlParameter("suffix", stepWorker[^WorkerStepName.SuffixLength..]));
        var withdrawn = false;
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            withdrawn |= reader.GetBoolean(0);
        }

        return withdrawn;
    }

    /// <summary>
    /// The one rule of who holds a task, asked inside every statement that acts for its holder: this
    /// worker, under the present lease, which has not run out. An answer read earlier is never relied on.
    /// </summary>
    private const string Held =
        "id = @id AND worker_id = @worker AND lease_hash = @lease AND state = 1 AND lease_expires_at > now()";

    /// <summary>
    /// Gives an offered task to a worker under a new lease. False when it is not on offer any more:
    /// another worker took it, it was closed, or its build was asked to stop.
    /// </summary>
    public static async Task<bool> LeaseAsync(
        SilexGisDbContext db, Guid taskId, Guid workerId, byte[] leaseHash, TimeSpan lease, bool isProtected, CancellationToken ct)
    {
        await using var command = await PipelineRunsSql.CommandAsync(db, ct, needsTransaction: true);
        command.CommandText = """
            UPDATE pipeline_worker_tasks
            SET state = 1, worker_id = @worker, lease_hash = @lease, lease_expires_at = now() + @for,
                claimed_at = now(), first_contact_at = NULL, protected_at_claim = @protected
            WHERE id = @id AND state = 0 AND cancel_requested_at IS NULL
            """;
        AddHolder(command, new WorkerHold(taskId, workerId, leaseHash));
        command.Parameters.Add(new NpgsqlParameter("for", lease));
        command.Parameters.Add(new NpgsqlParameter("protected", isProtected));
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    /// <summary>
    /// Counts a download of one input of a held task, keeps that its holder has shown itself, and
    /// locks the task for the rest of the caller's transaction. Answers how many downloads of the
    /// input that makes, whoever held the task; null when it is not held.
    /// </summary>
    public static async Task<int?> DownloadAsync(SilexGisDbContext db, WorkerHold hold, string sha256, CancellationToken ct)
    {
        await using var command = await PipelineRunsSql.CommandAsync(db, ct, needsTransaction: true);
        command.CommandText = $"""
            UPDATE pipeline_worker_tasks
            SET first_contact_at = coalesce(first_contact_at, now()),
                downloads = downloads || jsonb_build_object(@input, coalesce((downloads->>@input)::int, 0) + 1)
            WHERE {Held}
            RETURNING (downloads->>@input)::int
            """;
        AddHolder(command, hold);
        command.Parameters.Add(new NpgsqlParameter("input", NpgsqlDbType.Text) { Value = sha256 });
        return await command.ExecuteScalarAsync(ct) as int?;
    }

    /// <summary>
    /// Renews a lease, and counts a piece of log that starts at <paramref name="logOffset"/> and is
    /// <paramref name="logLength"/> bytes long. Null when the task is not held. A stop somebody asked
    /// for counts as delivered from here on.
    /// </summary>
    public static async Task<WorkerRenewal?> RenewAsync(
        SilexGisDbContext db, WorkerHold hold, TimeSpan lease, long logOffset, int logLength, CancellationToken ct)
    {
        await using var command = await PipelineRunsSql.CommandAsync(db, ct);

        // The old count comes from a look that locks the row first: what an update returns are the
        // values it wrote.
        command.CommandText = $"""
            WITH before AS (SELECT id, log_bytes FROM pipeline_worker_tasks WHERE {Held} FOR UPDATE)
            UPDATE pipeline_worker_tasks t
            SET lease_expires_at = now() + @for,
                first_contact_at = coalesce(t.first_contact_at, now()),
                cancel_delivered_at = CASE WHEN t.cancel_requested_at IS NULL THEN NULL ELSE coalesce(t.cancel_delivered_at, now()) END,
                log_bytes = CASE WHEN @length = 0 THEN t.log_bytes ELSE greatest(t.log_bytes, @offset + @length) END
            FROM before WHERE t.id = before.id
            RETURNING t.cancel_requested_at IS NOT NULL, before.log_bytes, t.log_bytes
            """;
        AddHolder(command, hold);
        command.Parameters.Add(new NpgsqlParameter("for", lease));
        command.Parameters.Add(new NpgsqlParameter("offset", logOffset));
        command.Parameters.Add(new NpgsqlParameter("length", (long)logLength));
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? new WorkerRenewal(reader.GetBoolean(0), reader.GetInt64(1), reader.GetInt64(2)) : null;
    }

    /// <summary>
    /// Reserves room for an upload of <paramref name="length"/> bytes to <paramref name="path"/>, in
    /// one statement, so that uploads opened at once cannot each be let in on the same remainder. A
    /// path that is there already is replaced, not added. False when there is no room, too many are
    /// open, or the task is not held; the row says which.
    /// </summary>
    public static async Task<bool> ReserveAsync(
        SilexGisDbContext db, WorkerHold hold, string path, long length, CancellationToken ct)
    {
        await using var command = await PipelineRunsSql.CommandAsync(db, ct);
        command.CommandText = $"""
            UPDATE pipeline_worker_tasks
            SET reserved_bytes = reserved_bytes + @length, uploads_open = uploads_open + 1,
                first_contact_at = coalesce(first_contact_at, now())
            WHERE {Held} AND uploads_open < @open
              AND output_bytes - coalesce((outputs->>@path)::bigint, 0) + reserved_bytes + @length <= max_output_bytes
              AND output_files + uploads_open + 1 - jsonb_exists(outputs, @path)::int <= max_output_files
            """;
        AddHolder(command, hold);
        command.Parameters.Add(new NpgsqlParameter("path", path));
        command.Parameters.Add(new NpgsqlParameter("length", length));
        command.Parameters.Add(new NpgsqlParameter("open", WorkerProtocol.MaxOpenUploads));
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    /// <summary>Gives back what an upload that put nothing in place had reserved, whatever became of the task meanwhile.</summary>
    public static async Task ReleaseAsync(SilexGisDbContext db, Guid taskId, long length, CancellationToken ct)
    {
        await using var command = await PipelineRunsSql.CommandAsync(db, ct);
        command.CommandText =
            "UPDATE pipeline_worker_tasks SET reserved_bytes = reserved_bytes - @length, uploads_open = uploads_open - 1 WHERE id = @id";
        command.Parameters.Add(new NpgsqlParameter("id", taskId));
        command.Parameters.Add(new NpgsqlParameter("length", length));
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Locks a held task for the rest of the caller's transaction and answers the paths its uploads
    /// have in place; null when it is not held. Whoever writes into the attempt's folder does it
    /// behind this, and whoever closes the task takes the same lock first: once a task is closed
    /// nothing is put into its folder any more.
    /// </summary>
    public static async Task<IReadOnlyList<string>?> HoldAsync(SilexGisDbContext db, WorkerHold hold, CancellationToken ct)
    {
        await using var command = await PipelineRunsSql.CommandAsync(db, ct, needsTransaction: true);
        command.CommandText = $"""
            SELECT ARRAY(SELECT jsonb_object_keys(outputs)) FROM pipeline_worker_tasks WHERE {Held} FOR UPDATE
            """;
        AddHolder(command, hold);
        return await command.ExecuteScalarAsync(ct) as string[];
    }

    /// <summary>Counts an upload whose file is in place, and gives its reservation back. Behind <see cref="HoldAsync"/>.</summary>
    public static async Task PlacedAsync(SilexGisDbContext db, Guid taskId, string path, long length, CancellationToken ct)
    {
        await using var command = await PipelineRunsSql.CommandAsync(db, ct, needsTransaction: true);
        command.CommandText = """
            UPDATE pipeline_worker_tasks
            SET output_bytes = output_bytes - coalesce((outputs->>@path)::bigint, 0) + @length,
                output_files = output_files + 1 - jsonb_exists(outputs, @path)::int,
                outputs = outputs || jsonb_build_object(@path, @length),
                reserved_bytes = reserved_bytes - @length, uploads_open = uploads_open - 1
            WHERE id = @id
            """;
        command.Parameters.Add(new NpgsqlParameter("id", taskId));
        command.Parameters.Add(new NpgsqlParameter("path", NpgsqlDbType.Text) { Value = path });
        command.Parameters.Add(new NpgsqlParameter("length", length));
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Keeps how a task ended on its worker. Behind <see cref="HoldAsync"/>.</summary>
    public static async Task ReportedAsync(SilexGisDbContext db, Guid taskId, string outcome, CancellationToken ct)
    {
        await using var command = await PipelineRunsSql.CommandAsync(db, ct, needsTransaction: true);
        command.CommandText =
            "UPDATE pipeline_worker_tasks SET state = 2, reported_at = now(), first_contact_at = coalesce(first_contact_at, now()), outcome = @outcome WHERE id = @id";
        command.Parameters.Add(new NpgsqlParameter("id", taskId));
        command.Parameters.Add(new NpgsqlParameter("outcome", NpgsqlDbType.Jsonb) { Value = outcome });
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Closes a task that is not closed yet; false when it was.</summary>
    public static async Task<bool> CloseAsync(SilexGisDbContext db, Guid taskId, string closedAs, CancellationToken ct)
    {
        await using var command = await PipelineRunsSql.CommandAsync(db, ct);
        command.CommandText =
            "UPDATE pipeline_worker_tasks SET state = 3, closed_as = @as, closed_at = now() WHERE id = @id AND state <> 3";
        command.Parameters.Add(new NpgsqlParameter("id", taskId));
        command.Parameters.Add(new NpgsqlParameter("as", closedAs));
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    private static void AddHolder(System.Data.Common.DbCommand command, WorkerHold hold)
    {
        command.Parameters.Add(new NpgsqlParameter("id", hold.TaskId));
        command.Parameters.Add(new NpgsqlParameter("worker", hold.WorkerId));
        command.Parameters.Add(new NpgsqlParameter("lease", hold.LeaseHash));
    }

    // ---- the server's own side of a task -----------------------------------------------------

    /// <summary>
    /// The task of an attempt as whoever waits for it reads it: the row, and what its times mean on
    /// the database's clock. Null when it is gone.
    /// </summary>
    public static async Task<WorkerTaskLook?> LookAsync(SilexGisDbContext db, Guid taskId, TimeSpan offerWait, CancellationToken ct)
    {
        await using var command = await PipelineRunsSql.CommandAsync(db, ct);
        command.CommandText = """
            SELECT t.state, t.created_at < now() - @wait, coalesce(t.lease_expires_at <= now(), false), t.first_contact_at IS NOT NULL,
                   t.cancel_requested_at IS NOT NULL, t.cancel_delivered_at IS NOT NULL, t.outcome::text, w.id, w.name
            FROM pipeline_worker_tasks t LEFT JOIN pipeline_workers w ON w.id = t.worker_id
            WHERE t.id = @id
            """;
        command.Parameters.Add(new NpgsqlParameter("id", taskId));
        command.Parameters.Add(new NpgsqlParameter("wait", offerWait));
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)
            ? new WorkerTaskLook(
                (PipelineWorkerTaskState)reader.GetInt16(0), reader.GetBoolean(1), reader.GetBoolean(2), reader.GetBoolean(3),
                reader.GetBoolean(4), reader.GetBoolean(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : WorkerStepName.Of(reader.GetString(8), reader.GetGuid(7)))
            : null;
    }

    /// <summary>
    /// Offers a task again whose lease ran out before its holder ever showed itself: the answer to
    /// the claim may not have arrived, and nothing was sent for it. False when that is not how it
    /// stands any more.
    /// </summary>
    public static async Task<bool> PutBackAsync(SilexGisDbContext db, Guid taskId, CancellationToken ct)
    {
        await using var command = await PipelineRunsSql.CommandAsync(db, ct);
        command.CommandText = """
            UPDATE pipeline_worker_tasks
            SET state = 0, worker_id = NULL, lease_hash = NULL, lease_expires_at = NULL, claimed_at = NULL, protected_at_claim = NULL
            WHERE id = @id AND state = 1 AND first_contact_at IS NULL AND lease_expires_at <= now()
            """;
        command.Parameters.Add(new NpgsqlParameter("id", taskId));
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    /// <summary>
    /// Closes a task that is still in <paramref name="from"/>; false when it has moved on. It waits
    /// for a file being put in place, and none is after it.
    /// </summary>
    public static async Task<bool> CloseFromAsync(
        SilexGisDbContext db, Guid taskId, PipelineWorkerTaskState from, string closedAs, CancellationToken ct)
    {
        await using var command = await PipelineRunsSql.CommandAsync(db, ct);
        command.CommandText =
            "UPDATE pipeline_worker_tasks SET state = 3, closed_as = @as, closed_at = now() WHERE id = @id AND state = @from";
        command.Parameters.Add(new NpgsqlParameter("id", taskId));
        command.Parameters.Add(new NpgsqlParameter("from", (short)from));
        command.Parameters.Add(new NpgsqlParameter("as", closedAs));
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    /// <summary>Asks the holder of an attempt's task to stop: it hears so in the answer to its next sign of life.</summary>
    public static async Task AskToStopAsync(SilexGisDbContext db, Guid attemptId, CancellationToken ct)
    {
        await using var command = await PipelineRunsSql.CommandAsync(db, ct);
        command.CommandText = """
            UPDATE pipeline_worker_tasks SET cancel_requested_at = coalesce(cancel_requested_at, now())
            WHERE attempt_id = @attempt AND state <> 3
            """;
        command.Parameters.Add(new NpgsqlParameter("attempt", attemptId));
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Takes back the tasks of a step's attempts, all of them over: a worker would otherwise go on
    /// holding one against what it may hold, and could not claim the very retry.
    /// </summary>
    public static async Task<int> CloseOfStepAsync(SilexGisDbContext db, Guid stepRunId, CancellationToken ct)
    {
        await using var command = await PipelineRunsSql.CommandAsync(db, ct);
        command.CommandText = """
            UPDATE pipeline_worker_tasks SET state = 3, closed_as = @withdrawn, closed_at = now()
            WHERE step_run_id = @step AND state <> 3
            """;
        command.Parameters.Add(new NpgsqlParameter("step", stepRunId));
        command.Parameters.Add(new NpgsqlParameter("withdrawn", WorkerTaskClosings.Withdrawn));
        return await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Takes back every task nobody waits for any more: its attempt is over, or it has been open for
    /// longer than a day. A database that was away when a task was to be closed leaves one behind.
    /// </summary>
    public static async Task<int> CloseOrphanedAsync(SilexGisDbContext db, CancellationToken ct)
    {
        await using var command = await PipelineRunsSql.CommandAsync(db, ct);
        command.CommandText = """
            UPDATE pipeline_worker_tasks t SET state = 3, closed_as = @withdrawn, closed_at = now()
            WHERE t.state <> 3
              AND (t.created_at < now() - interval '1 day'
                   OR NOT EXISTS (SELECT 1 FROM pipeline_step_attempts a WHERE a.id = t.attempt_id AND a.status = @running))
            """;
        command.Parameters.Add(new NpgsqlParameter("withdrawn", WorkerTaskClosings.Withdrawn));
        command.Parameters.Add(new NpgsqlParameter("running", NpgsqlDbType.Smallint) { Value = (short)PipelineAttemptStatus.Running });
        return await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// How the attempt before <paramref name="attempt"/> of a step ended on a worker, as its task was
    /// closed. One that had no task because there was no worker to offer it to counts as one nobody
    /// claimed; null for any other that had none.
    /// </summary>
    public static async Task<string?> PreviousClosingAsync(SilexGisDbContext db, Guid stepRunId, int attempt, CancellationToken ct)
    {
        await using var command = await PipelineRunsSql.CommandAsync(db, ct);
        command.CommandText = """
            SELECT CASE WHEN t.id IS NOT NULL THEN t.closed_as WHEN a.error_code = @none THEN @unclaimed END
            FROM pipeline_step_attempts a LEFT JOIN pipeline_worker_tasks t ON t.attempt_id = a.id
            WHERE a.pipeline_step_run_id = @step AND a.attempt = @attempt - 1
            """;
        command.Parameters.Add(new NpgsqlParameter("none", NpgsqlDbType.Text) { Value = PipelineFailureSentences.WorkerUnavailable });
        command.Parameters.Add(new NpgsqlParameter("unclaimed", NpgsqlDbType.Text) { Value = WorkerTaskClosings.Unclaimed });
        command.Parameters.Add(new NpgsqlParameter("step", stepRunId));
        command.Parameters.Add(new NpgsqlParameter("attempt", attempt));
        return await command.ExecuteScalarAsync(ct) as string;
    }
}

/// <summary>What a call about a task claims to be: this worker, under this lease.</summary>
/// <param name="LeaseHash">The hash of the secret the call carries.</param>
public sealed record WorkerHold(Guid TaskId, Guid WorkerId, byte[] LeaseHash);

/// <summary>What a renewed lease found.</summary>
/// <param name="Cancelled">Somebody asked the build to stop.</param>
/// <param name="LogBytesBefore">How much of the worker's log had arrived before this piece.</param>
/// <param name="LogBytes">How much has with it.</param>
public sealed record WorkerRenewal(bool Cancelled, long LogBytesBefore, long LogBytes);

/// <summary>A task as whoever waits for it sees it, its times read on the database's clock.</summary>
/// <param name="OfferedTooLong">It was put on offer longer ago than a step waits for a worker.</param>
/// <param name="LeaseOver">It has a lease, and that has run out.</param>
/// <param name="Contacted">Its holder has shown itself.</param>
/// <param name="CancelRequested">Somebody asked the build to stop.</param>
/// <param name="CancelDelivered">Its holder was told so.</param>
/// <param name="Outcome">What the worker reported, as JSON.</param>
/// <param name="Worker">The worker that holds or held it, as a step's row names one.</param>
public sealed record WorkerTaskLook(
    PipelineWorkerTaskState State,
    bool OfferedTooLong,
    bool LeaseOver,
    bool Contacted,
    bool CancelRequested,
    bool CancelDelivered,
    string? Outcome,
    string? Worker);
