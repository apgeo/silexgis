using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace SilexGis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PipelineJoins : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "join_change_set",
                table: "pipeline_runs",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "join_id",
                table: "pipeline_runs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "join_trial",
                table: "pipeline_runs",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "pipeline_joins",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    pipeline_project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    survey_upload_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_by = table.Column<Guid>(type: "uuid", nullable: false),
                    state = table.Column<short>(type: "smallint", nullable: false),
                    base_ref = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    base_sha = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    target_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    base_run_id = table.Column<Guid>(type: "uuid", nullable: true),
                    request = table.Column<string>(type: "jsonb", nullable: true),
                    request_version = table.Column<int>(type: "integer", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    summary = table.Column<string>(type: "jsonb", nullable: true),
                    change_set_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    change_set_revision = table.Column<int>(type: "integer", nullable: true),
                    error_code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    prepared_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pipeline_joins", x => x.id);
                    table.ForeignKey(
                        name: "fk_pipeline_joins_pipeline_projects_pipeline_project_id",
                        column: x => x.pipeline_project_id,
                        principalTable: "pipeline_projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pipeline_joins_pipeline_runs_base_run_id",
                        column: x => x.base_run_id,
                        principalTable: "pipeline_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_pipeline_joins_survey_uploads_survey_upload_id",
                        column: x => x.survey_upload_id,
                        principalTable: "survey_uploads",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pipeline_joins_users_requested_by",
                        column: x => x.requested_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "pipeline_join_stations",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    join_id = table.Column<Guid>(type: "uuid", nullable: false),
                    side = table.Column<short>(type: "smallint", nullable: false),
                    name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    path = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    file = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    hint = table.Column<short>(type: "smallint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pipeline_join_stations", x => x.id);
                    table.ForeignKey(
                        name: "fk_pipeline_join_stations_pipeline_joins_join_id",
                        column: x => x.join_id,
                        principalTable: "pipeline_joins",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_runs_join_id",
                table: "pipeline_runs",
                column: "join_id",
                filter: "join_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_join_stations_join_side_id",
                table: "pipeline_join_stations",
                columns: new[] { "join_id", "side", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_join_stations_join_side_path",
                table: "pipeline_join_stations",
                columns: new[] { "join_id", "side", "path" });

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_joins_base_run_id",
                table: "pipeline_joins",
                column: "base_run_id");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_joins_expires_at",
                table: "pipeline_joins",
                column: "expires_at");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_joins_project_requester",
                table: "pipeline_joins",
                columns: new[] { "pipeline_project_id", "requested_by" });

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_joins_requested_by",
                table: "pipeline_joins",
                column: "requested_by");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_joins_survey_upload_id",
                table: "pipeline_joins",
                column: "survey_upload_id");

            migrationBuilder.AddForeignKey(
                name: "fk_pipeline_runs_pipeline_joins_join_id",
                table: "pipeline_runs",
                column: "join_id",
                principalTable: "pipeline_joins",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_pipeline_runs_pipeline_joins_join_id",
                table: "pipeline_runs");

            migrationBuilder.DropTable(
                name: "pipeline_join_stations");

            migrationBuilder.DropTable(
                name: "pipeline_joins");

            migrationBuilder.DropIndex(
                name: "ix_pipeline_runs_join_id",
                table: "pipeline_runs");

            migrationBuilder.DropColumn(
                name: "join_change_set",
                table: "pipeline_runs");

            migrationBuilder.DropColumn(
                name: "join_id",
                table: "pipeline_runs");

            migrationBuilder.DropColumn(
                name: "join_trial",
                table: "pipeline_runs");
        }
    }
}
