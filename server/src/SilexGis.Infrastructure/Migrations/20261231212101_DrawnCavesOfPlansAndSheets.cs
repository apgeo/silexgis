using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SilexGis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class DrawnCavesOfPlansAndSheets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid[]>(
                name: "build_caves",
                table: "georeferenced_maps",
                type: "uuid[]",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "written_by_repository",
                table: "documents",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "ix_documents_written_by_repository",
                table: "documents",
                column: "written_by_repository",
                filter: "written_by_repository");

            // What repositories have published already says which caves it may draw.
            migrationBuilder.Sql(DrawnCavesOfPlansAndSheetsSql.Documents);
            migrationBuilder.Sql(DrawnCavesOfPlansAndSheetsSql.Sheets);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_documents_written_by_repository",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "build_caves",
                table: "georeferenced_maps");

            migrationBuilder.DropColumn(
                name: "written_by_repository",
                table: "documents");
        }
    }
}
