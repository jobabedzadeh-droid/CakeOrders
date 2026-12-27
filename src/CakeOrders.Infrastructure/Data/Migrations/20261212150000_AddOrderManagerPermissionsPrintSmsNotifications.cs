using System;
using CakeOrders.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CakeOrders.Infrastructure.Data.Migrations;

[DbContext(typeof(CakeOrdersDbContext))]
[Migration("20261212150000_AddOrderManagerPermissionsPrintSmsNotifications")]
public sealed class AddOrderManagerPermissionsPrintSmsNotifications : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "CanCancelOrders",
            table: "AspNetUsers",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "CanEditOrders",
            table: "AspNetUsers",
            type: "bit",
            nullable: false,
            defaultValue: true);

        migrationBuilder.AddColumn<bool>(
            name: "CanManageCustomers",
            table: "AspNetUsers",
            type: "bit",
            nullable: false,
            defaultValue: true);

        migrationBuilder.AddColumn<bool>(
            name: "CanPrintOrderSlip",
            table: "AspNetUsers",
            type: "bit",
            nullable: false,
            defaultValue: true);

        migrationBuilder.AddColumn<bool>(
            name: "CanViewReports",
            table: "AspNetUsers",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "CancellationReason",
            table: "Orders",
            type: "nvarchar(1000)",
            maxLength: 1000,
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "CancelledAtUtc",
            table: "Orders",
            type: "datetime2",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "CancelledByUserId",
            table: "Orders",
            type: "nvarchar(450)",
            maxLength: 450,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "PrintSettings",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false),
                StoreTitle = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                LogoPath = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                FooterText = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: false),
                Phone = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                WhatsAppNumber = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                Address = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PrintSettings", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "SmsSettings",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false),
                IsEnabled = table.Column<bool>(type: "bit", nullable: false),
                Username = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                Password = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                FromNumber = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                SendOnOrderCreated = table.Column<bool>(type: "bit", nullable: false),
                OrderCreatedTemplate = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                SendOnDepositPaid = table.Column<bool>(type: "bit", nullable: false),
                DepositPaidTemplate = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                SendOnReadyForDelivery = table.Column<bool>(type: "bit", nullable: false),
                ReadyForDeliveryTemplate = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                SendOnDelivered = table.Column<bool>(type: "bit", nullable: false),
                DeliveredTemplate = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                SendOnCancelled = table.Column<bool>(type: "bit", nullable: false),
                CancelledTemplate = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SmsSettings", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "NotificationScheduleRules",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Title = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                IsEnabled = table.Column<bool>(type: "bit", nullable: false),
                TriggerType = table.Column<int>(type: "int", nullable: false),
                DailyTimeMinutes = table.Column<int>(type: "int", nullable: true),
                MinutesBeforeDelivery = table.Column<int>(type: "int", nullable: true),
                OrderKindFilter = table.Column<int>(type: "int", nullable: true),
                NotifyCustomer = table.Column<bool>(type: "bit", nullable: false),
                NotifyOrderCreator = table.Column<bool>(type: "bit", nullable: false),
                NotifyOrderManagers = table.Column<bool>(type: "bit", nullable: false),
                NotifyAdmins = table.Column<bool>(type: "bit", nullable: false),
                NotifyAssignedWorkshopManager = table.Column<bool>(type: "bit", nullable: false),
                CustomPhoneNumbers = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                SendSms = table.Column<bool>(type: "bit", nullable: false),
                SendInAppNotification = table.Column<bool>(type: "bit", nullable: false),
                MessageTemplate = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                CreatedByUserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_NotificationScheduleRules", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "NotificationScheduleDispatches",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                ScheduleRuleId = table.Column<long>(type: "bigint", nullable: false),
                OrderId = table.Column<long>(type: "bigint", nullable: false),
                OccurrenceKey = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                DispatchedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_NotificationScheduleDispatches", x => x.Id);
                table.ForeignKey(
                    name: "FK_NotificationScheduleDispatches_NotificationScheduleRules_ScheduleRuleId",
                    column: x => x.ScheduleRuleId,
                    principalTable: "NotificationScheduleRules",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_NotificationScheduleDispatches_Orders_OrderId",
                    column: x => x.OrderId,
                    principalTable: "Orders",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "SmsLogs",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                OrderId = table.Column<long>(type: "bigint", nullable: true),
                ScheduleRuleId = table.Column<long>(type: "bigint", nullable: true),
                EventType = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                RecipientPhone = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                RecipientLabel = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: true),
                MessageBody = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                Succeeded = table.Column<bool>(type: "bit", nullable: false),
                ProviderResponse = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SmsLogs", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_NotificationScheduleDispatches_OrderId",
            table: "NotificationScheduleDispatches",
            column: "OrderId");

        migrationBuilder.CreateIndex(
            name: "IX_NotificationScheduleDispatches_ScheduleRuleId_OrderId_OccurrenceKey",
            table: "NotificationScheduleDispatches",
            columns: new[] { "ScheduleRuleId", "OrderId", "OccurrenceKey" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_NotificationScheduleRules_IsEnabled_TriggerType",
            table: "NotificationScheduleRules",
            columns: new[] { "IsEnabled", "TriggerType" });

        migrationBuilder.CreateIndex(
            name: "IX_SmsLogs_CreatedAtUtc",
            table: "SmsLogs",
            column: "CreatedAtUtc");

        migrationBuilder.CreateIndex(
            name: "IX_SmsLogs_OrderId",
            table: "SmsLogs",
            column: "OrderId");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "NotificationScheduleDispatches");
        migrationBuilder.DropTable(name: "PrintSettings");
        migrationBuilder.DropTable(name: "SmsLogs");
        migrationBuilder.DropTable(name: "SmsSettings");
        migrationBuilder.DropTable(name: "NotificationScheduleRules");

        migrationBuilder.DropColumn(name: "CanCancelOrders", table: "AspNetUsers");
        migrationBuilder.DropColumn(name: "CanEditOrders", table: "AspNetUsers");
        migrationBuilder.DropColumn(name: "CanManageCustomers", table: "AspNetUsers");
        migrationBuilder.DropColumn(name: "CanPrintOrderSlip", table: "AspNetUsers");
        migrationBuilder.DropColumn(name: "CanViewReports", table: "AspNetUsers");

        migrationBuilder.DropColumn(name: "CancellationReason", table: "Orders");
        migrationBuilder.DropColumn(name: "CancelledAtUtc", table: "Orders");
        migrationBuilder.DropColumn(name: "CancelledByUserId", table: "Orders");
    }
}
