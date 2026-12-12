using System.Security.Claims;
using CakeOrders.Domain.Entities;
using CakeOrders.Infrastructure.Data;
using CakeOrders.Infrastructure.Identity;
using CakeOrders.Web.Helpers;
using CakeOrders.Web.Services;
using CakeOrders.Web.ViewModels.Dashboard;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CakeOrders.Web.Controllers;

[Authorize]
public sealed class HomeController(CakeOrdersDbContext db, IUserPermissionService permissions) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!string.IsNullOrWhiteSpace(userId))
        {
            var isWorkshopMember = await db.Users
                .AsNoTracking()
                .AnyAsync(x => x.Id == userId &&
                               x.IsActive &&
                               x.WorkshopId != null &&
                               x.WorkshopRole != null,
                    cancellationToken);

            if (isWorkshopMember)
                return RedirectToAction("Index", "WorkshopPanel");
        }

        if (User.IsInRole(AppRoles.Admin) || User.IsInRole(AppRoles.OrderManager))
            return RedirectToAction(nameof(AdminDashboard));

        if (User.IsInRole("User"))
            return RedirectToAction(nameof(UserDashboard));

        return RedirectToAction(nameof(AccessDenied));
    }

    [Authorize(Roles = AppRoles.ManagementRoles)]
    [HttpGet]
    public async Task<IActionResult> AdminDashboard(
        DateTime? deliveryDate,
        DateTime? createdDate,
        string? customer,
        CakeType? cakeType,
        DateTime? deliveryFilterDate,
        decimal? amount,
        OrderStatus? status,
        CancellationToken cancellationToken)
    {
        var model = await BuildDashboardAsync(
            deliveryDate, createdDate, customer, cakeType, deliveryFilterDate, amount, status, cancellationToken);
        return View(model);
    }

    [Authorize(Roles = "User")]
    [HttpGet]
    public async Task<IActionResult> UserDashboard(
        DateTime? deliveryDate,
        DateTime? createdDate,
        string? customer,
        CakeType? cakeType,
        DateTime? deliveryFilterDate,
        decimal? amount,
        OrderStatus? status,
        CancellationToken cancellationToken)
    {
        var model = await BuildDashboardAsync(
            deliveryDate, createdDate, customer, cakeType, deliveryFilterDate, amount, status, cancellationToken);
        return View(model);
    }

    [Authorize(Roles = AppRoles.OperatorRoles)]
    [HttpGet]
    public async Task<IActionResult> DeliveryScheduleStats(
        DateTime? deliveryDate,
        CancellationToken cancellationToken)
    {
        var selectedDate = (deliveryDate ?? DateTime.Now).Date;
        var schedule = await BuildHourlyScheduleAsync(selectedDate, cancellationToken);

        return Json(new
        {
            title = schedule.Title,
            persianDateText = schedule.PersianDateText,
            isoDate = schedule.IsoDate,
            totalDayOrders = schedule.TotalDayOrders,
            otherHoursCount = schedule.OtherHoursCount,
            hourHeaders = schedule.HourHeaders,
            rows = schedule.Rows.Select(r => new
            {
                title = r.Title,
                counts = r.Counts.Select(c => PersianDateTime.ToPersianDigits(c.ToString()))
            }),
            columnTotals = schedule.ColumnTotals.Select(c => PersianDateTime.ToPersianDigits(c.ToString()))
        });
    }

    private async Task<DashboardViewModel> BuildDashboardAsync(
        DateTime? deliveryDate,
        DateTime? createdDate,
        string? customer,
        CakeType? cakeType,
        DateTime? deliveryFilterDate,
        decimal? amount,
        OrderStatus? status,
        CancellationToken cancellationToken)
    {
        var perms = await permissions.GetCurrentAsync(cancellationToken);
        var canViewFinancial = perms.CanViewReports;
        var now = DateTime.Now;
        var today = now.Date;
        var tomorrow = today.AddDays(1);
        var nextWeek = today.AddDays(7);

        var todayUtc = DateTime.SpecifyKind(today, DateTimeKind.Local).ToUniversalTime();
        var tomorrowUtc = DateTime.SpecifyKind(tomorrow, DateTimeKind.Local).ToUniversalTime();
        var nextWeekUtc = DateTime.SpecifyKind(nextWeek, DateTimeKind.Local).ToUniversalTime();
        var nowUtc = DateTime.UtcNow;

        var selectedDeliveryDate = (deliveryDate ?? today).Date;
        var orders = db.Orders.AsNoTracking();

        var recentQuery = orders;

        if (createdDate.HasValue)
        {
            var cStartUtc = DateTime.SpecifyKind(createdDate.Value.Date, DateTimeKind.Local).ToUniversalTime();
            var cEndUtc = DateTime.SpecifyKind(createdDate.Value.Date.AddDays(1), DateTimeKind.Local).ToUniversalTime();
            recentQuery = recentQuery.Where(x => x.CreatedAtUtc >= cStartUtc && x.CreatedAtUtc < cEndUtc);
        }

        if (!string.IsNullOrWhiteSpace(customer))
        {
            var term = customer.Trim();
            recentQuery = recentQuery.Where(x =>
                (x.CustomerName != null && x.CustomerName.Contains(term)) ||
                (x.CustomerPhone != null && x.CustomerPhone.Contains(term)) ||
                x.OrderNumber.Contains(term));
        }

        if (cakeType.HasValue)
            recentQuery = recentQuery.Where(x => x.CakeType == cakeType.Value);

        if (deliveryFilterDate.HasValue)
        {
            var dStartUtc = DateTime.SpecifyKind(deliveryFilterDate.Value.Date, DateTimeKind.Local).ToUniversalTime();
            var dEndUtc = DateTime.SpecifyKind(deliveryFilterDate.Value.Date.AddDays(1), DateTimeKind.Local).ToUniversalTime();
            recentQuery = recentQuery.Where(x => x.DeliveryAt >= dStartUtc && x.DeliveryAt < dEndUtc);
        }

        if (amount.HasValue)
            recentQuery = recentQuery.Where(x => x.FinalAmount == amount.Value);

        if (status.HasValue)
            recentQuery = recentQuery.Where(x => x.Status == status.Value);

        var hasRecentFilters =
            createdDate.HasValue ||
            !string.IsNullOrWhiteSpace(customer) ||
            cakeType.HasValue ||
            deliveryFilterDate.HasValue ||
            amount.HasValue ||
            status.HasValue;

        var model = new DashboardViewModel
        {
            CanViewFinancialSummary = canViewFinancial,
            TotalOrders = await orders.CountAsync(cancellationToken),
            PendingOrders = await orders.CountAsync(x => x.Status == OrderStatus.PendingReview, cancellationToken),
            ConfirmedOrders = await orders.CountAsync(x => x.Status == OrderStatus.Confirmed, cancellationToken),
            InProductionOrders = await orders.CountAsync(x => x.Status == OrderStatus.InProduction, cancellationToken),
            ReadyForDeliveryOrders = await orders.CountAsync(x => x.Status == OrderStatus.ReadyForDelivery, cancellationToken),
            DeliveredOrders = await orders.CountAsync(x => x.Status == OrderStatus.Delivered, cancellationToken),
            TodayDeliveries = await orders.CountAsync(
                x => x.DeliveryAt >= todayUtc && x.DeliveryAt < tomorrowUtc, cancellationToken),
            UpcomingDeliveries = await orders.CountAsync(
                x => x.DeliveryAt >= nowUtc && x.DeliveryAt < nextWeekUtc, cancellationToken),

            TotalSales = canViewFinancial
                ? await orders
                    .Where(x => x.Status != OrderStatus.Cancelled && x.Status != OrderStatus.Rejected)
                    .SumAsync(x => (decimal?)x.FinalAmount, cancellationToken) ?? 0
                : 0m,
            TotalDeposits = canViewFinancial
                ? await orders
                    .Where(x => x.Status != OrderStatus.Cancelled && x.Status != OrderStatus.Rejected)
                    .SumAsync(x => (decimal?)x.DepositAmount, cancellationToken) ?? 0
                : 0m,
            RemainingPayments = canViewFinancial
                ? await orders
                    .Where(x => x.Status != OrderStatus.Cancelled && x.Status != OrderStatus.Rejected)
                    .SumAsync(x => (decimal?)(
                        x.FinalAmount > x.DepositAmount
                            ? x.FinalAmount - x.DepositAmount
                            : 0m), cancellationToken) ?? 0
                : 0m,

            SelectedDeliveryDate = selectedDeliveryDate,
            DeliverySchedule = await BuildHourlyScheduleAsync(selectedDeliveryDate, cancellationToken),

            CreatedDate = createdDate?.Date,
            Customer = customer?.Trim(),
            CakeTypeFilter = cakeType,
            DeliveryFilterDate = deliveryFilterDate?.Date,
            Amount = amount,
            StatusFilter = status,

            RecentOrders = await recentQuery
                .OrderByDescending(x => x.CreatedAtUtc)
                .Take(hasRecentFilters ? 30 : 8)
                .ToListAsync(cancellationToken)
        };

        return model;
    }

    private async Task<DashboardHourlyScheduleViewModel> BuildHourlyScheduleAsync(
        DateTime localDate,
        CancellationToken cancellationToken)
    {
        var dayStartUtc = DateTime.SpecifyKind(localDate.Date, DateTimeKind.Local).ToUniversalTime();
        var dayEndUtc = DateTime.SpecifyKind(localDate.Date.AddDays(1), DateTimeKind.Local).ToUniversalTime();

        var dayOrders = await db.Orders
            .AsNoTracking()
            .Where(x => x.Kind == OrderKind.BirthdayCake &&
                        x.Status != OrderStatus.Cancelled &&
                        x.Status != OrderStatus.Rejected &&
                        x.DeliveryAt >= dayStartUtc &&
                        x.DeliveryAt < dayEndUtc)
            .Select(x => new { x.CakeType, x.DeliveryAt })
            .ToListAsync(cancellationToken);

        var hours = DashboardHourlyScheduleViewModel.DisplayHours;
        var hourIndex = new Dictionary<int, int>(hours.Length);
        for (var i = 0; i < hours.Length; i++)
            hourIndex[hours[i]] = i;

        var creamCounts = new int[hours.Length];
        var semiFondantCounts = new int[hours.Length];
        var fullFondantCounts = new int[hours.Length];
        var columnTotals = new int[hours.Length];
        var otherHoursCount = 0;

        foreach (var order in dayOrders)
        {
            var localDelivery = order.DeliveryAt.Kind == DateTimeKind.Utc
                ? order.DeliveryAt.ToLocalTime()
                : order.DeliveryAt;
            if (!hourIndex.TryGetValue(localDelivery.Hour, out var idx))
            {
                otherHoursCount++;
                continue;
            }

            switch (order.CakeType)
            {
                case CakeType.Cream:
                    creamCounts[idx]++;
                    break;
                case CakeType.SemiFondant:
                    semiFondantCounts[idx]++;
                    break;
                case CakeType.FullFondant:
                    fullFondantCounts[idx]++;
                    break;
            }
            columnTotals[idx]++;
        }

        var persianDateText = PersianDateTime.FormatDate(localDate);
        var persianDayName = PersianDateTime.FormatDayOfWeek(localDate);

        return new DashboardHourlyScheduleViewModel
        {
            Title = $"آمار سفارشات کیک روز {persianDayName} تاریخ {persianDateText}",
            PersianDateText = persianDateText,
            IsoDate = localDate.ToString("yyyy-MM-dd"),
            TotalDayOrders = dayOrders.Count,
            OtherHoursCount = otherHoursCount,
            HourHeaders = hours.Select(h => PersianDateTime.ToPersianDigits($"{h}:00")).ToList(),
            Rows =
            [
                new DashboardHourlyScheduleRowViewModel { Title = "کیک خامه‌ای", Counts = creamCounts },
                new DashboardHourlyScheduleRowViewModel { Title = "کیک نیمه فوندانت", Counts = semiFondantCounts },
                new DashboardHourlyScheduleRowViewModel { Title = "کیک تمام فوندانت", Counts = fullFondantCounts }
            ],
            ColumnTotals = columnTotals
        };
    }

    [HttpGet]
    public IActionResult AccessDenied()
    {
        return View();
    }

    [AllowAnonymous]
    [HttpGet]
    public IActionResult Error()
    {
        return View("Index");
    }
}
