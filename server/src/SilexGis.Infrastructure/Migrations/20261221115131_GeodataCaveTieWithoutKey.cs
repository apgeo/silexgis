using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SilexGis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class GeodataCaveTieWithoutKey : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_geofiles_caves_cave_feature_id",
                table: "geofiles");

            migrationBuilder.DropForeignKey(
                name: "fk_georeferenced_maps_caves_cave_feature_id",
                table: "georeferenced_maps");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddForeignKey(
                name: "fk_geofiles_caves_cave_feature_id",
                table: "geofiles",
                column: "cave_feature_id",
                principalTable: "caves",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "fk_georeferenced_maps_caves_cave_feature_id",
                table: "georeferenced_maps",
                column: "cave_feature_id",
                principalTable: "caves",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }
    }
}
