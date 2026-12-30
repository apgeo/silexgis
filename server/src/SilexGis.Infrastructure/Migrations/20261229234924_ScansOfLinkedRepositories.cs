using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SilexGis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ScansOfLinkedRepositories : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "pipeline_release_id",
                table: "scan_comparisons",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "target_id",
                table: "scan_comparisons",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "pipeline_project_scans",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    pipeline_project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    cave_survey_id = table.Column<Guid>(type: "uuid", nullable: false),
                    target_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    warn_over = table.Column<double>(type: "double precision", nullable: true),
                    from_file = table.Column<bool>(type: "boolean", nullable: false),
                    linked_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pipeline_project_scans", x => x.id);
                    table.ForeignKey(
                        name: "fk_pipeline_project_scans_pipeline_projects_pipeline_project_id",
                        column: x => x.pipeline_project_id,
                        principalTable: "pipeline_projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pipeline_project_scans_users_linked_by",
                        column: x => x.linked_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "ux_scan_comparisons_release_target_scan",
                table: "scan_comparisons",
                columns: new[] { "pipeline_release_id", "target_id", "scan_model_id" },
                unique: true,
                filter: "pipeline_release_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_scan_comparisons_one_survey",
                table: "scan_comparisons",
                sql: "(line_model_id IS NULL) <> (pipeline_release_id IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_scan_comparisons_target",
                table: "scan_comparisons",
                sql: "(target_id IS NULL) = (pipeline_release_id IS NULL)");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_project_scans_linked_by",
                table: "pipeline_project_scans",
                column: "linked_by");

            migrationBuilder.CreateIndex(
                name: "ux_pipeline_project_scans_name",
                table: "pipeline_project_scans",
                columns: new[] { "pipeline_project_id", "from_file", "name" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_scan_comparisons_pipeline_releases_pipeline_release_id",
                table: "scan_comparisons",
                column: "pipeline_release_id",
                principalTable: "pipeline_releases",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Without the two columns a release's comparison is of no survey at all: it would belong to
            // nothing, and keep the columns' check from ever being added again.
            migrationBuilder.Sql("DELETE FROM scan_comparisons WHERE pipeline_release_id IS NOT NULL;");

            migrationBuilder.DropForeignKey(
                name: "fk_scan_comparisons_pipeline_releases_pipeline_release_id",
                table: "scan_comparisons");

            migrationBuilder.DropTable(
                name: "pipeline_project_scans");

            migrationBuilder.DropIndex(
                name: "ux_scan_comparisons_release_target_scan",
                table: "scan_comparisons");

            migrationBuilder.DropCheckConstraint(
                name: "ck_scan_comparisons_one_survey",
                table: "scan_comparisons");

            migrationBuilder.DropCheckConstraint(
                name: "ck_scan_comparisons_target",
                table: "scan_comparisons");

            migrationBuilder.DropColumn(
                name: "pipeline_release_id",
                table: "scan_comparisons");

            migrationBuilder.DropColumn(
                name: "target_id",
                table: "scan_comparisons");
        }
    }
}
