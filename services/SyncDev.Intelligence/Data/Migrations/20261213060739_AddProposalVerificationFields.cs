using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SyncDev.Intelligence.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddProposalVerificationFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "status",
                schema: "ai",
                table: "ai_proposals",
                type: "character varying(24)",
                maxLength: 24,
                nullable: false,
                defaultValue: "pending",
                oldClrType: typeof(string),
                oldType: "character varying(16)",
                oldMaxLength: 16,
                oldDefaultValue: "pending");

            migrationBuilder.AddColumn<string>(
                name: "code_sha256",
                schema: "ai",
                table: "ai_proposals",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "evaluation_id",
                schema: "ai",
                table: "ai_proposals",
                type: "character varying(160)",
                maxLength: 160,
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "code_sha256",
                schema: "ai",
                table: "ai_proposals");

            migrationBuilder.DropColumn(
                name: "evaluation_id",
                schema: "ai",
                table: "ai_proposals");

            migrationBuilder.AlterColumn<string>(
                name: "status",
                schema: "ai",
                table: "ai_proposals",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "pending",
                oldClrType: typeof(string),
                oldType: "character varying(24)",
                oldMaxLength: 24,
                oldDefaultValue: "pending");
        }
    }
}
