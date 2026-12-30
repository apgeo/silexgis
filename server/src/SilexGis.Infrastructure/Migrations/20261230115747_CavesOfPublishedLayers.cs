using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SilexGis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CavesOfPublishedLayers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid[]>(
                name: "build_caves",
                table: "geofiles",
                type: "uuid[]",
                nullable: true);

            migrationBuilder.AddColumn<Guid[]>(
                name: "layer_caves",
                table: "documents",
                type: "uuid[]",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_documents_layer_caves",
                table: "documents",
                column: "layer_caves",
                filter: "layer_caves is not null")
                .Annotation("Npgsql:IndexMethod", "gin");

            // The layers repositories have written already say which caves they may draw.
            migrationBuilder.Sql(CavesOfPublishedLayersSql.Backfill);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_documents_layer_caves",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "layer_caves",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "build_caves",
                table: "geofiles");
        }
    }
}
