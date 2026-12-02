using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Atoo.Communication.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Messages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "conversation",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    guest_id = table.Column<Guid>(type: "uuid", nullable: true),
                    establishment_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reservation_reference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    guest_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    writable_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    is_cancelled = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_message_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_message_side = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    last_message_preview = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    requester_read_up_to = table.Column<long>(type: "bigint", nullable: false),
                    requester_read_message_id = table.Column<Guid>(type: "uuid", nullable: true),
                    team_read_up_to = table.Column<long>(type: "bigint", nullable: false),
                    team_read_message_id = table.Column<Guid>(type: "uuid", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_conversation", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "message",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    conversation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    author_side = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    author_id = table.Column<Guid>(type: "uuid", nullable: false),
                    text = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    client_message_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reservation_reference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_message", x => x.id);
                    table.ForeignKey(
                        name: "fk_message_conversation_conversation_id",
                        column: x => x.conversation_id,
                        principalTable: "conversation",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_conversation_guest",
                table: "conversation",
                columns: new[] { "guest_id", "last_message_at" });

            migrationBuilder.CreateIndex(
                name: "ix_conversation_hotel_inbox",
                table: "conversation",
                columns: new[] { "establishment_id", "last_message_at" });

            migrationBuilder.CreateIndex(
                name: "ix_conversation_kind",
                table: "conversation",
                columns: new[] { "kind", "last_message_at" });

            migrationBuilder.CreateIndex(
                name: "ux_conversation_one_guest_support",
                table: "conversation",
                column: "guest_id",
                unique: true,
                filter: "kind = 'GuestSupport'");

            migrationBuilder.CreateIndex(
                name: "ux_conversation_one_hotel_support",
                table: "conversation",
                column: "establishment_id",
                unique: true,
                filter: "kind = 'HotelSupport'");

            migrationBuilder.CreateIndex(
                name: "ux_conversation_one_per_stay",
                table: "conversation",
                column: "reservation_reference",
                unique: true,
                filter: "kind = 'Stay'");

            migrationBuilder.CreateIndex(
                name: "ix_message_author_id_created_at",
                table: "message",
                columns: new[] { "author_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_message_conversation_id_number",
                table: "message",
                columns: new[] { "conversation_id", "number" });

            migrationBuilder.CreateIndex(
                name: "ix_message_number",
                table: "message",
                column: "number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_message_client_message_id",
                table: "message",
                columns: new[] { "conversation_id", "author_id", "client_message_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "message");

            migrationBuilder.DropTable(
                name: "conversation");
        }
    }
}
