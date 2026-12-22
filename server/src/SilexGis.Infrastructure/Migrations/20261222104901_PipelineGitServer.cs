using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SilexGis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PipelineGitServer : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "hosted_repository",
                table: "pipeline_projects",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "protect_branch",
                table: "pipeline_projects",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "git_accounts",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    remote_id = table.Column<long>(type: "bigint", nullable: true),
                    username = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    state = table.Column<short>(type: "smallint", nullable: false),
                    synced_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_git_accounts", x => x.user_id);
                    table.ForeignKey(
                        name: "fk_git_accounts_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "git_hosted_repositories",
                columns: table => new
                {
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    remote_id = table.Column<long>(type: "bigint", nullable: true),
                    state = table.Column<short>(type: "smallint", nullable: false),
                    size_bytes = table.Column<long>(type: "bigint", nullable: true),
                    size_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    archived_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_git_hosted_repositories", x => x.name);
                    table.ForeignKey(
                        name: "fk_git_hosted_repositories_users_created_by",
                        column: x => x.created_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "git_server_state",
                columns: table => new
                {
                    id = table.Column<short>(type: "smallint", nullable: false),
                    version_seen = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    adopted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_sync_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_sync_ok_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_sync_error = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    findings = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb"),
                    sync_alert_level = table.Column<short>(type: "smallint", nullable: false, defaultValue: (short)0),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_git_server_state", x => x.id);
                    table.CheckConstraint("ck_git_server_state_one_row", "id = 1");
                });

            migrationBuilder.CreateTable(
                name: "git_tokens",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    remote_id = table.Column<long>(type: "bigint", nullable: true),
                    last_eight = table.Column<string>(type: "char(8)", maxLength: 8, nullable: true),
                    access = table.Column<short>(type: "smallint", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_git_tokens", x => x.id);
                    table.ForeignKey(
                        name: "fk_git_tokens_git_accounts_user_id",
                        column: x => x.user_id,
                        principalTable: "git_accounts",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "git_hosted_repository_caves",
                columns: table => new
                {
                    repository_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    cave_feature_id = table.Column<Guid>(type: "uuid", nullable: false),
                    added_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    added_by_project = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_git_hosted_repository_caves", x => new { x.repository_name, x.cave_feature_id });
                    table.ForeignKey(
                        name: "fk_git_hosted_repository_caves_git_hosted_repositories_reposit",
                        column: x => x.repository_name,
                        principalTable: "git_hosted_repositories",
                        principalColumn: "name",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_projects_hosted_repository",
                table: "pipeline_projects",
                column: "hosted_repository");

            migrationBuilder.AddCheckConstraint(
                name: "ck_pipeline_projects_hosted_without_token",
                table: "pipeline_projects",
                sql: "hosted_repository IS NULL OR protected_token IS NULL");

            migrationBuilder.CreateIndex(
                name: "ux_git_accounts_remote_id",
                table: "git_accounts",
                column: "remote_id",
                unique: true,
                filter: "remote_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_git_accounts_username",
                table: "git_accounts",
                column: "username",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_git_hosted_repositories_created_by",
                table: "git_hosted_repositories",
                column: "created_by");

            migrationBuilder.CreateIndex(
                name: "ix_git_hosted_repository_caves_cave_feature_id",
                table: "git_hosted_repository_caves",
                column: "cave_feature_id");

            migrationBuilder.CreateIndex(
                name: "ix_git_tokens_expires_at",
                table: "git_tokens",
                column: "expires_at",
                filter: "revoked_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_git_tokens_user_id",
                table: "git_tokens",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ux_git_tokens_user_id_name",
                table: "git_tokens",
                columns: new[] { "user_id", "name" },
                unique: true,
                filter: "revoked_at IS NULL");

            migrationBuilder.AddForeignKey(
                name: "fk_pipeline_projects_git_hosted_repositories_hosted_repository",
                table: "pipeline_projects",
                column: "hosted_repository",
                principalTable: "git_hosted_repositories",
                principalColumn: "name");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_pipeline_projects_git_hosted_repositories_hosted_repository",
                table: "pipeline_projects");

            migrationBuilder.DropTable(
                name: "git_hosted_repository_caves");

            migrationBuilder.DropTable(
                name: "git_server_state");

            migrationBuilder.DropTable(
                name: "git_tokens");

            migrationBuilder.DropTable(
                name: "git_hosted_repositories");

            migrationBuilder.DropTable(
                name: "git_accounts");

            migrationBuilder.DropIndex(
                name: "ix_pipeline_projects_hosted_repository",
                table: "pipeline_projects");

            migrationBuilder.DropCheckConstraint(
                name: "ck_pipeline_projects_hosted_without_token",
                table: "pipeline_projects");

            migrationBuilder.DropColumn(
                name: "hosted_repository",
                table: "pipeline_projects");

            migrationBuilder.DropColumn(
                name: "protect_branch",
                table: "pipeline_projects");
        }
    }
}
