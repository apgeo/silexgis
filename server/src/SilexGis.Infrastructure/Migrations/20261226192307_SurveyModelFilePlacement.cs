using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SilexGis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class SurveyModelFilePlacement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "file_grid_scale",
                table: "survey_models",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "file_origin_x",
                table: "survey_models",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "file_origin_y",
                table: "survey_models",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "placed_file_id",
                table: "survey_models",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "file_grid_scale",
                table: "survey_models");

            migrationBuilder.DropColumn(
                name: "file_origin_x",
                table: "survey_models");

            migrationBuilder.DropColumn(
                name: "file_origin_y",
                table: "survey_models");

            migrationBuilder.DropColumn(
                name: "placed_file_id",
                table: "survey_models");
        }
    }
}
