using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FiveThreeOneTracker.Migrations
{
    /// <inheritdoc />
    public partial class AddGymEquipmentProfile : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "GymEquipment",
                table: "AspNetUsers",
                type: "text",
                nullable: true);

            migrationBuilder.UpdateData(
                table: "ExerciseDefinitions",
                keyColumn: "Id",
                keyValue: -57,
                column: "Equipment",
                value: "Lat pulldown station, close-grip handle");

            migrationBuilder.UpdateData(
                table: "ExerciseDefinitions",
                keyColumn: "Id",
                keyValue: -41,
                column: "Equipment",
                value: "Barbell, flat bench, rack");

            migrationBuilder.UpdateData(
                table: "ExerciseDefinitions",
                keyColumn: "Id",
                keyValue: -25,
                column: "Equipment",
                value: "Barbell, incline bench, rack");

            migrationBuilder.UpdateData(
                table: "ExerciseDefinitions",
                keyColumn: "Id",
                keyValue: -13,
                column: "Equipment",
                value: "Cable, rope attachment");

            migrationBuilder.UpdateData(
                table: "ExerciseDefinitions",
                keyColumn: "Id",
                keyValue: -10,
                column: "Equipment",
                value: "Seated cable row station");

            migrationBuilder.UpdateData(
                table: "ExerciseDefinitions",
                keyColumn: "Id",
                keyValue: -8,
                column: "Equipment",
                value: "Lat pulldown station");

            migrationBuilder.UpdateData(
                table: "ExerciseDefinitions",
                keyColumn: "Id",
                keyValue: -1,
                column: "Equipment",
                value: "Barbell, flat bench, rack");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "GymEquipment",
                table: "AspNetUsers");

            migrationBuilder.UpdateData(
                table: "ExerciseDefinitions",
                keyColumn: "Id",
                keyValue: -57,
                column: "Equipment",
                value: "Cable, close-grip handle");

            migrationBuilder.UpdateData(
                table: "ExerciseDefinitions",
                keyColumn: "Id",
                keyValue: -41,
                column: "Equipment",
                value: "Barbell, bench");

            migrationBuilder.UpdateData(
                table: "ExerciseDefinitions",
                keyColumn: "Id",
                keyValue: -25,
                column: "Equipment",
                value: "Barbell, incline bench");

            migrationBuilder.UpdateData(
                table: "ExerciseDefinitions",
                keyColumn: "Id",
                keyValue: -13,
                column: "Equipment",
                value: "Cable");

            migrationBuilder.UpdateData(
                table: "ExerciseDefinitions",
                keyColumn: "Id",
                keyValue: -10,
                column: "Equipment",
                value: "Cable");

            migrationBuilder.UpdateData(
                table: "ExerciseDefinitions",
                keyColumn: "Id",
                keyValue: -8,
                column: "Equipment",
                value: "Cable");

            migrationBuilder.UpdateData(
                table: "ExerciseDefinitions",
                keyColumn: "Id",
                keyValue: -1,
                column: "Equipment",
                value: "Barbell");
        }
    }
}
