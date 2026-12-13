using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SyncDev.Intelligence.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddAiRunIdempotencyAndProps : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "caller_client_id",
                schema: "ai",
                table: "ai_runs",
                type: "character varying(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "idempotency_key",
                schema: "ai",
                table: "ai_runs",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "input_json",
                schema: "ai",
                table: "ai_runs",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "properties_json",
                schema: "ai",
                table: "ai_runs",
                type: "jsonb",
                nullable: false,
                defaultValueSql: "'{}'::jsonb");

            migrationBuilder.CreateIndex(
                name: "ai_runs_idempotency_idx",
                schema: "ai",
                table: "ai_runs",
                column: "idempotency_key",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ai_runs_idempotency_idx",
                schema: "ai",
                table: "ai_runs");

            migrationBuilder.DropColumn(
                name: "caller_client_id",
                schema: "ai",
                table: "ai_runs");

            migrationBuilder.DropColumn(
                name: "idempotency_key",
                schema: "ai",
                table: "ai_runs");

            migrationBuilder.DropColumn(
                name: "input_json",
                schema: "ai",
                table: "ai_runs");

            migrationBuilder.DropColumn(
                name: "properties_json",
                schema: "ai",
                table: "ai_runs");
        }
    }
}
