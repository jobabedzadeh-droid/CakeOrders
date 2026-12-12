using CakeOrders.Domain.Entities;

namespace CakeOrders.Web.ViewModels.Orders;

public sealed class OrderPrintViewModel
{
    public Order Order { get; set; } = null!;
    public PrintSettings Settings { get; set; } = new();
    public string CreatorDisplayName { get; set; } = "—";
    public string? CustomerAddress { get; set; }
}
