using System.ComponentModel.DataAnnotations;
using CakeOrders.Domain.Entities;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace CakeOrders.Web.ViewModels.Orders;

public sealed class SweetsOrderFormViewModel
{
    public bool PayAtRahkaranCashier { get; set; }

    public long Id { get; set; }

    public string? OrderNumber { get; set; }

    [Display(Name = "شعبه تولیدکننده")]
    [Range(1, long.MaxValue, ErrorMessage = "لطفاً شعبه تولیدکننده را انتخاب کنید.")]
    public long ProductionBranchId { get; set; }

    [Display(Name = "شعبه تولیدکننده")]
    public string? ProductionBranchName { get; set; }

    [Display(Name = "مشتری")]
    public long? CustomerId { get; set; }

    [Display(Name = "نام و نام خانوادگی مشتری")]
    [StringLength(150, ErrorMessage = "نام مشتری حداکثر ۱۵۰ کاراکتر می‌تواند باشد.")]
    public string? CustomerName { get; set; }

    [Display(Name = "نام مشتری")]
    [StringLength(100)]
    public string? CustomerFirstName { get; set; }

    [Display(Name = "نام خانوادگی مشتری")]
    [StringLength(100)]
    public string? CustomerLastName { get; set; }

    [Display(Name = "شماره تماس مشتری")]
    [StringLength(30, ErrorMessage = "شماره تماس حداکثر ۳۰ کاراکتر می‌تواند باشد.")]
    public string? CustomerPhone { get; set; }

    [Display(Name = "زمان تحویل")]
    [Required(ErrorMessage = "زمان تحویل را وارد کنید.")]
    public DateTime DeliveryAt { get; set; } = DateTime.Now.AddHours(2);

    [Display(Name = "توضیحات سفارش")]
    [StringLength(2000)]
    public string? DesignNotes { get; set; }

    [Display(Name = "مبلغ بیعانه درخواستی")]
    [Range(0, 1000000000, ErrorMessage = "مبلغ بیعانه معتبر نیست.")]
    public decimal RequestedDepositAmount { get; set; }

    [Display(Name = "کد معرف (در صورت عدم اخذ بیعانه)")]
    [StringLength(50)]
    public string? ReferrerCode { get; set; }

    public decimal ExistingDepositAmount { get; set; }

    public decimal ExistingPaidAmount { get; set; }

    [Microsoft.AspNetCore.Mvc.ModelBinding.BindNever]
    public bool HasEmployeeDiscount { get; set; }

    public List<SweetsOrderItemInputViewModel> Items { get; set; } = new();

    public List<SelectListItem> ProductionBranches { get; set; } = new();

    public string CatalogJson { get; set; } = "{}";

    public decimal CalculatedTotal =>
        Items.Sum(x => Math.Round(Math.Max(0m, x.Quantity) * Math.Max(0m, x.UnitPrice), 0, MidpointRounding.AwayFromZero));

    public static string GetUnitLabel(ProductUnit unit) => unit switch
    {
        ProductUnit.Piece => "عدد",
        ProductUnit.Kilogram => "کیلوگرم",
        ProductUnit.Tray => "سینی",
        ProductUnit.Box => "جعبه",
        _ => unit.ToString()
    };
}

public sealed class SweetsOrderItemInputViewModel
{
    [Display(Name = "محصول")]
    public long? ProductId { get; set; }

    [Display(Name = "کارگاه")]
    public long? WorkshopId { get; set; }

    [Display(Name = "تعداد درخواستی (عدد)")]
    [Range(0, 1000000, ErrorMessage = "تعداد درخواستی معتبر نیست.")]
    public decimal? RequestedPieces { get; set; }

    [Display(Name = "مقدار / وزن")]
    [Range(0, 1000000, ErrorMessage = "مقدار یا وزن معتبر نیست.")]
    public decimal Quantity { get; set; }

    [Display(Name = "قیمت واحد (ریال)")]
    [Range(0, 1000000000, ErrorMessage = "قیمت واحد معتبر نیست.")]
    public decimal UnitPrice { get; set; }

    [Display(Name = "توضیحات قلم")]
    [StringLength(500)]
    public string? Notes { get; set; }
}
