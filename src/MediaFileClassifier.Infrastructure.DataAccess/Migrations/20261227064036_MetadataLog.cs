using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MediaFileClassifier.Infrastructure.DataAccess.Migrations
{
    /// <inheritdoc />
    public partial class MetadataLog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "history_started_at",
                table: "library",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            // An upgraded library starts with an empty history, and the history says from when.
            migrationBuilder.Sql("""UPDATE "library" SET "history_started_at" = CAST((julianday('now') - 2440587.5) * 86400000 AS INTEGER);""");

            migrationBuilder.CreateTable(
                name: "metadata_log_operation",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    operation_id = table.Column<string>(type: "TEXT", nullable: false),
                    kind = table.Column<int>(type: "INTEGER", nullable: false),
                    started_at = table.Column<long>(type: "INTEGER", nullable: false),
                    last_changed_at = table.Column<long>(type: "INTEGER", nullable: false),
                    item_count = table.Column<int>(type: "INTEGER", nullable: false),
                    job_id = table.Column<string>(type: "TEXT", nullable: true),
                    detail = table.Column<string>(type: "TEXT", nullable: true),
                    undoes = table.Column<string>(type: "TEXT", nullable: true),
                    keeps_tag_layers = table.Column<bool>(type: "INTEGER", nullable: false),
                    undone_at = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_metadata_log_operation", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "metadata_log_change",
                columns: table => new
                {
                    id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    operation_row_id = table.Column<long>(type: "INTEGER", nullable: false),
                    item_id = table.Column<string>(type: "TEXT", nullable: false),
                    key = table.Column<string>(type: "TEXT", nullable: false),
                    changed_at = table.Column<long>(type: "INTEGER", nullable: false),
                    old_source = table.Column<int>(type: "INTEGER", nullable: false),
                    old_value = table.Column<string>(type: "TEXT", nullable: true),
                    new_fingerprint = table.Column<long>(type: "INTEGER", nullable: false),
                    tag_layers = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_metadata_log_change", x => x.id);
                    table.ForeignKey(
                        name: "FK_metadata_log_change_media_item_item_id",
                        column: x => x.item_id,
                        principalTable: "media_item",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_metadata_log_change_metadata_log_operation_operation_row_id",
                        column: x => x.operation_row_id,
                        principalTable: "metadata_log_operation",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_metadata_log_change_item_id",
                table: "metadata_log_change",
                column: "item_id");

            migrationBuilder.CreateIndex(
                name: "IX_metadata_log_change_operation_row_id_item_id",
                table: "metadata_log_change",
                columns: new[] { "operation_row_id", "item_id" });

            migrationBuilder.CreateIndex(
                name: "IX_metadata_log_operation_operation_id",
                table: "metadata_log_operation",
                column: "operation_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_metadata_log_operation_started_at",
                table: "metadata_log_operation",
                column: "started_at");

            migrationBuilder.CreateIndex(
                name: "IX_metadata_log_operation_undoes",
                table: "metadata_log_operation",
                column: "undoes",
                filter: "\"undoes\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "metadata_log_change");

            migrationBuilder.DropTable(
                name: "metadata_log_operation");

            migrationBuilder.DropColumn(
                name: "history_started_at",
                table: "library");
        }
    }
}
