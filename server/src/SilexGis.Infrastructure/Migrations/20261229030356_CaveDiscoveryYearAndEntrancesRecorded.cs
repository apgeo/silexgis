using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SilexGis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CaveDiscoveryYearAndEntrancesRecorded : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "all_entrances_recorded",
                table: "caves",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "discovery_year",
                table: "caves",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "all_entrances_recorded",
                table: "caves");

            migrationBuilder.DropColumn(
                name: "discovery_year",
                table: "caves");
        }
    }
}
