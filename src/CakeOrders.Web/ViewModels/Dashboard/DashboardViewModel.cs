using CakeOrders.Domain.Entities;

namespace CakeOrders.Web.ViewModels.Dashboard;

public sealed class DashboardViewModel
{
    public bool CanViewFinancialSummary { get; set; }

    public int TotalOrders { get; set; }
    public int PendingOrders { get; set; }
    public int ConfirmedOrders { get; set; }
    public int InProductionOrders { get; set; }
    public int ReadyForDeliveryOrders { get; set; }
    public int DeliveredOrders { get; set; }

    public int TodayDeliveries { get; set; }
    public int UpcomingDeliveries { get; set; }

    public decimal TotalSales { get; set; }
    public decimal TotalDeposits { get; set; }
    public decimal RemainingPayments { get; set; }

    // Delivery hourly schedule breakdown
    public DateTime SelectedDeliveryDate { get; set; }
    public DashboardHourlyScheduleViewModel DeliverySchedule { get; set; } = new();

    // Recent orders filters
    public DateTime? CreatedDate { get; set; }
    public string? Customer { get; set; }
    public CakeType? CakeTypeFilter { get; set; }
    public DateTime? DeliveryFilterDate { get; set; }
    public decimal? Amount { get; set; }
    public OrderStatus? StatusFilter { get; set; }

    public bool HasRecentFilters =>
        CreatedDate.HasValue ||
        !string.IsNullOrWhiteSpace(Customer) ||
        CakeTypeFilter.HasValue ||
        DeliveryFilterDate.HasValue ||
        Amount.HasValue ||
        StatusFilter.HasValue;

    public IReadOnlyList<Order> RecentOrders { get; set; } = Array.Empty<Order>();
}

public sealed class DashboardHourlyScheduleViewModel
{
    public static readonly int[] DisplayHours = [9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 0];

    public string Title { get; set; } = string.Empty;
    public string PersianDateText { get; set; } = string.Empty;
    public string IsoDate { get; set; } = string.Empty;
    public int TotalDayOrders { get; set; }
    public int OtherHoursCount { get; set; }
    public IReadOnlyList<string> HourHeaders { get; set; } = Array.Empty<string>();
    public IReadOnlyList<DashboardHourlyScheduleRowViewModel> Rows { get; set; } = Array.Empty<DashboardHourlyScheduleRowViewModel>();
    public IReadOnlyList<int> ColumnTotals { get; set; } = Array.Empty<int>();
}

public sealed class DashboardHourlyScheduleRowViewModel
{
    public string Title { get; set; } = string.Empty;
    public IReadOnlyList<int> Counts { get; set; } = Array.Empty<int>();
}
