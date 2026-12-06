using CakeOrders.Domain.Entities;

namespace CakeOrders.Web.ViewModels.Orders;

public sealed class OrderPaymentHistoryViewModel
{
    public long OrderId { get; set; }
    public string OrderNumber { get; set; } = string.Empty;
    public decimal FinalAmount { get; set; }
    public decimal RequestedDepositAmount { get; set; }
    public decimal DepositAmount { get; set; }
    public decimal PaidAmount { get; set; }
    public decimal RemainingAmount { get; set; }
    public IReadOnlyList<OrderCashPayment> CashPayments { get; set; } = Array.Empty<OrderCashPayment>();
    public IReadOnlyDictionary<string, string> CashReceiverNames { get; set; } = new Dictionary<string, string>();
    public IReadOnlyList<PaymentTransaction> PosPayments { get; set; } = Array.Empty<PaymentTransaction>();
}
