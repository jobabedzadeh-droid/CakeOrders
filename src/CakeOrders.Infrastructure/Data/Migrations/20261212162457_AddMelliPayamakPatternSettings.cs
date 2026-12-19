using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CakeOrders.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddMelliPayamakPatternSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CancelledPatternId",
                table: "SmsSettings",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CancelledPatternVariables",
                table: "SmsSettings",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DeliveredPatternId",
                table: "SmsSettings",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DeliveredPatternVariables",
                table: "SmsSettings",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DepositPaidPatternId",
                table: "SmsSettings",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DepositPaidPatternVariables",
                table: "SmsSettings",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "OrderCreatedPatternId",
                table: "SmsSettings",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OrderCreatedPatternVariables",
                table: "SmsSettings",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ReadyForDeliveryPatternId",
                table: "SmsSettings",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReadyForDeliveryPatternVariables",
                table: "SmsSettings",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SmsPatternId",
                table: "NotificationScheduleRules",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SmsPatternVariables",
                table: "NotificationScheduleRules",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CancelledPatternId",
                table: "SmsSettings");

            migrationBuilder.DropColumn(
                name: "CancelledPatternVariables",
                table: "SmsSettings");

            migrationBuilder.DropColumn(
                name: "DeliveredPatternId",
                table: "SmsSettings");

            migrationBuilder.DropColumn(
                name: "DeliveredPatternVariables",
                table: "SmsSettings");

            migrationBuilder.DropColumn(
                name: "DepositPaidPatternId",
                table: "SmsSettings");

            migrationBuilder.DropColumn(
                name: "DepositPaidPatternVariables",
                table: "SmsSettings");

            migrationBuilder.DropColumn(
                name: "OrderCreatedPatternId",
                table: "SmsSettings");

            migrationBuilder.DropColumn(
                name: "OrderCreatedPatternVariables",
                table: "SmsSettings");

            migrationBuilder.DropColumn(
                name: "ReadyForDeliveryPatternId",
                table: "SmsSettings");

            migrationBuilder.DropColumn(
                name: "ReadyForDeliveryPatternVariables",
                table: "SmsSettings");

            migrationBuilder.DropColumn(
                name: "SmsPatternId",
                table: "NotificationScheduleRules");

            migrationBuilder.DropColumn(
                name: "SmsPatternVariables",
                table: "NotificationScheduleRules");
        }
    }
}
