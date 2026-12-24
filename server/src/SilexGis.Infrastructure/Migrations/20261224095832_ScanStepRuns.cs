using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SilexGis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ScanStepRuns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "stop_requested_at",
                table: "survey_uploads",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "stop_requested_by",
                table: "survey_uploads",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "scan_step_runs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    survey_upload_id = table.Column<Guid>(type: "uuid", nullable: false),
                    job_id = table.Column<long>(type: "bigint", nullable: false),
                    step_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    attempt = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<short>(type: "smallint", nullable: false),
                    params_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    input_artifact_ids = table.Column<Guid[]>(type: "uuid[]", nullable: false, defaultValueSql: "'{}'::uuid[]"),
                    directory = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    issued_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    deadline_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tool = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    tool_version = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    seconds = table.Column<double>(type: "double precision", nullable: true),
                    error_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_scan_step_runs", x => x.id);
                    table.ForeignKey(
                        name: "fk_scan_step_runs_survey_uploads_survey_upload_id",
                        column: x => x.survey_upload_id,
                        principalTable: "survey_uploads",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_survey_uploads_stop_requested_by",
                table: "survey_uploads",
                column: "stop_requested_by");

            migrationBuilder.CreateIndex(
                name: "ix_scan_step_runs_upload_issued_at",
                table: "scan_step_runs",
                columns: new[] { "survey_upload_id", "issued_at" });

            migrationBuilder.CreateIndex(
                name: "ux_scan_step_runs_running",
                table: "scan_step_runs",
                column: "survey_upload_id",
                unique: true,
                filter: "status = 0");

            migrationBuilder.AddForeignKey(
                name: "fk_survey_uploads_users_stop_requested_by",
                table: "survey_uploads",
                column: "stop_requested_by",
                principalTable: "users",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_survey_uploads_users_stop_requested_by",
                table: "survey_uploads");

            migrationBuilder.DropTable(
                name: "scan_step_runs");

            migrationBuilder.DropIndex(
                name: "ix_survey_uploads_stop_requested_by",
                table: "survey_uploads");

            migrationBuilder.DropColumn(
                name: "stop_requested_at",
                table: "survey_uploads");

            migrationBuilder.DropColumn(
                name: "stop_requested_by",
                table: "survey_uploads");
        }
    }
}
