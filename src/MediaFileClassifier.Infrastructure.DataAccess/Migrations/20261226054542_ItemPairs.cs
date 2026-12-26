using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MediaFileClassifier.Infrastructure.DataAccess.Migrations
{
    /// <inheritdoc />
    public partial class ItemPairs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "item_pair",
                columns: table => new
                {
                    item_id = table.Column<string>(type: "TEXT", nullable: false),
                    main_item_id = table.Column<string>(type: "TEXT", nullable: false),
                    paired_at = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_item_pair", x => x.item_id);
                    table.ForeignKey(
                        name: "FK_item_pair_media_item_item_id",
                        column: x => x.item_id,
                        principalTable: "media_item",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_item_pair_media_item_main_item_id",
                        column: x => x.main_item_id,
                        principalTable: "media_item",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_item_pair_main_item_id",
                table: "item_pair",
                column: "main_item_id");

            // The files next to a RAW file are found by the path without its extension, ignoring case (ASCII letters).
            migrationBuilder.Sql("""CREATE INDEX "ix_media_item_path_nocase" ON "media_item" ("folder_id", "path" COLLATE NOCASE);""");

            // The RAW files whose pair may have changed. Only RAW files are queued, so a picture without one costs a lookup.
            migrationBuilder.Sql("""CREATE TABLE "item_pair_dirty" ("item_id" TEXT NOT NULL PRIMARY KEY) WITHOUT ROWID;""");

            // rtrim(path, path without dots) cuts the path after its last dot; '/' is the character after '.'.
            migrationBuilder.Sql("""
                CREATE TRIGGER "item_pair_metadata_insert" AFTER INSERT ON "technical_metadata"
                WHEN new."container_format" IN ('raw', 'jpeg', 'heic')
                BEGIN
                    INSERT OR IGNORE INTO "item_pair_dirty" ("item_id") SELECT new."item_id" WHERE new."container_format" = 'raw';
                    INSERT OR IGNORE INTO "item_pair_dirty" ("item_id") SELECT "item_id" FROM "item_pair" WHERE "main_item_id" = new."item_id" OR "item_id" = new."item_id";
                    INSERT OR IGNORE INTO "item_pair_dirty" ("item_id")
                    SELECT r."id" FROM "media_item" m
                    JOIN "media_item" r ON r."folder_id" = m."folder_id"
                        AND r."path" COLLATE NOCASE >= rtrim(m."path", replace(m."path", '.', ''))
                        AND r."path" COLLATE NOCASE < substr(rtrim(m."path", replace(m."path", '.', '')), 1, length(rtrim(m."path", replace(m."path", '.', ''))) - 1) || '/'
                    JOIN "technical_metadata" t ON t."item_id" = r."id" AND t."container_format" = 'raw'
                    WHERE m."id" = new."item_id" AND new."container_format" IN ('jpeg', 'heic');
                END;
                """);
            migrationBuilder.Sql("""
                CREATE TRIGGER "item_pair_metadata_update" AFTER UPDATE OF "container_format", "date_taken", "date_taken_source" ON "technical_metadata"
                WHEN (new."container_format" IN ('raw', 'jpeg', 'heic') OR old."container_format" IN ('raw', 'jpeg', 'heic'))
                    AND (new."container_format" IS NOT old."container_format"
                        OR new."date_taken" IS NOT old."date_taken"
                        OR new."date_taken_source" IS NOT old."date_taken_source")
                BEGIN
                    INSERT OR IGNORE INTO "item_pair_dirty" ("item_id") SELECT new."item_id" WHERE new."container_format" = 'raw';
                    INSERT OR IGNORE INTO "item_pair_dirty" ("item_id") SELECT "item_id" FROM "item_pair" WHERE "main_item_id" = new."item_id" OR "item_id" = new."item_id";
                    INSERT OR IGNORE INTO "item_pair_dirty" ("item_id")
                    SELECT r."id" FROM "media_item" m
                    JOIN "media_item" r ON r."folder_id" = m."folder_id"
                        AND r."path" COLLATE NOCASE >= rtrim(m."path", replace(m."path", '.', ''))
                        AND r."path" COLLATE NOCASE < substr(rtrim(m."path", replace(m."path", '.', '')), 1, length(rtrim(m."path", replace(m."path", '.', ''))) - 1) || '/'
                    JOIN "technical_metadata" t ON t."item_id" = r."id" AND t."container_format" = 'raw'
                    WHERE m."id" = new."item_id" AND new."container_format" IN ('jpeg', 'heic');
                END;
                """);

            // Status 4 is Missing and 5 Excluded.
            migrationBuilder.Sql("""
                CREATE TRIGGER "item_pair_item_update" AFTER UPDATE OF "folder_id", "path", "status" ON "media_item"
                WHEN new."folder_id" IS NOT old."folder_id" OR new."path" IS NOT old."path"
                    OR (new."status" IS NOT old."status" AND (new."status" IN (4, 5) OR old."status" IN (4, 5)))
                BEGIN
                    INSERT OR IGNORE INTO "item_pair_dirty" ("item_id")
                    SELECT "item_id" FROM "technical_metadata" WHERE "item_id" = new."id" AND "container_format" = 'raw';
                    INSERT OR IGNORE INTO "item_pair_dirty" ("item_id") SELECT "item_id" FROM "item_pair" WHERE "main_item_id" = new."id";
                    INSERT OR IGNORE INTO "item_pair_dirty" ("item_id")
                    SELECT r."id" FROM "media_item" r
                    JOIN "technical_metadata" t ON t."item_id" = r."id" AND t."container_format" = 'raw'
                    WHERE r."folder_id" = new."folder_id"
                        AND r."path" COLLATE NOCASE >= rtrim(new."path", replace(new."path", '.', ''))
                        AND r."path" COLLATE NOCASE < substr(rtrim(new."path", replace(new."path", '.', '')), 1, length(rtrim(new."path", replace(new."path", '.', ''))) - 1) || '/'
                        AND EXISTS (SELECT 1 FROM "technical_metadata" p WHERE p."item_id" = new."id" AND p."container_format" IN ('jpeg', 'heic'));
                END;
                """);

            // A hidden item leaves the search results and the visual duplicates, and comes back when its pair ends, also when
            // its main item is deleted.
            migrationBuilder.Sql("""
                CREATE TRIGGER "item_pair_insert" AFTER INSERT ON "item_pair"
                BEGIN
                    UPDATE "search_document" SET "excluded" = 1 WHERE "item_id" = new."item_id";
                    INSERT OR REPLACE INTO "duplicate_dirty_item" ("item_id") VALUES (new."item_id");
                END;
                """);
            migrationBuilder.Sql("""
                CREATE TRIGGER "item_pair_delete" AFTER DELETE ON "item_pair"
                BEGIN
                    UPDATE "search_document" SET "excluded" = (SELECT "status" = 5 FROM "media_item" WHERE "id" = old."item_id")
                        WHERE "item_id" = old."item_id" AND EXISTS (SELECT 1 FROM "media_item" WHERE "id" = old."item_id");
                    INSERT OR REPLACE INTO "duplicate_dirty_item" ("item_id") SELECT "id" FROM "media_item" WHERE "id" = old."item_id";
                    INSERT OR IGNORE INTO "item_pair_dirty" ("item_id") SELECT "id" FROM "media_item" WHERE "id" = old."item_id";
                END;
                """);
            migrationBuilder.Sql("""DROP TRIGGER IF EXISTS "search_item_status";""");
            migrationBuilder.Sql("""
                CREATE TRIGGER "search_item_status" AFTER UPDATE OF "status" ON "media_item" WHEN (new."status" = 5) IS NOT (old."status" = 5)
                BEGIN
                    UPDATE "search_document" SET "excluded" = (new."status" = 5 OR EXISTS (SELECT 1 FROM "item_pair" WHERE "item_id" = new."id"))
                        WHERE "item_id" = new."id";
                END;
                """);

            // The RAW files already in the library are paired when it opens.
            migrationBuilder.Sql("""
                INSERT INTO "item_pair_dirty" ("item_id") SELECT "item_id" FROM "technical_metadata" WHERE "container_format" = 'raw';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The hidden items show again: schema 32 doesn't know pairs.
            migrationBuilder.Sql("""DELETE FROM "item_pair";""");
            foreach (var trigger in new[] { "item_pair_metadata_insert", "item_pair_metadata_update", "item_pair_item_update", "item_pair_insert", "item_pair_delete", "search_item_status" })
            {
                migrationBuilder.Sql($"""DROP TRIGGER IF EXISTS "{trigger}";""");
            }

            migrationBuilder.Sql("""
                CREATE TRIGGER "search_item_status" AFTER UPDATE OF "status" ON "media_item" WHEN (new."status" = 5) IS NOT (old."status" = 5)
                BEGIN
                    UPDATE "search_document" SET "excluded" = (new."status" = 5) WHERE "item_id" = new."id";
                END;
                """);
            migrationBuilder.Sql("""DROP TABLE IF EXISTS "item_pair_dirty";""");
            migrationBuilder.Sql("""DROP INDEX IF EXISTS "ix_media_item_path_nocase";""");

            migrationBuilder.DropTable(
                name: "item_pair");
        }
    }
}
