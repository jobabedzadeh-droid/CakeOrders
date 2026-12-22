using CakeOrders.Domain.Entities;

namespace CakeOrders.Web.ViewModels.Orders;

public sealed record OrderCheckoutViewModel(
    long OrderId,
    string OrderNumber,
    DateTime DeliveryAt,
    decimal DepositAmount,
    decimal PaidAmount,
    decimal RemainingAmount,
    PaymentPurpose Purpose,
    decimal StageRemaining,
    ManualPaymentMethod? Method,
    bool Split,
    long? OpenPaymentId);
