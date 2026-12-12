using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Pgvector;

#nullable disable

namespace SyncDev.Knowledge.Data.Migrations
{
    /// <inheritdoc />
    public partial class InitialKnowledgeSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "knowledge");

            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:PostgresExtension:vector", ",,");

            migrationBuilder.CreateTable(
                name: "documents",
                schema: "knowledge",
                columns: table => new
                {
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    scope = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false, defaultValue: "workspace"),
                    visibility = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false, defaultValue: "all"),
                    source_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, defaultValue: "upload"),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    room_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false, defaultValue: ""),
                    content_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    content_size_bytes = table.Column<int>(type: "integer", nullable: false),
                    created_by_user_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false, defaultValue: ""),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_documents", x => x.document_id);
                });

            migrationBuilder.CreateTable(
                name: "inbox_messages",
                schema: "knowledge",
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
                name: "chunks",
                schema: "knowledge",
                columns: table => new
                {
                    chunk_id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    chunk_order = table.Column<int>(type: "integer", nullable: false),
                    heading_path = table.Column<string>(type: "character varying(240)", maxLength: 240, nullable: false, defaultValue: ""),
                    symbol_name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false, defaultValue: ""),
                    content = table.Column<string>(type: "character varying(16000)", maxLength: 16000, nullable: false),
                    token_count = table.Column<int>(type: "integer", nullable: false),
                    embedding = table.Column<Vector>(type: "vector(768)", nullable: true),
                    embedding_model = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, defaultValue: "nomic-embed-text")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_chunks", x => x.chunk_id);
                    table.ForeignKey(
                        name: "fk_chunks_documents_document_id",
                        column: x => x.document_id,
                        principalSchema: "knowledge",
                        principalTable: "documents",
                        principalColumn: "document_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "knowledge_chunks_doc_order_idx",
                schema: "knowledge",
                table: "chunks",
                columns: new[] { "document_id", "chunk_order" });

            migrationBuilder.CreateIndex(
                name: "knowledge_documents_hash_idx",
                schema: "knowledge",
                table: "documents",
                columns: new[] { "workspace_id", "content_hash" });

            migrationBuilder.CreateIndex(
                name: "knowledge_documents_security_idx",
                schema: "knowledge",
                table: "documents",
                columns: new[] { "workspace_id", "scope", "visibility" });

            migrationBuilder.Sql(
                """
                CREATE INDEX IF NOT EXISTS knowledge_chunks_embedding_hnsw_idx
                    ON knowledge.chunks USING hnsw (embedding vector_cosine_ops);
                CREATE INDEX IF NOT EXISTS knowledge_chunks_content_fts_idx
                    ON knowledge.chunks USING gin (to_tsvector('english', content));
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                DROP INDEX IF EXISTS knowledge.knowledge_chunks_embedding_hnsw_idx;
                DROP INDEX IF EXISTS knowledge.knowledge_chunks_content_fts_idx;
                """);

            migrationBuilder.DropTable(
                name: "chunks",
                schema: "knowledge");

            migrationBuilder.DropTable(
                name: "inbox_messages",
                schema: "knowledge");

            migrationBuilder.DropTable(
                name: "documents",
                schema: "knowledge");
        }
    }
}
