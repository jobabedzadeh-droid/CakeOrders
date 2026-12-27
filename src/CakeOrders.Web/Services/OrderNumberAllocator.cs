using System.Globalization;
using CakeOrders.Domain.Entities;
using CakeOrders.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace CakeOrders.Web.Services;

public sealed class OrderNumberAllocator(CakeOrdersDbContext db)
{
    public async Task<string> ReserveAsync(DateTime createdAtUtc, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Order number allocation requires the order's database transaction.");

        // The singleton settings row serializes reservations and settings edits on SQL Server.
        var settings = await db.OrderNumberConfigurations
            .FromSqlInterpolated($"""
                SELECT * FROM [OrderNumberSettings] WITH (UPDLOCK, HOLDLOCK)
                WHERE [Id] = {OrderNumberSettings.SettingsId}
                """)
            .AsNoTracking()
            .SingleAsync(cancellationToken);

        var (before, after, periodKey) = OrderNumberFormat.Resolve(
            settings.Pattern, settings.CounterReset, createdAtUtc);
        var counter = await db.OrderNumberCounters.FindAsync([periodKey], cancellationToken);
        if (counter is null)
        {
            counter = new OrderNumberCounter { PeriodKey = periodKey };
            db.OrderNumberCounters.Add(counter);
        }

        var next = checked(counter.LastValue + 1);
        string Format(int sequence) =>
            before + OrderNumberFormat.FormatSequence(sequence, settings.MinimumDigits) + after;

        var number = Format(next);
        if (await db.Orders.AnyAsync(order => order.OrderNumber == number, cancellationToken))
        {
            // A previously used template or reset mode may have allocated numbers in this range.
            var matchingNumbers = await db.Orders.AsNoTracking()
                .Where(order => order.OrderNumber.StartsWith(before) && order.OrderNumber.EndsWith(after))
                .Select(order => order.OrderNumber)
                .ToListAsync(cancellationToken);

            var occupied = new HashSet<int>();
            foreach (var existing in matchingNumbers)
            {
                var length = existing.Length - before.Length - after.Length;
                if (length > 0 &&
                    int.TryParse(existing.AsSpan(before.Length, length), NumberStyles.None,
                        CultureInfo.InvariantCulture, out var sequence) &&
                    Format(sequence).Equals(existing, StringComparison.OrdinalIgnoreCase))
                {
                    occupied.Add(sequence);
                }
            }

            while (occupied.Contains(next))
                next = checked(next + 1);
            number = Format(next);
        }

        counter.LastValue = next;
        return number;
    }
}
