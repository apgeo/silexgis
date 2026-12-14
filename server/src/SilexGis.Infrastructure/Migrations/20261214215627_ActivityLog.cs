using System;
using System.Net;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace SilexGis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ActivityLog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "activity_contexts",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    ip = table.Column<IPAddress>(type: "inet", nullable: true),
                    browser = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    browser_version = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    os = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    device_class = table.Column<short>(type: "smallint", nullable: true),
                    client = table.Column<short>(type: "smallint", nullable: false),
                    client_version = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    language = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_activity_contexts", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "activity_errors",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    kind = table.Column<short>(type: "smallint", nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    message = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    frame = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    stack = table.Column<string>(type: "text", nullable: true),
                    first_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    count = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_activity_errors", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "activity_events",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    session_id = table.Column<long>(type: "bigint", nullable: false),
                    tab = table.Column<short>(type: "smallint", nullable: true),
                    kind = table.Column<short>(type: "smallint", nullable: false),
                    operation_id = table.Column<short>(type: "smallint", nullable: false),
                    target_type = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    target_id = table.Column<Guid>(type: "uuid", nullable: true),
                    target_key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    status = table.Column<short>(type: "smallint", nullable: true),
                    problem_code = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    duration_ms = table.Column<int>(type: "integer", nullable: true),
                    trace_id = table.Column<Guid>(type: "uuid", nullable: true),
                    change_set_id = table.Column<Guid>(type: "uuid", nullable: true),
                    error_id = table.Column<int>(type: "integer", nullable: true),
                    data = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_activity_events", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "activity_operations",
                columns: table => new
                {
                    id = table.Column<short>(type: "smallint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_activity_operations", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "activity_sessions",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    sign_in_session = table.Column<Guid>(type: "uuid", nullable: true),
                    access_key_id = table.Column<Guid>(type: "uuid", nullable: true),
                    visitor_key = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    context_id = table.Column<int>(type: "integer", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    event_count = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_activity_sessions", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ux_activity_contexts_hash",
                table: "activity_contexts",
                column: "hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_activity_errors_fingerprint",
                table: "activity_errors",
                column: "fingerprint",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_activity_events_at",
                table: "activity_events",
                column: "at");

            migrationBuilder.CreateIndex(
                name: "ix_activity_events_change_set",
                table: "activity_events",
                column: "change_set_id",
                filter: "change_set_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_activity_events_session_at",
                table: "activity_events",
                columns: new[] { "session_id", "at" });

            migrationBuilder.CreateIndex(
                name: "ix_activity_events_target",
                table: "activity_events",
                columns: new[] { "target_type", "target_id", "at" },
                filter: "target_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_activity_events_trace",
                table: "activity_events",
                column: "trace_id",
                filter: "trace_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_activity_operations_name",
                table: "activity_operations",
                column: "name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_activity_sessions_last_at",
                table: "activity_sessions",
                column: "last_at");

            migrationBuilder.CreateIndex(
                name: "ix_activity_sessions_sign_in",
                table: "activity_sessions",
                columns: new[] { "sign_in_session", "last_at" },
                filter: "sign_in_session IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_activity_sessions_user_started",
                table: "activity_sessions",
                columns: new[] { "user_id", "started_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ix_activity_sessions_visitor",
                table: "activity_sessions",
                columns: new[] { "visitor_key", "last_at" },
                filter: "visitor_key IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "activity_contexts");

            migrationBuilder.DropTable(
                name: "activity_errors");

            migrationBuilder.DropTable(
                name: "activity_events");

            migrationBuilder.DropTable(
                name: "activity_operations");

            migrationBuilder.DropTable(
                name: "activity_sessions");
        }
    }
}
