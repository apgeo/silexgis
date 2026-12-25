using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SilexGis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class MarkShippedChecklistGiven : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The shipped trip purposes are pointed at the shipped checklist only on a fresh
            // installation, when that list is first created. The list may have been deleted here,
            // which leaves no row, so an installation already in use is marked as given it and its
            // purposes stay as they are. Trip purposes are seeded on every start: a database that
            // has none has never been started, gets no mark, and the seeder writes it.
            migrationBuilder.Sql("""
                INSERT INTO app_settings (key, value, created_at, updated_at)
                SELECT 'shippedChecklistGiven', 'true'::jsonb, now(), now()
                WHERE EXISTS (SELECT 1 FROM trip_types)
                ON CONFLICT (key) DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM app_settings WHERE key = 'shippedChecklistGiven';");
        }
    }
}
