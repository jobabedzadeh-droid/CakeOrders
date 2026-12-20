using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CakeOrders.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddOrderWorkflowSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "MinimumDeliveryDays",
                table: "PrintSettings",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "RequireWorkshopConfirmation",
                table: "PrintSettings",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "WorkshopLeadMinutes",
                table: "PrintSettings",
                type: "int",
                nullable: false,
                defaultValue: 60);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "MinimumDeliveryDays",
                table: "PrintSettings");

            migrationBuilder.DropColumn(
                name: "RequireWorkshopConfirmation",
                table: "PrintSettings");

            migrationBuilder.DropColumn(
                name: "WorkshopLeadMinutes",
                table: "PrintSettings");
        }
    }
}
