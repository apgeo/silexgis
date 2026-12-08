// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Data.Common;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.TestData;

/// <summary>How many of a table's rows a run accounts for, and how many of them fill each column.</summary>
public sealed record TestDataTableCoverage(string Table, long Rows, IReadOnlyList<TestDataColumnCoverage> Columns);

public sealed record TestDataColumnCoverage(string Column, long NonNull);

/// <summary>
/// The coverage report's queries: counts only, never a value. A table is measured over the rows
/// a run accounts for — the rows it listed, or the rows that share their key with them or point
/// at them — so a report of one run is not inflated by what else the database holds.
/// </summary>
public static class TestDataCoverageSql
{
    /// <summary>A table the report measures: which listed rows it covers, and through which column.</summary>
    /// <param name="KeyType">The SQL type of the registry table's key, which the registry stores as text: <c>uuid</c> or <c>bigint</c>.</param>
    public sealed record Scope(string Table, string RegistryTable, string KeyColumn, string KeyType = "uuid");

    /// <summary>
    /// The tables measured, each tied to the registry table its rows hang from. Grows with the
    /// generator; a table the generator writes and no scope names is caught by the coverage test.
    /// </summary>
    public static IReadOnlyList<Scope> Scopes { get; } =
    [
        new("features", "features", "id"),
        new("caves", "features", "id"),
        new("cave_entrances", "features", "id"),
        new("feature_hierarchy_edges", "features", "child_id"),
        new("feature_ancestors", "features", "feature_id"),
        new("taggings", "features", "feature_id"),
        new("users", "users", "id"),
        new("user_roles", "users", "user_id"),
        new("user_addresses", "user_addresses", "id"),
        new("user_notification_preferences", "user_notification_preferences", "id", "bigint"),
        new("calendar_feed_tokens", "calendar_feed_tokens", "id"),
        new("api_access_keys", "api_access_keys", "id"),
        new("cavers", "cavers", "id"),
        new("caving_groups", "caving_groups", "id"),
        new("caving_group_memberships", "caving_group_memberships", "id", "bigint"),
        new("permission_groups", "permission_groups", "id"),
        new("permission_group_members", "permission_group_members", "id", "bigint"),
        new("access_entries", "access_entries", "id", "bigint"),
        new("feature_links", "feature_links", "id", "bigint"),
        new("feature_external_ids", "feature_external_ids", "id"),
        new("feature_shares", "feature_shares", "id"),
        new("cave_qr_publications", "cave_qr_publications", "id"),
        new("link_kinds", "link_kinds", "id", "bigint"),
        new("cave_types", "cave_types", "id", "bigint"),
        new("entrance_types", "entrance_types", "id", "bigint"),
        new("rock_types", "rock_types", "id", "bigint"),
        new("feature_types", "feature_types", "id", "bigint"),
        new("cave_surveys", "cave_surveys", "id"),
        new("survey_models", "survey_models", "id"),
        new("survey_sources", "survey_sources", "id"),
        new("cave_depth_places", "cave_depth_places", "id"),
        new("cave_level_bands", "cave_level_bands", "id"),
        new("documents", "documents", "id"),
        new("document_versions", "document_versions", "id"),
        new("files", "files", "id"),
        new("trip_logs", "trip_logs", "id"),
        new("trip_log_participants", "trip_logs", "trip_log_id"),
        new("trip_invitations", "trip_logs", "trip_log_id"),
        new("trip_teams", "trip_logs", "trip_log_id"),
        new("trip_checklist_ticks", "trip_logs", "trip_log_id"),
        new("trip_party_numbers", "trip_logs", "trip_log_id"),
        new("res_links", "res_links", "id"),
        new("res_link_members", "res_links", "res_link_id"),
        new("expeditions", "expeditions", "id"),
        new("expedition_trips", "expeditions", "expedition_id"),
        new("expedition_roster", "expeditions", "expedition_id"),
        new("events", "events", "id"),
        new("checklists", "checklists", "id"),
        new("checklist_items", "checklists", "checklist_id"),
        new("trip_types", "trip_types", "id", "bigint"),
        new("trip_type_schemas", "trip_types", "trip_type_id", "bigint"),
        new("trip_participant_roles", "trip_participant_roles", "id", "bigint"),
        new("expedition_roster_roles", "expedition_roster_roles", "id", "bigint"),
        new("trip_tracking", "trip_logs", "trip_log_id"),
        new("trip_tracking_participants", "trip_logs", "trip_log_id"),
        new("trip_tracking_shares", "trip_logs", "trip_log_id"),
        new("trip_position_events", "trip_logs", "trip_log_id"),
        new("res_link_relation_types", "res_link_relation_types", "id", "bigint"),
        new("map_views", "map_views", "id"),
        new("saved_filters", "saved_filters", "id"),
        new("report_templates", "report_templates", "id"),
        new("cave_potential_models", "cave_potential_models", "id"),
        new("caving_group_announcements", "caving_group_announcements", "id"),
        new("document_comments", "documents", "document_id"),
        new("photo_details", "documents", "document_id"),
        new("attachments", "files", "file_id"),
        new("cabinets", "cabinets", "id"),
        new("cabinet_documents", "cabinets", "cabinet_id"),
        new("albums", "albums", "id"),
        new("album_items", "albums", "album_id"),
        new("album_shares", "albums", "album_id"),
        new("feature_sets", "feature_sets", "id"),
        new("feature_set_members", "feature_sets", "feature_set_id"),
        new("document_types", "document_types", "id", "bigint"),
        new("document_type_schemas", "document_types", "document_type_id", "bigint"),
        new("upload_batches", "upload_batches", "id"),
        new("upload_batch_items", "upload_batches", "upload_batch_id"),
        new("geofiles", "geofiles", "id"),
        new("geofile_import_sessions", "geofile_import_sessions", "id"),
        new("georeferenced_maps", "georeferenced_maps", "id"),
        new("raster_maps", "raster_maps", "id"),
        new("photo_import_sessions", "photo_import_sessions", "id"),
        new("trip_import_sessions", "trip_import_sessions", "id"),
        new("speleoloc_import_sessions", "speleoloc_import_sessions", "id"),
        new("map_layers", "map_layers", "id", "bigint"),
        new("import_batches", "import_batches", "id"),
        new("import_batch_items", "import_batches", "import_batch_id"),
        new("survey_uploads", "survey_uploads", "id"),
        new("survey_upload_files", "survey_uploads", "survey_upload_id"),
        new("survey_upload_public_links", "survey_upload_public_links", "id"),
        new("user_survey_upload_preferences", "user_survey_upload_preferences", "user_id"),
        new("sync_sets", "sync_sets", "id"),
        new("sync_set_members", "sync_sets", "sync_set_id"),
        new("trip_recordings", "trip_recordings", "id"),
        new("trip_recording_points", "trip_recordings", "recording_id"),
        new("device_persons", "device_persons", "device_user_id"),
        new("processing_profiles", "processing_profiles", "id"),
        new("user_scan_profile_choices", "users", "user_id"),
        new("term_rule_sets", "term_rule_sets", "id"),
        new("terrain_builds", "terrain_builds", "id"),
        new("terrain_build_sources", "terrain_builds", "terrain_build_id"),
        new("terrain_derivative_layers", "terrain_derivative_layers", "id"),
        new("account_data_exports", "account_data_exports", "id"),
    ];

