using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SilexGis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PipelineWorkers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "pipeline_workers",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    token_prefix = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    token_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    capabilities = table.Column<List<string>>(type: "text[]", nullable: false),
                    operator_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    exact_locations = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    exact_locations_set_by = table.Column<Guid>(type: "uuid", nullable: true),
                    exact_locations_set_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    sandbox_attested = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    sandbox_attested_by = table.Column<Guid>(type: "uuid", nullable: true),
                    sandbox_attested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    sandbox_note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    on_demand = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    max_concurrent = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                    enabled = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    token_set_by = table.Column<Guid>(type: "uuid", nullable: false),
                    token_set_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    reuse_stopped_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    software = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    protocol = table.Column<int>(type: "integer", nullable: true),
                    announcement = table.Column<string>(type: "jsonb", nullable: true),
                    not_offered = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pipeline_workers", x => x.id);
                    table.CheckConstraint("ck_pipeline_workers_max_concurrent", "max_concurrent BETWEEN 1 AND 8");
                    table.ForeignKey(
                        name: "fk_pipeline_workers_users_operator_user_id",
                        column: x => x.operator_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "pipeline_worker_tasks",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    attempt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    step_run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    capability = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    step_type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    resource_class = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    sandbox = table.Column<string>(type: "jsonb", nullable: true),
                    discloses_location = table.Column<bool>(type: "boolean", nullable: false),
                    timeout_seconds = table.Column<int>(type: "integer", nullable: false),
                    input_bytes = table.Column<long>(type: "bigint", nullable: false),
                    max_output_bytes = table.Column<long>(type: "bigint", nullable: false),
                    max_output_files = table.Column<int>(type: "integer", nullable: false),
                    inputs = table.Column<string>(type: "jsonb", nullable: false),
                    downloads = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb"),
                    state = table.Column<short>(type: "smallint", nullable: false),
                    closed_as = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    worker_id = table.Column<Guid>(type: "uuid", nullable: true),
                    lease_hash = table.Column<byte[]>(type: "bytea", nullable: true),
                    lease_expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    first_contact_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    protected_at_claim = table.Column<bool>(type: "boolean", nullable: true),
                    cancel_requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cancel_delivered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    output_bytes = table.Column<long>(type: "bigint", nullable: false, defaultValue: 0L),
                    output_files = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    outputs = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb"),
                    reserved_bytes = table.Column<long>(type: "bigint", nullable: false, defaultValue: 0L),
                    uploads_open = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    outcome = table.Column<string>(type: "jsonb", nullable: true),
                    log_bytes = table.Column<long>(type: "bigint", nullable: false, defaultValue: 0L),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    claimed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    reported_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pipeline_worker_tasks", x => x.id);
                    table.ForeignKey(
                        name: "fk_pipeline_worker_tasks_pipeline_step_runs_step_run_id",
                        column: x => x.step_run_id,
                        principalTable: "pipeline_step_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pipeline_worker_tasks_pipeline_workers_worker_id",
                        column: x => x.worker_id,
                        principalTable: "pipeline_workers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_worker_tasks_offered",
                table: "pipeline_worker_tasks",
                columns: new[] { "state", "capability", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_worker_tasks_step_run",
                table: "pipeline_worker_tasks",
                column: "step_run_id");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_worker_tasks_worker",
                table: "pipeline_worker_tasks",
                column: "worker_id");

            migrationBuilder.CreateIndex(
                name: "ux_pipeline_worker_tasks_attempt",
                table: "pipeline_worker_tasks",
                column: "attempt_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_workers_operator_user_id",
                table: "pipeline_workers",
                column: "operator_user_id");

            migrationBuilder.CreateIndex(
                name: "ux_pipeline_workers_name_active",
                table: "pipeline_workers",
                column: "name",
                unique: true,
                filter: "revoked_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ux_pipeline_workers_token_hash",
                table: "pipeline_workers",
                column: "token_hash",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "pipeline_worker_tasks");

            migrationBuilder.DropTable(
                name: "pipeline_workers");
        }
    }
}
