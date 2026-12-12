using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SyncDev.Execution.Data.Migrations
{
    /// <inheritdoc />
    public partial class InitialExecutionSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "execution");

            migrationBuilder.CreateTable(
                name: "evaluations",
                schema: "execution",
                columns: table => new
                {
                    evaluation_id = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    room_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    revision = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    language = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    code_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    tests_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    verified = table.Column<bool>(type: "boolean", nullable: false),
                    passed_count = table.Column<int>(type: "integer", nullable: false),
                    total_count = table.Column<int>(type: "integer", nullable: false),
                    results = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'[]'::jsonb"),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_evaluations", x => x.evaluation_id);
                });

            migrationBuilder.CreateTable(
                name: "inbox_messages",
                schema: "execution",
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
                name: "outbox_messages",
                schema: "execution",
                columns: table => new
                {
                    message_id = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    topic = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    partition_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    payload = table.Column<byte[]>(type: "bytea", nullable: false),
                    correlation_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    trace_parent = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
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
                name: "run_logs",
                schema: "execution",
                columns: table => new
                {
                    run_id = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    room_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    revision = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    language = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    exit_code = table.Column<int>(type: "integer", nullable: false),
                    duration_ms = table.Column<long>(type: "bigint", nullable: false),
                    stdout = table.Column<string>(type: "character varying(5000)", maxLength: 5000, nullable: false),
                    stderr = table.Column<string>(type: "character varying(5000)", maxLength: 5000, nullable: false),
                    provider = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_run_logs", x => x.run_id);
                });

            migrationBuilder.CreateIndex(
                name: "executions_evaluations_room_created_idx",
                schema: "execution",
                table: "evaluations",
                columns: new[] { "room_id", "created_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "execution_outbox_unprocessed_idx",
                schema: "execution",
                table: "outbox_messages",
                columns: new[] { "processed_at_utc", "created_at_utc" });

            migrationBuilder.CreateIndex(
                name: "execution_run_logs_room_created_idx",
                schema: "execution",
                table: "run_logs",
                columns: new[] { "room_id", "created_at" },
                descending: new[] { false, true });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "evaluations",
                schema: "execution");

            migrationBuilder.DropTable(
                name: "inbox_messages",
                schema: "execution");

            migrationBuilder.DropTable(
                name: "outbox_messages",
                schema: "execution");

            migrationBuilder.DropTable(
                name: "run_logs",
                schema: "execution");
        }
    }
}
