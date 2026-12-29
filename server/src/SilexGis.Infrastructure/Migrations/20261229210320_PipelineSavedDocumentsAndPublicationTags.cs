using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SilexGis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class PipelineSavedDocumentsAndPublicationTags : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "tag_error_code",
                table: "pipeline_publications",
                type: "character varying(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "tag_name",
                table: "pipeline_publications",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "tagged_at",
                table: "pipeline_publications",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "tag_publications",
                table: "pipeline_projects",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "replacement_error",
                table: "geofiles",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "replacement_sha256",
                table: "geofiles",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<Guid[]>(
                name: "build_caves",
                table: "documents",
                type: "uuid[]",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "pipeline_saved_documents",
                columns: table => new
                {
                    pipeline_project_id = table.Column<Guid>(type: "uuid", nullable: false),
                    target_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    output_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    cave_feature_id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    last_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    saved_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pipeline_saved_documents", x => new { x.pipeline_project_id, x.target_id, x.output_id });
                    table.ForeignKey(
                        name: "fk_pipeline_saved_documents_caves_cave_feature_id",
                        column: x => x.cave_feature_id,
                        principalTable: "caves",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pipeline_saved_documents_documents_document_id",
                        column: x => x.document_id,
                        principalTable: "documents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pipeline_saved_documents_pipeline_projects_pipeline_project",
                        column: x => x.pipeline_project_id,
                        principalTable: "pipeline_projects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_pipeline_saved_documents_users_saved_by",
                        column: x => x.saved_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "ix_documents_build_caves",
                table: "documents",
                column: "build_caves",
                filter: "build_caves is not null")
                .Annotation("Npgsql:IndexMethod", "gin");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_saved_documents_cave_feature_id",
                table: "pipeline_saved_documents",
                column: "cave_feature_id");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_saved_documents_document_id",
                table: "pipeline_saved_documents",
                column: "document_id");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_saved_documents_saved_by",
                table: "pipeline_saved_documents",
                column: "saved_by");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "pipeline_saved_documents");

            migrationBuilder.DropIndex(
                name: "ix_documents_build_caves",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "tag_error_code",
                table: "pipeline_publications");

            migrationBuilder.DropColumn(
                name: "tag_name",
                table: "pipeline_publications");

            migrationBuilder.DropColumn(
                name: "tagged_at",
                table: "pipeline_publications");

            migrationBuilder.DropColumn(
                name: "tag_publications",
                table: "pipeline_projects");

            migrationBuilder.DropColumn(
                name: "replacement_error",
                table: "geofiles");

            migrationBuilder.DropColumn(
                name: "replacement_sha256",
                table: "geofiles");

            migrationBuilder.DropColumn(
                name: "build_caves",
                table: "documents");
        }
    }
}
