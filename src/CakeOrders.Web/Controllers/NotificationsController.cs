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
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> UnreadCount(long? afterId, CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId))
            return Challenge();

        var unread = db.UserNotifications.AsNoTracking()
            .Where(x => x.RecipientUserId == userId && x.ReadAtUtc == null);
        var count = await unread.CountAsync(cancellationToken);
        var page = afterId.HasValue
            ? unread.Where(x => x.Id > afterId.Value).OrderBy(x => x.Id).Take(5)
            : unread.OrderByDescending(x => x.Id).Take(3);
        var items = await page.Select(x => new { x.Id, x.Title, x.Message }).ToListAsync(cancellationToken);
        var notifications = items.OrderBy(x => x.Id).Select(x => new
        {
            id = x.Id.ToString(CultureInfo.InvariantCulture),
            x.Title,
            x.Message,
            url = Url.Action(nameof(Index))
        });
        return Json(new { count, notifications });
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
            SmsPatternId = model.SmsPatternId,
            SmsPatternVariables = model.SmsPatternVariables?.Trim(),
            SendInAppNotification = model.SendInAppNotification,
            MessageTemplate = model.MessageTemplate?.Trim() ?? string.Empty,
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
            SmsPatternId = rule.SmsPatternId,
            SmsPatternVariables = rule.SmsPatternVariables,
            SendInAppNotification = rule.SendInAppNotification,
            MessageTemplate = rule.TriggerType == NotificationScheduleTriggerType.StartOfDay
                ? DailyOrderReminder.EffectiveTemplate(rule.MessageTemplate)
                : rule.MessageTemplate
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
        rule.SmsPatternId = model.SmsPatternId;
        rule.SmsPatternVariables = model.SmsPatternVariables?.Trim();
        rule.SendInAppNotification = model.SendInAppNotification;
        rule.MessageTemplate = model.MessageTemplate?.Trim() ?? string.Empty;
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
            OrderCreatedPatternId = settings.OrderCreatedPatternId,
            OrderCreatedPatternVariables = settings.OrderCreatedPatternVariables,
            SendOnDepositPaid = settings.SendOnDepositPaid,
            DepositPaidTemplate = settings.DepositPaidTemplate,
            DepositPaidPatternId = settings.DepositPaidPatternId,
            DepositPaidPatternVariables = settings.DepositPaidPatternVariables,
            SendOnReadyForDelivery = settings.SendOnReadyForDelivery,
            ReadyForDeliveryTemplate = settings.ReadyForDeliveryTemplate,
            ReadyForDeliveryPatternId = settings.ReadyForDeliveryPatternId,
            ReadyForDeliveryPatternVariables = settings.ReadyForDeliveryPatternVariables,
            SendOnDelivered = settings.SendOnDelivered,
            DeliveredTemplate = settings.DeliveredTemplate,
            DeliveredPatternId = settings.DeliveredPatternId,
            DeliveredPatternVariables = settings.DeliveredPatternVariables,
            SendOnCancelled = settings.SendOnCancelled,
            CancelledTemplate = settings.CancelledTemplate,
            CancelledPatternId = settings.CancelledPatternId,
            CancelledPatternVariables = settings.CancelledPatternVariables,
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

        ValidatePattern(model.OrderCreatedPatternId, model.OrderCreatedPatternVariables, nameof(model.OrderCreatedPatternVariables));
        RequireMessage(model.SendOnOrderCreated && model.OrderCreatedPatternId is null,
            model.OrderCreatedTemplate, nameof(model.OrderCreatedTemplate));
        ValidatePattern(model.DepositPaidPatternId, model.DepositPaidPatternVariables, nameof(model.DepositPaidPatternVariables), allowPaidNow: true);
        RequireMessage(model.SendOnDepositPaid && model.DepositPaidPatternId is null,
            model.DepositPaidTemplate, nameof(model.DepositPaidTemplate));
        ValidatePattern(model.ReadyForDeliveryPatternId, model.ReadyForDeliveryPatternVariables, nameof(model.ReadyForDeliveryPatternVariables));
        RequireMessage(model.SendOnReadyForDelivery && model.ReadyForDeliveryPatternId is null,
            model.ReadyForDeliveryTemplate, nameof(model.ReadyForDeliveryTemplate));
        ValidatePattern(model.DeliveredPatternId, model.DeliveredPatternVariables, nameof(model.DeliveredPatternVariables));
        RequireMessage(model.SendOnDelivered && model.DeliveredPatternId is null,
            model.DeliveredTemplate, nameof(model.DeliveredTemplate));
        ValidatePattern(model.CancelledPatternId, model.CancelledPatternVariables, nameof(model.CancelledPatternVariables));
        RequireMessage(model.SendOnCancelled && model.CancelledPatternId is null,
            model.CancelledTemplate, nameof(model.CancelledTemplate));

        if (!ModelState.IsValid)
            return View(model);

        settings.IsEnabled = model.IsEnabled;
        settings.Username = model.Username?.Trim() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(model.Password))
            settings.Password = model.Password;
        settings.FromNumber = model.FromNumber?.Trim() ?? string.Empty;

        settings.SendOnOrderCreated = model.SendOnOrderCreated;
        settings.OrderCreatedTemplate = model.OrderCreatedTemplate?.Trim() ?? string.Empty;
        settings.OrderCreatedPatternId = model.OrderCreatedPatternId;
        settings.OrderCreatedPatternVariables = model.OrderCreatedPatternVariables?.Trim();
        settings.SendOnDepositPaid = model.SendOnDepositPaid;
        settings.DepositPaidTemplate = model.DepositPaidTemplate?.Trim() ?? string.Empty;
        settings.DepositPaidPatternId = model.DepositPaidPatternId;
        settings.DepositPaidPatternVariables = model.DepositPaidPatternVariables?.Trim();
        settings.SendOnReadyForDelivery = model.SendOnReadyForDelivery;
        settings.ReadyForDeliveryTemplate = model.ReadyForDeliveryTemplate?.Trim() ?? string.Empty;
        settings.ReadyForDeliveryPatternId = model.ReadyForDeliveryPatternId;
        settings.ReadyForDeliveryPatternVariables = model.ReadyForDeliveryPatternVariables?.Trim();
        settings.SendOnDelivered = model.SendOnDelivered;
        settings.DeliveredTemplate = model.DeliveredTemplate?.Trim() ?? string.Empty;
        settings.DeliveredPatternId = model.DeliveredPatternId;
        settings.DeliveredPatternVariables = model.DeliveredPatternVariables?.Trim();
        settings.SendOnCancelled = model.SendOnCancelled;
        settings.CancelledTemplate = model.CancelledTemplate?.Trim() ?? string.Empty;
        settings.CancelledPatternId = model.CancelledPatternId;
        settings.CancelledPatternVariables = model.CancelledPatternVariables?.Trim();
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
        int? testPatternId,
        string? testPatternValues,
        CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid || testPatternId is <= 0 || testPatternValues?.Length > 2000)
        {
            TempData["Error"] = "شماره مقصد، شناسه پترن و مقادیر آزمایشی را بررسی کنید.";
            return RedirectToAction(nameof(SmsSettings));
        }

        if (testPatternId is null && !string.IsNullOrWhiteSpace(testPatternValues))
        {
            TempData["Error"] = "برای ارسال مقادیر آزمایشی، شناسه پترن را وارد کنید.";
            return RedirectToAction(nameof(SmsSettings));
        }

        var values = string.IsNullOrEmpty(testPatternValues)
            ? []
            : testPatternValues.TrimEnd('\r', '\n').Split('\n', StringSplitOptions.TrimEntries);
        var pattern = testPatternId is int bodyId ? new MelliPayamakPattern(bodyId, values) : null;

        var message = string.IsNullOrWhiteSpace(testMessage)
            ? "پیامک آزمایشی سامانه مدیریت سفارش CakeOrders از طریق ملی‌پیامک"
            : testMessage.Trim();

        var result = await notificationDispatcher.SendTestSmsAsync(testPhone, message, pattern, cancellationToken);
        if (result.Succeeded)
            TempData["Success"] = $"پیامک آزمایشی با موفقیت ارسال شد. پاسخ وب‌سرویس: {result.RawResponse}";
        else
            TempData["Error"] = $"ارسال پیامک آزمایشی ناموفق بود: {result.ErrorHint ?? result.RawResponse}";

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

    private void RequireMessage(bool required, string? message, string field)
    {
        if (required && string.IsNullOrWhiteSpace(message))
            ModelState.AddModelError(field, "متن پیام برای ارسال عادی یا اعلان داخل سامانه لازم است.");
    }

    private void ValidatePattern(int? bodyId, string? variables, string field, bool allowPaidNow = false)
    {
        if (bodyId is null && !string.IsNullOrWhiteSpace(variables))
        {
            ModelState.AddModelError(field, "برای استفاده از متغیرهای پترن، شناسه پترن را وارد کنید.");
        }
        else if (OrderNotificationTemplate.SplitPatternVariables(variables)
            .Any(name => !OrderNotificationTemplate.IsPatternVariable(name, allowPaidNow)))
        {
            ModelState.AddModelError(field, "نام متغیرها را بدون آکولاد و به ترتیب شماره پترن، با ویرگول جدا کنید.");
        }
    }

    private void ValidateScheduleForm(NotificationScheduleFormViewModel model, out int dailyMinutes)
    {
        dailyMinutes = 480;

        if (model.TriggerType == NotificationScheduleTriggerType.StartOfDay)
        {
            if (model.SendSms && model.SmsPatternId.HasValue)
            {
                var variables = OrderNotificationTemplate.SplitPatternVariables(model.SmsPatternVariables);
                if (!DailyOrderReminder.IsDigestPattern(variables))
                {
                    ModelState.AddModelError(nameof(model.SmsPatternVariables),
                        "پترن ابتدای روز باید OrderRows داشته باشد. متغیرهای دیگر می‌توانند DeliveryDay و DeliveryDate باشند.");
                }
            }
            else if (model.SendSms && !string.IsNullOrWhiteSpace(model.SmsPatternVariables))
            {
                ModelState.AddModelError(nameof(model.SmsPatternVariables), "شناسه پترن ابتدای روز را وارد کنید.");
            }
        }
        else
        {
            ValidatePattern(model.SmsPatternId, model.SmsPatternVariables, nameof(model.SmsPatternVariables));
            RequireMessage(model.SendInAppNotification || (model.SendSms && model.SmsPatternId is null),
                model.MessageTemplate, nameof(model.MessageTemplate));
        }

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
