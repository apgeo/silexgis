using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace SilexGis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PipelineEngine : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "cancellable",
                table: "pipeline_step_runs",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "enqueued_at",
                table: "pipeline_step_runs",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "error_message",
                table: "pipeline_step_runs",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "input_hashes",
                table: "pipeline_step_runs",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "log_bytes",
                table: "pipeline_step_runs",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<bool>(
                name: "log_truncated",
                table: "pipeline_step_runs",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "placement",
                table: "pipeline_step_runs",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "progress_at",
                table: "pipeline_step_runs",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<float>(
                name: "progress_fraction",
                table: "pipeline_step_runs",
                type: "real",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "progress_message",
                table: "pipeline_step_runs",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "resource_class",
                table: "pipeline_step_runs",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "result_data",
                table: "pipeline_step_runs",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "reuse_key",
                table: "pipeline_step_runs",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            // Whether the step was reused is kept apart from the link to the step that stood in for
            // it, because retention removes that step's run and the link with it. Nothing to fill in
            // from the link: the link column is new in this migration too, so no row has one yet.
            migrationBuilder.AddColumn<bool>(
                name: "reused",
                table: "pipeline_step_runs",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "reused_from_step_run_id",
                table: "pipeline_step_runs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "target_id",
                table: "pipeline_step_runs",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "timeout_seconds",
                table: "pipeline_step_runs",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "cancel_requested_at",
                table: "pipeline_runs",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "cancel_requested_by",
                table: "pipeline_runs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "commit_time",
                table: "pipeline_runs",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "definition_hash",
                table: "pipeline_runs",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<short>(
                name: "definition_source",
                table: "pipeline_runs",
                type: "smallint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "problems",
                table: "pipeline_runs",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "retry_from_step",
                table: "pipeline_runs",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "retry_of_run_id",
                table: "pipeline_runs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "source_changed_at",
                table: "pipeline_projects",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "pipeline_artefacts",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    pipeline_run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    pipeline_step_run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    port = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    kind = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    path = table.Column<string>(type: "character varying(260)", maxLength: 260, nullable: false),
                    sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    size_bytes = table.Column<long>(type: "bigint", nullable: false),
                    target_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    output_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pipeline_artefacts", x => x.id);
                    table.ForeignKey(
                        name: "fk_pipeline_artefacts_pipeline_runs_pipeline_run_id",
                        column: x => x.pipeline_run_id,
                        principalTable: "pipeline_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pipeline_artefacts_pipeline_step_runs_pipeline_step_run_id",
                        column: x => x.pipeline_step_run_id,
                        principalTable: "pipeline_step_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "pipeline_step_attempts",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    pipeline_step_run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    attempt = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<short>(type: "smallint", nullable: false),
                    worker = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    exit_code = table.Column<int>(type: "integer", nullable: true),
                    timed_out = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    error_code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    error_message = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    resources = table.Column<string>(type: "jsonb", nullable: true),
                    log_offset = table.Column<long>(type: "bigint", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pipeline_step_attempts", x => x.id);
                    table.ForeignKey(
                        name: "fk_pipeline_step_attempts_pipeline_step_runs_pipeline_step_run",
                        column: x => x.pipeline_step_run_id,
                        principalTable: "pipeline_step_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "pipeline_step_logs",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    pipeline_step_run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    attempt = table.Column<int>(type: "integer", nullable: false),
                    stream = table.Column<short>(type: "smallint", nullable: false),
                    byte_offset = table.Column<long>(type: "bigint", nullable: false),
                    length = table.Column<int>(type: "integer", nullable: false),
                    content = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pipeline_step_logs", x => x.id);
                    table.ForeignKey(
                        name: "fk_pipeline_step_logs_pipeline_step_runs_pipeline_step_run_id",
                        column: x => x.pipeline_step_run_id,
                        principalTable: "pipeline_step_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_step_runs_reuse_key",
                table: "pipeline_step_runs",
                column: "reuse_key",
                filter: "status = 2 AND reuse_key IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_step_runs_reused_from",
                table: "pipeline_step_runs",
                column: "reused_from_step_run_id");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_runs_retry_of_run_id",
                table: "pipeline_runs",
                column: "retry_of_run_id");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_artefacts_run",
                table: "pipeline_artefacts",
                column: "pipeline_run_id");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_artefacts_sha256",
                table: "pipeline_artefacts",
                column: "sha256");

            migrationBuilder.CreateIndex(
                name: "ux_pipeline_artefacts_step_port_path",
                table: "pipeline_artefacts",
                columns: new[] { "pipeline_step_run_id", "port", "path" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_pipeline_step_attempts_step_attempt",
                table: "pipeline_step_attempts",
                columns: new[] { "pipeline_step_run_id", "attempt" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_pipeline_step_logs_step_offset",
                table: "pipeline_step_logs",
                columns: new[] { "pipeline_step_run_id", "byte_offset" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_pipeline_runs_pipeline_runs_retry_of_run_id",
                table: "pipeline_runs",
                column: "retry_of_run_id",
                principalTable: "pipeline_runs",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "fk_pipeline_step_runs_pipeline_step_runs_reused_from_step_run_",
                table: "pipeline_step_runs",
                column: "reused_from_step_run_id",
                principalTable: "pipeline_step_runs",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);

            // A step's placement was kept in its worker column before; the worker column now names
            // the process that ran it.
            migrationBuilder.Sql(
                "UPDATE pipeline_step_runs SET placement = worker, worker = NULL WHERE placement IS NULL;");

            // A build that had not ended when the server was updated cannot be carried on by the new
            // engine: it fails, its open steps end skipped (4) at the same time — skipped rather
            // than cancelled (5), because nobody asked for them to stop — and its job, queued or
            // running, is removed so no sweep puts it back for a handler that no longer exists.
            migrationBuilder.Sql(
                """
                UPDATE pipeline_runs
                   SET status = 3,
                       error_code = 'pipeline.interrupted_by_upgrade',
                       error_message = 'The build was under way when SilexGIS was updated; build again.',
                       finished_at = now()
                 WHERE status IN (0, 1);
                UPDATE pipeline_step_runs SET status = 4, finished_at = now() WHERE status IN (0, 1);
                DELETE FROM processing_jobs WHERE kind = 'pipeline-run' AND status IN (0, 1);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_pipeline_runs_pipeline_runs_retry_of_run_id",
                table: "pipeline_runs");

            migrationBuilder.DropForeignKey(
                name: "fk_pipeline_step_runs_pipeline_step_runs_reused_from_step_run_",
                table: "pipeline_step_runs");

            migrationBuilder.DropTable(
                name: "pipeline_artefacts");

            migrationBuilder.DropTable(
                name: "pipeline_step_attempts");

            migrationBuilder.DropTable(
                name: "pipeline_step_logs");

            migrationBuilder.DropIndex(
                name: "ix_pipeline_step_runs_reuse_key",
                table: "pipeline_step_runs");

            migrationBuilder.DropIndex(
                name: "ix_pipeline_step_runs_reused_from",
                table: "pipeline_step_runs");

            migrationBuilder.DropIndex(
                name: "ix_pipeline_runs_retry_of_run_id",
                table: "pipeline_runs");

            migrationBuilder.DropColumn(
                name: "cancellable",
                table: "pipeline_step_runs");

            migrationBuilder.DropColumn(
                name: "enqueued_at",
                table: "pipeline_step_runs");

            migrationBuilder.DropColumn(
                name: "error_message",
                table: "pipeline_step_runs");

            migrationBuilder.DropColumn(
                name: "input_hashes",
                table: "pipeline_step_runs");

            migrationBuilder.DropColumn(
                name: "log_bytes",
                table: "pipeline_step_runs");

            migrationBuilder.DropColumn(
                name: "log_truncated",
                table: "pipeline_step_runs");

            migrationBuilder.DropColumn(
                name: "placement",
                table: "pipeline_step_runs");

            migrationBuilder.DropColumn(
                name: "progress_at",
                table: "pipeline_step_runs");

            migrationBuilder.DropColumn(
                name: "progress_fraction",
                table: "pipeline_step_runs");

            migrationBuilder.DropColumn(
                name: "progress_message",
                table: "pipeline_step_runs");

            migrationBuilder.DropColumn(
                name: "resource_class",
                table: "pipeline_step_runs");

            migrationBuilder.DropColumn(
                name: "result_data",
                table: "pipeline_step_runs");

            migrationBuilder.DropColumn(
                name: "reuse_key",
                table: "pipeline_step_runs");

            migrationBuilder.DropColumn(
                name: "reused",
                table: "pipeline_step_runs");

            migrationBuilder.DropColumn(
                name: "reused_from_step_run_id",
                table: "pipeline_step_runs");

            migrationBuilder.DropColumn(
                name: "target_id",
                table: "pipeline_step_runs");

            migrationBuilder.DropColumn(
                name: "timeout_seconds",
                table: "pipeline_step_runs");

            migrationBuilder.DropColumn(
                name: "cancel_requested_at",
                table: "pipeline_runs");

            migrationBuilder.DropColumn(
                name: "cancel_requested_by",
                table: "pipeline_runs");

            migrationBuilder.DropColumn(
                name: "commit_time",
                table: "pipeline_runs");

            migrationBuilder.DropColumn(
                name: "definition_hash",
                table: "pipeline_runs");

            migrationBuilder.DropColumn(
                name: "definition_source",
                table: "pipeline_runs");

            migrationBuilder.DropColumn(
                name: "problems",
                table: "pipeline_runs");

            migrationBuilder.DropColumn(
                name: "retry_from_step",
                table: "pipeline_runs");

            migrationBuilder.DropColumn(
                name: "retry_of_run_id",
                table: "pipeline_runs");

            migrationBuilder.DropColumn(
                name: "source_changed_at",
                table: "pipeline_projects");
        }
    }
}
