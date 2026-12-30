// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Entities;
using SilexGis.Domain.ResLinks;

namespace SilexGis.Domain.TestData;

/// <summary>The kinds of content an administrator is told an installation already holds.</summary>
public enum TestDataContentKind
{
    Caves,

    /// <summary>Entrances, springs, areas and every other place on the map that is not a cave.</summary>
    Places,

    Trips,

    /// <summary>Camps, events and announcements.</summary>
    Gatherings,

    /// <summary>The list of cavers, the clubs and the people phones have sent.</summary>
    People,

    /// <summary>Documents, photographs, and the shelves and albums they are kept in.</summary>
    Documents,

    /// <summary>Map files, georeferenced and raster maps.</summary>
    Maps,

    Surveys,

    /// <summary>Links, saved searches and views, checklists, templates and unfinished imports.</summary>
    Other,
}

/// <summary>A table whose rows are content that stands on its own.</summary>
/// <param name="Kind">What the administrator is told it is.</param>
/// <param name="KeyColumn">The column a run lists the table's rows by.</param>
/// <param name="Only">
/// An SQL condition on the row, named <c>d</c>, leaving out what the installation ships with or
/// works out by itself; null when every row is somebody's.
/// </param>
public sealed record TestDataContentTable(TestDataContentKind Kind, string Table, string KeyColumn = "id", string? Only = null);

/// <summary>
/// What counts as data already in an installation when somebody is about to generate test data
/// beside it, table by table. Every table of the schema is either counted or named here with the
/// reason it is not, and a test compares the two lists with the schema, so a new kind of content
/// cannot be left out of the question without somebody saying so.
/// </summary>
/// <remarks>
/// One rule decides: a row is counted when it stands on its own. What only exists as part of
/// something counted — an entrance's position, a trip's roster, a document's versions — is not
/// counted a second time, and neither is what the application derives, logs or is configured with.
/// Rows a test-data run wrote are never counted; they are recognised by the runs' own registry.
/// </remarks>
public static class TestDataContent
{
    private const string NotShipped = "NOT d.is_seeded";

    public static IReadOnlyList<TestDataContentTable> Counted { get; } =
    [
        new(TestDataContentKind.Caves, "features", Only: $"d.kind = {(short)FeatureKind.Cave}"),
        // Not the centrelines: those are drawn from a survey, which is counted.
        new(TestDataContentKind.Places, "features", Only: $"d.kind IN ({(short)FeatureKind.Generic}, {(short)FeatureKind.CaveEntrance})"),
        new(TestDataContentKind.Trips, "trip_logs"),
        new(TestDataContentKind.Trips, "trip_recordings"),
        new(TestDataContentKind.Gatherings, "expeditions"),
        new(TestDataContentKind.Gatherings, "events"),
        new(TestDataContentKind.Gatherings, "caving_group_announcements"),
        // Not the card every account gets for itself: the first administrator has one from the first start.
        new(TestDataContentKind.People, "cavers", Only: "d.user_id IS NULL"),
        new(TestDataContentKind.People, "caving_groups"),
        new(TestDataContentKind.People, "device_persons", "device_user_id"),
        new(TestDataContentKind.Documents, "documents"),
        new(TestDataContentKind.Documents, "cabinets"),
        new(TestDataContentKind.Documents, "albums"),
        new(TestDataContentKind.Maps, "geofiles"),
        new(TestDataContentKind.Maps, "georeferenced_maps"),
        new(TestDataContentKind.Maps, "raster_maps"),
        new(TestDataContentKind.Surveys, "survey_models"),
        new(TestDataContentKind.Surveys, "cave_surveys"),
        new(TestDataContentKind.Surveys, "survey_uploads"),
        new(TestDataContentKind.Surveys, "pipeline_projects"),
        new(TestDataContentKind.Surveys, "git_hosted_repositories", "name"),
        // A link that only says what a trip was about is part of the trip.
        new(TestDataContentKind.Other, "res_links", Only:
            "NOT EXISTS (SELECT 1 FROM res_link_relation_types t WHERE t.id = d.relation_type_id AND t.code IN ("
            + string.Join(", ", ResLinkRelationTypeSeeds.TripRoleCodes.Select(c => $"'{c}'")) + "))"),
        new(TestDataContentKind.Other, "feature_links"),
        new(TestDataContentKind.Other, "feature_sets"),
        new(TestDataContentKind.Other, "map_views"),
        new(TestDataContentKind.Other, "saved_filters"),
        new(TestDataContentKind.Other, "cave_potential_models"),
        new(TestDataContentKind.Other, "sync_sets"),
        new(TestDataContentKind.Other, "checklists", Only: NotShipped),
        new(TestDataContentKind.Other, "term_rule_sets", Only: NotShipped),
        new(TestDataContentKind.Other, "processing_profiles", Only: $"d.origin <> '{ProcessingProfileOrigins.BuiltIn}'"),
        new(TestDataContentKind.Other, "report_templates"),
        new(TestDataContentKind.Other, "pipeline_templates"),
        // An upload somebody has read in and not finished reviewing exists nowhere else yet.
        new(TestDataContentKind.Other, "geofile_import_sessions"),
        new(TestDataContentKind.Other, "photo_import_sessions"),
        new(TestDataContentKind.Other, "trip_import_sessions"),
        new(TestDataContentKind.Other, "speleoloc_import_sessions"),
    ];

