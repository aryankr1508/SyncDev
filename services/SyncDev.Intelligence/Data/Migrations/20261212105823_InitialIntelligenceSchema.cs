using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SyncDev.Intelligence.Data.Migrations
{
    /// <inheritdoc />
    public partial class InitialIntelligenceSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "ai");

            migrationBuilder.CreateTable(
                name: "ai_proposals",
                schema: "ai",
                columns: table => new
                {
                    proposal_id = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    room_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    thread_id = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    base_revision = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    language = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    hunks = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'[]'::jsonb"),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, defaultValue: "pending"),
                    verified = table.Column<bool>(type: "boolean", nullable: false),
                    verification_summary = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false, defaultValue: ""),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    resolved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ai_proposals", x => x.proposal_id);
                });

            migrationBuilder.CreateTable(
                name: "ai_runs",
                schema: "ai",
                columns: table => new
                {
                    ai_run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    room_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    workspace_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    workflow = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: false),
                    caller_role = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    model_used = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    prompt_version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    prompt_tokens = table.Column<int>(type: "integer", nullable: false),
                    completion_tokens = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ai_runs", x => x.ai_run_id);
                });

            migrationBuilder.CreateTable(
                name: "budgets",
                schema: "ai",
                columns: table => new
                {
                    workspace_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    monthly_token_cap = table.Column<long>(type: "bigint", nullable: false),
                    room_token_cap = table.Column<long>(type: "bigint", nullable: false),
                    enforce_hard_stop = table.Column<bool>(type: "boolean", nullable: false),
                    local_models_only = table.Column<bool>(type: "boolean", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_budgets", x => x.workspace_id);
                });

            migrationBuilder.CreateTable(
                name: "copilot_threads",
                schema: "ai",
                columns: table => new
                {
                    thread_id = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    room_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    visibility = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    owner_client_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    locked = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_copilot_threads", x => x.thread_id);
                });

            migrationBuilder.CreateTable(
                name: "inbox_messages",
                schema: "ai",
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
                name: "provider_connections",
                schema: "ai",
                columns: table => new
                {
                    provider_connection_id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    owner_user_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false, defaultValue: ""),
                    scope = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false, defaultValue: "workspace"),
                    provider_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    display_name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    base_url = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    encrypted_api_key = table.Column<string>(type: "character varying(4096)", maxLength: 4096, nullable: false, defaultValue: ""),
                    masked_key = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, defaultValue: ""),
                    is_local = table.Column<bool>(type: "boolean", nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_provider_connections", x => x.provider_connection_id);
                });

            migrationBuilder.CreateTable(
                name: "usage_ledger",
                schema: "ai",
                columns: table => new
                {
                    usage_id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    room_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    ai_run_id = table.Column<Guid>(type: "uuid", nullable: true),
                    provider_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    model_id = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    prompt_tokens = table.Column<int>(type: "integer", nullable: false),
                    completion_tokens = table.Column<int>(type: "integer", nullable: false),
                    estimated_usd = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_usage_ledger", x => x.usage_id);
                });

            migrationBuilder.CreateTable(
                name: "ai_run_steps",
                schema: "ai",
                columns: table => new
                {
                    step_id = table.Column<Guid>(type: "uuid", nullable: false),
                    ai_run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    step_order = table.Column<int>(type: "integer", nullable: false),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    summary = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ai_run_steps", x => x.step_id);
                    table.ForeignKey(
                        name: "fk_ai_run_steps_ai_runs_ai_run_id",
                        column: x => x.ai_run_id,
                        principalSchema: "ai",
                        principalTable: "ai_runs",
                        principalColumn: "ai_run_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "copilot_messages",
                schema: "ai",
                columns: table => new
                {
                    message_id = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    thread_id = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    room_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    sender_role = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    author_name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    copilot_mode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    content = table.Column<string>(type: "character varying(100000)", maxLength: 100000, nullable: false),
                    proposal_json = table.Column<string>(type: "character varying(200000)", maxLength: 200000, nullable: false, defaultValue: ""),
                    model_used = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false, defaultValue: ""),
                    prompt_version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, defaultValue: ""),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_copilot_messages", x => x.message_id);
                    table.ForeignKey(
                        name: "fk_copilot_messages_copilot_threads_thread_id",
                        column: x => x.thread_id,
                        principalSchema: "ai",
                        principalTable: "copilot_threads",
                        principalColumn: "thread_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "model_routes",
                schema: "ai",
                columns: table => new
                {
                    model_route_id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    task_route = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    provider_connection_id = table.Column<Guid>(type: "uuid", nullable: false),
                    model_id = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    fallback_order = table.Column<int>(type: "integer", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_model_routes", x => x.model_route_id);
                    table.ForeignKey(
                        name: "fk_model_routes_provider_connections_provider_connection_id",
                        column: x => x.provider_connection_id,
                        principalSchema: "ai",
                        principalTable: "provider_connections",
                        principalColumn: "provider_connection_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ai_proposals_room_idx",
                schema: "ai",
                table: "ai_proposals",
                columns: new[] { "room_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_ai_run_steps_ai_run_id",
                schema: "ai",
                table: "ai_run_steps",
                column: "ai_run_id");

            migrationBuilder.CreateIndex(
                name: "ai_runs_room_idx",
                schema: "ai",
                table: "ai_runs",
                columns: new[] { "room_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ai_messages_thread_idx",
                schema: "ai",
                table: "copilot_messages",
                columns: new[] { "thread_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ai_threads_room_idx",
                schema: "ai",
                table: "copilot_threads",
                columns: new[] { "room_id", "visibility" });

            migrationBuilder.CreateIndex(
                name: "ai_model_routes_lookup_idx",
                schema: "ai",
                table: "model_routes",
                columns: new[] { "workspace_id", "task_route", "fallback_order" });

            migrationBuilder.CreateIndex(
                name: "ix_model_routes_provider_connection_id",
                schema: "ai",
                table: "model_routes",
                column: "provider_connection_id");

            migrationBuilder.CreateIndex(
                name: "ai_providers_workspace_idx",
                schema: "ai",
                table: "provider_connections",
                columns: new[] { "workspace_id", "scope" });

            migrationBuilder.CreateIndex(
                name: "ai_usage_room_idx",
                schema: "ai",
                table: "usage_ledger",
                column: "room_id");

            migrationBuilder.CreateIndex(
                name: "ai_usage_workspace_idx",
                schema: "ai",
                table: "usage_ledger",
                columns: new[] { "workspace_id", "created_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ai_proposals",
                schema: "ai");

            migrationBuilder.DropTable(
                name: "ai_run_steps",
                schema: "ai");

            migrationBuilder.DropTable(
                name: "budgets",
                schema: "ai");

            migrationBuilder.DropTable(
                name: "copilot_messages",
                schema: "ai");

            migrationBuilder.DropTable(
                name: "inbox_messages",
                schema: "ai");

            migrationBuilder.DropTable(
                name: "model_routes",
                schema: "ai");

            migrationBuilder.DropTable(
                name: "usage_ledger",
                schema: "ai");

            migrationBuilder.DropTable(
                name: "ai_runs",
                schema: "ai");

            migrationBuilder.DropTable(
                name: "copilot_threads",
                schema: "ai");

            migrationBuilder.DropTable(
                name: "provider_connections",
                schema: "ai");
        }
    }
}
