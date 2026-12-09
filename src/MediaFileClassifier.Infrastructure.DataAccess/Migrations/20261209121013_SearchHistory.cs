using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MediaFileClassifier.Infrastructure.DataAccess.Migrations
{
    /// <summary>
    /// Library schema 29: recent searches (E09-S08-T01, MFC-526). Adds <c>search_history_entry</c>, one row per search the
    /// user ran (text, filters, mode, similar items or the stored picture's file name, time), unique by its match key.
    /// </summary>
    public partial class SearchHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "search_history_entry",
                columns: table => new
                {
                    id = table.Column<string>(type: "TEXT", nullable: false),
                    mode = table.Column<int>(type: "INTEGER", nullable: false),
                    text = table.Column<string>(type: "TEXT", nullable: false),
                    filters_json = table.Column<string>(type: "TEXT", nullable: true),
                    similar_item_ids = table.Column<string>(type: "TEXT", nullable: false),
                    source_name = table.Column<string>(type: "TEXT", nullable: true),
                    image_file = table.Column<string>(type: "TEXT", nullable: true),
                    match_key = table.Column<string>(type: "TEXT", nullable: false),
                    executed_at = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_search_history_entry", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_search_history_entry_executed_at",
                table: "search_history_entry",
                column: "executed_at");

            migrationBuilder.CreateIndex(
                name: "IX_search_history_entry_match_key",
                table: "search_history_entry",
                column: "match_key",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "search_history_entry");
        }
    }
}
