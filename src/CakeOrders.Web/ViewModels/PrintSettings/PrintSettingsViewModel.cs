using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Http;

namespace CakeOrders.Web.ViewModels.PrintSettings;

public sealed class PrintSettingsViewModel
{
    public bool RouteRahkaranCashierOrdersToWorkshop { get; set; }
    public bool AllowRahkaranCashierOrders { get; set; }

    [Required(ErrorMessage = "عنوان فروشگاه الزامی است.")]
    [MaxLength(200)]
    public string StoreTitle { get; set; } = "کیک و شیرینی پدیده";

    public string? CurrentLogoPath { get; set; }

    public IFormFile? LogoFile { get; set; }

    public bool RequireWorkshopConfirmation { get; set; }
    [Range(0, 1440)]
    public int WorkshopLeadMinutes { get; set; } = 60;
    [Range(0, 365)]
    public int MinimumDeliveryDays { get; set; }

    public bool RemoveLogo { get; set; }

    [Required(ErrorMessage = "متن انتهایی برگه سفارش الزامی است.")]
    [MaxLength(4000)]
    public string FooterText { get; set; } = string.Empty;

    [MaxLength(50)]
    public string? Phone { get; set; }

    [MaxLength(50)]
    public string? WhatsAppNumber { get; set; }

    [MaxLength(500)]
    public string? Address { get; set; }
}
