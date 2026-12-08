// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.TestData;

/// <summary>
/// Moves a run's timestamps to the story it tells. Written in an hour, a register of thirty years
/// says every cave, trip and document was entered today, and every screen that sorts or groups by
/// when something was recorded — the history, "recently changed", the activity of a month — shows
/// one day. Back-dated, a trip report is entered a few days after its trip, a camp is planned two
/// months before it starts, a document is filed after its own date, and the rest is spread over the
/// years the run covers. The history entries the run wrote move with their rows, so a row's history
/// starts when the row does. Nothing ever moves into the future.
/// </summary>
public static class TestDataBackdateSql
{
    /// <summary>A table moved, with the moment each of its rows was entered, written over its row as <c>t</c>.</summary>
    private sealed record Story(string Table, string Registry, string EnteredAt);

    /// <summary>A day spread over the run's years up to a month ago, from the row's own id, so the same row lands on the same day every time.</summary>
    private const string Spread =
        "(make_date(@from, 1, 1) + (abs(hashtext(t.id::text)) % greatest(1, current_date - 30 - make_date(@from, 1, 1))))::timestamptz";

    private const string Hours = " + (abs(hashtext(t.id::text || 'h')) % 12 + 8) * interval '1 hour'";

    private static readonly Story[] Stories =
    [
        new("features", "features", Spread + Hours),
        new("cavers", "cavers", Spread + Hours),
        new("caving_groups", "caving_groups", Spread + Hours),
        new("geofiles", "geofiles", Spread + Hours),
        new("georeferenced_maps", "georeferenced_maps", Spread + Hours),

        // A report is entered a few days after the trip; a planned trip some days before today.
        new("trip_logs", "trip_logs",
            "(CASE WHEN t.trip_date < current_date THEN t.trip_date + 1 + abs(hashtext(t.id::text)) % 6 "
            + "ELSE current_date - 1 - abs(hashtext(t.id::text)) % 20 END)::timestamptz" + Hours),
        new("expeditions", "expeditions", "(t.start_date - 60 - abs(hashtext(t.id::text)) % 60)::timestamptz" + Hours),
        new("events", "events", "(t.start_date - 14 - abs(hashtext(t.id::text)) % 30)::timestamptz" + Hours),

        // A document is filed after its own date, or spread when it has none.
        new("documents", "documents",
            "coalesce((SELECT min(v.document_date) FROM document_versions v WHERE v.document_id = t.id) + 1 + abs(hashtext(t.id::text)) % 10, "
            + Spread.Replace("::timestamptz", string.Empty, StringComparison.Ordinal) + ")::timestamptz" + Hours),
    ];

    /// <summary>Back-dates the run's rows and their history; answers how many rows moved.</summary>
    public static async Task<int> BackdateAsync(SilexGisDbContext db, Guid runId, int fromYear, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync(ct);
        }

        var moved = 0;
        foreach (var story in Stories)
        {
            // Identifiers come from the list above, never from a caller. The update never moves a
            // row later than it already is, so nothing lands in the future.
            var sql = $"""
                WITH s AS (
                    SELECT t.id, least({story.EnteredAt}, t.created_at) AS at
                    FROM {story.Table} t
                    WHERE t.id IN (SELECT row_id::uuid FROM test_data_rows WHERE run_id = @run AND table_name = @registry))
                UPDATE {story.Table} t
                SET created_at = s.at,
                    updated_at = least(s.at + (abs(hashtext(t.id::text || 'u')) % 40) * interval '1 day', t.updated_at)
                FROM s WHERE t.id = s.id
                """;
            moved += await ExecuteAsync(connection, db, sql, runId, story.Registry, fromYear, ct);

            // The run's own history of those rows: created when the row was, changed when it last was.
            var history = $"""
                UPDATE audit_log a
                SET at = CASE WHEN a.action = '{AuditActions.Created}' THEN t.created_at ELSE t.updated_at END
                FROM {story.Table} t
                WHERE a.entity_id = t.id::text AND a.source = {(short)ChangeSource.Generated}
                  AND t.id IN (SELECT row_id::uuid FROM test_data_rows WHERE run_id = @run AND table_name = @registry)
                """;
            await ExecuteAsync(connection, db, history, runId, story.Registry, fromYear, ct);
        }

        return moved;
    }

    private static async Task<int> ExecuteAsync(
        NpgsqlConnection connection, SilexGisDbContext db, string sql, Guid runId, string registry, int fromYear, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction() as NpgsqlTransaction;
        command.CommandText = sql;
        command.Parameters.Add(new NpgsqlParameter("run", NpgsqlDbType.Uuid) { Value = runId });
        command.Parameters.Add(new NpgsqlParameter("registry", NpgsqlDbType.Text) { Value = registry });
        command.Parameters.Add(new NpgsqlParameter("from", NpgsqlDbType.Integer) { Value = fromYear });
        return await command.ExecuteNonQueryAsync(ct);
    }
}
