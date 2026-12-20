using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CakeOrders.Infrastructure.Data.Migrations
{
    public partial class SeedInitialWorkshops : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Existing installations may already have the original branches.
            // A fresh database lets the administrator configure its own branches and workshops.
            migrationBuilder.Sql("""
                INSERT INTO [Workshops] ([BranchId], [Name], [IsActive], [CreatedAtUtc])
                SELECT seed.[BranchId], seed.[Name], 1, '2026-11-01T00:00:00'
                FROM (VALUES
                    (2, N'کیک‌سازی'), (2, N'خشک‌کاری'), (2, N'بیکری'),
                    (1, N'ترکاری'), (1, N'خشک‌کاری'), (1, N'دسرزنی'), (1, N'کیک‌سازی')
                ) AS seed ([BranchId], [Name])
                INNER JOIN [Branches] AS branch ON branch.[Id] = seed.[BranchId]
                WHERE NOT EXISTS (
                    SELECT 1 FROM [Workshops] AS workshop
                    WHERE workshop.[BranchId] = seed.[BranchId] AND workshop.[Name] = seed.[Name]
                );
                """);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Preserve workshop configuration, including any rows used by orders.
        }
    }
}