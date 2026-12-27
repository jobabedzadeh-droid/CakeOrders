using System.ComponentModel.DataAnnotations;
using CakeOrders.Domain.Entities;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace CakeOrders.Web.ViewModels.Orders;

public sealed class OrderNumberSettingsViewModel
{
    [Required(ErrorMessage = "قالب شماره سفارش را وارد کنید.")]
    [StringLength(OrderNumberSettings.MaxPatternLength)]
    public string Pattern { get; set; } = string.Empty;

    public OrderNumberReset CounterReset { get; set; }

    [Range(1, 8, ErrorMessage = "حداقل تعداد رقم شمارنده می‌تواند از ۱ تا ۸ باشد.")]
    public int MinimumDigits { get; set; } = 3;

    [BindNever]
    public string SampleDate { get; set; } = string.Empty;

    [BindNever]
    public string SampleNumber { get; set; } = string.Empty;
}
