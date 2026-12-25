using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SilexGis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class DocumentVersionIsWriteUp : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Versions already here stay unmarked: a corrected copy a person sent back often keeps
            // the generated name, so nothing stored proves which of them the application wrote.
            migrationBuilder.AddColumn<bool>(
                name: "is_write_up",
                table: "document_versions",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "is_write_up",
                table: "document_versions");
        }
    }
}
