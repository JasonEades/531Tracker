using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FiveThreeOneTracker.Migrations
{
    /// <inheritdoc />
    public partial class AddEquipmentLoadingPresets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "LoadingType",
                table: "Bars",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateIndex(
                name: "IX_Bars_UserId_LoadingType",
                table: "Bars",
                columns: new[] { "UserId", "LoadingType" },
                unique: true,
                filter: "\"LoadingType\" <> 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""DELETE FROM "Bars" WHERE "LoadingType" <> 0;""");

            migrationBuilder.DropIndex(
                name: "IX_Bars_UserId_LoadingType",
                table: "Bars");

            migrationBuilder.DropColumn(
                name: "LoadingType",
                table: "Bars");
        }
    }
}
