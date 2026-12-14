using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SyncDev.Gateway.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddGrowthSaaSAndTotpSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "recovery_codes_hash_json",
                schema: "core",
                table: "users",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "totp_enabled",
                schema: "core",
                table: "users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "totp_secret_protected",
                schema: "core",
                table: "users",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "training_paths",
                schema: "core",
                columns: table => new
                {
                    training_path_id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    title = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    problem_ids_json = table.Column<string>(type: "text", nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_training_paths", x => x.training_path_id);
                });

            migrationBuilder.CreateTable(
                name: "usage_meters",
                schema: "core",
                columns: table => new
                {
                    usage_meter_id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    date_utc = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    execution_count = table.Column<int>(type: "integer", nullable: false),
                    execution_duration_ms = table.Column<long>(type: "bigint", nullable: false),
                    ai_run_count = table.Column<int>(type: "integer", nullable: false),
                    evaluation_count = table.Column<int>(type: "integer", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_usage_meters", x => x.usage_meter_id);
                });

            migrationBuilder.CreateIndex(
                name: "training_paths_workspace_idx",
                schema: "core",
                table: "training_paths",
                column: "workspace_id");

            migrationBuilder.CreateIndex(
                name: "usage_meters_ws_date_uidx",
                schema: "core",
                table: "usage_meters",
                columns: new[] { "workspace_id", "date_utc" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "training_paths",
                schema: "core");

            migrationBuilder.DropTable(
                name: "usage_meters",
                schema: "core");

            migrationBuilder.DropColumn(
                name: "recovery_codes_hash_json",
                schema: "core",
                table: "users");

            migrationBuilder.DropColumn(
                name: "totp_enabled",
                schema: "core",
                table: "users");

            migrationBuilder.DropColumn(
                name: "totp_secret_protected",
                schema: "core",
                table: "users");
        }
    }
}
