using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MediaFileClassifier.Infrastructure.DataAccess.Migrations
{
    /// <summary>
    /// Library schema 30: saved searches (E09-S09-T01, MFC-535). The table reserved in schema 1 gets what a search needs to
    /// run again exactly: its kind (text, image, find similar), the sort direction, the items of a "find similar" search,
    /// the reference image's name, embedding, model and small copy, and when it was last changed. Rows from before keep
    /// their text and filters as a text search, sorted descending, changed when they were created.
    /// </summary>
    public partial class SavedSearchDefinitions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<byte[]>(
                name: "image_copy",
                table: "saved_search",
                type: "BLOB",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "image_embedding",
                table: "saved_search",
                type: "BLOB",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "image_model_id",
                table: "saved_search",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "image_name",
                table: "saved_search",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "kind",
                table: "saved_search",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "similar_item_ids",
                table: "saved_search",
                type: "TEXT",
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.AddColumn<string>(
                name: "similar_name",
                table: "saved_search",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "sort_descending",
                table: "saved_search",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<long>(
                name: "updated_at",
                table: "saved_search",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.Sql("""UPDATE "saved_search" SET "updated_at" = "created_at";""");
            // Descending is the natural direction of every sort but Name (1) and Manual (5), which run ascending.
            migrationBuilder.Sql("""UPDATE "saved_search" SET "sort_descending" = 0 WHERE "sort" IN (1, 5);""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Plain columns, so SQLite drops them in place; EF's DropColumn would rebuild the table.
            migrationBuilder.Sql("""ALTER TABLE "saved_search" DROP COLUMN "image_copy";""");
            migrationBuilder.Sql("""ALTER TABLE "saved_search" DROP COLUMN "image_embedding";""");
            migrationBuilder.Sql("""ALTER TABLE "saved_search" DROP COLUMN "image_model_id";""");
            migrationBuilder.Sql("""ALTER TABLE "saved_search" DROP COLUMN "image_name";""");
            migrationBuilder.Sql("""ALTER TABLE "saved_search" DROP COLUMN "kind";""");
            migrationBuilder.Sql("""ALTER TABLE "saved_search" DROP COLUMN "similar_item_ids";""");
            migrationBuilder.Sql("""ALTER TABLE "saved_search" DROP COLUMN "similar_name";""");
            migrationBuilder.Sql("""ALTER TABLE "saved_search" DROP COLUMN "sort_descending";""");
            migrationBuilder.Sql("""ALTER TABLE "saved_search" DROP COLUMN "updated_at";""");
        }
    }
}
