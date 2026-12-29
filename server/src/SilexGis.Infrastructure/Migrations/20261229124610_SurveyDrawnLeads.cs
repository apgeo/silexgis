using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SilexGis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class SurveyDrawnLeads : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_pipeline_station_bindings_station",
                table: "pipeline_station_bindings");

            migrationBuilder.AddColumn<decimal>(
                name: "explored_m",
                table: "pipeline_station_bindings",
                type: "numeric(12,2)",
                precision: 12,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "lead_text",
                table: "pipeline_station_bindings",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<short>(
                name: "source",
                table: "pipeline_station_bindings",
                type: "smallint",
                nullable: false,
                defaultValue: (short)0);

            migrationBuilder.AddColumn<string>(
                name: "survey_label",
                table: "pipeline_station_bindings",
                type: "character varying(400)",
                maxLength: 400,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "drawn_error",
                table: "pipeline_data_states",
                type: "character varying(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "drawn_model_id",
                table: "pipeline_data_states",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "drawn_model_read_at",
                table: "pipeline_data_states",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "drawn_sha256",
                table: "pipeline_data_states",
                type: "character(64)",
                fixedLength: true,
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_station_bindings_target",
                table: "pipeline_station_bindings",
                columns: new[] { "pipeline_project_id", "target_id" });

            migrationBuilder.CreateIndex(
                name: "ux_pipeline_station_bindings_station",
                table: "pipeline_station_bindings",
                columns: new[] { "pipeline_project_id", "target_id", "kind", "station_name" },
                unique: true,
                filter: "source = 0");

            migrationBuilder.CreateIndex(
                name: "ix_pipeline_data_states_drawn_model_id",
                table: "pipeline_data_states",
                column: "drawn_model_id");

            migrationBuilder.AddForeignKey(
                name: "fk_pipeline_data_states_survey_models_drawn_model_id",
                table: "pipeline_data_states",
                column: "drawn_model_id",
                principalTable: "survey_models",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_pipeline_data_states_survey_models_drawn_model_id",
                table: "pipeline_data_states");

            migrationBuilder.DropIndex(
                name: "ix_pipeline_station_bindings_target",
                table: "pipeline_station_bindings");

            migrationBuilder.DropIndex(
                name: "ux_pipeline_station_bindings_station",
                table: "pipeline_station_bindings");

            migrationBuilder.DropIndex(
                name: "ix_pipeline_data_states_drawn_model_id",
                table: "pipeline_data_states");

            // Several drawn continuations stand at one station, which the older unique index does not allow.
            migrationBuilder.Sql("DELETE FROM pipeline_station_bindings WHERE source = 1;");

            migrationBuilder.DropColumn(
                name: "explored_m",
                table: "pipeline_station_bindings");

            migrationBuilder.DropColumn(
                name: "lead_text",
                table: "pipeline_station_bindings");

            migrationBuilder.DropColumn(
                name: "source",
                table: "pipeline_station_bindings");

            migrationBuilder.DropColumn(
                name: "survey_label",
                table: "pipeline_station_bindings");

            migrationBuilder.DropColumn(
                name: "drawn_error",
                table: "pipeline_data_states");

            migrationBuilder.DropColumn(
                name: "drawn_model_id",
                table: "pipeline_data_states");

            migrationBuilder.DropColumn(
                name: "drawn_model_read_at",
                table: "pipeline_data_states");

            migrationBuilder.DropColumn(
                name: "drawn_sha256",
                table: "pipeline_data_states");

            migrationBuilder.CreateIndex(
                name: "ux_pipeline_station_bindings_station",
                table: "pipeline_station_bindings",
                columns: new[] { "pipeline_project_id", "target_id", "kind", "station_name" },
                unique: true);
        }
    }
}
