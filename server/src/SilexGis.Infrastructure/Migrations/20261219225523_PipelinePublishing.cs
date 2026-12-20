using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SilexGis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PipelinePublishing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid[]>(
                name: "covered_caves",
                table: "pipeline_runs",
                type: "uuid[]",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "release_id",
                table: "pipeline_runs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "auto_publish_by",
                table: "pipeline_projects",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string[]>(
                name: "auto_publish_powers",
                table: "pipeline_projects",
                type: "text[]",
                nullable: false,
                defaultValueSql: "'{}'::text[]");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "auto_publish_since",
                table: "pipeline_projects",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "publish_arrival_notified_at",
                table: "pipeline_projects",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<short>(
                name: "publish_mode",
                table: "pipeline_projects",
                type: "smallint",
                nullable: false,
                defaultValue: (short)0);

            migrationBuilder.AddColumn<string>(
                name: "publish_paused_code",
                table: "pipeline_projects",
                type: "character varying(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "publish_paused_since",
                table: "pipeline_projects",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "cave_feature_id",
                table: "geofiles",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "cave_watches",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    cave_feature_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cave_watches", x => new { x.user_id, x.cave_feature_id });
                    table.ForeignKey(
                        name: "fk_cave_watches_caves_cave_feature_id",
                        column: x => x.cave_feature_id,
                        principalTable: "caves",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_cave_watches_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "pipeline_project_targets",
                columns: table => new
                {
                    pipeline_project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    target_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    cave_feature_id = table.Column<Guid>(type: "uuid", nullable: true),
                    cave_survey_id = table.Column<Guid>(type: "uuid", nullable: true),
                    bound_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pipeline_project_targets", x => new { x.pipeline_project_id, x.target_id });
                    table.ForeignKey(
                        name: "fk_pipeline_project_targets_cave_surveys_cave_survey_id",
                        column: x => x.cave_survey_id,
                        principalTable: "cave_surveys",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_pipeline_project_targets_caves_cave_feature_id",
                        column: x => x.cave_feature_id,
                        principalTable: "caves",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_pipeline_project_targets_pipeline_projects_pipeline_project",
                        column: x => x.pipeline_project_id,
                        principalTable: "pipeline_projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pipeline_project_targets_users_bound_by",
                        column: x => x.bound_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "pipeline_releases",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    pipeline_project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<int>(type: "integer", nullable: false),
                    run_id = table.Column<Guid>(type: "uuid", nullable: true),
                    covered_caves = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    source_ref = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: false),
                    commit_sha = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    commit_time = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    definition_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    definition_source = table.Column<short>(type: "smallint", nullable: false),
                    template = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    tools = table.Column<string>(type: "jsonb", nullable: false),
                    figures = table.Column<string>(type: "jsonb", nullable: false),
                    missing = table.Column<string>(type: "jsonb", nullable: false),
                    origin = table.Column<short>(type: "smallint", nullable: false),
                    archive_only = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pipeline_releases", x => x.id);
                    table.ForeignKey(
                        name: "fk_pipeline_releases_pipeline_projects_pipeline_project_id",
                        column: x => x.pipeline_project_id,
                        principalTable: "pipeline_projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pipeline_releases_pipeline_runs_run_id",
                        column: x => x.run_id,
                        principalTable: "pipeline_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "pipeline_publications",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    pipeline_project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    stage = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    number = table.Column<int>(type: "integer", nullable: false),
                    pipeline_release_id = table.Column<Guid>(type: "uuid", nullable: false),
                    previous_release_id = table.Column<Guid>(type: "uuid", nullable: true),
                    targets = table.Column<string[]>(type: "character varying(40)[]", nullable: false),
                    covered_caves = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    kind = table.Column<short>(type: "smallint", nullable: false),
                    mode = table.Column<short>(type: "smallint", nullable: false),
                    published_by = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<short>(type: "smallint", nullable: false),
                    error_code = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    acknowledged = table.Column<string[]>(type: "text[]", nullable: false),
                    staged = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'[]'::jsonb"),
                    result = table.Column<string>(type: "jsonb", nullable: false),
                    job_id = table.Column<long>(type: "bigint", nullable: true),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pipeline_publications", x => x.id);
                    table.ForeignKey(
                        name: "fk_pipeline_publications_pipeline_projects_pipeline_project_id",
                        column: x => x.pipeline_project_id,
                        principalTable: "pipeline_projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pipeline_publications_pipeline_releases_pipeline_release_id",
                        column: x => x.pipeline_release_id,
                        principalTable: "pipeline_releases",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_pipeline_publications_pipeline_releases_previous_release_id",
                        column: x => x.previous_release_id,
                        principalTable: "pipeline_releases",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_pipeline_publications_users_published_by",
                        column: x => x.published_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "pipeline_release_outputs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    pipeline_release_id = table.Column<Guid>(type: "uuid", nullable: false),
                    target_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    output_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    export = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    path = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    size_bytes = table.Column<long>(type: "bigint", nullable: false),
                    part = table.Column<short>(type: "smallint", nullable: false),
                    publish = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pipeline_release_outputs", x => x.id);
                    table.ForeignKey(
                        name: "fk_pipeline_release_outputs_pipeline_releases_pipeline_release",
                        column: x => x.pipeline_release_id,
                        principalTable: "pipeline_releases",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "pipeline_slots",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    pipeline_project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    target_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    output_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    role = table.Column<short>(type: "smallint", nullable: false),
                    cave_feature_id = table.Column<Guid>(type: "uuid", nullable: false),
                    survey_model_id = table.Column<Guid>(type: "uuid", nullable: true),
                    document_id = table.Column<Guid>(type: "uuid", nullable: true),
                    georeferenced_map_id = table.Column<Guid>(type: "uuid", nullable: true),
                    geofile_id = table.Column<Guid>(type: "uuid", nullable: true),
                    last_release_id = table.Column<Guid>(type: "uuid", nullable: true),
                    last_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    last_publication_id = table.Column<Guid>(type: "uuid", nullable: true),
                    retired_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pipeline_slots", x => x.id);
                    table.CheckConstraint("ck_pipeline_slots_entity_matches_role", "role IN (0, 1, 2, 3) AND num_nonnulls(survey_model_id, document_id, georeferenced_map_id, geofile_id) <= 1 AND (survey_model_id IS NULL OR role = 0) AND (document_id IS NULL OR role = 1) AND (georeferenced_map_id IS NULL OR role = 2) AND (geofile_id IS NULL OR role = 3)");
                    table.ForeignKey(
                        name: "fk_pipeline_slots_caves_cave_feature_id",
                        column: x => x.cave_feature_id,
                        principalTable: "caves",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pipeline_slots_documents_document_id",
                        column: x => x.document_id,
                        principalTable: "documents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_pipeline_slots_geofiles_geofile_id",
                        column: x => x.geofile_id,
                        principalTable: "geofiles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_pipeline_slots_georeferenced_maps_georeferenced_map_id",
                        column: x => x.georeferenced_map_id,
                        principalTable: "georeferenced_maps",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_pipeline_slots_pipeline_projects_pipeline_project_id",
                        column: x => x.pipeline_project_id,
                        principalTable: "pipeline_projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pipeline_slots_pipeline_publications_last_publication_id",
                        column: x => x.last_publication_id,
                        principalTable: "pipeline_publications",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_pipeline_slots_pipeline_releases_last_release_id",
                        column: x => x.last_release_id,
                        principalTable: "pipeline_releases",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_pipeline_slots_survey_models_survey_model_id",
                        column: x => x.survey_model_id,
                        principalTable: "survey_models",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "pipeline_stages",
                columns: table => new
                {
                    pipeline_project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    cave_feature_id = table.Column<Guid>(type: "uuid", nullable: false),
                    pipeline_release_id = table.Column<Guid>(type: "uuid", nullable: false),
                    pipeline_publication_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pipeline_stages", x => new { x.pipeline_project_id, x.name });
                    table.ForeignKey(
                        name: "fk_pipeline_stages_caves_cave_feature_id",
                        column: x => x.cave_feature_id,
                        principalTable: "caves",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pipeline_stages_pipeline_projects_pipeline_project_id",
                        column: x => x.pipeline_project_id,
                        principalTable: "pipeline_projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pipeline_stages_pipeline_publications_pipeline_publication_",
                        column: x => x.pipeline_publication_id,
                        principalTable: "pipeline_publications",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_pipeline_stages_pipeline_releases_pipeline_release_id",
                        column: x => x.pipeline_release_id,
                        principalTable: "pipeline_releases",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "pipeline_publication_outputs",
                columns: table => new
                {
                    pipeline_publication_id = table.Column<Guid>(type: "uuid", nullable: false),
                    target_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    output_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    role = table.Column<short>(type: "smallint", nullable: false),
                    outcome = table.Column<short>(type: "smallint", nullable: false),
                    code = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    pipeline_slot_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pipeline_publication_outputs", x => new { x.pipeline_publication_id, x.target_id, x.output_id, x.role });
                    table.ForeignKey(
                        name: "fk_pipeline_publication_outputs_pipeline_publications_pipeline",
                        column: x => x.pipeline_publication_id,
                        principalTable: "pipeline_publications",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pipeline_publication_outputs_pipeline_slots_pipeline_slot_id",
                        column: x => x.pipeline_slot_id,
                        principalTable: "pipeline_slots",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_runs_release_id",
                table: "pipeline_runs",
                column: "release_id");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_projects_auto_publish_by",
                table: "pipeline_projects",
                column: "auto_publish_by");

            migrationBuilder.CreateIndex(
                name: "ix_geofiles_cave_feature_id",
                table: "geofiles",
                column: "cave_feature_id");

            migrationBuilder.CreateIndex(
                name: "ix_cave_watches_cave_feature_id",
                table: "cave_watches",
                column: "cave_feature_id");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_project_targets_bound_by",
                table: "pipeline_project_targets",
                column: "bound_by");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_project_targets_cave_feature_id",
                table: "pipeline_project_targets",
                column: "cave_feature_id");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_project_targets_cave_survey_id",
                table: "pipeline_project_targets",
                column: "cave_survey_id");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_publication_outputs_slot_id",
                table: "pipeline_publication_outputs",
                column: "pipeline_slot_id");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_publications_previous_release_id",
                table: "pipeline_publications",
                column: "previous_release_id");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_publications_published_by",
                table: "pipeline_publications",
                column: "published_by");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_publications_release_id",
                table: "pipeline_publications",
                column: "pipeline_release_id");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_publications_targets",
                table: "pipeline_publications",
                column: "targets")
                .Annotation("Npgsql:IndexMethod", "gin");

            migrationBuilder.CreateIndex(
                name: "ux_pipeline_publications_one_applying",
                table: "pipeline_publications",
                column: "pipeline_project_id",
                unique: true,
                filter: "status = 0");

            migrationBuilder.CreateIndex(
                name: "ux_pipeline_publications_project_stage_number",
                table: "pipeline_publications",
                columns: new[] { "pipeline_project_id", "stage", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_release_outputs_sha256",
                table: "pipeline_release_outputs",
                column: "sha256");

            migrationBuilder.CreateIndex(
                name: "ux_pipeline_release_outputs_file",
                table: "pipeline_release_outputs",
                columns: new[] { "pipeline_release_id", "target_id", "output_id", "part" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_releases_project_created",
                table: "pipeline_releases",
                columns: new[] { "pipeline_project_id", "created_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_releases_run_id",
                table: "pipeline_releases",
                column: "run_id");

            migrationBuilder.CreateIndex(
                name: "ux_pipeline_releases_project_number",
                table: "pipeline_releases",
                columns: new[] { "pipeline_project_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_slots_cave_feature_id",
                table: "pipeline_slots",
                column: "cave_feature_id");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_slots_document_id",
                table: "pipeline_slots",
                column: "document_id");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_slots_geofile_id",
                table: "pipeline_slots",
                column: "geofile_id");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_slots_georeferenced_map_id",
                table: "pipeline_slots",
                column: "georeferenced_map_id");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_slots_last_publication_id",
                table: "pipeline_slots",
                column: "last_publication_id");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_slots_last_release_id",
                table: "pipeline_slots",
                column: "last_release_id");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_slots_project_id",
                table: "pipeline_slots",
                column: "pipeline_project_id");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_slots_survey_model_id",
                table: "pipeline_slots",
                column: "survey_model_id");

            migrationBuilder.CreateIndex(
                name: "ux_pipeline_slots_live_key",
                table: "pipeline_slots",
                columns: new[] { "pipeline_project_id", "target_id", "output_id", "role" },
                unique: true,
                filter: "retired_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_stages_cave_feature_id",
                table: "pipeline_stages",
                column: "cave_feature_id");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_stages_publication_id",
                table: "pipeline_stages",
                column: "pipeline_publication_id");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_stages_release_id",
                table: "pipeline_stages",
                column: "pipeline_release_id");

            migrationBuilder.AddForeignKey(
                name: "fk_geofiles_caves_cave_feature_id",
                table: "geofiles",
                column: "cave_feature_id",
                principalTable: "caves",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "fk_pipeline_projects_users_auto_publish_by",
                table: "pipeline_projects",
                column: "auto_publish_by",
                principalTable: "users",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "fk_pipeline_runs_pipeline_releases_release_id",
                table: "pipeline_runs",
                column: "release_id",
                principalTable: "pipeline_releases",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_geofiles_caves_cave_feature_id",
                table: "geofiles");

            migrationBuilder.DropForeignKey(
                name: "fk_pipeline_projects_users_auto_publish_by",
                table: "pipeline_projects");

            migrationBuilder.DropForeignKey(
                name: "fk_pipeline_runs_pipeline_releases_release_id",
                table: "pipeline_runs");

            migrationBuilder.DropTable(
                name: "cave_watches");

            migrationBuilder.DropTable(
                name: "pipeline_project_targets");

            migrationBuilder.DropTable(
                name: "pipeline_publication_outputs");

            migrationBuilder.DropTable(
                name: "pipeline_release_outputs");

            migrationBuilder.DropTable(
                name: "pipeline_stages");

            migrationBuilder.DropTable(
                name: "pipeline_slots");

            migrationBuilder.DropTable(
                name: "pipeline_publications");

            migrationBuilder.DropTable(
                name: "pipeline_releases");

            migrationBuilder.DropIndex(
                name: "ix_pipeline_runs_release_id",
                table: "pipeline_runs");

            migrationBuilder.DropIndex(
                name: "ix_pipeline_projects_auto_publish_by",
                table: "pipeline_projects");

            migrationBuilder.DropIndex(
                name: "ix_geofiles_cave_feature_id",
                table: "geofiles");

            migrationBuilder.DropColumn(
                name: "covered_caves",
                table: "pipeline_runs");

            migrationBuilder.DropColumn(
                name: "release_id",
                table: "pipeline_runs");

            migrationBuilder.DropColumn(
                name: "auto_publish_by",
                table: "pipeline_projects");

            migrationBuilder.DropColumn(
                name: "auto_publish_powers",
                table: "pipeline_projects");

            migrationBuilder.DropColumn(
                name: "auto_publish_since",
                table: "pipeline_projects");

            migrationBuilder.DropColumn(
                name: "publish_arrival_notified_at",
                table: "pipeline_projects");

            migrationBuilder.DropColumn(
                name: "publish_mode",
                table: "pipeline_projects");

            migrationBuilder.DropColumn(
                name: "publish_paused_code",
                table: "pipeline_projects");

            migrationBuilder.DropColumn(
                name: "publish_paused_since",
                table: "pipeline_projects");

            migrationBuilder.DropColumn(
                name: "cave_feature_id",
                table: "geofiles");
        }
    }
}
