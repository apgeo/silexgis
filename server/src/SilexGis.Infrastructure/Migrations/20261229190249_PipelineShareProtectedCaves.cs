using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SilexGis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PipelineShareProtectedCaves : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid[]>(
                name: "held_caves",
                table: "pipeline_shares",
                type: "uuid[]",
                nullable: false,
                defaultValueSql: "'{}'::uuid[]");

            migrationBuilder.AddColumn<Guid[]>(
                name: "protected_caves",
                table: "pipeline_shares",
                type: "uuid[]",
                nullable: false,
                defaultValueSql: "'{}'::uuid[]");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "protected_lapsed_at",
                table: "pipeline_shares",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "held_caves",
                table: "pipeline_shares");

            migrationBuilder.DropColumn(
                name: "protected_caves",
                table: "pipeline_shares");

            migrationBuilder.DropColumn(
                name: "protected_lapsed_at",
                table: "pipeline_shares");
        }
    }
}
