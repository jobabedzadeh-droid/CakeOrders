using System.ComponentModel.DataAnnotations;

namespace CakeOrders.Web.ViewModels.Customers;

public sealed class CustomerListItemViewModel
{
    public long Id { get; init; }
    public string FirstName { get; init; } = string.Empty;
    public string LastName { get; init; } = string.Empty;
    public string FullName { get; init; } = string.Empty;
    public string Phone { get; init; } = string.Empty;
    public string? RahkaranCustomerId { get; init; }
    public string? RahkaranCustomerNumber { get; init; }
    public string? RahkaranDLCode { get; init; }
    public string? CompanyName { get; init; }
    public bool IsActive { get; init; }
    public DateTime? LastRahkaranSyncAtUtc { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public int OrdersCount { get; init; }
}

public sealed class CustomerIndexViewModel
{
    public string? Search { get; init; }
    public string SyncStatus { get; init; } = "all";
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 25;
    public int TotalCount { get; init; }
    public int TotalPages { get; init; }
    public int AllCustomersCount { get; init; }
    public int LinkedCount { get; init; }
    public int UnlinkedCount { get; init; }
    public int WithDlCodeCount { get; init; }
    public IReadOnlyList<CustomerListItemViewModel> Items { get; init; } = [];
}

public sealed class CustomerEditViewModel
{
    public long Id { get; set; }

    [Display(Name = "نام")]
    [Required(ErrorMessage = "نام مشتری را وارد کنید.")]
    [StringLength(100)]
    public string FirstName { get; set; } = string.Empty;

    [Display(Name = "نام خانوادگی")]
    [Required(ErrorMessage = "نام خانوادگی مشتری را وارد کنید.")]
    [StringLength(100)]
    public string LastName { get; set; } = string.Empty;

    [Display(Name = "شماره موبایل")]
    [StringLength(30)]
    public string? Phone { get; set; }

    [Display(Name = "شناسه مشتری راهکاران (CustomerID)")]
    [StringLength(50)]
    public string? RahkaranCustomerId { get; set; }

    [Display(Name = "کد تفصیلی راهکاران (DLCode)")]
    [StringLength(50)]
    public string? RahkaranDLCode { get; set; }

    [Display(Name = "مشتری فعال باشد")]
    public bool IsActive { get; set; } = true;

    public long? RahkaranPartyId { get; set; }
    public string? RahkaranCustomerNumber { get; set; }
    public string? CompanyName { get; set; }
    public string? Telephone { get; set; }
    public string? NationalId { get; set; }
    public DateTime? LastRahkaranSyncAtUtc { get; set; }
    public int OrdersCount { get; set; }
}
