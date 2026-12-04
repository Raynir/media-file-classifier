using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MediaFileClassifier.Infrastructure.DataAccess.Migrations
{
    /// <summary>
    /// Library schema 23: review state and queue (E08-S01, MFC-146). Adds <c>media_item.review_outcome</c> (Accepted,
    /// Edited or Rejected while the item is Reviewed, else null) and the review queue index. Items reviewed before
    /// outcomes existed count as Accepted; every other item stays Unreviewed.
    /// </summary>
    public partial class ReviewOutcome : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "review_outcome",
                table: "media_item",
                type: "INTEGER",
                nullable: true);

            // Reviewed (1) without an outcome becomes Accepted (0), so the domain invariant holds for stored rows.
            migrationBuilder.Sql("""UPDATE "media_item" SET "review_outcome" = 0 WHERE "review_status" = 1;""");

            migrationBuilder.CreateIndex(
                name: "ix_media_item_review_queue",
                table: "media_item",
                columns: new[] { "review_status", "status", "imported_at", "id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_media_item_review_queue",
                table: "media_item");

            // A plain DROP COLUMN (SQLite 3.35+). EF's DropColumn rebuilds the table, which the search and duplicate
            // triggers on media_item don't survive.
            migrationBuilder.Sql("""ALTER TABLE "media_item" DROP COLUMN "review_outcome";""");
        }
    }
}
