using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CakeOrders.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddOrderNumberConfiguration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "OrderNumberCounters",
                columns: table => new
                {
                    PeriodKey = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    LastValue = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderNumberCounters", x => x.PeriodKey);
                });

            migrationBuilder.CreateTable(
                name: "OrderNumberSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    Pattern = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    CounterReset = table.Column<int>(type: "int", nullable: false),
                    MinimumDigits = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderNumberSettings", x => x.Id);
                });

            migrationBuilder.InsertData(
                table: "OrderNumberSettings",
                columns: new[] { "Id", "CounterReset", "MinimumDigits", "Pattern" },
                values: new object[] { 1, 1, 3, "SP-{Date}-{Seq}" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OrderNumberCounters");

            migrationBuilder.DropTable(
                name: "OrderNumberSettings");
        }
    }
}