    public static async Task<IReadOnlyList<TestDataTableCoverage>> MeasureAsync(
        SilexGisDbContext db, Guid runId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var columnsByTable = await ColumnsAsync(db, [.. Scopes.Select(s => s.Table).Distinct()], ct);
        var report = new List<TestDataTableCoverage>();
        foreach (var scope in Scopes)
        {
            if (!columnsByTable.TryGetValue(scope.Table, out var columns) || !columns.Contains(scope.KeyColumn))
            {
                continue;
            }

            report.Add(await MeasureTableAsync(db, runId, scope, columns, ct));
        }

        return report;
    }

    private static async Task<TestDataTableCoverage> MeasureTableAsync(
        SilexGisDbContext db, Guid runId, Scope scope, IReadOnlyList<string> columns, CancellationToken ct)
    {
        // Identifiers come from information_schema, never from a caller, and are quoted besides.
        var select = new StringBuilder("SELECT count(*)");
        foreach (var column in columns)
        {
            select.Append(", count(").Append(Quote(column)).Append(')');
        }

        select.Append(" FROM ").Append(Quote(scope.Table))
            // The registry's text id is cast, never the table's uuid key: a cast key cannot use the
            // key's index, and every scope would read its whole table to count one run's rows.
            .Append(" WHERE ").Append(Quote(scope.KeyColumn)).Append(" IN (")
            .Append("SELECT row_id::").Append(scope.KeyType is "bigint" ? "bigint" : "uuid")
            .Append(" FROM test_data_rows WHERE run_id = @run AND table_name = @registry)");

        await using var command = await CommandAsync(db, ct);
        command.CommandText = select.ToString();
        command.Parameters.Add(new NpgsqlParameter("run", NpgsqlDbType.Uuid) { Value = runId });
        command.Parameters.Add(new NpgsqlParameter("registry", NpgsqlDbType.Text) { Value = scope.RegistryTable });
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        var rows = reader.GetInt64(0);
        var measured = columns.Select((c, i) => new TestDataColumnCoverage(c, reader.GetInt64(i + 1))).ToList();
        return new TestDataTableCoverage(scope.Table, rows, measured);
    }

    /// <summary>The columns of each table, in their order.</summary>
    private static async Task<Dictionary<string, IReadOnlyList<string>>> ColumnsAsync(
        SilexGisDbContext db, string[] tables, CancellationToken ct)
    {
        await using var command = await CommandAsync(db, ct);
        command.CommandText = """
            SELECT table_name, column_name FROM information_schema.columns
            WHERE table_schema = current_schema() AND table_name = ANY(@tables)
              AND is_generated = 'NEVER'
            ORDER BY table_name, ordinal_position
            """;
        command.Parameters.Add(new NpgsqlParameter("tables", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = tables });
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                var table = reader.GetString(0);
                if (!result.TryGetValue(table, out var list))
                {
                    result[table] = list = [];
                }

                list.Add(reader.GetString(1));
            }
        }

        return result.ToDictionary(p => p.Key, p => (IReadOnlyList<string>)p.Value, StringComparer.Ordinal);
    }

    private static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private static async Task<DbCommand> CommandAsync(SilexGisDbContext db, CancellationToken ct)
    {
        var connection = db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync(ct);
        }

        return connection.CreateCommand();
    }
}
