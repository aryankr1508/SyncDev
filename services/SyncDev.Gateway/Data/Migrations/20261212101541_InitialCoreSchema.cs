using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SyncDev.Gateway.Data.Migrations
{
    /// <inheritdoc />
    public partial class InitialCoreSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "core");

            migrationBuilder.CreateTable(
                name: "outbox_messages",
                schema: "core",
                columns: table => new
                {
                    message_id = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    topic = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    partition_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    payload = table.Column<byte[]>(type: "bytea", nullable: false),
                    correlation_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false, defaultValue: ""),
                    trace_parent = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, defaultValue: ""),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    processed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    last_error = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_outbox_messages", x => x.message_id);
                });

            migrationBuilder.CreateTable(
                name: "syncdev_rooms",
                schema: "core",
                columns: table => new
                {
                    room_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    code = table.Column<string>(type: "character varying(500000)", maxLength: 500000, nullable: false, defaultValue: ""),
                    revision = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false, defaultValue: ""),
                    author_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false, defaultValue: ""),
                    host_key_hash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false, defaultValue: ""),
                    mode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "interview"),
                    edit_policy = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "everyone"),
                    ai_policy = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "hints-only"),
                    language = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false, defaultValue: "javascript"),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_syncdev_rooms", x => x.room_id);
                    table.CheckConstraint("ck_syncdev_rooms_ai_policy", "ai_policy IN ('off', 'hints-only', 'copilot', 'agent')");
                    table.CheckConstraint("ck_syncdev_rooms_edit_policy", "edit_policy IN ('everyone', 'host-only')");
                    table.CheckConstraint("ck_syncdev_rooms_mode", "mode IN ('interview', 'training', 'debugging')");
                });

            migrationBuilder.CreateTable(
                name: "syncdev_room_clients",
                schema: "core",
                columns: table => new
                {
                    room_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    client_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    username = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    role = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "participant"),
                    token_hash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false, defaultValue: ""),
                    seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_syncdev_room_clients", x => new { x.room_id, x.client_id });
                    table.CheckConstraint("ck_syncdev_room_clients_role", "role IN ('host', 'participant', 'observer')");
                    table.ForeignKey(
                        name: "fk_syncdev_room_clients_syncdev_rooms_room_id",
                        column: x => x.room_id,
                        principalSchema: "core",
                        principalTable: "syncdev_rooms",
                        principalColumn: "room_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "syncdev_room_events",
                schema: "core",
                columns: table => new
                {
                    event_id = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    room_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    event_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    revision = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false, defaultValue: ""),
                    actor_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false, defaultValue: ""),
                    actor_name = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, defaultValue: ""),
                    code = table.Column<string>(type: "character varying(500000)", maxLength: 500000, nullable: false, defaultValue: ""),
                    metadata = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb"),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_syncdev_room_events", x => new { x.room_id, x.event_id });
                    table.CheckConstraint("ck_syncdev_room_events_type", "event_type IN ('code', 'checkpoint', 'restore', 'run', 'test-run', 'settings', 'role', 'ai-patch')");
                    table.ForeignKey(
                        name: "fk_syncdev_room_events_syncdev_rooms_room_id",
                        column: x => x.room_id,
                        principalSchema: "core",
                        principalTable: "syncdev_rooms",
                        principalColumn: "room_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "syncdev_room_tests",
                schema: "core",
                columns: table => new
                {
                    room_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    test_id = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    label = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    stdin = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: false, defaultValue: ""),
                    expected_output = table.Column<string>(type: "character varying(50000)", maxLength: 50000, nullable: false, defaultValue: ""),
                    is_hidden = table.Column<bool>(type: "boolean", nullable: false),
                    created_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false, defaultValue: ""),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_syncdev_room_tests", x => new { x.room_id, x.test_id });
                    table.ForeignKey(
                        name: "fk_syncdev_room_tests_syncdev_rooms_room_id",
                        column: x => x.room_id,
                        principalSchema: "core",
                        principalTable: "syncdev_rooms",
                        principalColumn: "room_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "outbox_messages_unprocessed_idx",
                schema: "core",
                table: "outbox_messages",
                columns: new[] { "processed_at_utc", "created_at_utc" });

            migrationBuilder.CreateIndex(
                name: "syncdev_room_clients_seen_at_idx",
                schema: "core",
                table: "syncdev_room_clients",
                columns: new[] { "room_id", "seen_at" });

            migrationBuilder.CreateIndex(
                name: "syncdev_room_events_created_at_idx",
                schema: "core",
                table: "syncdev_room_events",
                columns: new[] { "room_id", "created_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "syncdev_rooms_expires_at_idx",
                schema: "core",
                table: "syncdev_rooms",
                column: "expires_at");

            migrationBuilder.Sql("""
                create or replace function core.prune_syncdev_room_events()
                returns trigger
                language plpgsql
                security definer
                set search_path = core
                as $$
                begin
                    delete from core.syncdev_room_events
                    where (room_id, event_id) in (
                        select room_id, event_id
                        from core.syncdev_room_events
                        where room_id = new.room_id
                        order by created_at desc, event_id desc
                        offset 120
                    );
                    return new;
                end;
                $$;

                drop trigger if exists syncdev_room_events_prune_trigger
                    on core.syncdev_room_events;
                create trigger syncdev_room_events_prune_trigger
                after insert on core.syncdev_room_events
                for each row execute function core.prune_syncdev_room_events();

                revoke all on function core.prune_syncdev_room_events() from public;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                drop trigger if exists syncdev_room_events_prune_trigger on core.syncdev_room_events;
                drop function if exists core.prune_syncdev_room_events();
                """);

            migrationBuilder.DropTable(
                name: "outbox_messages",
                schema: "core");

            migrationBuilder.DropTable(
                name: "syncdev_room_clients",
                schema: "core");

            migrationBuilder.DropTable(
                name: "syncdev_room_events",
                schema: "core");

            migrationBuilder.DropTable(
                name: "syncdev_room_tests",
                schema: "core");

            migrationBuilder.DropTable(
                name: "syncdev_rooms",
                schema: "core");
        }
    }
}
