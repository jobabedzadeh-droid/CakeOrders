using System.Globalization;
using CakeOrders.Domain.Entities;
using CakeOrders.Web.Helpers;

namespace CakeOrders.Web.Services;

internal static class DailyOrderReminder
{
    internal const string DefaultTemplate = "سفارشات روز {DeliveryDay} {DeliveryDate}\n{OrderRows}";
    private const string RowsToken = "{OrderRows}";
    private const int MessageLimit = 2000;
    private static readonly string[] Variables = ["DeliveryDay", "DeliveryDate", "OrderRows"];

    internal static DateTime ToLocalDeliveryTime(DateTime storedDelivery) =>
        storedDelivery.Kind == DateTimeKind.Local
            ? storedDelivery
            : DateTime.SpecifyKind(storedDelivery, DateTimeKind.Utc).ToLocalTime();

    internal static bool IsDigestPattern(IReadOnlyCollection<string> variables) =>
        variables.Contains("OrderRows", StringComparer.OrdinalIgnoreCase) &&
        variables.All(name => Variables.Contains(name, StringComparer.OrdinalIgnoreCase));

    internal static string EffectiveTemplate(string? template) =>
        template?.Contains(RowsToken, StringComparison.OrdinalIgnoreCase) == true
            ? template
            : DefaultTemplate;

    internal static IEnumerable<(string Text, MelliPayamakPattern? Pattern)> CreateMessages(
        DateTime day, IEnumerable<Order> orders, string? template, int? bodyId = null, string[]? variables = null)
    {
        var dayName = PersianDateTime.FormatDayOfWeek(day);
        var date = PersianDateTime.FormatDate(day, usePersianDigits: false);
        var header = EffectiveTemplate(template)
            .Replace("{DeliveryDay}", dayName, StringComparison.OrdinalIgnoreCase)
            .Replace("{DeliveryDate}", date, StringComparison.OrdinalIgnoreCase);
        var headerLength = header.Replace(RowsToken, "", StringComparison.OrdinalIgnoreCase).Length;
        var placeholderCount = (header.Length - headerLength) / RowsToken.Length;
        if (headerLength + placeholderCount > MessageLimit)
        {
            header = $"سفارشات روز {dayName} {date}\n{RowsToken}";
            headerLength = header.Length - RowsToken.Length;
            placeholderCount = 1;
        }
        var rowsLimit = (MessageLimit - headerLength) / placeholderCount;

        var rows = new List<string>();
        var length = 0;
        foreach (var order in orders.OrderBy(order => order.DeliveryAt).ThenBy(order => order.Id))
        {
            var row = FormatRow(order);
            if (row.Length > rowsLimit)
                row = row[..rowsLimit];

            if (rows.Count > 0 && length + 1 + row.Length > rowsLimit)
            {
                yield return BuildMessage(rows);
                rows.Clear();
                length = 0;
            }

            length += row.Length + (rows.Count > 0 ? 1 : 0);
            rows.Add(row);
        }

        if (rows.Count > 0)
            yield return BuildMessage(rows);

        (string Text, MelliPayamakPattern? Pattern) BuildMessage(List<string> lines)
        {
            var orderRows = string.Join('\n', lines);
            var text = header.Replace(RowsToken, orderRows, StringComparison.OrdinalIgnoreCase);
            if (bodyId is not int id || variables is null)
                return (text, null);

            // The provider uses semicolons to separate values, so preserve those in names as Persian punctuation.
            var values = variables.Select(name => name.ToUpperInvariant() switch
            {
                "DELIVERYDAY" => dayName,
                "DELIVERYDATE" => date,
                _ => orderRows.Replace(';', '؛'),
            }).ToArray();
            return (text, new MelliPayamakPattern(id, values));
        }
    }

    private static string FormatRow(Order order)
    {
        var localDelivery = ToLocalDeliveryTime(order.DeliveryAt);
        var name = order.CustomerName;
        if (string.IsNullOrWhiteSpace(name) && order.Customer is { } customer)
            name = $"{customer.FirstName} {customer.LastName}";
        name = string.IsNullOrWhiteSpace(name) ? "مشتری" : name.Trim().ReplaceLineEndings(" ");
        var product = order.Kind == OrderKind.BirthdayCake
            ? "کیک تولد"
            : string.Join("، ", order.Items.OrderBy(item => item.Id)
                .Select(item => item.ProductName.Trim().ReplaceLineEndings(" "))
                .Where(name => name.Length > 0)
                .Distinct(StringComparer.Ordinal));

        return $"ساعت {localDelivery.ToString("HH:mm", CultureInfo.InvariantCulture)} {name} " +
            (string.IsNullOrEmpty(product) ? "شیرینی" : product);
    }
}
