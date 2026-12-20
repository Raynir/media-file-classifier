using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MediaFileClassifier.Infrastructure.DataAccess.Migrations
{
    /// <summary>
    /// Library schema 31: video transcripts (E06-S09-T04, MFC-372). A <c>transcript</c> row per transcribed video and its
    /// timed <c>transcript_segment</c> rows, both deleted with the item. Each segment is also a row of the
    /// <c>transcript_segment_text</c> keyword index, with the same tokenizer and Russian stems as <c>search_text</c>, so a
    /// hit on the item's transcript can name the segment that matched; its rowid is the segment's <c>id</c>, and a
    /// trigger deletes it with the segment. <c>SearchSchema</c> repeats both statements for a rebuild.
    /// </summary>
    public partial class Transcripts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "transcript",
                columns: table => new
                {
                    item_id = table.Column<string>(type: "TEXT", nullable: false),
                    run_id = table.Column<string>(type: "TEXT", nullable: false),
                    kind = table.Column<int>(type: "INTEGER", nullable: false),
                    language = table.Column<string>(type: "TEXT", nullable: true),
                    created_at = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_transcript", x => x.item_id);
                    table.ForeignKey(
                        name: "FK_transcript_media_item_item_id",
                        column: x => x.item_id,
                        principalTable: "media_item",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "transcript_segment",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    item_id = table.Column<string>(type: "TEXT", nullable: false),
                    segment_index = table.Column<int>(type: "INTEGER", nullable: false),
                    start = table.Column<long>(type: "INTEGER", nullable: false),
                    end = table.Column<long>(type: "INTEGER", nullable: false),
                    text = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_transcript_segment", x => x.id);
                    table.ForeignKey(
                        name: "FK_transcript_segment_transcript_item_id",
                        column: x => x.item_id,
                        principalTable: "transcript",
                        principalColumn: "item_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_transcript_segment_item_id_segment_index",
                table: "transcript_segment",
                columns: new[] { "item_id", "segment_index" },
                unique: true);

            migrationBuilder.Sql(
                """
                CREATE VIRTUAL TABLE "transcript_segment_text" USING fts5(
                    "text", "stems",
                    tokenize = 'unicode61 remove_diacritics 2',
                    prefix = '1 2 3'
                );
                """);
            migrationBuilder.Sql(
                """
                CREATE TRIGGER "transcript_segment_delete" AFTER DELETE ON "transcript_segment"
                BEGIN
                    DELETE FROM "transcript_segment_text" WHERE "rowid" = old."id";
                END;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""DROP TRIGGER IF EXISTS "transcript_segment_delete";""");
            migrationBuilder.Sql("""DROP TABLE IF EXISTS "transcript_segment_text";""");

            migrationBuilder.DropTable(
                name: "transcript_segment");

            migrationBuilder.DropTable(
                name: "transcript");
        }
    }
}
