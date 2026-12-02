using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MediaFileClassifier.Infrastructure.DataAccess.Migrations
{
    /// <summary>
    /// Library schema 24: staged runs (E08-S06-T03, MFC-151). Adds <c>analysis_run.is_staged</c>: a completed run that is
    /// stored for review but neither active nor a previous run. Existing runs aren't staged. A partial index finds the
    /// items with a staged run for the New suggestions scope and count.
    /// </summary>
    public partial class StagedRuns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "is_staged",
                table: "analysis_run",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.Sql("""CREATE INDEX "ix_analysis_run_staged" ON "analysis_run" ("item_id") WHERE "is_staged" = 1;""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""DROP INDEX "ix_analysis_run_staged";""");

            // A plain DROP COLUMN (SQLite 3.35+), like schema 23: EF's DropColumn rebuilds the table.
            migrationBuilder.Sql("""ALTER TABLE "analysis_run" DROP COLUMN "is_staged";""");
        }
    }
}
