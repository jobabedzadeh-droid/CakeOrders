using System.ComponentModel.DataAnnotations;

namespace CakeOrders.Domain.Entities;

public sealed class PrintSettings
{
    public int Id { get; set; } = 1;

    [MaxLength(200)]
    public string StoreTitle { get; set; } = "کیک و شیرینی پدیده";

    [MaxLength(500)]
    public string? LogoPath { get; set; }

    [MaxLength(4000)]
    public string FooterText { get; set; } =
        "لطفاً بعد از ثبت سفارش محتویات برگ سفارش را چک نموده و در صورت مغایرت به مسئول سفارش اطلاع دهید.\n" +
        "لطفاً در تحویل شیرینی تر حتماً در ساعت تعیین شده برای تحویل سفارش اقدام فرمایید.\n" +
        "هنگام تحویل سفارش حتماً رسید سفارش و یا کد سفارش را همراه خود داشته باشید.\n" +
        "شرایط لغو سفارش: حداقل تا ۲۴ ساعت قبل از زمان تحویل و حتماً به صورت حضوری امکان‌پذیر می‌باشد.\n" +
        "در صورت عدم مراجعه جهت دریافت سفارش تا پایان روز تحویل، به جهت جلوگیری از مشکلات بهداشتی احتمالی، سفارش لغو شده و مبلغ بیعانه عودت داده نخواهد شد.\n" +
        "جهت نگهداری سفارش و عدم لغو آن پس از آماده‌سازی، تسویه حساب الزامی می‌باشد.";

    [MaxLength(50)]
    public string Phone { get; set; } = string.Empty;

    [MaxLength(50)]
    public string WhatsAppNumber { get; set; } = string.Empty;

    [MaxLength(500)]
    public string Address { get; set; } = string.Empty;

    public bool RouteRahkaranCashierOrdersToWorkshop { get; set; }
    public bool AllowRahkaranCashierOrders { get; set; }
    public bool RequireWorkshopConfirmation { get; set; }
    public int WorkshopLeadMinutes { get; set; } = 60;
    public int MinimumDeliveryDays { get; set; }

    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}
