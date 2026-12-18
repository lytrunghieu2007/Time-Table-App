using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TimeTableApp.Migrations
{
    /// <inheritdoc />
    public partial class AddMakeupRescheduleAndCancelFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_MakeupRequests_Rooms_RoomId",
                table: "MakeupRequests");

            migrationBuilder.AlterColumn<int>(
                name: "RoomId",
                table: "MakeupRequests",
                type: "INTEGER",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "INTEGER");

            migrationBuilder.AddColumn<DateTime>(
                name: "OriginalDate",
                table: "MakeupRequests",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "OriginalEndPeriod",
                table: "MakeupRequests",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OriginalRoomName",
                table: "MakeupRequests",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "OriginalScheduleId",
                table: "MakeupRequests",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "OriginalStartPeriod",
                table: "MakeupRequests",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RequestType",
                table: "MakeupRequests",
                type: "TEXT",
                nullable: false,
                defaultValue: "MakeupOnly");

            migrationBuilder.AddForeignKey(
                name: "FK_MakeupRequests_Rooms_RoomId",
                table: "MakeupRequests",
                column: "RoomId",
                principalTable: "Rooms",
                principalColumn: "RoomId",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_MakeupRequests_Rooms_RoomId",
                table: "MakeupRequests");

            migrationBuilder.DropColumn(
                name: "OriginalDate",
                table: "MakeupRequests");

            migrationBuilder.DropColumn(
                name: "OriginalEndPeriod",
                table: "MakeupRequests");

            migrationBuilder.DropColumn(
                name: "OriginalRoomName",
                table: "MakeupRequests");

            migrationBuilder.DropColumn(
                name: "OriginalScheduleId",
                table: "MakeupRequests");

            migrationBuilder.DropColumn(
                name: "OriginalStartPeriod",
                table: "MakeupRequests");

            migrationBuilder.DropColumn(
                name: "RequestType",
                table: "MakeupRequests");

            migrationBuilder.AlterColumn<int>(
                name: "RoomId",
                table: "MakeupRequests",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "INTEGER",
                oldNullable: true);

            migrationBuilder.AddForeignKey(
                name: "FK_MakeupRequests_Rooms_RoomId",
                table: "MakeupRequests",
                column: "RoomId",
                principalTable: "Rooms",
                principalColumn: "RoomId",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
