using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SilexGis.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class TripInvitationWithdrawn : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "withdrawn_at",
                table: "trip_invitations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "withdrawn_by_user_id",
                table: "trip_invitations",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_trip_invitations_withdrawn_by_user_id",
                table: "trip_invitations",
                column: "withdrawn_by_user_id");

            migrationBuilder.AddForeignKey(
                name: "fk_trip_invitations_users_withdrawn_by_user_id",
                table: "trip_invitations",
                column: "withdrawn_by_user_id",
                principalTable: "users",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_trip_invitations_users_withdrawn_by_user_id",
                table: "trip_invitations");

            migrationBuilder.DropIndex(
                name: "ix_trip_invitations_withdrawn_by_user_id",
                table: "trip_invitations");

            migrationBuilder.DropColumn(
                name: "withdrawn_at",
                table: "trip_invitations");

            migrationBuilder.DropColumn(
                name: "withdrawn_by_user_id",
                table: "trip_invitations");
        }
    }
}
