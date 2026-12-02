using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TimeTableApp.Migrations
{
    /// <inheritdoc />
    public partial class AddPeriodRangeToSchedule : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "TimeSlot",
                table: "Schedules",
                newName: "StartPeriod");

            migrationBuilder.AddColumn<int>(
                name: "EndPeriod",
                table: "Schedules",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.Sql(@"
                UPDATE Schedules
                SET
                    EndPeriod = CASE StartPeriod
                        WHEN 1 THEN 4
                        WHEN 2 THEN 5
                        WHEN 3 THEN 9
                        WHEN 4 THEN 10
                        ELSE StartPeriod
                    END,
                    StartPeriod = CASE StartPeriod
                        WHEN 1 THEN 1
                        WHEN 2 THEN 1
                        WHEN 3 THEN 6
                        WHEN 4 THEN 6
                        ELSE StartPeriod
                    END
                WHERE EndPeriod = 0;
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "EndPeriod",
                table: "Schedules");

            migrationBuilder.RenameColumn(
                name: "StartPeriod",
                table: "Schedules",
                newName: "TimeSlot");
        }
    }
}
