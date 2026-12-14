// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Activity;

/// <summary>
/// What the writer remembers between batches, so that a busy hour costs one insert per batch and
/// not a lookup per act: the ids of operation names and contexts, and each open sitting.
/// </summary>
internal sealed class ActivityWriteCache
{
    public Dictionary<string, short> Operations { get; } = new(StringComparer.Ordinal);

    public Dictionary<ActivityWhere, int> Contexts { get; } = [];

    public Dictionary<(ActivityWho Who, int Context), OpenSession> Sessions { get; } = [];

    public void Clear()
    {
        Operations.Clear();
        Contexts.Clear();
        Sessions.Clear();
    }

    /// <summary>Forgets sittings nobody has added to for longer than one can stay open.</summary>
    public void ForgetClosed(DateTimeOffset now)
    {
        foreach (var key in Sessions.Where(s => now - s.Value.LastAt > ActivityLogSql.SessionIdle).Select(s => s.Key).ToList())
        {
            Sessions.Remove(key);
        }
    }

    internal sealed class OpenSession(long id, DateTimeOffset lastAt)
    {
        public long Id { get; } = id;

        public DateTimeOffset LastAt { get; set; } = lastAt;
    }
}

/// <summary>
/// The activity log's writes (raw SQL lives only in *Sql.cs files). One batch is one transaction:
/// names and contexts first, then the sittings the acts belong to, then the acts, then each
/// sitting's count — so a batch is either wholly in the log or not at all.
/// </summary>
internal static class ActivityLogSql
{
    /// <summary>
    /// A sitting ends after this long with nothing; the next act opens another. Half an hour is
    /// the usual measure of a visit, and long enough for a coffee in the middle of an edit.
    /// </summary>
    public static readonly TimeSpan SessionIdle = TimeSpan.FromMinutes(30);

    public static async Task WriteBatchAsync(
        SilexGisDbContext db, IReadOnlyList<ActivityRecord> batch, ActivityWriteCache cache, CancellationToken ct)
    {
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync(ct);
        }

        await using var transaction = await connection.BeginTransactionAsync(ct);

        await NameOperationsAsync(connection, batch, cache, ct);
        await PlaceContextsAsync(connection, batch, cache, ct);

        var sessionOf = new long[batch.Count];
        var touched = new Dictionary<long, (int Count, DateTimeOffset LastAt)>();
        for (var i = 0; i < batch.Count; i++)
        {
            var record = batch[i];
            var context = cache.Contexts[record.Where];
            var key = (record.Who, context);
            if (!cache.Sessions.TryGetValue(key, out var open) || record.At - open.LastAt > SessionIdle)
            {
                open = await AdoptOrOpenSessionAsync(connection, record.Who, context, record.At, ct);
                cache.Sessions[key] = open;
            }

            if (record.At > open.LastAt) open.LastAt = record.At;
            sessionOf[i] = open.Id;
            touched[open.Id] = touched.TryGetValue(open.Id, out var t)
                ? (t.Count + 1, t.LastAt > record.At ? t.LastAt : record.At)
                : (1, record.At);
        }