    private const string PartOf = "part of a row that is counted";
    private const string Derived = "worked out by the application from rows that are counted";
    private const string Configured = "how the installation is set up, not what was recorded in it";
    private const string Vocabulary = "the words the forms offer; what uses one is counted";
    private const string Account = "an account and its own settings: every installation has at least one, and who may sign in is not content";
    private const string Logged = "the application's own record of what happened, or work in passing";

    /// <summary>Every other table, with why its rows are not counted.</summary>
    public static IReadOnlyDictionary<string, string> NotCounted { get; } = new Dictionary<string, string>(
        Because(PartOf,
            "caves", "cave_entrances", "feature_hierarchy_edges", "taggings", "feature_external_ids", "feature_shares",
            "cave_qr_publications", "cave_depth_places", "cave_level_bands", "survey_sources", "trip_log_participants",
            "trip_invitations", "trip_teams", "trip_tracking", "trip_tracking_shares", "trip_tracking_participants",
            "trip_position_events", "trip_checklist_ticks", "trip_party_numbers", "trip_recording_points", "checklist_items",
            "expedition_trips", "expedition_roster", "res_link_members", "caving_group_memberships", "document_versions",
            "files", "document_comments", "cabinet_documents", "attachments", "album_items", "album_shares", "photo_details",
            "feature_set_members", "sync_set_members", "survey_upload_files", "survey_upload_public_links",
            "git_hosted_repository_caves", "pipeline_project_targets", "pipeline_shares", "pipeline_share_items",
            "pipeline_station_bindings", "pipeline_project_scans", "pipeline_joins", "pipeline_join_stations",
            "pipeline_saved_documents", "upload_batches", "upload_batch_items")
        .Concat(Because(Derived,
            "feature_ancestors", "centerlines", "survey_stations", "survey_shots", "survey_lrud", "survey_topology",
            "survey_topology_references", "survey_compilations", "survey_compilation_loops", "karst_analyses",
            "analysis_results", "terrain_flow_results", "terrain_searches", "terrain_candidates",
            "cave_potential_results", "document_pages", "geofile_features", "scan_artifacts", "scan_step_runs", "scan_comparisons",
            "pipeline_runs", "pipeline_step_runs", "pipeline_step_attempts", "pipeline_step_logs", "pipeline_artefacts",
            "pipeline_releases", "pipeline_release_outputs", "pipeline_publications", "pipeline_publication_outputs",
            "pipeline_stages", "pipeline_stage_moves", "pipeline_slots", "pipeline_events", "pipeline_data_states", "pipeline_survey_people",
            "pipeline_survey_sessions", "pipeline_survey_session_people", "flyby_renders", "flyby_render_files",
            "trip_attentions"))
        .Concat(Because(Configured,
            "app_settings", "message_templates", "map_layers", "terrain_builds", "terrain_build_sources",
            "terrain_build_rasters", "terrain_derivative_layers", "terrain_derivative_rasters", "scan_step_defaults",
            "render_nodes", "pipeline_workers", "pipeline_webhook_endpoints", "permission_groups",
            "permission_group_members", "access_entries", "text_search_languages", "git_server_state", "roles",
            "role_claims", "OpenIddictApplications", "OpenIddictScopes"))
        .Concat(Because(Vocabulary,
            "tags", "link_kinds", "cave_types", "entrance_types", "rock_types", "feature_types", "document_types",
            "document_type_schemas", "trip_types", "trip_type_schemas", "trip_participant_roles",
            "expedition_roster_roles", "res_link_relation_types"))
        .Concat(Because(Account,
            "users", "user_roles", "user_claims", "user_logins", "user_tokens", "user_addresses",
            "user_notification_preferences", "user_survey_upload_preferences", "user_scan_profile_choices",
            "calendar_feed_tokens", "api_access_keys", "cave_watches", "git_accounts", "git_tokens",
            "account_data_exports", "OpenIddictAuthorizations", "OpenIddictTokens"))
        .Concat(Because(Logged,
            "audit_log", "audit_geometry_values", "file_access_log", "activity_operations", "activity_contexts",
            "activity_sessions", "activity_events", "activity_errors", "processing_jobs", "notifications",
            "notification_deliveries", "import_batches", "import_batch_items", "upload_sessions",
            "duplicate_upload_records", "sync_link_removals", "sync_survey_model_removals", "storage_alert_states",
            "storage_report_snapshots", "pipeline_project_store_states", "pipeline_worker_tasks",
            "pipeline_webhook_deliveries", "test_data_runs", "test_data_rows")),
        StringComparer.Ordinal);

    private static IEnumerable<KeyValuePair<string, string>> Because(string reason, params string[] tables) =>
        tables.Select(t => KeyValuePair.Create(t, reason));
}
