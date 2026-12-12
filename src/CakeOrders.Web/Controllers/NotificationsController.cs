using System.Globalization;
using System.Security.Claims;
using CakeOrders.Domain.Entities;
using CakeOrders.Infrastructure.Data;
using CakeOrders.Infrastructure.Identity;
using CakeOrders.Web.Services;
using CakeOrders.Web.ViewModels.Notifications;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CakeOrders.Web.Controllers;

[Authorize(Roles = AppRoles.OperatorRoles)]
[Route("[controller]/[action]")]
public sealed class NotificationsController(
    CakeOrdersDbContext db,
    IUserPermissionService permissions,
    INotificationDispatcherService notificationDispatcher) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId))
            return Challenge();

        var perms = await permissions.GetCurrentAsync(cancellationToken);
        var notifications = await db.UserNotifications
            .AsNoTracking()
            .Where(x => x.RecipientUserId == userId)
            .OrderByDescending(x => x.CreatedAtUtc)
            .Take(100)
            .ToListAsync(cancellationToken);

        return View(new NotificationsIndexViewModel
        {
            Notifications = notifications,
            UnreadCount = notifications.Count(x => x.ReadAtUtc is null),
            CanManageNotifications = perms.CanManageSettings
        });
    }

    [HttpGet]
    public async Task<IActionResult> UnreadCount(CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId))
            return Json(new { count = 0 });

        var count = await db.UserNotifications
            .AsNoTracking()
            .CountAsync(x => x.RecipientUserId == userId && x.ReadAtUtc == null, cancellationToken);

        return Json(new { count });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkAsRead(long id, CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId))
            return Challenge();

        var notification = await db.UserNotifications
            .FirstOrDefaultAsync(
                x => x.Id == id && x.RecipientUserId == userId,
                cancellationToken);

        if (notification is null)
            return NotFound();

        if (notification.ReadAtUtc is null)
        {
            notification.ReadAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
        }

        if (!string.IsNullOrWhiteSpace(notification.Link) &&
            Url.IsLocalUrl(notification.Link))
            return LocalRedirect(notification.Link);

        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkAllAsRead(CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId))
            return Challenge();

        var unread = await db.UserNotifications
            .Where(x => x.RecipientUserId == userId && x.ReadAtUtc == null)
            .ToListAsync(cancellationToken);

        if (unread.Count > 0)
        {
            var now = DateTime.UtcNow;
            foreach (var item in unread)
                item.ReadAtUtc = now;
            await db.SaveChangesAsync(cancellationToken);
        }

        TempData["Success"] = "همه اعلان‌ها به‌عنوان خوانده‌شده ثبت شدند.";
        return RedirectToAction(nameof(Index));
    }

    [Authorize(Roles = AppRoles.ManagementRoles)]
    [HttpGet]
    public async Task<IActionResult> Schedules(CancellationToken cancellationToken)
    {
        var rules = await db.NotificationScheduleRules
            .AsNoTracking()
            .OrderByDescending(x => x.IsEnabled)
            .ThenBy(x => x.TriggerType)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);

        return View(rules);
    }

    [Authorize(Roles = AppRoles.ManagementRoles)]
    [HttpGet]
    public IActionResult CreateSchedule()
    {
        return View("ScheduleForm", new NotificationScheduleFormViewModel());
    }

    [Authorize(Roles = AppRoles.ManagementRoles)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateSchedule(
        NotificationScheduleFormViewModel model,
        CancellationToken cancellationToken)
    {
        ValidateScheduleForm(model, out var dailyMinutes);
        if (!ModelState.IsValid)
            return View("ScheduleForm", model);

        var rule = new NotificationScheduleRule
        {
            Title = model.Title.Trim(),
            IsEnabled = model.IsEnabled,
            TriggerType = model.TriggerType,
            DailyTimeMinutes = model.TriggerType == NotificationScheduleTriggerType.StartOfDay ? dailyMinutes : null,
            MinutesBeforeDelivery = model.TriggerType == NotificationScheduleTriggerType.BeforeDelivery ? model.MinutesBeforeDelivery : null,
            OrderKindFilter = model.OrderKindFilter,
            NotifyCustomer = model.NotifyCustomer,
            NotifyOrderCreator = model.NotifyOrderCreator,
            NotifyOrderManagers = model.NotifyOrderManagers,
            NotifyAdmins = model.NotifyAdmins,
            NotifyAssignedWorkshopManager = model.NotifyAssignedWorkshopManager,
            CustomPhoneNumbers = string.IsNullOrWhiteSpace(model.CustomPhoneNumbers) ? null : model.CustomPhoneNumbers.Trim(),
            SendSms = model.SendSms,
            SendInAppNotification = model.SendInAppNotification,
            MessageTemplate = model.MessageTemplate.Trim(),
            CreatedByUserId = User.FindFirstValue(ClaimTypes.NameIdentifier),
            CreatedAtUtc = DateTime.UtcNow
        };

        db.NotificationScheduleRules.Add(rule);
        await db.SaveChangesAsync(cancellationToken);

        TempData["Success"] = $"زمان‌بندی «{rule.Title}» با موفقیت ثبت شد.";
        return RedirectToAction(nameof(Schedules));
    }

    [Authorize(Roles = AppRoles.ManagementRoles)]
    [HttpGet]
    public async Task<IActionResult> EditSchedule(long id, CancellationToken cancellationToken)
    {
        var rule = await db.NotificationScheduleRules
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

        if (rule is null)
            return NotFound();

        var mins = rule.DailyTimeMinutes ?? 480;
        var timeText = $"{mins / 60:00}:{mins % 60:00}";

        return View("ScheduleForm", new NotificationScheduleFormViewModel
        {
            Id = rule.Id,
            Title = rule.Title,
            IsEnabled = rule.IsEnabled,
            TriggerType = rule.TriggerType,
            DailyTime = timeText,
            MinutesBeforeDelivery = rule.MinutesBeforeDelivery ?? 240,
            OrderKindFilter = rule.OrderKindFilter,
            NotifyCustomer = rule.NotifyCustomer,
            NotifyOrderCreator = rule.NotifyOrderCreator,
            NotifyOrderManagers = rule.NotifyOrderManagers,
            NotifyAdmins = rule.NotifyAdmins,
            NotifyAssignedWorkshopManager = rule.NotifyAssignedWorkshopManager,
            CustomPhoneNumbers = rule.CustomPhoneNumbers,
            SendSms = rule.SendSms,
            SendInAppNotification = rule.SendInAppNotification,
            MessageTemplate = rule.MessageTemplate
        });
    }

    [Authorize(Roles = AppRoles.ManagementRoles)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> EditSchedule(
        long id,
        NotificationScheduleFormViewModel model,
        CancellationToken cancellationToken)
    {
        if (model.Id != id)
            return BadRequest();

        ValidateScheduleForm(model, out var dailyMinutes);
        if (!ModelState.IsValid)
            return View("ScheduleForm", model);

        var rule = await db.NotificationScheduleRules
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

        if (rule is null)
            return NotFound();

        rule.Title = model.Title.Trim();
        rule.IsEnabled = model.IsEnabled;
        rule.TriggerType = model.TriggerType;
        rule.DailyTimeMinutes = model.TriggerType == NotificationScheduleTriggerType.StartOfDay ? dailyMinutes : null;
        rule.MinutesBeforeDelivery = model.TriggerType == NotificationScheduleTriggerType.BeforeDelivery ? model.MinutesBeforeDelivery : null;
        rule.OrderKindFilter = model.OrderKindFilter;
        rule.NotifyCustomer = model.NotifyCustomer;
        rule.NotifyOrderCreator = model.NotifyOrderCreator;
        rule.NotifyOrderManagers = model.NotifyOrderManagers;
        rule.NotifyAdmins = model.NotifyAdmins;
        rule.NotifyAssignedWorkshopManager = model.NotifyAssignedWorkshopManager;
        rule.CustomPhoneNumbers = string.IsNullOrWhiteSpace(model.CustomPhoneNumbers) ? null : model.CustomPhoneNumbers.Trim();
        rule.SendSms = model.SendSms;
        rule.SendInAppNotification = model.SendInAppNotification;
        rule.MessageTemplate = model.MessageTemplate.Trim();
        rule.UpdatedAtUtc = DateTime.UtcNow;

        await db.SaveChangesAsync(cancellationToken);

        TempData["Success"] = $"زمان‌بندی «{rule.Title}» ذخیره شد.";
        return RedirectToAction(nameof(Schedules));
    }

    [Authorize(Roles = AppRoles.ManagementRoles)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleSchedule(long id, CancellationToken cancellationToken)
    {
        var rule = await db.NotificationScheduleRules
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

        if (rule is null)
            return NotFound();

        rule.IsEnabled = !rule.IsEnabled;
        rule.UpdatedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(cancellationToken);

        TempData["Success"] = rule.IsEnabled
            ? $"زمان‌بندی «{rule.Title}» فعال شد."
            : $"زمان‌بندی «{rule.Title}» غیرفعال شد.";
        return RedirectToAction(nameof(Schedules));
    }

    [Authorize(Roles = AppRoles.ManagementRoles)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteSchedule(long id, CancellationToken cancellationToken)
    {
        var rule = await db.NotificationScheduleRules
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

        if (rule is null)
            return NotFound();

        db.NotificationScheduleRules.Remove(rule);
        await db.SaveChangesAsync(cancellationToken);

        TempData["Success"] = $"زمان‌بندی «{rule.Title}» حذف شد.";
        return RedirectToAction(nameof(Schedules));
    }

    [Authorize(Roles = AppRoles.ManagementRoles)]
    [HttpGet]
    public async Task<IActionResult> SmsSettings(CancellationToken cancellationToken)
    {
        var settings = await notificationDispatcher.GetOrCreateSmsSettingsAsync(cancellationToken);
        return View(new SmsSettingsViewModel
        {
            IsEnabled = settings.IsEnabled,
            Username = settings.Username,
            HasExistingPassword = !string.IsNullOrWhiteSpace(settings.Password),
            FromNumber = settings.FromNumber,
            SendOnOrderCreated = settings.SendOnOrderCreated,
            OrderCreatedTemplate = settings.OrderCreatedTemplate,
            SendOnDepositPaid = settings.SendOnDepositPaid,
            DepositPaidTemplate = settings.DepositPaidTemplate,
            SendOnReadyForDelivery = settings.SendOnReadyForDelivery,
            ReadyForDeliveryTemplate = settings.ReadyForDeliveryTemplate,
            SendOnDelivered = settings.SendOnDelivered,
            DeliveredTemplate = settings.DeliveredTemplate,
            SendOnCancelled = settings.SendOnCancelled,
            CancelledTemplate = settings.CancelledTemplate
        });
    }

    [Authorize(Roles = AppRoles.ManagementRoles)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SmsSettings(
        SmsSettingsViewModel model,
        CancellationToken cancellationToken)
    {
        var settings = await notificationDispatcher.GetOrCreateSmsSettingsAsync(cancellationToken);
        model.HasExistingPassword = !string.IsNullOrWhiteSpace(settings.Password);

        if (!ModelState.IsValid)
            return View(model);

        settings.IsEnabled = model.IsEnabled;
        settings.Username = model.Username?.Trim() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(model.Password))
            settings.Password = model.Password;
        settings.FromNumber = model.FromNumber?.Trim() ?? string.Empty;

        settings.SendOnOrderCreated = model.SendOnOrderCreated;
        settings.OrderCreatedTemplate = model.OrderCreatedTemplate.Trim();
        settings.SendOnDepositPaid = model.SendOnDepositPaid;
        settings.DepositPaidTemplate = model.DepositPaidTemplate.Trim();
        settings.SendOnReadyForDelivery = model.SendOnReadyForDelivery;
        settings.ReadyForDeliveryTemplate = model.ReadyForDeliveryTemplate.Trim();
        settings.SendOnDelivered = model.SendOnDelivered;
        settings.DeliveredTemplate = model.DeliveredTemplate.Trim();
        settings.SendOnCancelled = model.SendOnCancelled;
        settings.CancelledTemplate = model.CancelledTemplate.Trim();
        settings.UpdatedAtUtc = DateTime.UtcNow;

        await db.SaveChangesAsync(cancellationToken);

        TempData["Success"] = "تنظیمات ملی‌پیامک و الگوهای رویداد ذخیره شد.";
        return RedirectToAction(nameof(SmsSettings));
    }

    [Authorize(Roles = AppRoles.ManagementRoles)]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SendTestSms(
        string testPhone,
        string? testMessage,
        CancellationToken cancellationToken)
    {
        var message = string.IsNullOrWhiteSpace(testMessage)
            ? "پیامک آزمایشی سامانه مدیریت سفارش CakeOrders از طریق ملی‌پیامک"
            : testMessage.Trim();

        var result = await notificationDispatcher.SendTestSmsAsync(testPhone, message, cancellationToken);
        if (result.Succeeded)
            TempData["Success"] = $"پیامک آزمایشی با موفقیت ارسال شد. پاسخ وب‌سرویس: {result.RawResponse}";
        else
            TempData["Error"] = $"ارسال پیامک آزمایشی ناموفق بود: {result.RawResponse}";

        return RedirectToAction(nameof(SmsSettings));
    }

    [Authorize(Roles = AppRoles.ManagementRoles)]
    [HttpGet]
    public async Task<IActionResult> SmsLogs(CancellationToken cancellationToken)
    {
        var logs = await db.SmsLogs
            .AsNoTracking()
            .OrderByDescending(x => x.CreatedAtUtc)
            .ThenByDescending(x => x.Id)
            .Take(150)
            .ToListAsync(cancellationToken);

        return View(logs);
    }

    private void ValidateScheduleForm(NotificationScheduleFormViewModel model, out int dailyMinutes)
    {
        dailyMinutes = 480;

        if (!model.SendSms && !model.SendInAppNotification)
        {
            ModelState.AddModelError(string.Empty, "حداقل یکی از کانال‌های ارسال (پیامک یا نوتیفیکیشن داخل سیستم) باید انتخاب شود.");
        }

        if (!model.NotifyCustomer &&
            !model.NotifyOrderCreator &&
            !model.NotifyOrderManagers &&
            !model.NotifyAdmins &&
            !model.NotifyAssignedWorkshopManager &&
            string.IsNullOrWhiteSpace(model.CustomPhoneNumbers))
        {
            ModelState.AddModelError(string.Empty, "حداقل یک دریافت‌کننده یا شماره تماس دلخواه مشخص کنید.");
        }

        if (model.TriggerType == NotificationScheduleTriggerType.StartOfDay)
        {
            if (TimeSpan.TryParseExact(model.DailyTime?.Trim(), @"hh\:mm", CultureInfo.InvariantCulture, out var parsed) ||
                TimeSpan.TryParseExact(model.DailyTime?.Trim(), @"h\:mm", CultureInfo.InvariantCulture, out parsed))
            {
                dailyMinutes = (int)parsed.TotalMinutes;
            }
            else
            {
                ModelState.AddModelError(nameof(model.DailyTime), "ساعت اجرا باید به فرمت HH:mm مانند 08:00 باشد.");
            }
        }
        else if (model.TriggerType == NotificationScheduleTriggerType.BeforeDelivery)
        {
            if (!model.MinutesBeforeDelivery.HasValue || model.MinutesBeforeDelivery.Value <= 0)
                ModelState.AddModelError(nameof(model.MinutesBeforeDelivery), "مدت زمان مانده به تحویل (به دقیقه) را وارد کنید.");
        }
    }
}
