using System.ComponentModel.DataAnnotations;

namespace CakeOrders.Domain.Entities;

public enum NotificationScheduleTriggerType
{
    [Display(Name = "ابتدای روز")]
    StartOfDay = 1,

    [Display(Name = "پیش از تحویل")]
    BeforeDelivery = 2
}

public sealed class SmsSettings
{
    public int Id { get; set; } = 1;

    public bool IsEnabled { get; set; }

    [MaxLength(200)]
    public string Username { get; set; } = string.Empty;

    [MaxLength(200)]
    public string Password { get; set; } = string.Empty;

    [MaxLength(50)]
    public string FromNumber { get; set; } = string.Empty;

    public bool SendOnOrderCreated { get; set; } = true;

    [MaxLength(1000)]
    public string OrderCreatedTemplate { get; set; } =
        "{CustomerName} عزیز، سفارش {OrderKind} شما به شماره {OrderNumber} در {StoreTitle} ثبت شد. زمان تحویل: {DeliveryDate} ساعت {DeliveryTime}.";
    public int? OrderCreatedPatternId { get; set; }
    [MaxLength(500)]
    public string? OrderCreatedPatternVariables { get; set; }

    public bool SendOnDepositPaid { get; set; } = true;

    [MaxLength(1000)]
    public string DepositPaidTemplate { get; set; } =
        "{CustomerName} عزیز، بیعانه سفارش {OrderNumber} به مبلغ {DepositAmount} ریال ثبت و سفارش شما تأیید شد. مانده: {RemainingAmount} ریال.";
    public int? DepositPaidPatternId { get; set; }
    [MaxLength(500)]
    public string? DepositPaidPatternVariables { get; set; }

    public bool SendOnReadyForDelivery { get; set; } = true;

    [MaxLength(1000)]
    public string ReadyForDeliveryTemplate { get; set; } =
        "{CustomerName} عزیز، سفارش {OrderNumber} آماده تحویل است. لطفاً در زمان مقرر به {StoreTitle} مراجعه فرمایید.";
    public int? ReadyForDeliveryPatternId { get; set; }
    [MaxLength(500)]
    public string? ReadyForDeliveryPatternVariables { get; set; }

    public bool SendOnDelivered { get; set; }

    [MaxLength(1000)]
    public string DeliveredTemplate { get; set; } =
        "{CustomerName} عزیز، سفارش {OrderNumber} تحویل شد. از خرید شما سپاسگزاریم.";
    public int? DeliveredPatternId { get; set; }
    [MaxLength(500)]
    public string? DeliveredPatternVariables { get; set; }

    public bool SendOnCancelled { get; set; } = true;

    [MaxLength(1000)]
    public string CancelledTemplate { get; set; } =
        "{CustomerName} عزیز، سفارش {OrderNumber} لغو شد. جهت پیگیری با {StoreTitle} تماس بگیرید.";
    public int? CancelledPatternId { get; set; }
    [MaxLength(500)]
    public string? CancelledPatternVariables { get; set; }

    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

public sealed class NotificationScheduleRule
{
    public long Id { get; set; }

    [MaxLength(200)]
    public string Title { get; set; } = string.Empty;

    public bool IsEnabled { get; set; } = true;

    public NotificationScheduleTriggerType TriggerType { get; set; } = NotificationScheduleTriggerType.BeforeDelivery;

    // Minutes from 00:00 local time for StartOfDay trigger (e.g. 480 = 08:00).
    public int? DailyTimeMinutes { get; set; }

    // Minutes before DeliveryAt for BeforeDelivery trigger (e.g. 240 = 4 hours, 60 = 1 hour).
    public int? MinutesBeforeDelivery { get; set; }

    public OrderKind? OrderKindFilter { get; set; }

    public bool NotifyCustomer { get; set; }
    public bool NotifyOrderCreator { get; set; }
    public bool NotifyOrderManagers { get; set; }
    public bool NotifyAdmins { get; set; }
    public bool NotifyAssignedWorkshopManager { get; set; }

    [MaxLength(2000)]
    public string? CustomPhoneNumbers { get; set; }

    public bool SendSms { get; set; } = true;
    public int? SmsPatternId { get; set; }
    [MaxLength(500)]
    public string? SmsPatternVariables { get; set; }
    public bool SendInAppNotification { get; set; } = true;

    [MaxLength(2000)]
    public string MessageTemplate { get; set; } = string.Empty;

    [MaxLength(450)]
    public string? CreatedByUserId { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAtUtc { get; set; }
}

public sealed class NotificationScheduleDispatch
{
    public long Id { get; set; }
    public long ScheduleRuleId { get; set; }
    public NotificationScheduleRule ScheduleRule { get; set; } = null!;
    public long OrderId { get; set; }
    public Order Order { get; set; } = null!;

    [MaxLength(64)]
    public string OccurrenceKey { get; set; } = string.Empty;

    public DateTime DispatchedAtUtc { get; set; } = DateTime.UtcNow;
}

public sealed class SmsLog
{
    public long Id { get; set; }
    public long? OrderId { get; set; }
    public long? ScheduleRuleId { get; set; }

    [MaxLength(100)]
    public string EventType { get; set; } = string.Empty;

    [MaxLength(30)]
    public string RecipientPhone { get; set; } = string.Empty;

    [MaxLength(150)]
    public string? RecipientLabel { get; set; }

    [MaxLength(2000)]
    public string MessageBody { get; set; } = string.Empty;

    public bool Succeeded { get; set; }

    [MaxLength(1000)]
    public string? ProviderResponse { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}
