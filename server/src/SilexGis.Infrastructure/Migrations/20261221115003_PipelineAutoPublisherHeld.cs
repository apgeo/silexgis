using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SilexGis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PipelineAutoPublisherHeld : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_pipeline_projects_users_auto_publish_by",
                table: "pipeline_projects");

            migrationBuilder.AddForeignKey(
                name: "fk_pipeline_projects_users_auto_publish_by",
                table: "pipeline_projects",
                column: "auto_publish_by",
                principalTable: "users",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_pipeline_projects_users_auto_publish_by",
                table: "pipeline_projects");

            migrationBuilder.AddForeignKey(
                name: "fk_pipeline_projects_users_auto_publish_by",
                table: "pipeline_projects",
                column: "auto_publish_by",
                principalTable: "users",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }
    }
}
