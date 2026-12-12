using System.Text.RegularExpressions;
using CakeOrders.Domain.Entities;
using CakeOrders.Web.Helpers;

namespace CakeOrders.Web.Services;

internal static partial class OrderNotificationTemplate
{
    private sealed record TemplateData(
        Order Order, PrintSettings PrintSettings, DateTime LocalDelivery, string WorkshopNames, decimal? PaidNowAmount);

    private static readonly Dictionary<string, Func<TemplateData, string>> Fields =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["OrderNumber"] = data => data.Order.OrderNumber,
            ["CustomerName"] = data => string.IsNullOrWhiteSpace(data.Order.CustomerName)
                ? "مشتری گرامی"
                : data.Order.CustomerName.Trim(),
            ["CustomerPhone"] = data => data.Order.CustomerPhone ?? string.Empty,
            ["OrderKind"] = data => data.Order.Kind == OrderKind.BirthdayCake ? "کیک تولد" : "شیرینی",
            ["DeliveryDate"] = data => PersianDateTime.FormatDate(data.LocalDelivery),
            ["DeliveryTime"] = data => PersianDateTime.ToPersianDigits(data.LocalDelivery.ToString("HH:mm")),
            ["TotalAmount"] = data => data.Order.FinalAmount.ToString("N0"),
            ["DepositAmount"] = data => data.Order.DepositAmount.ToString("N0"),
            ["PaidAmount"] = data => data.Order.PaidAmount.ToString("N0"),
            ["PaidNowAmount"] = data => data.PaidNowAmount?.ToString("N0") ?? "{PaidNowAmount}",
            ["RemainingAmount"] = data => data.Order.RemainingAmount.ToString("N0"),
            ["BranchName"] = data => data.Order.ProductionBranch?.Name ?? string.Empty,
            ["StoreTitle"] = data => data.Order.ProductionBranch is { } branch
                ? $"{data.PrintSettings.StoreTitle} (شعبه {branch.Name})"
                : data.PrintSettings.StoreTitle,
            ["WorkshopNames"] = data => string.IsNullOrWhiteSpace(data.WorkshopNames) ? "نامشخص" : data.WorkshopNames,
            ["CancellationReason"] = data => data.Order.CancellationReason ?? string.Empty,
        };

    public static string Render(
        string template, Order order, PrintSettings printSettings, string workshopNames, decimal? paidNowAmount)
    {
        var localDelivery = order.DeliveryAt.Kind == DateTimeKind.Utc
            ? order.DeliveryAt.ToLocalTime()
            : order.DeliveryAt;

        var data = new TemplateData(order, printSettings, localDelivery, workshopNames, paidNowAmount);
        return Placeholder().Replace(template, match =>
            Fields.TryGetValue(match.Groups[1].Value, out var value) ? value(data) : match.Value);
    }

    public static string[] SplitPatternVariables(string? variables) =>
        string.IsNullOrWhiteSpace(variables) ? [] : variables.Split([',', '،'], StringSplitOptions.TrimEntries);

    public static bool IsPatternVariable(string name, bool allowPaidNow) =>
        Fields.ContainsKey(name) &&
        (allowPaidNow || !name.Equals("PaidNowAmount", StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex(@"\{([A-Za-z]+)\}")]
    private static partial Regex Placeholder();
}
