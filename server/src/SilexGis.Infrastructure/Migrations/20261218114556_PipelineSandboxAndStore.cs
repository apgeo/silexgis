using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SilexGis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PipelineSandboxAndStore : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Two nullable columns and nothing else: a step written before them reads with no stage
            // code and no tool environment, and no row is changed.
            migrationBuilder.AddColumn<string>(
                name: "progress_code",
                table: "pipeline_step_runs",
                type: "character varying(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "tool_environment",
                table: "pipeline_step_runs",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "progress_code",
                table: "pipeline_step_runs");

            migrationBuilder.DropColumn(
                name: "tool_environment",
                table: "pipeline_step_runs");
        }
    }
}
