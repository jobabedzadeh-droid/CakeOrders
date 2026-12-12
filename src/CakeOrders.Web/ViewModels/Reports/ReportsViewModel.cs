using CakeOrders.Domain.Entities;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace CakeOrders.Web.ViewModels.Reports;

public sealed class ReportsViewModel
{
    public DateTime FromDate { get; set; }
    public DateTime ToDate { get; set; }
    public long? BranchId { get; set; }
    public OrderKind? Kind { get; set; }
    public OrderStatus? Status { get; set; }
    public string? CreatedByUserId { get; set; }

    public List<SelectListItem> Branches { get; set; } = new();
    public List<SelectListItem> Operators { get; set; } = new();

    public int TotalOrders { get; set; }
    public int ActiveOrders { get; set; }
    public int CancelledOrders { get; set; }
    public decimal TotalSales { get; set; }
    public decimal TotalDeposits { get; set; }
    public decimal TotalPaid { get; set; }
    public decimal RemainingAmount { get; set; }

    public List<ReportBreakdownRow> StatusBreakdown { get; set; } = new();
    public List<ReportBreakdownRow> BranchBreakdown { get; set; } = new();
    public List<ReportBreakdownRow> SpecialistBreakdown { get; set; } = new();
    public List<ReportBreakdownRow> ProductBreakdown { get; set; } = new();
    public List<ReportOrderRow> Orders { get; set; } = new();
}

public sealed class ReportBreakdownRow
{
    public string Title { get; set; } = string.Empty;
    public int OrderCount { get; set; }
    public decimal TotalAmount { get; set; }
    public decimal PaidAmount { get; set; }
}

public sealed class ReportOrderRow
{
    public long Id { get; set; }
    public string OrderNumber { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime DeliveryAt { get; set; }
    public OrderKind Kind { get; set; }
    public OrderStatus Status { get; set; }
    public string CustomerName { get; set; } = "—";
    public string CustomerPhone { get; set; } = "—";
    public string BranchName { get; set; } = "—";
    public string CreatorName { get; set; } = "—";
    public decimal FinalAmount { get; set; }
    public decimal DepositAmount { get; set; }
    public decimal PaidAmount { get; set; }
    public decimal RemainingAmount { get; set; }
}
