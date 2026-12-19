using CakeOrders.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CakeOrders.Infrastructure.Data.Migrations;

[DbContext(typeof(CakeOrdersDbContext))]
[Migration("20261212100000_AddProductPiecesPerKgAndSweetsOrderItemDetails")]
public sealed class AddProductPiecesPerKgAndSweetsOrderItemDetails : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<decimal>(
            name: "PiecesPerKg",
            table: "Products",
            type: "decimal(10,2)",
            precision: 10,
            scale: 2,
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "RequestedPieces",
            table: "OrderItems",
            type: "decimal(18,2)",
            precision: 18,
            scale: 2,
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "PiecesPerKgSnapshot",
            table: "OrderItems",
            type: "decimal(10,2)",
            precision: 10,
            scale: 2,
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "EstimatedWeightKg",
            table: "OrderItems",
            type: "decimal(18,3)",
            precision: 18,
            scale: 3,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Notes",
            table: "OrderItems",
            type: "nvarchar(500)",
            maxLength: 500,
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "PiecesPerKg", table: "Products");
        migrationBuilder.DropColumn(name: "RequestedPieces", table: "OrderItems");
        migrationBuilder.DropColumn(name: "PiecesPerKgSnapshot", table: "OrderItems");
        migrationBuilder.DropColumn(name: "EstimatedWeightKg", table: "OrderItems");
        migrationBuilder.DropColumn(name: "Notes", table: "OrderItems");
    }
}
