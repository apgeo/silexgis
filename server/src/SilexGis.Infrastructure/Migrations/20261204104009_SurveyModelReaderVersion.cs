using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SilexGis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class SurveyModelReaderVersion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "reader_version",
                table: "survey_models",
                type: "integer",
                nullable: true);

            // Every line plot that holds a reading now was read by a reader that recorded no
            // version, so which one is unknown: 0, below every version a reader records, which
            // counts each of them as read by an older reader. A model holding no station was never
            // read (still waiting, or a Survex model kept beside a Therion one and not read) and
            // stays without a version. Wall meshes and point clouds hold no stations either.
            migrationBuilder.Sql(
                """
                UPDATE survey_models m
                SET reader_version = 0
                WHERE EXISTS (SELECT 1 FROM survey_stations s WHERE s.survey_model_id = m.id);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "reader_version",
                table: "survey_models");
        }
    }
}
