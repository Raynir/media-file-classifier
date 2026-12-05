using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MediaFileClassifier.Infrastructure.DataAccess.Migrations
{
    /// <summary>
    /// Library schema 27: nested collections (E11-S04-T01, MFC-797). Adds <c>collection.include_sub_collections</c>,
    /// whether opening a collection shows its sub-collections' items too; on for existing collections, as for new ones.
    /// </summary>
    public partial class CollectionIncludeSubCollections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "include_sub_collections",
                table: "collection",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // A plain column, so SQLite drops it in place; EF's DropColumn would rebuild the table.
            migrationBuilder.Sql("""ALTER TABLE "collection" DROP COLUMN "include_sub_collections";""");
        }
    }
}
