using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SilexGis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ScanWorkerTurns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "estimated_store_bytes",
                table: "scan_step_runs",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "estimated_worker_bytes",
                table: "scan_step_runs",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "worker",
                table: "scan_step_runs",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ux_scan_step_runs_worker",
                table: "scan_step_runs",
                column: "worker",
                unique: true,
                filter: "status = 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_scan_step_runs_worker",
                table: "scan_step_runs");

            migrationBuilder.DropColumn(
                name: "estimated_store_bytes",
                table: "scan_step_runs");

            migrationBuilder.DropColumn(
                name: "estimated_worker_bytes",
                table: "scan_step_runs");

            migrationBuilder.DropColumn(
                name: "worker",
                table: "scan_step_runs");
        }
    }
}
