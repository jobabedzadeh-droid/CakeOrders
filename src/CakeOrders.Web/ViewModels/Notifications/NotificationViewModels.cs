using System.ComponentModel.DataAnnotations;
using CakeOrders.Domain.Entities;

namespace CakeOrders.Web.ViewModels.Notifications;

public sealed class NotificationsIndexViewModel
{
    public IReadOnlyList<UserNotification> Notifications { get; set; } = Array.Empty<UserNotification>();
    public int UnreadCount { get; set; }
    public bool CanManageNotifications { get; set; }
}

public sealed class SmsSettingsViewModel
{
    public bool IsEnabled { get; set; }

    [MaxLength(200)]
    public string? Username { get; set; }

    [MaxLength(200)]
    public string? Password { get; set; }

    public bool HasExistingPassword { get; set; }

    [MaxLength(50)]
    public string? FromNumber { get; set; }

    public bool SendOnOrderCreated { get; set; } = true;

    [Required(ErrorMessage = "متن پیامک ثبت سفارش الزامی است.")]
    [MaxLength(1000)]
    public string OrderCreatedTemplate { get; set; } = string.Empty;

    public bool SendOnDepositPaid { get; set; } = true;

    [Required(ErrorMessage = "متن پیامک پرداخت بیعانه الزامی است.")]
    [MaxLength(1000)]
    public string DepositPaidTemplate { get; set; } = string.Empty;

    public bool SendOnReadyForDelivery { get; set; } = true;

    [Required(ErrorMessage = "متن پیامک آماده تحویل الزامی است.")]
    [MaxLength(1000)]
    public string ReadyForDeliveryTemplate { get; set; } = string.Empty;

    public bool SendOnDelivered { get; set; }

    [Required(ErrorMessage = "متن پیامک تحویل سفارش الزامی است.")]
    [MaxLength(1000)]
    public string DeliveredTemplate { get; set; } = string.Empty;

    public bool SendOnCancelled { get; set; } = true;

    [Required(ErrorMessage = "متن پیامک لغو سفارش الزامی است.")]
    [MaxLength(1000)]
    public string CancelledTemplate { get; set; } = string.Empty;
}

public sealed class NotificationScheduleFormViewModel
{
    public long? Id { get; set; }

    [Required(ErrorMessage = "عنوان زمان‌بندی الزامی است.")]
    [MaxLength(200)]
    public string Title { get; set; } = string.Empty;

    public bool IsEnabled { get; set; } = true;

    public NotificationScheduleTriggerType TriggerType { get; set; } = NotificationScheduleTriggerType.BeforeDelivery;

    // HH:mm for StartOfDay
    public string DailyTime { get; set; } = "08:00";

    // Minutes before delivery for BeforeDelivery (default 4 hours = 240 min)
    [Range(1, 10080, ErrorMessage = "فاصله زمانی باید بین ۱ تا ۱۰۰۸۰ دقیقه باشد.")]
    public int? MinutesBeforeDelivery { get; set; } = 240;

    public OrderKind? OrderKindFilter { get; set; }

    public bool NotifyCustomer { get; set; }
    public bool NotifyOrderCreator { get; set; } = true;
    public bool NotifyOrderManagers { get; set; } = true;
    public bool NotifyAdmins { get; set; }
    public bool NotifyAssignedWorkshopManager { get; set; } = true;

    [MaxLength(2000)]
    public string? CustomPhoneNumbers { get; set; }

    public bool SendSms { get; set; } = true;
    public bool SendInAppNotification { get; set; } = true;

    [Required(ErrorMessage = "متن پیام الزامی است.")]
    [MaxLength(2000)]
    public string MessageTemplate { get; set; } =
        "یادآوری سفارش {OrderNumber} ({OrderKind}) برای مشتری {CustomerName} - زمان تحویل: {DeliveryDate} ساعت {DeliveryTime} - کارگاه: {WorkshopNames}";
}
