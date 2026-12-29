using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SilexGis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ScanComparisons : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "scan_comparisons",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    cave_feature_id = table.Column<Guid>(type: "uuid", nullable: false),
                    scan_model_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_model_id = table.Column<Guid>(type: "uuid", nullable: true),
                    outline_artifact_id = table.Column<Guid>(type: "uuid", nullable: true),
                    placement_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    line_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    running_of = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    status = table.Column<short>(type: "smallint", nullable: false),
                    error_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    figures = table.Column<string>(type: "jsonb", nullable: true),
                    stations = table.Column<string>(type: "jsonb", nullable: true),
                    requested_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_scan_comparisons", x => x.id);
                    table.ForeignKey(
                        name: "fk_scan_comparisons_features_cave_feature_id",
                        column: x => x.cave_feature_id,
                        principalTable: "features",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_scan_comparisons_survey_models_line_model_id",
                        column: x => x.line_model_id,
                        principalTable: "survey_models",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_scan_comparisons_survey_models_scan_model_id",
                        column: x => x.scan_model_id,
                        principalTable: "survey_models",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_scan_comparisons_users_requested_by",
                        column: x => x.requested_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "ix_scan_comparisons_cave_feature_id",
                table: "scan_comparisons",
                column: "cave_feature_id");

            migrationBuilder.CreateIndex(
                name: "ix_scan_comparisons_line_model_id",
                table: "scan_comparisons",
                column: "line_model_id");

            migrationBuilder.CreateIndex(
                name: "ix_scan_comparisons_requested_by",
                table: "scan_comparisons",
                column: "requested_by");

            migrationBuilder.CreateIndex(
                name: "ix_scan_comparisons_scan_model_id",
                table: "scan_comparisons",
                column: "scan_model_id");

            migrationBuilder.CreateIndex(
                name: "ux_scan_comparisons_scan_line",
                table: "scan_comparisons",
                columns: new[] { "scan_model_id", "line_model_id" },
                unique: true,
                filter: "line_model_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "scan_comparisons");
        }
    }
}
