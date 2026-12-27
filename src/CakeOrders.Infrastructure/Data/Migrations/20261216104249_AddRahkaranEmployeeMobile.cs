using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CakeOrders.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddRahkaranEmployeeMobile : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "EmployeeMobile",
                table: "Referrers",
                type: "nvarchar(11)",
                maxLength: 11,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Referrers_EmployeeMobile",
                table: "Referrers",
                column: "EmployeeMobile");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Referrers_EmployeeMobile",
                table: "Referrers");

            migrationBuilder.DropColumn(
                name: "EmployeeMobile",
                table: "Referrers");
        }
    }
}
