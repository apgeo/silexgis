using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SilexGis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PipelineDataOut : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "event_endpoints",
                table: "pipeline_projects",
                type: "jsonb",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "pipeline_data_states",
                columns: table => new
                {
                    pipeline_project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    target_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    status = table.Column<short>(type: "smallint", nullable: false),
                    allowed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    allowed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    error_code = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    pipeline_publication_id = table.Column<Guid>(type: "uuid", nullable: true),
                    sha256 = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: true),
                    filter_model_id = table.Column<Guid>(type: "uuid", nullable: true),
                    filter_model_read_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    read_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    counts = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb"),
                    stations_model_id = table.Column<Guid>(type: "uuid", nullable: true),
                    stations_read_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pipeline_data_states", x => new { x.pipeline_project_id, x.target_id });
                    table.ForeignKey(
                        name: "fk_pipeline_data_states_pipeline_projects_pipeline_project_id",
                        column: x => x.pipeline_project_id,
                        principalTable: "pipeline_projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pipeline_data_states_pipeline_publications_pipeline_publica",
                        column: x => x.pipeline_publication_id,
                        principalTable: "pipeline_publications",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_pipeline_data_states_survey_models_filter_model_id",
                        column: x => x.filter_model_id,
                        principalTable: "survey_models",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_pipeline_data_states_survey_models_stations_model_id",
                        column: x => x.stations_model_id,
                        principalTable: "survey_models",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_pipeline_data_states_users_allowed_by",
                        column: x => x.allowed_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "pipeline_shares",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    pipeline_project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    token_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    token_protected = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    text = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    audience = table.Column<short>(type: "smallint", nullable: false, defaultValue: (short)0),
                    covered_caves = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    opened_by = table.Column<Guid>(type: "uuid", nullable: true),
                    opened_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    revoked_by = table.Column<Guid>(type: "uuid", nullable: true),
                    protected_acknowledged_by = table.Column<Guid>(type: "uuid", nullable: true),
                    protected_acknowledged_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pipeline_shares", x => x.id);
                    table.CheckConstraint("ck_pipeline_shares_acknowledged", "protected_acknowledged_by IS NULL OR protected_acknowledged_at IS NOT NULL");
                    table.CheckConstraint("ck_pipeline_shares_audience", "audience = 0");
                    table.ForeignKey(
                        name: "fk_pipeline_shares_pipeline_projects_pipeline_project_id",
                        column: x => x.pipeline_project_id,
                        principalTable: "pipeline_projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pipeline_shares_users_created_by",
                        column: x => x.created_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_pipeline_shares_users_opened_by",
                        column: x => x.opened_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_pipeline_shares_users_protected_acknowledged_by",
                        column: x => x.protected_acknowledged_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_pipeline_shares_users_revoked_by",
                        column: x => x.revoked_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "pipeline_station_bindings",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    pipeline_project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    target_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    kind = table.Column<short>(type: "smallint", nullable: false),
                    station_name = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    feature_id = table.Column<Guid>(type: "uuid", nullable: true),
                    state = table.Column<short>(type: "smallint", nullable: false),
                    decided_by = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    present = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pipeline_station_bindings", x => x.id);
                    table.ForeignKey(
                        name: "fk_pipeline_station_bindings_features_feature_id",
                        column: x => x.feature_id,
                        principalTable: "features",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_pipeline_station_bindings_pipeline_projects_pipeline_projec",
                        column: x => x.pipeline_project_id,
                        principalTable: "pipeline_projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pipeline_station_bindings_users_decided_by",
                        column: x => x.decided_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "pipeline_survey_people",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    pipeline_project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    given = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    surname = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    caver_id = table.Column<Guid>(type: "uuid", nullable: true),
                    proposed_caver_id = table.Column<Guid>(type: "uuid", nullable: true),
                    match = table.Column<short>(type: "smallint", nullable: false),
                    match_rung = table.Column<short>(type: "smallint", nullable: true),
                    state = table.Column<short>(type: "smallint", nullable: false),
                    decided_by = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    present = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pipeline_survey_people", x => x.id);
                    table.ForeignKey(
                        name: "fk_pipeline_survey_people_cavers_caver_id",
                        column: x => x.caver_id,
                        principalTable: "cavers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_pipeline_survey_people_cavers_proposed_caver_id",
                        column: x => x.proposed_caver_id,
                        principalTable: "cavers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_pipeline_survey_people_pipeline_projects_pipeline_project_id",
                        column: x => x.pipeline_project_id,
                        principalTable: "pipeline_projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pipeline_survey_people_users_decided_by",
                        column: x => x.decided_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "pipeline_survey_sessions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    pipeline_project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    target_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    session_key = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    survey_full_name = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    survey_title = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true),
                    title = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true),
                    topo_date = table.Column<DateOnly>(type: "date", nullable: true),
                    explo_date = table.Column<DateOnly>(type: "date", nullable: true),
                    length_m = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: true),
                    surface_length_m = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: true),
                    duplicate_length_m = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: true),
                    trip_log_id = table.Column<Guid>(type: "uuid", nullable: true),
                    state = table.Column<short>(type: "smallint", nullable: false),
                    decided_by = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    present = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pipeline_survey_sessions", x => x.id);
                    table.ForeignKey(
                        name: "fk_pipeline_survey_sessions_pipeline_projects_pipeline_project",
                        column: x => x.pipeline_project_id,
                        principalTable: "pipeline_projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pipeline_survey_sessions_trip_logs_trip_log_id",
                        column: x => x.trip_log_id,
                        principalTable: "trip_logs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_pipeline_survey_sessions_users_decided_by",
                        column: x => x.decided_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "pipeline_webhook_endpoints",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    url = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    protected_secret = table.Column<string>(type: "text", nullable: false),
                    protected_previous_secret = table.Column<string>(type: "text", nullable: true),
                    previous_secret_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    events = table.Column<string[]>(type: "character varying(40)[]", nullable: false, defaultValueSql: "'{release.published}'::character varying(40)[]"),
                    scope = table.Column<short>(type: "smallint", nullable: false),
                    caving_group_id = table.Column<Guid>(type: "uuid", nullable: true),
                    protected_caves = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    paused_code = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    paused_since = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    consecutive_failures = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    last_success_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_failure_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pipeline_webhook_endpoints", x => x.id);
                    table.CheckConstraint("ck_pipeline_webhook_endpoints_previous_secret", "(protected_previous_secret IS NULL) = (previous_secret_until IS NULL)");
                    table.CheckConstraint("ck_pipeline_webhook_endpoints_scope", "scope IN (0, 1) AND (scope = 0) = (caving_group_id IS NOT NULL)");
                    table.ForeignKey(
                        name: "fk_pipeline_webhook_endpoints_caving_groups_caving_group_id",
                        column: x => x.caving_group_id,
                        principalTable: "caving_groups",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pipeline_webhook_endpoints_users_created_by",
                        column: x => x.created_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_pipeline_webhook_endpoints_users_updated_by",
                        column: x => x.updated_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "pipeline_share_items",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    pipeline_share_id = table.Column<Guid>(type: "uuid", nullable: false),
                    slug = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    position = table.Column<short>(type: "smallint", nullable: false),
                    label = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    target_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    output_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    pipeline_publication_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pipeline_share_items", x => x.id);
                    table.ForeignKey(
                        name: "fk_pipeline_share_items_pipeline_publications_pipeline_publica",
                        column: x => x.pipeline_publication_id,
                        principalTable: "pipeline_publications",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pipeline_share_items_pipeline_shares_pipeline_share_id",
                        column: x => x.pipeline_share_id,
                        principalTable: "pipeline_shares",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "pipeline_survey_session_people",
                columns: table => new
                {
                    pipeline_survey_session_id = table.Column<Guid>(type: "uuid", nullable: false),
                    pipeline_survey_person_id = table.Column<Guid>(type: "uuid", nullable: false),
                    role = table.Column<short>(type: "smallint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pipeline_survey_session_people", x => new { x.pipeline_survey_session_id, x.pipeline_survey_person_id, x.role });
                    table.ForeignKey(
                        name: "fk_pipeline_survey_session_people_pipeline_survey_people_pipel",
                        column: x => x.pipeline_survey_person_id,
                        principalTable: "pipeline_survey_people",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pipeline_survey_session_people_pipeline_survey_sessions_pip",
                        column: x => x.pipeline_survey_session_id,
                        principalTable: "pipeline_survey_sessions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "pipeline_events",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    pipeline_project_id = table.Column<Guid>(type: "uuid", nullable: true),
                    type = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    facts = table.Column<string>(type: "jsonb", nullable: false),
                    endpoint_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    routed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pipeline_events", x => x.id);
                    table.CheckConstraint("ck_pipeline_events_ping", "(type = 'ping') = (pipeline_project_id IS NULL) AND (type = 'ping') = (endpoint_id IS NOT NULL)");
                    table.ForeignKey(
                        name: "fk_pipeline_events_pipeline_projects_pipeline_project_id",
                        column: x => x.pipeline_project_id,
                        principalTable: "pipeline_projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pipeline_events_pipeline_webhook_endpoints_endpoint_id",
                        column: x => x.endpoint_id,
                        principalTable: "pipeline_webhook_endpoints",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "pipeline_webhook_deliveries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    pipeline_event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    pipeline_webhook_endpoint_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<short>(type: "smallint", nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    not_before = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    body = table.Column<string>(type: "text", nullable: true),
                    response_status = table.Column<short>(type: "smallint", nullable: true),
                    error_code = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pipeline_webhook_deliveries", x => x.id);
                    table.ForeignKey(
                        name: "fk_pipeline_webhook_deliveries_pipeline_events_pipeline_event_",
                        column: x => x.pipeline_event_id,
                        principalTable: "pipeline_events",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pipeline_webhook_deliveries_pipeline_webhook_endpoints_pipe",
                        column: x => x.pipeline_webhook_endpoint_id,
                        principalTable: "pipeline_webhook_endpoints",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_data_states_allowed_by",
                table: "pipeline_data_states",
                column: "allowed_by");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_data_states_filter_model_id",
                table: "pipeline_data_states",
                column: "filter_model_id");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_data_states_publication_id",
                table: "pipeline_data_states",
                column: "pipeline_publication_id");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_data_states_stations_model_id",
                table: "pipeline_data_states",
                column: "stations_model_id");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_events_created_at",
                table: "pipeline_events",
                column: "created_at");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_events_endpoint_id",
                table: "pipeline_events",
                column: "endpoint_id");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_events_project_created",
                table: "pipeline_events",
                columns: new[] { "pipeline_project_id", "created_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_events_unrouted",
                table: "pipeline_events",
                column: "id",
                filter: "routed_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_share_items_publication_id",
                table: "pipeline_share_items",
                column: "pipeline_publication_id");

            migrationBuilder.CreateIndex(
                name: "ux_pipeline_share_items_share_slug",
                table: "pipeline_share_items",
                columns: new[] { "pipeline_share_id", "slug" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_shares_created_by",
                table: "pipeline_shares",
                column: "created_by");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_shares_opened_by",
                table: "pipeline_shares",
                column: "opened_by");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_shares_project_id",
                table: "pipeline_shares",
                column: "pipeline_project_id");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_shares_protected_acknowledged_by",
                table: "pipeline_shares",
                column: "protected_acknowledged_by");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_shares_revoked_by",
                table: "pipeline_shares",
                column: "revoked_by");

            migrationBuilder.CreateIndex(
                name: "ux_pipeline_shares_token_hash",
                table: "pipeline_shares",
                column: "token_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_station_bindings_decided_by",
                table: "pipeline_station_bindings",
                column: "decided_by");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_station_bindings_feature_id",
                table: "pipeline_station_bindings",
                column: "feature_id");

            migrationBuilder.CreateIndex(
                name: "ux_pipeline_station_bindings_station",
                table: "pipeline_station_bindings",
                columns: new[] { "pipeline_project_id", "target_id", "kind", "station_name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_survey_people_caver_id",
                table: "pipeline_survey_people",
                column: "caver_id");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_survey_people_decided_by",
                table: "pipeline_survey_people",
                column: "decided_by");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_survey_people_proposed_caver_id",
                table: "pipeline_survey_people",
                column: "proposed_caver_id");

            migrationBuilder.CreateIndex(
                name: "ux_pipeline_survey_people_project_name",
                table: "pipeline_survey_people",
                columns: new[] { "pipeline_project_id", "name_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_survey_session_people_person_id",
                table: "pipeline_survey_session_people",
                column: "pipeline_survey_person_id");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_survey_sessions_date",
                table: "pipeline_survey_sessions",
                columns: new[] { "pipeline_project_id", "target_id", "topo_date" });

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_survey_sessions_decided_by",
                table: "pipeline_survey_sessions",
                column: "decided_by");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_survey_sessions_trip_log_id",
                table: "pipeline_survey_sessions",
                column: "trip_log_id");

            migrationBuilder.CreateIndex(
                name: "ux_pipeline_survey_sessions_key",
                table: "pipeline_survey_sessions",
                columns: new[] { "pipeline_project_id", "target_id", "session_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_webhook_deliveries_due",
                table: "pipeline_webhook_deliveries",
                columns: new[] { "status", "not_before", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_webhook_deliveries_endpoint_created",
                table: "pipeline_webhook_deliveries",
                columns: new[] { "pipeline_webhook_endpoint_id", "created_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ux_pipeline_webhook_deliveries_event_endpoint",
                table: "pipeline_webhook_deliveries",
                columns: new[] { "pipeline_event_id", "pipeline_webhook_endpoint_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_webhook_endpoints_caving_group_id",
                table: "pipeline_webhook_endpoints",
                column: "caving_group_id");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_webhook_endpoints_created_by",
                table: "pipeline_webhook_endpoints",
                column: "created_by");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_webhook_endpoints_updated_by",
                table: "pipeline_webhook_endpoints",
                column: "updated_by");

            migrationBuilder.CreateIndex(
                name: "ux_pipeline_webhook_endpoints_key",
                table: "pipeline_webhook_endpoints",
                column: "key",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "pipeline_data_states");

            migrationBuilder.DropTable(
                name: "pipeline_share_items");

            migrationBuilder.DropTable(
                name: "pipeline_station_bindings");

            migrationBuilder.DropTable(
                name: "pipeline_survey_session_people");

            migrationBuilder.DropTable(
                name: "pipeline_webhook_deliveries");

            migrationBuilder.DropTable(
                name: "pipeline_shares");

            migrationBuilder.DropTable(
                name: "pipeline_survey_people");

            migrationBuilder.DropTable(
                name: "pipeline_survey_sessions");

            migrationBuilder.DropTable(
                name: "pipeline_events");

            migrationBuilder.DropTable(
                name: "pipeline_webhook_endpoints");

            migrationBuilder.DropColumn(
                name: "event_endpoints",
                table: "pipeline_projects");
        }
    }
}
