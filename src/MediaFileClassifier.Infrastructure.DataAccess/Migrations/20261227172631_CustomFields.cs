using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MediaFileClassifier.Infrastructure.DataAccess.Migrations
{
    /// <inheritdoc />
    public partial class CustomFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "custom_field_id",
                table: "package_import_conflict",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "custom_field",
                columns: table => new
                {
                    id = table.Column<string>(type: "TEXT", nullable: false),
                    name = table.Column<string>(type: "TEXT", nullable: false),
                    name_key = table.Column<string>(type: "TEXT", nullable: false),
                    type = table.Column<int>(type: "INTEGER", nullable: false),
                    position = table.Column<int>(type: "INTEGER", nullable: false),
                    unit = table.Column<string>(type: "TEXT", nullable: true),
                    created_at = table.Column<long>(type: "INTEGER", nullable: false),
                    deleted_at = table.Column<long>(type: "INTEGER", nullable: true),
                    deleted_by = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_custom_field", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "custom_field_choice",
                columns: table => new
                {
                    id = table.Column<string>(type: "TEXT", nullable: false),
                    field_id = table.Column<string>(type: "TEXT", nullable: false),
                    name = table.Column<string>(type: "TEXT", nullable: false),
                    name_key = table.Column<string>(type: "TEXT", nullable: false),
                    position = table.Column<int>(type: "INTEGER", nullable: false),
                    deleted_at = table.Column<long>(type: "INTEGER", nullable: true),
                    deleted_by = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_custom_field_choice", x => x.id);
                    table.ForeignKey(
                        name: "FK_custom_field_choice_custom_field_field_id",
                        column: x => x.field_id,
                        principalTable: "custom_field",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "custom_value",
                columns: table => new
                {
                    item_id = table.Column<string>(type: "TEXT", nullable: false),
                    field_id = table.Column<string>(type: "TEXT", nullable: false),
                    type = table.Column<int>(type: "INTEGER", nullable: false),
                    text = table.Column<string>(type: "TEXT", nullable: true),
                    number = table.Column<double>(type: "REAL", nullable: true),
                    choice_id = table.Column<string>(type: "TEXT", nullable: true),
                    updated_at = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_custom_value", x => new { x.item_id, x.field_id });
                    table.ForeignKey(
                        name: "FK_custom_value_custom_field_choice_choice_id",
                        column: x => x.choice_id,
                        principalTable: "custom_field_choice",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_custom_value_custom_field_field_id",
                        column: x => x.field_id,
                        principalTable: "custom_field",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_custom_value_media_item_item_id",
                        column: x => x.item_id,
                        principalTable: "media_item",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_custom_field_name_key",
                table: "custom_field",
                column: "name_key",
                unique: true,
                filter: "\"deleted_at\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_custom_field_choice_field_id_name_key",
                table: "custom_field_choice",
                columns: new[] { "field_id", "name_key" },
                unique: true,
                filter: "\"deleted_at\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_custom_value_choice_id_item_id",
                table: "custom_value",
                columns: new[] { "choice_id", "item_id" },
                filter: "\"choice_id\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_custom_value_field_id_number_item_id",
                table: "custom_value",
                columns: new[] { "field_id", "number", "item_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "custom_value");

            migrationBuilder.DropTable(
                name: "custom_field_choice");

            migrationBuilder.DropTable(
                name: "custom_field");

            migrationBuilder.DropColumn(
                name: "custom_field_id",
                table: "package_import_conflict");
        }
    }
}
