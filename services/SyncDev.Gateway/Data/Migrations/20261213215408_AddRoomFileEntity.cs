using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SyncDev.Gateway.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddRoomFileEntity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "room_files",
                schema: "core",
                columns: table => new
                {
                    room_file_id = table.Column<Guid>(type: "uuid", nullable: false),
                    room_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    path = table.Column<string>(type: "character varying(260)", maxLength: 260, nullable: false),
                    content = table.Column<string>(type: "character varying(100000)", maxLength: 100000, nullable: false),
                    language = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false, defaultValue: "javascript"),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_room_files", x => x.room_file_id);
                    table.CheckConstraint("ck_room_files_content_max", "char_length(content) <= 100000");
                    table.CheckConstraint("ck_room_files_max_files_per_room", "(select count(*) from core.room_files rmf2 where rmf2.room_id = rmf.room_id) <= 20");
                    table.CheckConstraint("ck_room_files_path_safe", "path !~ '^/' AND path !~ '\\.\\.'");
                    table.ForeignKey(
                        name: "fk_room_files_syncdev_rooms_room_id",
                        column: x => x.room_id,
                        principalSchema: "core",
                        principalTable: "syncdev_rooms",
                        principalColumn: "room_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "room_files_room_id_path_uidx",
                schema: "core",
                table: "room_files",
                columns: new[] { "room_id", "path" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "room_files",
                schema: "core");
        }
    }
}
