using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MediaFileClassifier.Infrastructure.DataAccess.Migrations
{
    /// <summary>
    /// Library schema 26: collection order and cover (E11-S02-T01, MFC-780, reserved for E11-S03). Adds
    /// <c>collection_membership.position</c>, the manual order, filled for existing memberships in the order they were
    /// added, and <c>collection.cover_item_id</c>, the chosen cover item, cleared when the item is forgotten.
    /// </summary>
    public partial class CollectionOrderAndCover : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "position",
                table: "collection_membership",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.Sql(
                """
                UPDATE "collection_membership" SET "position" = (
                    SELECT count(*) FROM "collection_membership" o
                    WHERE o."collection_id" = "collection_membership"."collection_id"
                        AND (o."added_at" < "collection_membership"."added_at"
                            OR (o."added_at" = "collection_membership"."added_at" AND o."item_id" < "collection_membership"."item_id")));
                """);

            // ADD COLUMN with a REFERENCES clause and a null default keeps the table; EF's AddForeignKey would rebuild it.
            migrationBuilder.Sql(
                """ALTER TABLE "collection" ADD COLUMN "cover_item_id" TEXT NULL REFERENCES "media_item" ("id") ON DELETE SET NULL;""");

            migrationBuilder.CreateIndex(
                name: "IX_collection_membership_collection_id_position",
                table: "collection_membership",
                columns: new[] { "collection_id", "position" });

            migrationBuilder.CreateIndex(
                name: "IX_collection_cover_item_id",
                table: "collection",
                column: "cover_item_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_collection_membership_collection_id_position",
                table: "collection_membership");

            migrationBuilder.DropIndex(
                name: "IX_collection_cover_item_id",
                table: "collection");

            migrationBuilder.Sql("""ALTER TABLE "collection_membership" DROP COLUMN "position";""");

            // SQLite can't DROP COLUMN a foreign key, so EF rebuilds the table here.
            migrationBuilder.DropColumn(
                name: "cover_item_id",
                table: "collection");
        }
    }
}
