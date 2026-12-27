using CakeOrders.Infrastructure.Data;
using CakeOrders.Infrastructure.Identity;
using CakeOrders.Web.Services;
using CakeOrders.Web.ViewModels.PrintSettings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CakeOrders.Web.Controllers;

[Authorize(Roles = AppRoles.ManagementRoles)]
public sealed class PrintSettingsController(
    CakeOrdersDbContext db,
    IWebHostEnvironment environment,
    INotificationDispatcherService notificationDispatcher) : Controller
{
    private const long MaxLogoBytes = 2 * 1024 * 1024;

    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        var settings = await notificationDispatcher.GetOrCreatePrintSettingsAsync(cancellationToken);
        return View(new PrintSettingsViewModel
        {
            RouteRahkaranCashierOrdersToWorkshop = settings.RouteRahkaranCashierOrdersToWorkshop,
            AllowRahkaranCashierOrders = settings.AllowRahkaranCashierOrders,
            RequireWorkshopConfirmation = settings.RequireWorkshopConfirmation,
            WorkshopLeadMinutes = settings.WorkshopLeadMinutes,
            MinimumDeliveryDays = settings.MinimumDeliveryDays,
            StoreTitle = settings.StoreTitle,
            CurrentLogoPath = settings.LogoPath,
            FooterText = settings.FooterText,
            Phone = settings.Phone,
            WhatsAppNumber = settings.WhatsAppNumber,
            Address = settings.Address
        });
    }

    [HttpPost]
    [Authorize(Roles = AppRoles.Admin)]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveRahkaranCashierPermission(bool allowRahkaranCashierOrders,
        bool routeRahkaranCashierOrdersToWorkshop, CancellationToken ct)
    {
        var settings = await notificationDispatcher.GetOrCreatePrintSettingsAsync(ct);
        settings.AllowRahkaranCashierOrders = allowRahkaranCashierOrders;
        settings.RouteRahkaranCashierOrdersToWorkshop = routeRahkaranCashierOrdersToWorkshop;
        settings.UpdatedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        TempData["Success"] = "مجوز ثبت سفارش با پرداخت در صندوق راهکاران ذخیره شد.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(3 * 1024 * 1024)]
    public async Task<IActionResult> Index(PrintSettingsViewModel model, CancellationToken cancellationToken)
    {
        var settings = await notificationDispatcher.GetOrCreatePrintSettingsAsync(cancellationToken);
        model.CurrentLogoPath = settings.LogoPath;

        if (model.LogoFile is { Length: > 0 })
        {
            if (model.LogoFile.Length > MaxLogoBytes)
                ModelState.AddModelError(nameof(model.LogoFile), "حجم لوگو حداکثر ۲ مگابایت می‌تواند باشد.");

            var ext = Path.GetExtension(model.LogoFile.FileName).ToLowerInvariant();
            if (ext is not (".png" or ".jpg" or ".jpeg" or ".webp"))
                ModelState.AddModelError(nameof(model.LogoFile), "فرمت لوگو باید PNG، JPG یا WebP باشد.");
        }

        if (!ModelState.IsValid)
            return View(model);

        if (model.RemoveLogo)
        {
            DeleteOldLogo(settings.LogoPath);
            settings.LogoPath = null;
        }

        if (model.LogoFile is { Length: > 0 })
        {
            var ext = Path.GetExtension(model.LogoFile.FileName).ToLowerInvariant();
            var folder = Path.Combine(environment.WebRootPath, "uploads", "branding");
            Directory.CreateDirectory(folder);

            await using var stream = model.LogoFile.OpenReadStream();
            var header = new byte[12];
            var read = await stream.ReadAsync(header.AsMemory(0, header.Length), cancellationToken);
            if (!IsSupportedImage(header, read, ext))
            {
                ModelState.AddModelError(nameof(model.LogoFile), "فایل انتخاب‌شده یک تصویر معتبر نیست.");
                return View(model);
            }

            stream.Position = 0;
            var fileName = $"logo-{Guid.NewGuid():N}{ext}";
            var fullPath = Path.Combine(folder, fileName);
            await using (var fs = System.IO.File.Create(fullPath))
                await stream.CopyToAsync(fs, cancellationToken);

            DeleteOldLogo(settings.LogoPath);
            settings.LogoPath = $"/uploads/branding/{fileName}";
        }

        settings.RequireWorkshopConfirmation = model.RequireWorkshopConfirmation;
        settings.WorkshopLeadMinutes = model.WorkshopLeadMinutes;
        settings.MinimumDeliveryDays = model.MinimumDeliveryDays;
        settings.StoreTitle = model.StoreTitle.Trim();
        settings.FooterText = model.FooterText.Trim();
        settings.Phone = model.Phone?.Trim() ?? string.Empty;
        settings.WhatsAppNumber = model.WhatsAppNumber?.Trim() ?? string.Empty;
        settings.Address = model.Address?.Trim() ?? string.Empty;
        settings.UpdatedAtUtc = DateTime.UtcNow;

        await db.SaveChangesAsync(cancellationToken);

        TempData["Success"] = "تنظیمات چاپ برگه سفارش با موفقیت ذخیره شد.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(3 * 1024 * 1024)]
    public async Task<IActionResult> MenuLogo(IFormFile? logo, bool reset, CancellationToken cancellationToken)
    {
        var folder = Path.Combine(environment.WebRootPath, "uploads", "branding");
        var target = Path.Combine(folder, "workspace-logo.png");
        if (reset)
        {
            if (System.IO.File.Exists(target)) System.IO.File.Delete(target);
            return RedirectToAction(nameof(Index));
        }

        if (logo is null || logo.Length is < 8 or > MaxLogoBytes)
        {
            TempData["MenuLogoError"] = "یک تصویر PNG حداکثر ۲ مگابایتی انتخاب کنید.";
            return RedirectToAction(nameof(Index));
        }

        await using var input = logo.OpenReadStream();
        var header = new byte[8];
        await input.ReadExactlyAsync(header, cancellationToken);
        if (!IsSupportedImage(header, header.Length, ".png"))
        {
            TempData["MenuLogoError"] = "فایل انتخاب‌شده PNG معتبر نیست.";
            return RedirectToAction(nameof(Index));
        }

        Directory.CreateDirectory(folder);
        var temporary = Path.Combine(folder, $"workspace-{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var output = System.IO.File.Create(temporary))
            {
                await output.WriteAsync(header, cancellationToken);
                await input.CopyToAsync(output, cancellationToken);
            }
            System.IO.File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            System.IO.File.Delete(temporary);
        }

        TempData["Success"] = "لوگوی منو ذخیره شد.";
        return RedirectToAction(nameof(Index));
    }

    private void DeleteOldLogo(string? logoPath)
    {
        if (string.IsNullOrWhiteSpace(logoPath))
            return;

        const string prefix = "/uploads/branding/";
        if (!logoPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return;

        var fileName = Path.GetFileName(logoPath);
        if (string.IsNullOrWhiteSpace(fileName))
            return;

        var fullPath = Path.Combine(environment.WebRootPath, "uploads", "branding", fileName);
        if (System.IO.File.Exists(fullPath))
            System.IO.File.Delete(fullPath);
    }

    private static bool IsSupportedImage(byte[] header, int length, string extension)
    {
        var jpeg = length >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF;
        var png = length >= 8 && header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47;
        var webp = length >= 12 && header[0] == 0x52 && header[1] == 0x49 && header[2] == 0x46 && header[3] == 0x46 &&
                   header[8] == 0x57 && header[9] == 0x45 && header[10] == 0x42 && header[11] == 0x50;
        return (jpeg && extension is ".jpg" or ".jpeg") || (png && extension == ".png") || (webp && extension == ".webp");
    }
}
