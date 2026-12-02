using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Atoo.Communication.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "call_device",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    establishment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    label = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    secret_hash = table.Column<byte[]>(type: "bytea", maxLength: 32, nullable: false),
                    registered_by = table.Column<Guid>(type: "uuid", nullable: false),
                    registered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    revoked_by = table.Column<Guid>(type: "uuid", nullable: true),
                    revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_call_device", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "call_line",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    establishment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    is_guest_entry = table.Column<bool>(type: "boolean", nullable: false),
                    ring_timeout_seconds = table.Column<int>(type: "integer", nullable: false),
                    backup_line_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_call_line", x => x.id);
                    table.ForeignKey(
                        name: "fk_call_line_call_line_backup_line_id",
                        column: x => x.backup_line_id,
                        principalTable: "call_line",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "duty_session",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    employee_id = table.Column<Guid>(type: "uuid", nullable: false),
                    establishment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    end_reason = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_duty_session", x => x.id);
                    table.ForeignKey(
                        name: "fk_duty_session_call_device_device_id",
                        column: x => x.device_id,
                        principalTable: "call_device",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "guest_call",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    establishment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reservation_reference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    caller_id = table.Column<Guid>(type: "uuid", nullable: false),
                    caller_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    room_number = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    stage = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ring_deadline = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    answered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    answered_by = table.Column<Guid>(type: "uuid", nullable: true),
                    ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    end_reason = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    callback_claimed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    callback_claimed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    callback_done_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_guest_call", x => x.id);
                    table.ForeignKey(
                        name: "fk_guest_call_call_line_line_id",
                        column: x => x.line_id,
                        principalTable: "call_line",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "line_member",
                columns: table => new
                {
                    line_id = table.Column<Guid>(type: "uuid", nullable: false),
                    employee_id = table.Column<Guid>(type: "uuid", nullable: false),
                    added_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_line_member", x => new { x.line_id, x.employee_id });
                    table.ForeignKey(
                        name: "fk_line_member_call_line_line_id",
                        column: x => x.line_id,
                        principalTable: "call_line",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "call_ring",
                columns: table => new
                {
                    call_id = table.Column<Guid>(type: "uuid", nullable: false),
                    employee_id = table.Column<Guid>(type: "uuid", nullable: false),
                    stage = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    rung_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    declined_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_call_ring", x => new { x.call_id, x.employee_id });
                    table.ForeignKey(
                        name: "fk_call_ring_guest_call_call_id",
                        column: x => x.call_id,
                        principalTable: "guest_call",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_call_device_establishment_id",
                table: "call_device",
                column: "establishment_id");

            migrationBuilder.CreateIndex(
                name: "ix_call_line_backup_line_id",
                table: "call_line",
                column: "backup_line_id");

            migrationBuilder.CreateIndex(
                name: "ix_call_line_establishment",
                table: "call_line",
                column: "establishment_id");

            migrationBuilder.CreateIndex(
                name: "ux_call_line_one_guest_entry_per_hotel",
                table: "call_line",
                column: "establishment_id",
                unique: true,
                filter: "is_guest_entry");

            migrationBuilder.CreateIndex(
                name: "ix_duty_session_device_id",
                table: "duty_session",
                column: "device_id");

            migrationBuilder.CreateIndex(
                name: "ix_duty_session_open_by_hotel",
                table: "duty_session",
                column: "establishment_id",
                filter: "ended_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ux_duty_session_one_open_per_employee",
                table: "duty_session",
                columns: new[] { "employee_id", "establishment_id" },
                unique: true,
                filter: "ended_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_guest_call_caller_id_created_at",
                table: "guest_call",
                columns: new[] { "caller_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_guest_call_establishment_id_created_at",
                table: "guest_call",
                columns: new[] { "establishment_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_guest_call_line_id",
                table: "guest_call",
                column: "line_id");

            migrationBuilder.CreateIndex(
                name: "ix_guest_call_ringing_deadline",
                table: "guest_call",
                column: "ring_deadline",
                filter: "status = 'Ringing'");

            migrationBuilder.CreateIndex(
                name: "ux_guest_call_one_ongoing_per_reservation",
                table: "guest_call",
                column: "reservation_reference",
                unique: true,
                filter: "status IN ('Ringing', 'Answered')");

            migrationBuilder.CreateIndex(
                name: "ix_line_member_employee_id",
                table: "line_member",
                column: "employee_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "call_ring");

            migrationBuilder.DropTable(
                name: "duty_session");

            migrationBuilder.DropTable(
                name: "line_member");

            migrationBuilder.DropTable(
                name: "guest_call");

            migrationBuilder.DropTable(
                name: "call_device");

            migrationBuilder.DropTable(
                name: "call_line");
        }
    }
}
