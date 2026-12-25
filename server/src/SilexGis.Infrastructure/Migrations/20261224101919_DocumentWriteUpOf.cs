using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SilexGis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class DocumentWriteUpOf : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "write_up_of_id",
                table: "documents",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_documents_write_up_of_id",
                table: "documents",
                column: "write_up_of_id",
                filter: "write_up_of_id is not null");

            // The write-ups already here say which trip or camp they are of, where that is proven.
            migrationBuilder.Sql(WriteUpOfSql.Backfill);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_documents_write_up_of_id",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "write_up_of_id",
                table: "documents");
        }
    }
}
