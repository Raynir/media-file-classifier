using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MediaFileClassifier.Infrastructure.DataAccess.Migrations
{
    /// <summary>
    /// Library schema 24: the review queue by confidence (E08-S05, MFC-674). Adds <c>media_item.lowest_confidence</c>, the
    /// item's lowest AI confidence among active, completed, unrejected runs, without values the user set or tags the user rejected (2 when no value has a score, so such items
    /// sort last), filled in for existing items, and the index that gives the "lowest confidence first" order.
    /// </summary>
    public partial class ReviewConfidenceOrder : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "lowest_confidence",
                table: "media_item",
                type: "REAL",
                nullable: false,
                defaultValue: 2.0);

            // Run status Completed = 1, source AI = 1.
            migrationBuilder.Sql("""
                UPDATE "media_item" SET "lowest_confidence" = coalesce((SELECT min(c) FROM (
                    SELECT v."confidence" AS c FROM "ai_field_value" v JOIN "analysis_run" r ON r."id" = v."run_id"
                        WHERE v."item_id" = "media_item"."id" AND v."confidence" IS NOT NULL
                            AND NOT EXISTS (SELECT 1 FROM "user_field_value" u WHERE u."item_id" = v."item_id" AND u."field" = v."field")
                            AND r."is_active" = 1 AND r."status" = 1 AND r."rejected_at" IS NULL
                    UNION ALL
                    SELECT t."confidence" FROM "tag_assignment" t JOIN "analysis_run" r ON r."id" = t."run_id"
                        WHERE t."item_id" = "media_item"."id" AND t."source" = 1 AND t."confidence" IS NOT NULL
                            AND NOT EXISTS (SELECT 1 FROM "tag_rejection" x WHERE x."item_id" = t."item_id" AND x."tag_key" = t."tag_key")
                            AND r."is_active" = 1 AND r."status" = 1 AND r."rejected_at" IS NULL)), 2.0);
                """);

            migrationBuilder.CreateIndex(
                name: "ix_media_item_review_confidence",
                table: "media_item",
                columns: new[] { "review_status", "status", "lowest_confidence", "imported_at", "id" },
                descending: new[] { false, false, false, true, true });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_media_item_review_confidence",
                table: "media_item");

            // A plain DROP COLUMN (SQLite 3.35+). EF's DropColumn rebuilds the table, which the search and duplicate
            // triggers on media_item don't survive.
            migrationBuilder.Sql("""ALTER TABLE "media_item" DROP COLUMN "lowest_confidence";""");
        }
    }
}
