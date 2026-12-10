using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FiveThreeOneTracker.Migrations
{
    /// <inheritdoc />
    public partial class BackfillUpperLowerExerciseCarryover : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "NeedsUpperLowerExerciseBackfill",
                table: "PplPrograms",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.Sql("""
                UPDATE "PplPrograms"
                SET "NeedsUpperLowerExerciseBackfill" = TRUE
                WHERE "Split" = 0 AND "DaysPerWeek" = 5 AND "EndedAt" IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "NeedsUpperLowerExerciseBackfill",
                table: "PplPrograms");
        }
    }
}
