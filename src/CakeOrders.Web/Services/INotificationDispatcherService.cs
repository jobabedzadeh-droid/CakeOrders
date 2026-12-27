using CakeOrders.Domain.Entities;

namespace CakeOrders.Web.Services;

public interface INotificationDispatcherService
{
    Task<PrintSettings> GetOrCreatePrintSettingsAsync(CancellationToken cancellationToken = default);
    Task<SmsSettings> GetOrCreateSmsSettingsAsync(CancellationToken cancellationToken = default);

    Task NotifyOrderCreatedAsync(long orderId, CancellationToken cancellationToken = default);
    Task NotifyDepositPaidAsync(long orderId, decimal depositJustPaid, CancellationToken cancellationToken = default);
    Task NotifyOrderReadyForDeliveryAsync(long orderId, CancellationToken cancellationToken = default);
    Task NotifyOrderDeliveredAsync(long orderId, CancellationToken cancellationToken = default);
    Task NotifyOrderCancelledAsync(long orderId, string? reason, CancellationToken cancellationToken = default);

    Task DispatchScheduleRuleAsync(
        NotificationScheduleRule rule,
        long orderId,
        CancellationToken cancellationToken = default);

    Task DispatchDailyScheduleRuleAsync(
        NotificationScheduleRule rule, DateTime localDay, IReadOnlyCollection<long> orderIds,
        CancellationToken cancellationToken = default);

    Task<MelliPayamakSendResult> SendTestSmsAsync(
        string toPhone,
        string message,
        MelliPayamakPattern? pattern = null,
        CancellationToken cancellationToken = default);
}
