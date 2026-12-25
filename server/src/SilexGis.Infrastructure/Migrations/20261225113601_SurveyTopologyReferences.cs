using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SilexGis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class SurveyTopologyReferences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "measured_file_id",
                table: "survey_topology",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "survey_topology_references",
                columns: table => new
                {
                    survey_model_id = table.Column<Guid>(type: "uuid", nullable: false),
                    outcome = table.Column<int>(type: "integer", nullable: false),
                    karstnet_version = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    differences = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'[]'::jsonb"),
                    failure_code = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    checked_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_survey_topology_references", x => x.survey_model_id);
                    table.ForeignKey(
                        name: "fk_survey_topology_references_survey_topology_survey_model_id",
                        column: x => x.survey_model_id,
                        principalTable: "survey_topology",
                        principalColumn: "survey_model_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_survey_topology_references_outcome",
                table: "survey_topology_references",
                column: "outcome");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "survey_topology_references");

            migrationBuilder.DropColumn(
                name: "measured_file_id",
                table: "survey_topology");
        }
    }
}
