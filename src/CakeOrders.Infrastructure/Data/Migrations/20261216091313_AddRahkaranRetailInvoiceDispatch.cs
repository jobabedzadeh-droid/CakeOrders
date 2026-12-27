using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CakeOrders.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddRahkaranRetailInvoiceDispatch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "InvoiceSubmissionUncertain",
                table: "RahkaranReceiptOutbox",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsRetailInvoice",
                table: "RahkaranReceiptOutbox",
                type: "bit",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "InvoiceSubmissionUncertain",
                table: "RahkaranReceiptOutbox");

            migrationBuilder.DropColumn(
                name: "IsRetailInvoice",
                table: "RahkaranReceiptOutbox");
        }
    }
}
