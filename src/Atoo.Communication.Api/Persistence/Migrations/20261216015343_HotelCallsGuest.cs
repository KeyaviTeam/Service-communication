using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Atoo.Communication.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class HotelCallsGuest : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "callback_of_call_id",
                table: "guest_call",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "direction",
                table: "guest_call",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                // Les appels déjà en base sont tous du voyageur vers l'hôtel.
                defaultValue: "GuestToHotel");

            migrationBuilder.AddColumn<string>(
                name: "hotel_name",
                table: "guest_call",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "placed_by",
                table: "guest_call",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "callback_of_call_id",
                table: "guest_call");

            migrationBuilder.DropColumn(
                name: "direction",
                table: "guest_call");

            migrationBuilder.DropColumn(
                name: "hotel_name",
                table: "guest_call");

            migrationBuilder.DropColumn(
                name: "placed_by",
                table: "guest_call");
        }
    }
}
