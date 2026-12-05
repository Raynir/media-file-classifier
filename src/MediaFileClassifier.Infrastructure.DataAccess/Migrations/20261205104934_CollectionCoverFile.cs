using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MediaFileClassifier.Infrastructure.DataAccess.Migrations
{
    /// <summary>
    /// Library schema 28: custom collection covers (E11-S03-T03, MFC-793). Adds <c>collection.cover_file</c>, the name of
    /// the small copy of a chosen image in the library's covers folder; null for collections without one.
    /// </summary>
    public partial class CollectionCoverFile : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "cover_file",
                table: "collection",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // A plain column, so SQLite drops it in place; EF's DropColumn would rebuild the table.
            migrationBuilder.Sql("""ALTER TABLE "collection" DROP COLUMN "cover_file";""");
        }
    }
}
