using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace FiveThreeOneTracker.Migrations
{
    /// <inheritdoc />
    public partial class AddWorkoutReminders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PplWorkoutReminders",
                columns: table => new
                {
                    DayTemplateId = table.Column<int>(type: "integer", nullable: false),
                    Day = table.Column<int>(type: "integer", nullable: true),
                    Time = table.Column<TimeOnly>(type: "time without time zone", nullable: false),
                    TimeZoneId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ReminderDate = table.Column<DateOnly>(type: "date", nullable: true),
                    OccurrenceId = table.Column<Guid>(type: "uuid", nullable: true),
                    LastSentUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    SentCount = table.Column<int>(type: "integer", nullable: false),
                    Dismissed = table.Column<bool>(type: "boolean", nullable: false),
                    KeepReminding = table.Column<bool>(type: "boolean", nullable: false),
                    Version = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PplWorkoutReminders", x => x.DayTemplateId);
                    table.ForeignKey(
                        name: "FK_PplWorkoutReminders_PplDayTemplates_DayTemplateId",
                        column: x => x.DayTemplateId,
                        principalTable: "PplDayTemplates",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WorkoutPushDevices",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<string>(type: "text", nullable: false),
                    Endpoint = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                    PublicKey = table.Column<string>(type: "character varying(87)", maxLength: 87, nullable: false),
                    AuthSecret = table.Column<string>(type: "character varying(22)", maxLength: 22, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkoutPushDevices", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WorkoutPushDevices_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WorkoutPushKeys",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    PublicKey = table.Column<string>(type: "text", nullable: false),
                    ProtectedPrivateKey = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkoutPushKeys", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PplWorkoutReminders_OccurrenceId",
                table: "PplWorkoutReminders",
                column: "OccurrenceId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WorkoutPushDevices_Endpoint",
                table: "WorkoutPushDevices",
                column: "Endpoint",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WorkoutPushDevices_UserId",
                table: "WorkoutPushDevices",
                column: "UserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PplWorkoutReminders");

            migrationBuilder.DropTable(
                name: "WorkoutPushDevices");

            migrationBuilder.DropTable(
                name: "WorkoutPushKeys");
        }
    }
}
