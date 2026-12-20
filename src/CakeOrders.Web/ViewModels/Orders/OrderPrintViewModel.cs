using CakeOrders.Domain.Entities;
using PrintSettingsEntity = CakeOrders.Domain.Entities.PrintSettings;

namespace CakeOrders.Web.ViewModels.Orders;

public sealed class OrderPrintViewModel
{
    public bool WorkshopOnly { get; init; }
    public long? WorkshopId { get; init; }
    public bool ContinueToCheckout { get; init; }

    public Order Order { get; set; } = null!;
    public PrintSettingsEntity Settings { get; set; } = new();
    public string CreatorDisplayName { get; set; } = "—";
    public string? CustomerAddress { get; set; }
}
