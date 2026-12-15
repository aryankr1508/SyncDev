using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SyncDev.Gateway.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddRoomEventTypesForFilesAndMcp : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_syncdev_room_events_type",
                schema: "core",
                table: "syncdev_room_events");

            migrationBuilder.AddCheckConstraint(
                name: "ck_syncdev_room_events_type",
                schema: "core",
                table: "syncdev_room_events",
                sql: "event_type IN ('code', 'checkpoint', 'restore', 'run', 'test-run', 'settings', 'role', 'ai-patch', 'file-save', 'file-delete', 'mcp-proposal')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_syncdev_room_events_type",
                schema: "core",
                table: "syncdev_room_events");

            migrationBuilder.AddCheckConstraint(
                name: "ck_syncdev_room_events_type",
                schema: "core",
                table: "syncdev_room_events",
                sql: "event_type IN ('code', 'checkpoint', 'restore', 'run', 'test-run', 'settings', 'role', 'ai-patch')");
        }
    }
}
