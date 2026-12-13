using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SyncDev.Intelligence.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddAiRunOneActivePerRoomIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ai_runs_one_active_per_room_idx",
                schema: "ai",
                table: "ai_runs",
                column: "room_id",
                unique: true,
                filter: "status IN ('queued', 'running')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ai_runs_one_active_per_room_idx",
                schema: "ai",
                table: "ai_runs");
        }
    }
}
