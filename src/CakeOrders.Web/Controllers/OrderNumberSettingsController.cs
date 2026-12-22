using CakeOrders.Domain.Entities;
using CakeOrders.Infrastructure.Data;
using CakeOrders.Infrastructure.Identity;
using CakeOrders.Web.Services;
using CakeOrders.Web.ViewModels.Orders;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CakeOrders.Web.Controllers;

[Authorize(Roles = AppRoles.ManagementRoles)]
public sealed class OrderNumberSettingsController(CakeOrdersDbContext db) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        var settings = await db.OrderNumberConfigurations.AsNoTracking()
            .SingleAsync(row => row.Id == OrderNumberSettings.SettingsId, cancellationToken);
        var model = new OrderNumberSettingsViewModel
        {
            Pattern = settings.Pattern,
            CounterReset = settings.CounterReset,
            MinimumDigits = settings.MinimumDigits,
        };
        PopulatePreview(model);
        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Index(OrderNumberSettingsViewModel model, CancellationToken cancellationToken)
    {
        model.Pattern = model.Pattern?.Trim() ?? string.Empty;
        if (!Enum.IsDefined(model.CounterReset))
            ModelState.AddModelError(nameof(model.CounterReset), "دورهٔ بازنشانی شمارنده را انتخاب کنید.");

        if (ModelState.IsValid && OrderNumberFormat.Validate(model.Pattern, model.CounterReset) is { } error)
            ModelState.AddModelError(nameof(model.Pattern), error);

        if (!ModelState.IsValid)
        {
            PopulatePreview(model);
            return View(model);
        }

        var settings = await db.OrderNumberConfigurations
            .SingleAsync(row => row.Id == OrderNumberSettings.SettingsId, cancellationToken);
        settings.Pattern = model.Pattern;
        settings.CounterReset = model.CounterReset;
        settings.MinimumDigits = model.MinimumDigits;
        await db.SaveChangesAsync(cancellationToken);

        TempData["Success"] = "قالب شمارهٔ سفارش ذخیره شد.";
        return RedirectToAction(nameof(Index));
    }

    private static void PopulatePreview(OrderNumberSettingsViewModel model)
    {
        var utc = DateTime.UtcNow;
        model.SampleDate = OrderNumberFormat.GetPeriod(utc, OrderNumberReset.Daily).Date;
        if (model.MinimumDigits is < 1 or > 8 || OrderNumberFormat.Validate(model.Pattern, model.CounterReset) is not null)
            return;

        var (before, after, _) = OrderNumberFormat.Resolve(model.Pattern, model.CounterReset, utc);
        model.SampleNumber = before + OrderNumberFormat.FormatSequence(1, model.MinimumDigits) + after;
    }
}
