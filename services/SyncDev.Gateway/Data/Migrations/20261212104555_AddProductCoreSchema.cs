using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SyncDev.Gateway.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddProductCoreSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "created_by_user_id",
                schema: "core",
                table: "syncdev_rooms",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "problem_id",
                schema: "core",
                table: "syncdev_rooms",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "workspace_id",
                schema: "core",
                table: "syncdev_rooms",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "report_shares",
                schema: "core",
                columns: table => new
                {
                    share_id = table.Column<Guid>(type: "uuid", nullable: false),
                    room_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    token_hash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    include_hidden_summary = table.Column<bool>(type: "boolean", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_report_shares", x => x.share_id);
                    table.ForeignKey(
                        name: "fk_report_shares_syncdev_rooms_room_id",
                        column: x => x.room_id,
                        principalSchema: "core",
                        principalTable: "syncdev_rooms",
                        principalColumn: "room_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "scorecards",
                schema: "core",
                columns: table => new
                {
                    scorecard_id = table.Column<Guid>(type: "uuid", nullable: false),
                    room_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: true),
                    author_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    author_name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, defaultValue: ""),
                    recommendation = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false, defaultValue: "yes"),
                    correctness_score = table.Column<int>(type: "integer", nullable: false),
                    problem_solving_score = table.Column<int>(type: "integer", nullable: false),
                    communication_score = table.Column<int>(type: "integer", nullable: false),
                    code_quality_score = table.Column<int>(type: "integer", nullable: false),
                    summary = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: false, defaultValue: ""),
                    cited_event_ids = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'[]'::jsonb"),
                    signed_off = table.Column<bool>(type: "boolean", nullable: false),
                    signed_off_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_scorecards", x => x.scorecard_id);
                    table.CheckConstraint("ck_scorecards_recommendation", "recommendation IN ('strong-yes', 'yes', 'mixed', 'no')");
                    table.ForeignKey(
                        name: "fk_scorecards_syncdev_rooms_room_id",
                        column: x => x.room_id,
                        principalSchema: "core",
                        principalTable: "syncdev_rooms",
                        principalColumn: "room_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "users",
                schema: "core",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    display_name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    provider = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, defaultValue: "dev"),
                    provider_subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, defaultValue: ""),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_users", x => x.user_id);
                });

            migrationBuilder.CreateTable(
                name: "workspaces",
                schema: "core",
                columns: table => new
                {
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    slug = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    plan = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false, defaultValue: "free"),
                    owner_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_workspaces", x => x.workspace_id);
                    table.CheckConstraint("ck_workspaces_plan", "plan IN ('free', 'pro', 'team', 'enterprise', 'platform')");
                });

            migrationBuilder.CreateTable(
                name: "problems",
                schema: "core",
                columns: table => new
                {
                    problem_id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    slug = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    title = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    description_md = table.Column<string>(type: "character varying(100000)", maxLength: 100000, nullable: false, defaultValue: ""),
                    mode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "interview"),
                    default_language = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false, defaultValue: "javascript"),
                    difficulty = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, defaultValue: "medium"),
                    starter_code = table.Column<string>(type: "character varying(500000)", maxLength: 500000, nullable: false, defaultValue: ""),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_problems", x => x.problem_id);
                    table.CheckConstraint("ck_problems_difficulty", "difficulty IN ('easy', 'medium', 'hard')");
                    table.CheckConstraint("ck_problems_mode", "mode IN ('interview', 'training', 'debugging')");
                    table.ForeignKey(
                        name: "fk_problems_workspaces_workspace_id",
                        column: x => x.workspace_id,
                        principalSchema: "core",
                        principalTable: "workspaces",
                        principalColumn: "workspace_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "workspace_members",
                schema: "core",
                columns: table => new
                {
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    role = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false, defaultValue: "member"),
                    joined_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_workspace_members", x => new { x.workspace_id, x.user_id });
                    table.CheckConstraint("ck_workspace_members_role", "role IN ('owner', 'admin', 'member', 'interviewer', 'viewer')");
                    table.ForeignKey(
                        name: "fk_workspace_members_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_workspace_members_workspaces_workspace_id",
                        column: x => x.workspace_id,
                        principalSchema: "core",
                        principalTable: "workspaces",
                        principalColumn: "workspace_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "problem_files",
                schema: "core",
                columns: table => new
                {
                    problem_file_id = table.Column<Guid>(type: "uuid", nullable: false),
                    problem_id = table.Column<Guid>(type: "uuid", nullable: false),
                    path = table.Column<string>(type: "character varying(260)", maxLength: 260, nullable: false),
                    content = table.Column<string>(type: "character varying(500000)", maxLength: 500000, nullable: false, defaultValue: ""),
                    is_readonly = table.Column<bool>(type: "boolean", nullable: false),
                    sort_order = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_problem_files", x => x.problem_file_id);
                    table.ForeignKey(
                        name: "fk_problem_files_problems_problem_id",
                        column: x => x.problem_id,
                        principalSchema: "core",
                        principalTable: "problems",
                        principalColumn: "problem_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "problem_tests",
                schema: "core",
                columns: table => new
                {
                    problem_test_id = table.Column<Guid>(type: "uuid", nullable: false),
                    problem_id = table.Column<Guid>(type: "uuid", nullable: false),
                    label = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    stdin = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: false, defaultValue: ""),
                    expected_output = table.Column<string>(type: "character varying(50000)", maxLength: 50000, nullable: false, defaultValue: ""),
                    is_hidden = table.Column<bool>(type: "boolean", nullable: false),
                    sort_order = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_problem_tests", x => x.problem_test_id);
                    table.ForeignKey(
                        name: "fk_problem_tests_problems_problem_id",
                        column: x => x.problem_id,
                        principalSchema: "core",
                        principalTable: "problems",
                        principalColumn: "problem_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "syncdev_rooms_problem_id_idx",
                schema: "core",
                table: "syncdev_rooms",
                column: "problem_id");

            migrationBuilder.CreateIndex(
                name: "syncdev_rooms_workspace_id_idx",
                schema: "core",
                table: "syncdev_rooms",
                column: "workspace_id");

            migrationBuilder.CreateIndex(
                name: "ix_problem_files_problem_id",
                schema: "core",
                table: "problem_files",
                column: "problem_id");

            migrationBuilder.CreateIndex(
                name: "ix_problem_tests_problem_id",
                schema: "core",
                table: "problem_tests",
                column: "problem_id");

            migrationBuilder.CreateIndex(
                name: "problems_workspace_slug_uidx",
                schema: "core",
                table: "problems",
                columns: new[] { "workspace_id", "slug" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "report_shares_room_expires_idx",
                schema: "core",
                table: "report_shares",
                columns: new[] { "room_id", "expires_at" });

            migrationBuilder.CreateIndex(
                name: "report_shares_token_hash_uidx",
                schema: "core",
                table: "report_shares",
                column: "token_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "scorecards_room_id_uidx",
                schema: "core",
                table: "scorecards",
                column: "room_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "users_email_uidx",
                schema: "core",
                table: "users",
                column: "email",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "users_provider_subject_idx",
                schema: "core",
                table: "users",
                columns: new[] { "provider", "provider_subject" });

            migrationBuilder.CreateIndex(
                name: "ix_workspace_members_user_id",
                schema: "core",
                table: "workspace_members",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "workspaces_slug_uidx",
                schema: "core",
                table: "workspaces",
                column: "slug",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "problem_files",
                schema: "core");

            migrationBuilder.DropTable(
                name: "problem_tests",
                schema: "core");

            migrationBuilder.DropTable(
                name: "report_shares",
                schema: "core");

            migrationBuilder.DropTable(
                name: "scorecards",
                schema: "core");

            migrationBuilder.DropTable(
                name: "workspace_members",
                schema: "core");

            migrationBuilder.DropTable(
                name: "problems",
                schema: "core");

            migrationBuilder.DropTable(
                name: "users",
                schema: "core");

            migrationBuilder.DropTable(
                name: "workspaces",
                schema: "core");

            migrationBuilder.DropIndex(
                name: "syncdev_rooms_problem_id_idx",
                schema: "core",
                table: "syncdev_rooms");

            migrationBuilder.DropIndex(
                name: "syncdev_rooms_workspace_id_idx",
                schema: "core",
                table: "syncdev_rooms");

            migrationBuilder.DropColumn(
                name: "created_by_user_id",
                schema: "core",
                table: "syncdev_rooms");

            migrationBuilder.DropColumn(
                name: "problem_id",
                schema: "core",
                table: "syncdev_rooms");

            migrationBuilder.DropColumn(
                name: "workspace_id",
                schema: "core",
                table: "syncdev_rooms");
        }
    }
}