        var errorOf = await CountErrorsAsync(connection, batch, ct);
        await InsertEventsAsync(connection, batch, sessionOf, errorOf, cache, ct);
        await CountIntoSessionsAsync(connection, touched, ct);
        await transaction.CommitAsync(ct);
    }

    private static async Task NameOperationsAsync(
        NpgsqlConnection connection, IReadOnlyList<ActivityRecord> batch, ActivityWriteCache cache, CancellationToken ct)
    {
        var unknown = batch.Select(r => Cut(r.Operation, 120)!).Where(n => !cache.Operations.ContainsKey(n))
            .Distinct(StringComparer.Ordinal).ToArray();
        if (unknown.Length == 0) return;

        // DO UPDATE rather than DO NOTHING: only a row the statement touched is returned, and the
        // id of a name another node stored first is wanted just as much.
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO activity_operations (name)
            SELECT unnest(@names)
            ON CONFLICT (name) DO UPDATE SET name = EXCLUDED.name
            RETURNING id, name
            """, connection);
        command.Parameters.Add(Array("names", NpgsqlDbType.Text, unknown));
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            cache.Operations[reader.GetString(1)] = reader.GetInt16(0);
        }
    }

    private static async Task PlaceContextsAsync(
        NpgsqlConnection connection, IReadOnlyList<ActivityRecord> batch, ActivityWriteCache cache, CancellationToken ct)
    {
        var unknown = batch.Select(r => r.Where).Where(w => !cache.Contexts.ContainsKey(w)).Distinct().ToArray();
        if (unknown.Length == 0) return;

        var byHash = unknown.ToDictionary(w => Convert.ToHexString(w.Hash()));
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO activity_contexts
                (hash, ip, browser, browser_version, os, device_class, client, client_version, language)
            SELECT * FROM unnest(@hash, @ip, @browser, @browser_version, @os, @device_class, @client,
                                 @client_version, @language)
            ON CONFLICT (hash) DO UPDATE SET hash = EXCLUDED.hash
            RETURNING id, hash
            """, connection);
        command.Parameters.Add(Array("hash", NpgsqlDbType.Bytea, unknown.Select(w => w.Hash()).ToArray()));
        command.Parameters.Add(Array("ip", NpgsqlDbType.Inet, unknown.Select(w => w.Ip).ToArray()));
        command.Parameters.Add(Array("browser", NpgsqlDbType.Text, unknown.Select(w => Cut(w.Browser, 40)).ToArray()));
        command.Parameters.Add(Array("browser_version", NpgsqlDbType.Text, unknown.Select(w => Cut(w.BrowserVersion, 20)).ToArray()));
        command.Parameters.Add(Array("os", NpgsqlDbType.Text, unknown.Select(w => Cut(w.Os, 40)).ToArray()));
        command.Parameters.Add(Array("device_class", NpgsqlDbType.Smallint, unknown.Select(w => (short?)w.DeviceClass).ToArray()));
        command.Parameters.Add(Array("client", NpgsqlDbType.Smallint, unknown.Select(w => (short)w.Client).ToArray()));
        command.Parameters.Add(Array("client_version", NpgsqlDbType.Text, unknown.Select(w => Cut(w.ClientVersion, 50)).ToArray()));
        command.Parameters.Add(Array("language", NpgsqlDbType.Text, unknown.Select(w => Cut(w.Language, 20)).ToArray()));
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var hash = (byte[])reader.GetValue(1);
            cache.Contexts[byHash[Convert.ToHexString(hash)]] = reader.GetInt32(0);
        }
    }

    /// <summary>
    /// The sitting an act belongs to: one this node does not know of but the table holds — the
    /// same person, from the same context, within the idle time (another node's, or this one's
    /// before a restart) — or a new one.
    /// </summary>
    private static async Task<ActivityWriteCache.OpenSession> AdoptOrOpenSessionAsync(
        NpgsqlConnection connection, ActivityWho who, int context, DateTimeOffset at, CancellationToken ct)
    {
        // The leading condition is chosen from fixed text only, so that the index for the most
        // telling key is the one used; every key is still compared in full after it.
        var leading = who switch
        {
            { SignInSession: not null } => "sign_in_session = @sign_in",
            { VisitorKey: not null } => "visitor_key = @visitor",
            { UserId: not null } => "user_id = @user",
            _ => "last_at > @since",
        };
        await using var command = new NpgsqlCommand(
            $"""
            WITH found AS (
                SELECT id, last_at FROM activity_sessions
                WHERE {leading} AND context_id = @context AND last_at > @since
                  AND user_id IS NOT DISTINCT FROM @user
                  AND sign_in_session IS NOT DISTINCT FROM @sign_in
                  AND access_key_id IS NOT DISTINCT FROM @access_key
                  AND visitor_key IS NOT DISTINCT FROM @visitor
                ORDER BY last_at DESC
                LIMIT 1),
            opened AS (
                INSERT INTO activity_sessions
                    (user_id, sign_in_session, access_key_id, visitor_key, context_id, started_at, last_at, event_count)
                SELECT @user, @sign_in, @access_key, @visitor, @context, @at, @at, 0
                WHERE NOT EXISTS (SELECT 1 FROM found)
                RETURNING id, last_at)
            SELECT id, last_at FROM found
            UNION ALL
            SELECT id, last_at FROM opened
            """, connection);
        command.Parameters.Add(Value("user", NpgsqlDbType.Uuid, who.UserId));
        command.Parameters.Add(Value("sign_in", NpgsqlDbType.Uuid, who.SignInSession));
        command.Parameters.Add(Value("access_key", NpgsqlDbType.Uuid, who.AccessKeyId));
        command.Parameters.Add(Value("visitor", NpgsqlDbType.Varchar, Cut(who.VisitorKey, 32)));
        command.Parameters.Add(Value("context", NpgsqlDbType.Integer, context));
        command.Parameters.Add(Value("at", NpgsqlDbType.TimestampTz, at));
        command.Parameters.Add(Value("since", NpgsqlDbType.TimestampTz, at - SessionIdle));
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return new ActivityWriteCache.OpenSession(reader.GetInt64(0), reader.GetFieldValue<DateTimeOffset>(1));
    }

    /// <summary>
    /// Stores each error the batch saw once, counting every sighting into it, and answers the
    /// row each act points at. Not remembered between batches: the count has to move every time.
    /// </summary>
    private static async Task<int?[]> CountErrorsAsync(
        NpgsqlConnection connection, IReadOnlyList<ActivityRecord> batch, CancellationToken ct)
    {
        var errorOf = new int?[batch.Count];
        var seen = batch.Select((r, i) => (r, i)).Where(x => x.r.Error is not null)
            .GroupBy(x => Cut(x.r.Error!.Fingerprint, 64)!, StringComparer.Ordinal).ToList();
        if (seen.Count == 0) return errorOf;

        await using var command = new NpgsqlCommand(
            """
            INSERT INTO activity_errors (fingerprint, kind, name, message, frame, stack, first_at, last_at, count)
            SELECT * FROM unnest(@fingerprint, @kind, @name, @message, @frame, @stack, @first, @last, @count)
            ON CONFLICT (fingerprint) DO UPDATE
                SET last_at = GREATEST(activity_errors.last_at, EXCLUDED.last_at),
                    count = activity_errors.count + EXCLUDED.count
            RETURNING id, fingerprint
            """, connection);
        var first = seen.Select(g => g.First().r.Error!).ToArray();
        command.Parameters.Add(Array("fingerprint", NpgsqlDbType.Text, seen.Select(g => g.Key).ToArray()));
        command.Parameters.Add(Array("kind", NpgsqlDbType.Smallint, first.Select(e => e.Kind).ToArray()));
        command.Parameters.Add(Array("name", NpgsqlDbType.Text, first.Select(e => Cut(e.Name, 200)).ToArray()));
        command.Parameters.Add(Array("message", NpgsqlDbType.Text, first.Select(e => Cut(e.Message, 2_000)).ToArray()));
        command.Parameters.Add(Array("frame", NpgsqlDbType.Text, first.Select(e => Cut(e.Frame, 500)).ToArray()));
        command.Parameters.Add(Array("stack", NpgsqlDbType.Text, first.Select(e => Cut(e.Stack, 8_000)).ToArray()));
        command.Parameters.Add(Array("first", NpgsqlDbType.TimestampTz, seen.Select(g => g.Min(x => x.r.At)).ToArray()));
        command.Parameters.Add(Array("last", NpgsqlDbType.TimestampTz, seen.Select(g => g.Max(x => x.r.At)).ToArray()));
        command.Parameters.Add(Array("count", NpgsqlDbType.Integer, seen.Select(g => g.Count()).ToArray()));

        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                ids[reader.GetString(1)] = reader.GetInt32(0);
            }
        }

        foreach (var group in seen)
        {
            foreach (var (_, i) in group)
            {
                errorOf[i] = ids[group.Key];
            }
        }

        return errorOf;
    }

    private static async Task InsertEventsAsync(
        NpgsqlConnection connection, IReadOnlyList<ActivityRecord> batch, long[] sessionOf, int?[] errorOf,
        ActivityWriteCache cache, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO activity_events
                (at, session_id, tab, kind, operation_id, target_type, target_id, target_key, status,
                 problem_code, duration_ms, trace_id, change_set_id, error_id, data)
            SELECT e.at, e.session_id, e.tab, e.kind, e.operation_id, e.target_type, e.target_id, e.target_key,
                   e.status, e.problem_code, e.duration_ms, e.trace_id, e.change_set_id, e.error_id, e.data::jsonb
            FROM unnest(@at, @session, @tab, @kind, @operation, @target_type, @target_id, @target_key, @status,
                        @problem_code, @duration, @trace, @change_set, @error, @data)
                AS e(at, session_id, tab, kind, operation_id, target_type, target_id, target_key, status,
                     problem_code, duration_ms, trace_id, change_set_id, error_id, data)
            """, connection);
        command.Parameters.Add(Array("at", NpgsqlDbType.TimestampTz, batch.Select(r => r.At).ToArray()));
        command.Parameters.Add(Array("session", NpgsqlDbType.Bigint, sessionOf));
        command.Parameters.Add(Array("tab", NpgsqlDbType.Smallint, batch.Select(r => r.Tab).ToArray()));
        command.Parameters.Add(Array("kind", NpgsqlDbType.Smallint, batch.Select(r => (short)r.Kind).ToArray()));
        command.Parameters.Add(Array("operation", NpgsqlDbType.Smallint,
            batch.Select(r => cache.Operations[Cut(r.Operation, 120)!]).ToArray()));
        command.Parameters.Add(Array("target_type", NpgsqlDbType.Text, batch.Select(r => Cut(r.TargetType, 40)).ToArray()));
        command.Parameters.Add(Array("target_id", NpgsqlDbType.Uuid, batch.Select(r => r.TargetId).ToArray()));
        command.Parameters.Add(Array("target_key", NpgsqlDbType.Text, batch.Select(r => Cut(r.TargetKey, 64)).ToArray()));
        command.Parameters.Add(Array("status", NpgsqlDbType.Smallint, batch.Select(r => r.Status).ToArray()));
        command.Parameters.Add(Array("problem_code", NpgsqlDbType.Text, batch.Select(r => Cut(r.ProblemCode, 80)).ToArray()));
        command.Parameters.Add(Array("duration", NpgsqlDbType.Integer, batch.Select(r => r.DurationMs).ToArray()));
        command.Parameters.Add(Array("trace", NpgsqlDbType.Uuid, batch.Select(r => r.TraceId).ToArray()));
        command.Parameters.Add(Array("change_set", NpgsqlDbType.Uuid, batch.Select(r => r.ChangeSetId).ToArray()));
        command.Parameters.Add(Array("error", NpgsqlDbType.Integer, batch.Select((r, i) => errorOf[i] ?? r.ErrorId).ToArray()));
        command.Parameters.Add(Array("data", NpgsqlDbType.Text, batch.Select(r => r.Data).ToArray()));
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task CountIntoSessionsAsync(
        NpgsqlConnection connection, Dictionary<long, (int Count, DateTimeOffset LastAt)> touched, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(
            """
            UPDATE activity_sessions s
            SET event_count = s.event_count + v.n, last_at = GREATEST(s.last_at, v.last_at)
            FROM unnest(@ids, @counts, @lasts) AS v(id, n, last_at)
            WHERE s.id = v.id
            """, connection);
        command.Parameters.Add(Array("ids", NpgsqlDbType.Bigint, touched.Keys.ToArray()));
        command.Parameters.Add(Array("counts", NpgsqlDbType.Integer, touched.Values.Select(t => t.Count).ToArray()));
        command.Parameters.Add(Array("lasts", NpgsqlDbType.TimestampTz, touched.Values.Select(t => t.LastAt).ToArray()));
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Deletes up to <paramref name="limit"/> acts of the given kinds older than the cut-off; the
    /// caller repeats until none is left, so no one statement holds the table for long.
    /// </summary>
    public static async Task<int> DeleteActsAsync(
        SilexGisDbContext db, short[] kinds, DateTimeOffset cutoff, int limit, CancellationToken ct)
    {
        await using var command = await CommandAsync(db, ct);
        command.CommandText = """
            DELETE FROM activity_events
            WHERE id IN (
                SELECT id FROM activity_events
                WHERE kind = ANY(@kinds) AND at < @cutoff
                LIMIT @limit)
            """;
        command.Parameters.Add(Array("kinds", NpgsqlDbType.Smallint, kinds));
        command.Parameters.Add(Value("cutoff", NpgsqlDbType.TimestampTz, cutoff));
        command.Parameters.Add(Value("limit", NpgsqlDbType.Integer, limit));
        return await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Deletes what no act names any more: sittings closed before <paramref name="closedBefore"/>
    /// with no act left, then contexts no sitting names, then errors no act names.
    /// </summary>
    public static async Task<(int Sessions, int Contexts, int Errors)> DeleteOrphansAsync(
        SilexGisDbContext db, DateTimeOffset closedBefore, CancellationToken ct)
    {
        await using var command = await CommandAsync(db, ct);
        command.CommandText = """
            DELETE FROM activity_sessions s
            WHERE s.last_at < @closed_before
              AND NOT EXISTS (SELECT 1 FROM activity_events e WHERE e.session_id = s.id)
            """;
        command.Parameters.Add(Value("closed_before", NpgsqlDbType.TimestampTz, closedBefore));
        var sessions = await command.ExecuteNonQueryAsync(ct);

        command.Parameters.Clear();
        command.CommandText = """
            DELETE FROM activity_contexts c
            WHERE NOT EXISTS (SELECT 1 FROM activity_sessions s WHERE s.context_id = c.id)
            """;
        var contexts = await command.ExecuteNonQueryAsync(ct);

        command.CommandText = """
            DELETE FROM activity_errors r
            WHERE NOT EXISTS (SELECT 1 FROM activity_events e WHERE e.error_id = r.id)
            """;
        var errors = await command.ExecuteNonQueryAsync(ct);
        return (sessions, contexts, errors);
    }

    private static async Task<NpgsqlCommand> CommandAsync(SilexGisDbContext db, CancellationToken ct)
    {
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync(ct);
        }

        return connection.CreateCommand();
    }

    private static NpgsqlParameter Array<T>(string name, NpgsqlDbType type, T[] values) =>
        new(name, NpgsqlDbType.Array | type) { Value = values };

    private static NpgsqlParameter Value(string name, NpgsqlDbType type, object? value) =>
        new(name, type) { Value = value ?? DBNull.Value };

    private static string? Cut(string? text, int max) => text is null || text.Length <= max ? text : text[..max];
}
