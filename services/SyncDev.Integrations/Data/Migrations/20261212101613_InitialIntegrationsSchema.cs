using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SyncDev.Integrations.Data.Migrations
{
    /// <inheritdoc />
    public partial class InitialIntegrationsSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "integrations");

            migrationBuilder.CreateTable(
                name: "inbox_messages",
                schema: "integrations",
                columns: table => new
                {
                    message_id = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    consumer_group = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    processed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_inbox_messages", x => new { x.message_id, x.consumer_group });
                });

            migrationBuilder.CreateTable(
                name: "integration_audit_entries",
                schema: "integrations",
                columns: table => new
                {
                    message_id = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    room_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    event_type = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    correlation_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    trace_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    received_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_integration_audit_entries", x => x.message_id);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "inbox_messages",
                schema: "integrations");

            migrationBuilder.DropTable(
                name: "integration_audit_entries",
                schema: "integrations");
        }
    }
}
