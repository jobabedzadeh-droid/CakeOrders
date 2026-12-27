using System.Text;
using CakeOrders.Domain.Entities;
using CakeOrders.Infrastructure.Data;
using CakeOrders.Infrastructure.Identity;
using CakeOrders.Web.Helpers;
using CakeOrders.Web.Services;
using CakeOrders.Web.ViewModels.Reports;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace CakeOrders.Web.Controllers;

[Authorize(Roles = AppRoles.OperatorRoles)]
public sealed class ReportsController(
    CakeOrdersDbContext db,
    IUserPermissionService permissions) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(
        DateTime? fromDate,
        DateTime? toDate,
        long? branchId,
        OrderKind? kind,
        OrderStatus? status,
        string? createdByUserId,
        CancellationToken cancellationToken)
    {
        var perms = await permissions.GetCurrentAsync(cancellationToken);
        if (!perms.CanViewReports)
            return Forbid();

        var model = await BuildReportAsync(
            fromDate, toDate, branchId, kind, status, createdByUserId, cancellationToken);

        return View(model);
    }

    [HttpGet]
    public async Task<IActionResult> ExportCsv(
        DateTime? fromDate,
        DateTime? toDate,
        long? branchId,
        OrderKind? kind,
        OrderStatus? status,
        string? createdByUserId,
        CancellationToken cancellationToken)
    {
        var perms = await permissions.GetCurrentAsync(cancellationToken);
        if (!perms.CanViewReports)
            return Forbid();

        var model = await BuildReportAsync(
            fromDate, toDate, branchId, kind, status, createdByUserId, cancellationToken);

        var sb = new StringBuilder();
        sb.AppendLine("شماره سفارش,تاریخ ثبت,زمان تحویل,نوع سفارش,وضعیت,مشتری,موبایل,شعبه,ثبت‌کننده,مبلغ کل,بیعانه,پرداخت‌شده,مانده");
        foreach (var row in model.Orders)
        {
            var kindText = row.Kind == OrderKind.BirthdayCake ? "کیک تولد" : "شیرینی";
            var statusText = GetStatusText(row.Status);
            sb.AppendLine(string.Join(",",
                EscapeCsv(row.OrderNumber),
                EscapeCsv(PersianDateTime.FormatUtc(row.CreatedAtUtc)),
                EscapeCsv(PersianDateTime.FormatUtc(row.DeliveryAt)),
                EscapeCsv(kindText),
                EscapeCsv(statusText),
                EscapeCsv(row.CustomerName),
                EscapeCsv(row.CustomerPhone),
                EscapeCsv(row.BranchName),
                EscapeCsv(row.CreatorName),
                row.FinalAmount.ToString("0"),
                row.DepositAmount.ToString("0"),
                row.PaidAmount.ToString("0"),
                row.RemainingAmount.ToString("0")));
        }

        var utf8Bom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        var bytes = utf8Bom.GetBytes(sb.ToString());
        var fileName = $"CakeOrders-Report-{model.FromDate:yyyyMMdd}-{model.ToDate:yyyyMMdd}.csv";
        return File(bytes, "text/csv; charset=utf-8", fileName);
    }

    private async Task<ReportsViewModel> BuildReportAsync(
        DateTime? fromDate,
        DateTime? toDate,
        long? branchId,
        OrderKind? kind,
        OrderStatus? status,
        string? createdByUserId,
        CancellationToken cancellationToken)
    {
        var localToday = DateTime.Now.Date;
        var fromLocal = (fromDate ?? localToday.AddDays(-29)).Date;
        var toLocal = (toDate ?? localToday).Date;
        if (toLocal < fromLocal)
            toLocal = fromLocal;

        var fromUtc = DateTime.SpecifyKind(fromLocal, DateTimeKind.Local).ToUniversalTime();
        var toUtcExclusive = DateTime.SpecifyKind(toLocal.AddDays(1), DateTimeKind.Local).ToUniversalTime();

        var query = db.Orders
            .AsNoTracking()
            .Include(x => x.ProductionBranch)
            .Include(x => x.Items)
            .Where(x => x.CreatedAtUtc >= fromUtc && x.CreatedAtUtc < toUtcExclusive);

        if (branchId.HasValue)
            query = query.Where(x => x.ProductionBranchId == branchId.Value);
        if (kind.HasValue)
            query = query.Where(x => x.Kind == kind.Value);
        if (status.HasValue)
            query = query.Where(x => x.Status == status.Value);
        if (!string.IsNullOrWhiteSpace(createdByUserId))
            query = query.Where(x => x.CreatedByUserId == createdByUserId);

        var orders = await query
            .OrderByDescending(x => x.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        var userIds = orders
            .Select(x => x.CreatedByUserId)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct()
            .ToList();

        var userNames = await db.Users
            .AsNoTracking()
            .Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.DisplayName, cancellationToken);

        var activeOrders = orders
            .Where(x => x.Status is not (OrderStatus.Cancelled or OrderStatus.Rejected))
            .ToList();

        var orderRows = orders.Select(o => new ReportOrderRow
        {
            Id = o.Id,
            OrderNumber = o.OrderNumber,
            CreatedAtUtc = o.CreatedAtUtc,
            DeliveryAt = o.DeliveryAt,
            Kind = o.Kind,
            Status = o.Status,
            CustomerName = string.IsNullOrWhiteSpace(o.CustomerName) ? "—" : o.CustomerName,
            CustomerPhone = string.IsNullOrWhiteSpace(o.CustomerPhone) ? "—" : o.CustomerPhone,
            BranchName = o.ProductionBranch?.Name ?? "—",
            CreatorName = !string.IsNullOrWhiteSpace(o.CreatedByUserId) && userNames.TryGetValue(o.CreatedByUserId, out var dn)
                ? dn
                : "نامشخص",
            FinalAmount = o.FinalAmount,
            DepositAmount = o.DepositAmount,
            PaidAmount = o.PaidAmount,
            RemainingAmount = o.RemainingAmount
        }).ToList();

        var statusBreakdown = orders
            .GroupBy(x => x.Status)
            .Select(g => new ReportBreakdownRow
            {
                Title = GetStatusText(g.Key),
                OrderCount = g.Count(),
                TotalAmount = g.Sum(o => o.FinalAmount),
                PaidAmount = g.Sum(o => o.PaidAmount)
            })
            .OrderByDescending(x => x.OrderCount)
            .ToList();

        var branchBreakdown = activeOrders
            .GroupBy(x => x.ProductionBranch?.Name ?? "تعیین‌نشده")
            .Select(g => new ReportBreakdownRow
            {
                Title = g.Key,
                OrderCount = g.Count(),
                TotalAmount = g.Sum(o => o.FinalAmount),
                PaidAmount = g.Sum(o => o.PaidAmount)
            })
            .OrderByDescending(x => x.TotalAmount)
            .ToList();

        var specialistBreakdown = activeOrders
            .GroupBy(x => !string.IsNullOrWhiteSpace(x.CreatedByUserId) && userNames.TryGetValue(x.CreatedByUserId, out var dn)
                ? dn
                : "نامشخص")
            .Select(g => new ReportBreakdownRow
            {
                Title = g.Key,
                OrderCount = g.Count(),
                TotalAmount = g.Sum(o => o.FinalAmount),
                PaidAmount = g.Sum(o => o.PaidAmount)
            })
            .OrderByDescending(x => x.OrderCount)
            .ToList();

        var productBreakdown = activeOrders
            .Where(x => x.Kind == OrderKind.Sweets)
            .SelectMany(x => x.Items)
            .GroupBy(i => i.ProductName)
            .Select(g => new ReportBreakdownRow
            {
                Title = g.Key,
                OrderCount = g.Count(),
                TotalAmount = g.Sum(i => i.LineTotal),
                PaidAmount = 0
            })
            .OrderByDescending(x => x.TotalAmount)
            .Take(15)
            .ToList();

        var branches = await db.Branches
            .AsNoTracking()
            .OrderBy(b => b.Name)
            .Select(b => new SelectListItem
            {
                Value = b.Id.ToString(),
                Text = b.Name,
                Selected = branchId == b.Id
            })
            .ToListAsync(cancellationToken);

        var operators = await db.Users
            .AsNoTracking()
            .Where(u => u.WorkshopId == null)
            .OrderBy(u => u.DisplayName)
            .Select(u => new SelectListItem
            {
                Value = u.Id,
                Text = string.IsNullOrWhiteSpace(u.DisplayName) ? (u.UserName ?? u.Id) : u.DisplayName,
                Selected = createdByUserId == u.Id
            })
            .ToListAsync(cancellationToken);

        return new ReportsViewModel
        {
            FromDate = fromLocal,
            ToDate = toLocal,
            BranchId = branchId,
            Kind = kind,
            Status = status,
            CreatedByUserId = createdByUserId,
            Branches = branches,
            Operators = operators,
            TotalOrders = orders.Count,
            ActiveOrders = activeOrders.Count,
            CancelledOrders = orders.Count(x => x.Status == OrderStatus.Cancelled),
            TotalSales = activeOrders.Sum(x => x.FinalAmount),
            TotalDeposits = activeOrders.Sum(x => x.DepositAmount),
            TotalPaid = activeOrders.Sum(x => x.PaidAmount),
            RemainingAmount = activeOrders.Sum(x => x.RemainingAmount),
            StatusBreakdown = statusBreakdown,
            BranchBreakdown = branchBreakdown,
            SpecialistBreakdown = specialistBreakdown,
            ProductBreakdown = productBreakdown,
            Orders = orderRows
        };
    }

    private static string GetStatusText(OrderStatus status) => status switch
    {
        OrderStatus.PendingReview => "در انتظار بررسی",
        OrderStatus.Confirmed => "تأیید شده",
        OrderStatus.SentToWorkshop => "ارسال‌شده به کارگاه",
        OrderStatus.Rejected => "رد شده",
        OrderStatus.InProduction => "در حال تولید",
        OrderStatus.ReadyForDelivery => "آماده تحویل",
        OrderStatus.Delivered => "تحویل شده",
        OrderStatus.Cancelled => "لغو شده",
        _ => "نامشخص"
    };

    private static string EscapeCsv(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "\"\"";
        return $"\"{value.Replace("\"", "\"\"")}\"";
    }
}
