using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SilexGis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PipelineRightsAndTemplates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Installations may already hold links, and their rows must come through: the two
            // columns that cannot be empty are added nullable, filled from what each link and its
            // cave say, and only then made not null. The statements are in PipelineRightsSql.
            migrationBuilder.AddColumn<Guid>(
                name: "caving_group_id",
                table: "pipeline_projects",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "owner_user_id",
                table: "pipeline_projects",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "template",
                table: "pipeline_projects",
                type: "character varying(90)",
                maxLength: 90,
                nullable: true);

            migrationBuilder.AddColumn<short>(
                name: "visibility",
                table: "pipeline_projects",
                type: "smallint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "watch_paused_code",
                table: "pipeline_projects",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "watch_paused_since",
                table: "pipeline_projects",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.Sql(PipelineRightsSql.Backfill);

            migrationBuilder.AlterColumn<Guid>(
                name: "owner_user_id",
                table: "pipeline_projects",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<short>(
                name: "visibility",
                table: "pipeline_projects",
                type: "smallint",
                nullable: false,
                oldClrType: typeof(short),
                oldType: "smallint",
                oldNullable: true);

            migrationBuilder.CreateTable(
                name: "pipeline_templates",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(81)", maxLength: 81, nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    inputs_schema = table.Column<string>(type: "text", nullable: false),
                    body = table.Column<string>(type: "text", nullable: false),
                    example = table.Column<string>(type: "text", nullable: false),
                    content_hash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    state = table.Column<short>(type: "smallint", nullable: false),
                    copied_from = table.Column<string>(type: "character varying(90)", maxLength: 90, nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    published_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    retired_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pipeline_templates", x => x.id);
                    table.CheckConstraint("ck_pipeline_templates_name", "name LIKE 'local/%'");
                    table.CheckConstraint("ck_pipeline_templates_version", "version BETWEEN 1 AND 9999");
                    table.ForeignKey(
                        name: "fk_pipeline_templates_users_created_by",
                        column: x => x.created_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_projects_caving_group_id",
                table: "pipeline_projects",
                column: "caving_group_id");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_projects_owner_user_id",
                table: "pipeline_projects",
                column: "owner_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_projects_template",
                table: "pipeline_projects",
                column: "template");

            migrationBuilder.AddCheckConstraint(
                name: "ck_pipeline_projects_visibility",
                table: "pipeline_projects",
                sql: "visibility <> 3");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_templates_created_by",
                table: "pipeline_templates",
                column: "created_by");

            migrationBuilder.CreateIndex(
                name: "ux_pipeline_templates_name_version",
                table: "pipeline_templates",
                columns: new[] { "name", "version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_pipeline_templates_one_draft",
                table: "pipeline_templates",
                column: "name",
                unique: true,
                filter: "state = 0");

            migrationBuilder.AddForeignKey(
                name: "fk_pipeline_projects_caving_groups_caving_group_id",
                table: "pipeline_projects",
                column: "caving_group_id",
                principalTable: "caving_groups",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "fk_pipeline_projects_users_owner_user_id",
                table: "pipeline_projects",
                column: "owner_user_id",
                principalTable: "users",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            // Existing permission groups are given over links what they held over the caves. A group
            // with any deny over features gets Read alone: its denies have no counterpart over links,
            // and copying its allows alone would let its members change, stop and read the logs of
            // links on the very caves the deny was written for. Whoever linked a repository owns it,
            // whatever they hold on the cave today; building and changing the source still ask it.
            migrationBuilder.Sql(PipelineRightsSql.SeedEntries);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(PipelineRightsSql.Down);

            migrationBuilder.DropForeignKey(
                name: "fk_pipeline_projects_caving_groups_caving_group_id",
                table: "pipeline_projects");

            migrationBuilder.DropForeignKey(
                name: "fk_pipeline_projects_users_owner_user_id",
                table: "pipeline_projects");

            migrationBuilder.DropTable(
                name: "pipeline_templates");

            migrationBuilder.DropIndex(
                name: "ix_pipeline_projects_caving_group_id",
                table: "pipeline_projects");

            migrationBuilder.DropIndex(
                name: "ix_pipeline_projects_owner_user_id",
                table: "pipeline_projects");

            migrationBuilder.DropIndex(
                name: "ix_pipeline_projects_template",
                table: "pipeline_projects");

            migrationBuilder.DropCheckConstraint(
                name: "ck_pipeline_projects_visibility",
                table: "pipeline_projects");

            migrationBuilder.DropColumn(
                name: "caving_group_id",
                table: "pipeline_projects");

            migrationBuilder.DropColumn(
                name: "owner_user_id",
                table: "pipeline_projects");

            migrationBuilder.DropColumn(
                name: "template",
                table: "pipeline_projects");

            migrationBuilder.DropColumn(
                name: "visibility",
                table: "pipeline_projects");

            migrationBuilder.DropColumn(
                name: "watch_paused_code",
                table: "pipeline_projects");

            migrationBuilder.DropColumn(
                name: "watch_paused_since",
                table: "pipeline_projects");
        }
    }
}
