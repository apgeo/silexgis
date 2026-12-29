using System;
using Microsoft.EntityFrameworkCore.Migrations;
using NetTopologySuite.Geometries;

#nullable disable

namespace SilexGis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddTerrainSearches : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "terrain_searches",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<short>(type: "smallint", nullable: false),
                    area_feature_id = table.Column<Guid>(type: "uuid", nullable: false),
                    cell_meters = table.Column<double>(type: "double precision", nullable: false),
                    parameters = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb"),
                    requested_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    terrain_build_id = table.Column<Guid>(type: "uuid", nullable: true),
                    resolution_m = table.Column<double>(type: "double precision", nullable: true),
                    resolution_stated = table.Column<bool>(type: "boolean", nullable: false),
                    tool_version = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    found_count = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<short>(type: "smallint", nullable: false),
                    error_code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    message = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    processing_job_id = table.Column<long>(type: "bigint", nullable: true),
                    import_batch_id = table.Column<Guid>(type: "uuid", nullable: true),
                    computed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_terrain_searches", x => x.id);
                    table.CheckConstraint("ck_terrain_searches_cell_meters", "cell_meters > 0");
                    table.ForeignKey(
                        name: "fk_terrain_searches_features_area_feature_id",
                        column: x => x.area_feature_id,
                        principalTable: "features",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_terrain_searches_import_batches_import_batch_id",
                        column: x => x.import_batch_id,
                        principalTable: "import_batches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_terrain_searches_processing_jobs_processing_job_id",
                        column: x => x.processing_job_id,
                        principalTable: "processing_jobs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_terrain_searches_users_requested_by_user_id",
                        column: x => x.requested_by_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "terrain_candidates",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    terrain_search_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<int>(type: "integer", nullable: false),
                    parent_id = table.Column<Guid>(type: "uuid", nullable: true),
                    kind = table.Column<short>(type: "smallint", nullable: false),
                    outline = table.Column<Polygon>(type: "geometry(Polygon, 4326)", nullable: false),
                    lowest_point = table.Column<Point>(type: "geometry(Point, 4326)", nullable: false),
                    depth_m = table.Column<double>(type: "double precision", nullable: false),
                    rim_elevation_m = table.Column<double>(type: "double precision", nullable: false),
                    floor_elevation_m = table.Column<double>(type: "double precision", nullable: false),
                    area_m2 = table.Column<double>(type: "double precision", nullable: false),
                    perimeter_m = table.Column<double>(type: "double precision", nullable: false),
                    roundness = table.Column<double>(type: "double precision", nullable: false),
                    long_axis_m = table.Column<double>(type: "double precision", nullable: true),
                    short_axis_m = table.Column<double>(type: "double precision", nullable: true),
                    long_axis_azimuth_degrees = table.Column<double>(type: "double precision", nullable: true),
                    volume_m3 = table.Column<double>(type: "double precision", nullable: true),
                    steepness_degrees = table.Column<double>(type: "double precision", nullable: false),
                    touches_edge = table.Column<bool>(type: "boolean", nullable: false),
                    drained_m2 = table.Column<double>(type: "double precision", nullable: true),
                    depth_score = table.Column<double>(type: "double precision", nullable: true),
                    steepness_score = table.Column<double>(type: "double precision", nullable: true),
                    drainage_score = table.Column<double>(type: "double precision", nullable: true),
                    score = table.Column<double>(type: "double precision", nullable: true),
                    state = table.Column<short>(type: "smallint", nullable: false),
                    decided_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    feature_id = table.Column<Guid>(type: "uuid", nullable: true),
                    import_batch_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_terrain_candidates", x => x.id);
                    table.ForeignKey(
                        name: "fk_terrain_candidates_features_feature_id",
                        column: x => x.feature_id,
                        principalTable: "features",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_terrain_candidates_import_batches_import_batch_id",
                        column: x => x.import_batch_id,
                        principalTable: "import_batches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_terrain_candidates_terrain_candidates_parent_id",
                        column: x => x.parent_id,
                        principalTable: "terrain_candidates",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_terrain_candidates_terrain_searches_terrain_search_id",
                        column: x => x.terrain_search_id,
                        principalTable: "terrain_searches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_terrain_candidates_users_decided_by_user_id",
                        column: x => x.decided_by_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "ix_terrain_candidates_decided_by_user_id",
                table: "terrain_candidates",
                column: "decided_by_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_terrain_candidates_feature_id",
                table: "terrain_candidates",
                column: "feature_id");

            migrationBuilder.CreateIndex(
                name: "ix_terrain_candidates_import_batch_id",
                table: "terrain_candidates",
                column: "import_batch_id");

            migrationBuilder.CreateIndex(
                name: "ix_terrain_candidates_lowest_point",
                table: "terrain_candidates",
                column: "lowest_point")
                .Annotation("Npgsql:IndexMethod", "gist");

            migrationBuilder.CreateIndex(
                name: "ix_terrain_candidates_outline",
                table: "terrain_candidates",
                column: "outline")
                .Annotation("Npgsql:IndexMethod", "gist");

            migrationBuilder.CreateIndex(
                name: "ix_terrain_candidates_parent_id",
                table: "terrain_candidates",
                column: "parent_id");

            migrationBuilder.CreateIndex(
                name: "ux_terrain_candidates_terrain_search_id_number",
                table: "terrain_candidates",
                columns: new[] { "terrain_search_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_terrain_searches_area_feature_id",
                table: "terrain_searches",
                column: "area_feature_id");

            migrationBuilder.CreateIndex(
                name: "ix_terrain_searches_import_batch_id",
                table: "terrain_searches",
                column: "import_batch_id");

            migrationBuilder.CreateIndex(
                name: "ix_terrain_searches_processing_job_id",
                table: "terrain_searches",
                column: "processing_job_id");

            migrationBuilder.CreateIndex(
                name: "ix_terrain_searches_requested_by_user_id",
                table: "terrain_searches",
                column: "requested_by_user_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "terrain_candidates");

            migrationBuilder.DropTable(
                name: "terrain_searches");
        }
    }
}
