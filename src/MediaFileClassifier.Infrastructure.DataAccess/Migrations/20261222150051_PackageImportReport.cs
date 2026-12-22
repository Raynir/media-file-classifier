using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MediaFileClassifier.Infrastructure.DataAccess.Migrations
{
    /// <summary>
    /// Library schema 32: the stored report of the last metadata import (E07-S09-T03, MFC-491, D935). A
    /// <c>package_import</c> header row, a <c>package_import_item</c> row per package item, its matches and its conflicts,
    /// both deleted with the package item. Library items aren't foreign keys, so the report outlives them.
    /// </summary>
    public partial class PackageImportReport : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "package_import",
                columns: table => new
                {
                    id = table.Column<string>(type: "TEXT", nullable: false),
                    package_name = table.Column<string>(type: "TEXT", nullable: false),
                    package_size = table.Column<long>(type: "INTEGER", nullable: false),
                    package_created_at = table.Column<long>(type: "INTEGER", nullable: false),
                    started_at = table.Column<long>(type: "INTEGER", nullable: false),
                    finished_at = table.Column<long>(type: "INTEGER", nullable: false),
                    backup_file_name = table.Column<string>(type: "TEXT", nullable: true),
                    summary = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_package_import", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "package_import_item",
                columns: table => new
                {
                    package_item_id = table.Column<string>(type: "TEXT", nullable: false),
                    folder_label = table.Column<string>(type: "TEXT", nullable: false),
                    relative_path = table.Column<string>(type: "TEXT", nullable: false),
                    media_type = table.Column<int>(type: "INTEGER", nullable: true),
                    size_bytes = table.Column<long>(type: "INTEGER", nullable: false),
                    file_created_at = table.Column<long>(type: "INTEGER", nullable: false),
                    file_modified_at = table.Column<long>(type: "INTEGER", nullable: false),
                    outcome = table.Column<int>(type: "INTEGER", nullable: false),
                    kind = table.Column<int>(type: "INTEGER", nullable: false),
                    reason = table.Column<int>(type: "INTEGER", nullable: true),
                    similarity = table.Column<int>(type: "INTEGER", nullable: true),
                    decision = table.Column<int>(type: "INTEGER", nullable: false),
                    decided_at = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_package_import_item", x => x.package_item_id);
                });

            migrationBuilder.CreateTable(
                name: "package_import_conflict",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    package_item_id = table.Column<string>(type: "TEXT", nullable: false),
                    item_id = table.Column<string>(type: "TEXT", nullable: false),
                    kind = table.Column<int>(type: "INTEGER", nullable: false),
                    field = table.Column<int>(type: "INTEGER", nullable: true),
                    tag = table.Column<string>(type: "TEXT", nullable: true),
                    incoming = table.Column<string>(type: "TEXT", nullable: true),
                    incoming_flag = table.Column<bool>(type: "INTEGER", nullable: true),
                    incoming_outcome = table.Column<int>(type: "INTEGER", nullable: true),
                    incoming_changed_at = table.Column<long>(type: "INTEGER", nullable: true),
                    decision = table.Column<int>(type: "INTEGER", nullable: false),
                    decided_at = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_package_import_conflict", x => x.id);
                    table.ForeignKey(
                        name: "FK_package_import_conflict_package_import_item_package_item_id",
                        column: x => x.package_item_id,
                        principalTable: "package_import_item",
                        principalColumn: "package_item_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "package_import_match",
                columns: table => new
                {
                    package_item_id = table.Column<string>(type: "TEXT", nullable: false),
                    item_id = table.Column<string>(type: "TEXT", nullable: false),
                    rank = table.Column<int>(type: "INTEGER", nullable: false),
                    similarity = table.Column<int>(type: "INTEGER", nullable: true),
                    changes = table.Column<int>(type: "INTEGER", nullable: false),
                    fields = table.Column<string>(type: "TEXT", nullable: false),
                    tags_added = table.Column<int>(type: "INTEGER", nullable: false),
                    collections_added = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_package_import_match", x => new { x.package_item_id, x.item_id });
                    table.ForeignKey(
                        name: "FK_package_import_match_package_import_item_package_item_id",
                        column: x => x.package_item_id,
                        principalTable: "package_import_item",
                        principalColumn: "package_item_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_package_import_conflict_package_item_id",
                table: "package_import_conflict",
                column: "package_item_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "package_import");

            migrationBuilder.DropTable(
                name: "package_import_conflict");

            migrationBuilder.DropTable(
                name: "package_import_match");

            migrationBuilder.DropTable(
                name: "package_import_item");
        }
    }
}
