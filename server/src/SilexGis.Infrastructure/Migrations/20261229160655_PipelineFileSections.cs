using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SilexGis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PipelineFileSections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "checks",
                table: "pipeline_releases",
                type: "jsonb",
                nullable: false,
                defaultValueSql: "'[]'::jsonb");

            migrationBuilder.AddColumn<string>(
                name: "stages",
                table: "pipeline_releases",
                type: "jsonb",
                nullable: false,
                defaultValueSql: "'[]'::jsonb");

            migrationBuilder.AddColumn<bool>(
                name: "commands_allowed",
                table: "pipeline_projects",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "commands_allowed_at",
                table: "pipeline_projects",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "commands_allowed_by",
                table: "pipeline_projects",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "pipeline_stage_moves",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    pipeline_project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    cave_feature_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    pipeline_release_id = table.Column<Guid>(type: "uuid", nullable: false),
                    moved_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pipeline_stage_moves", x => x.id);
                    table.ForeignKey(
                        name: "fk_pipeline_stage_moves_caves_cave_feature_id",
                        column: x => x.cave_feature_id,
                        principalTable: "caves",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pipeline_stage_moves_pipeline_projects_pipeline_project_id",
                        column: x => x.pipeline_project_id,
                        principalTable: "pipeline_projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pipeline_stage_moves_pipeline_releases_pipeline_release_id",
                        column: x => x.pipeline_release_id,
                        principalTable: "pipeline_releases",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pipeline_stage_moves_users_moved_by",
                        column: x => x.moved_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_stage_moves_cave_feature_id",
                table: "pipeline_stage_moves",
                column: "cave_feature_id");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_stage_moves_moved_by",
                table: "pipeline_stage_moves",
                column: "moved_by");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_stage_moves_project_name",
                table: "pipeline_stage_moves",
                columns: new[] { "pipeline_project_id", "name", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_stage_moves_release_id",
                table: "pipeline_stage_moves",
                column: "pipeline_release_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "pipeline_stage_moves");

            migrationBuilder.DropColumn(
                name: "checks",
                table: "pipeline_releases");

            migrationBuilder.DropColumn(
                name: "stages",
                table: "pipeline_releases");

            migrationBuilder.DropColumn(
                name: "commands_allowed",
                table: "pipeline_projects");

            migrationBuilder.DropColumn(
                name: "commands_allowed_at",
                table: "pipeline_projects");

            migrationBuilder.DropColumn(
                name: "commands_allowed_by",
                table: "pipeline_projects");
        }
    }
}
