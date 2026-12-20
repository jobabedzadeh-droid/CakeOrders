using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace CakeOrders.Web.ViewModels.WorkshopManagement;

public sealed class CreateWorkshopViewModel
{
    [Required(ErrorMessage = "نام کارگاه را وارد کنید.")]
    [StringLength(100, ErrorMessage = "نام کارگاه حداکثر ۱۰۰ نویسه است.")]
    public string Name { get; set; } = string.Empty;

    [Range(1, long.MaxValue, ErrorMessage = "شعبه را انتخاب کنید.")]
    public long BranchId { get; set; }

    public IEnumerable<SelectListItem> Branches { get; set; } = [];
}
