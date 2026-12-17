using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TimeTableApp.Migrations
{
    /// <inheritdoc />
    public partial class UpgradeClassActivityParticipantsAndLocation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ClassActivityRequests_Rooms_RoomId",
                table: "ClassActivityRequests");

            migrationBuilder.AlterColumn<int>(
                name: "RoomId",
                table: "ClassActivityRequests",
                type: "INTEGER",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "INTEGER");

            migrationBuilder.AddColumn<string>(
                name: "CustomLocation",
                table: "ClassActivityRequests",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ParticipantNote",
                table: "ClassActivityRequests",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ParticipantScope",
                table: "ClassActivityRequests",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "ParticipantUserIds",
                table: "ClassActivityRequests",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddForeignKey(
                name: "FK_ClassActivityRequests_Rooms_RoomId",
                table: "ClassActivityRequests",
                column: "RoomId",
                principalTable: "Rooms",
                principalColumn: "RoomId",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ClassActivityRequests_Rooms_RoomId",
                table: "ClassActivityRequests");

            migrationBuilder.DropColumn(
                name: "CustomLocation",
                table: "ClassActivityRequests");

            migrationBuilder.DropColumn(
                name: "ParticipantNote",
                table: "ClassActivityRequests");

            migrationBuilder.DropColumn(
                name: "ParticipantScope",
                table: "ClassActivityRequests");

            migrationBuilder.DropColumn(
                name: "ParticipantUserIds",
                table: "ClassActivityRequests");

            migrationBuilder.AlterColumn<int>(
                name: "RoomId",
                table: "ClassActivityRequests",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "INTEGER",
                oldNullable: true);

            migrationBuilder.AddForeignKey(
                name: "FK_ClassActivityRequests_Rooms_RoomId",
                table: "ClassActivityRequests",
                column: "RoomId",
                principalTable: "Rooms",
                principalColumn: "RoomId",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
