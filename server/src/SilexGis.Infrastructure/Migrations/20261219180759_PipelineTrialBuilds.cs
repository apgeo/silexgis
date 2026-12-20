using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SilexGis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PipelineTrialBuilds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "trial_scale",
                table: "pipeline_runs",
                type: "integer",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_pipeline_runs_trial_scale",
                table: "pipeline_runs",
                sql: "trial_scale IS NULL OR (trial_scale >= 50 AND trial_scale <= 100000)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_pipeline_runs_trial_scale",
                table: "pipeline_runs");

            migrationBuilder.DropColumn(
                name: "trial_scale",
                table: "pipeline_runs");
        }
    }
}
