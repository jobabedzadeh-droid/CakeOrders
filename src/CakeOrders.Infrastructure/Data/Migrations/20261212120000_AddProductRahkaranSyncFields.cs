using CakeOrders.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CakeOrders.Infrastructure.Data.Migrations;

[DbContext(typeof(CakeOrdersDbContext))]
[Migration("20261212120000_AddProductRahkaranSyncFields")]
public sealed class AddProductRahkaranSyncFields : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>(
            name: "RahkaranProductId",
            table: "Products",
            type: "bigint",
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "RahkaranUnitId",
            table: "Products",
            type: "bigint",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "LastRahkaranSyncAtUtc",
            table: "Products",
            type: "datetime2",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_Products_RahkaranProductId",
            table: "Products",
            column: "RahkaranProductId",
            filter: "[RahkaranProductId] IS NOT NULL");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Products_RahkaranProductId",
            table: "Products");

        migrationBuilder.DropColumn(
            name: "RahkaranProductId",
            table: "Products");

        migrationBuilder.DropColumn(
            name: "RahkaranUnitId",
            table: "Products");

        migrationBuilder.DropColumn(
            name: "LastRahkaranSyncAtUtc",
            table: "Products");
    }
}
