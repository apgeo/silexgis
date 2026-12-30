using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SilexGis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddTerrainFlowResults : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "terrain_flow_results",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    area_feature_id = table.Column<Guid>(type: "uuid", nullable: false),
                    cell_meters = table.Column<double>(type: "double precision", nullable: false),
                    margin_meters = table.Column<double>(type: "double precision", nullable: false),
                    depressions = table.Column<short>(type: "smallint", nullable: false),
                    shallow_meters = table.Column<double>(type: "double precision", nullable: false),
                    requested_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    terrain_build_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<short>(type: "smallint", nullable: false),
                    error_code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    message = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    processing_job_id = table.Column<long>(type: "bigint", nullable: true),
                    summary = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb"),
                    west = table.Column<double>(type: "double precision", nullable: true),
                    south = table.Column<double>(type: "double precision", nullable: true),
                    east = table.Column<double>(type: "double precision", nullable: true),
                    north = table.Column<double>(type: "double precision", nullable: true),
                    columns = table.Column<int>(type: "integer", nullable: true),
                    rows = table.Column<int>(type: "integer", nullable: true),
                    size_bytes = table.Column<long>(type: "bigint", nullable: false),
                    computed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_terrain_flow_results", x => x.id);
                    table.CheckConstraint("ck_terrain_flow_results_sizes", "cell_meters > 0 AND margin_meters >= 0 AND shallow_meters >= 0");
                    table.ForeignKey(
                        name: "fk_terrain_flow_results_features_area_feature_id",
                        column: x => x.area_feature_id,
                        principalTable: "features",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_terrain_flow_results_processing_jobs_processing_job_id",
                        column: x => x.processing_job_id,
                        principalTable: "processing_jobs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_terrain_flow_results_users_requested_by_user_id",
                        column: x => x.requested_by_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_terrain_flow_results_area_feature_id",
                table: "terrain_flow_results",
                column: "area_feature_id");

            migrationBuilder.CreateIndex(
                name: "ix_terrain_flow_results_processing_job_id",
                table: "terrain_flow_results",
                column: "processing_job_id");

            migrationBuilder.CreateIndex(
                name: "ix_terrain_flow_results_requested_by_user_id",
                table: "terrain_flow_results",
                column: "requested_by_user_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "terrain_flow_results");
        }
    }
}
