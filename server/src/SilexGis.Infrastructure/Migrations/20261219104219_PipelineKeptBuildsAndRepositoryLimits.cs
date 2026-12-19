using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SilexGis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PipelineKeptBuildsAndRepositoryLimits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_storage_alert_states_limit_kind",
                table: "storage_alert_states");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "kept_at",
                table: "pipeline_runs",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "kept_by",
                table: "pipeline_runs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "kept_note",
                table: "pipeline_runs",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "store_max_bytes",
                table: "pipeline_projects",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "pipeline_project_store_states",
                columns: table => new
                {
                    pipeline_project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    level = table.Column<short>(type: "smallint", nullable: false),
                    changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pipeline_project_store_states", x => x.pipeline_project_id);
                    table.CheckConstraint("ck_pipeline_project_store_states_level", "level >= 0 AND level <= 3");
                    table.ForeignKey(
                        name: "fk_pipeline_project_store_states_pipeline_projects_pipeline_pr",
                        column: x => x.pipeline_project_id,
                        principalTable: "pipeline_projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_storage_alert_states_limit_kind",
                table: "storage_alert_states",
                sql: "limit_kind >= 0 AND limit_kind <= 5");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_runs_kept",
                table: "pipeline_runs",
                column: "pipeline_project_id",
                filter: "kept_at IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "pipeline_project_store_states");

            migrationBuilder.DropCheckConstraint(
                name: "ck_storage_alert_states_limit_kind",
                table: "storage_alert_states");

            migrationBuilder.DropIndex(
                name: "ix_pipeline_runs_kept",
                table: "pipeline_runs");

            migrationBuilder.DropColumn(
                name: "kept_at",
                table: "pipeline_runs");

            migrationBuilder.DropColumn(
                name: "kept_by",
                table: "pipeline_runs");

            migrationBuilder.DropColumn(
                name: "kept_note",
                table: "pipeline_runs");

            migrationBuilder.DropColumn(
                name: "store_max_bytes",
                table: "pipeline_projects");

            migrationBuilder.AddCheckConstraint(
                name: "ck_storage_alert_states_limit_kind",
                table: "storage_alert_states",
                sql: "limit_kind >= 0 AND limit_kind <= 4");
        }
    }
}
