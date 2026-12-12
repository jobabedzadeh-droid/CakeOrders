using CakeOrders.Domain.Entities;
using CakeOrders.Infrastructure.Data;
using CakeOrders.Infrastructure.Identity;
using CakeOrders.Web.Helpers;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace CakeOrders.Web.Services;

public sealed class NotificationDispatcherService(
    CakeOrdersDbContext db,
    UserManager<ApplicationUser> userManager,
    IMelliPayamakClient melliPayamak,
    ILogger<NotificationDispatcherService> logger) : INotificationDispatcherService
{
    public async Task<PrintSettings> GetOrCreatePrintSettingsAsync(CancellationToken cancellationToken = default)
    {
        var settings = await db.PrintSettings.FirstOrDefaultAsync(x => x.Id == 1, cancellationToken);
        if (settings is not null)
            return settings;

        settings = new PrintSettings { Id = 1 };
        db.PrintSettings.Add(settings);
        await db.SaveChangesAsync(cancellationToken);
        return settings;
    }

    public async Task<SmsSettings> GetOrCreateSmsSettingsAsync(CancellationToken cancellationToken = default)
    {
        var settings = await db.SmsSettings.FirstOrDefaultAsync(x => x.Id == 1, cancellationToken);
        if (settings is not null)
            return settings;

        settings = new SmsSettings { Id = 1 };
        db.SmsSettings.Add(settings);
        await db.SaveChangesAsync(cancellationToken);
        return settings;
    }

    public async Task NotifyOrderCreatedAsync(long orderId, CancellationToken cancellationToken = default)
    {
        try
        {
            var smsSettings = await GetOrCreateSmsSettingsAsync(cancellationToken);
            if (!smsSettings.SendOnOrderCreated)
                return;

            var order = await LoadOrderForNotificationAsync(orderId, cancellationToken);
            if (order is null)
                return;

            var printSettings = await GetOrCreatePrintSettingsAsync(cancellationToken);
            var text = RenderTemplate(smsSettings.OrderCreatedTemplate, order, printSettings, string.Empty);

            await TrySendCustomerSmsAsync(smsSettings, order, "ثبت سفارش", text, null, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Error dispatching OrderCreated notification for OrderId={OrderId}", orderId);
        }
    }

    public async Task NotifyDepositPaidAsync(long orderId, decimal depositJustPaid, CancellationToken cancellationToken = default)
    {
        try
        {
            var smsSettings = await GetOrCreateSmsSettingsAsync(cancellationToken);
            if (!smsSettings.SendOnDepositPaid)
                return;

            var order = await LoadOrderForNotificationAsync(orderId, cancellationToken);
            if (order is null)
                return;

            var printSettings = await GetOrCreatePrintSettingsAsync(cancellationToken);
            var text = RenderTemplate(smsSettings.DepositPaidTemplate, order, printSettings, string.Empty)
                .Replace("{PaidNowAmount}", depositJustPaid.ToString("N0"), StringComparison.OrdinalIgnoreCase);

            await TrySendCustomerSmsAsync(smsSettings, order, "پرداخت بیعانه", text, null, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Error dispatching DepositPaid notification for OrderId={OrderId}", orderId);
        }
    }

    public async Task NotifyOrderReadyForDeliveryAsync(long orderId, CancellationToken cancellationToken = default)
    {
        try
        {
            var order = await LoadOrderForNotificationAsync(orderId, cancellationToken);
            if (order is null)
                return;

            var printSettings = await GetOrCreatePrintSettingsAsync(cancellationToken);
            var smsSettings = await GetOrCreateSmsSettingsAsync(cancellationToken);

            if (smsSettings.SendOnReadyForDelivery)
            {
                var text = RenderTemplate(smsSettings.ReadyForDeliveryTemplate, order, printSettings, string.Empty);
                await TrySendCustomerSmsAsync(smsSettings, order, "آماده تحویل", text, null, cancellationToken);
            }

            // Also send in-app notification to OrderCreator and OrderManagers
            var userIds = new HashSet<string>(StringComparer.Ordinal);
            if (!string.IsNullOrWhiteSpace(order.CreatedByUserId))
                userIds.Add(order.CreatedByUserId);
            foreach (var mgr in await userManager.GetUsersInRoleAsync(AppRoles.OrderManager))
            {
                if (mgr.IsActive) userIds.Add(mgr.Id);
            }

            await CreateInAppNotificationsAsync(
                userIds,
                $"سفارش {order.OrderNumber} آماده تحویل است",
                $"تولید سفارش {order.OrderNumber} ({order.CustomerName ?? "مشتری"}) تکمیل شده و آماده تحویل است.",
                $"/Orders/Details/{order.Id}",
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Error dispatching ReadyForDelivery notification for OrderId={OrderId}", orderId);
        }
    }

    public async Task NotifyOrderDeliveredAsync(long orderId, CancellationToken cancellationToken = default)
    {
        try
        {
            var smsSettings = await GetOrCreateSmsSettingsAsync(cancellationToken);
            if (!smsSettings.SendOnDelivered)
                return;

            var order = await LoadOrderForNotificationAsync(orderId, cancellationToken);
            if (order is null)
                return;

            var printSettings = await GetOrCreatePrintSettingsAsync(cancellationToken);
            var text = RenderTemplate(smsSettings.DeliveredTemplate, order, printSettings, string.Empty);

            await TrySendCustomerSmsAsync(smsSettings, order, "تحویل سفارش", text, null, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Error dispatching Delivered notification for OrderId={OrderId}", orderId);
        }
    }

    public async Task NotifyOrderCancelledAsync(long orderId, string? reason, CancellationToken cancellationToken = default)
    {
        try
        {
            var order = await LoadOrderForNotificationAsync(orderId, cancellationToken);
            if (order is null)
                return;

            var printSettings = await GetOrCreatePrintSettingsAsync(cancellationToken);
            var smsSettings = await GetOrCreateSmsSettingsAsync(cancellationToken);

            if (smsSettings.SendOnCancelled)
            {
                var text = RenderTemplate(smsSettings.CancelledTemplate, order, printSettings, string.Empty);
                await TrySendCustomerSmsAsync(smsSettings, order, "لغو سفارش", text, null, cancellationToken);
            }

            var userIds = new HashSet<string>(StringComparer.Ordinal);
            if (!string.IsNullOrWhiteSpace(order.CreatedByUserId))
                userIds.Add(order.CreatedByUserId);
            foreach (var mgr in await userManager.GetUsersInRoleAsync(AppRoles.OrderManager))
            {
                if (mgr.IsActive) userIds.Add(mgr.Id);
            }
            foreach (var wMgrId in await GetAssignedWorkshopManagerIdsAsync(order, cancellationToken))
                userIds.Add(wMgrId);

            var cleanReason = string.IsNullOrWhiteSpace(reason) ? "—" : reason.Trim();
            await CreateInAppNotificationsAsync(
                userIds,
                $"لغو سفارش {order.OrderNumber}",
                $"سفارش {order.OrderNumber} ({order.CustomerName ?? "مشتری"}) لغو شد. علت: {cleanReason}",
                $"/Orders/Details/{order.Id}",
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Error dispatching OrderCancelled notification for OrderId={OrderId}", orderId);
        }
    }

    public async Task DispatchScheduleRuleAsync(
        NotificationScheduleRule rule,
        long orderId,
        CancellationToken cancellationToken = default)
    {
        var order = await LoadOrderForNotificationAsync(orderId, cancellationToken);
        if (order is null)
            return;

        var printSettings = await GetOrCreatePrintSettingsAsync(cancellationToken);
        var smsSettings = await GetOrCreateSmsSettingsAsync(cancellationToken);

        var activeTasks = order.ProductionTasks
            .Where(t => t.Status is not (ProductionTaskStatus.Rejected or ProductionTaskStatus.Cancelled))
            .ToList();
        var workshopNames = string.Join("، ",
            activeTasks.Select(t => t.Workshop?.Name).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct());

        var message = RenderTemplate(rule.MessageTemplate, order, printSettings, workshopNames);
        var smsTargets = new Dictionary<string, string>(StringComparer.Ordinal); // phone -> label
        var inAppUserIds = new HashSet<string>(StringComparer.Ordinal);

        if (rule.NotifyCustomer)
        {
            var rawCustomerPhone = !string.IsNullOrWhiteSpace(order.CustomerPhone)
                ? order.CustomerPhone
                : order.Customer?.Phone;
            if (CustomerPhoneNormalizer.TryNormalize(rawCustomerPhone, out var normCustomer))
                smsTargets.TryAdd(normCustomer, $"مشتری ({order.CustomerName ?? "مشتری"})");
        }

        if (rule.NotifyOrderCreator && !string.IsNullOrWhiteSpace(order.CreatedByUserId))
        {
            var creator = await db.Users.AsNoTracking()
                .Where(u => u.Id == order.CreatedByUserId && u.IsActive)
                .Select(u => new { u.Id, u.DisplayName, u.PhoneNumber })
                .SingleOrDefaultAsync(cancellationToken);

            if (creator is not null)
            {
                inAppUserIds.Add(creator.Id);
                if (CustomerPhoneNormalizer.TryNormalize(creator.PhoneNumber, out var normCreator))
                    smsTargets.TryAdd(normCreator, $"کارشناس سفارش ({creator.DisplayName})");
            }
        }

        if (rule.NotifyOrderManagers)
        {
            foreach (var mgr in await userManager.GetUsersInRoleAsync(AppRoles.OrderManager))
            {
                if (!mgr.IsActive) continue;
                inAppUserIds.Add(mgr.Id);
                if (CustomerPhoneNormalizer.TryNormalize(mgr.PhoneNumber, out var normMgr))
                    smsTargets.TryAdd(normMgr, $"مسئول سفارشات ({mgr.DisplayName})");
            }
        }

        if (rule.NotifyAdmins)
        {
            foreach (var admin in await userManager.GetUsersInRoleAsync(AppRoles.Admin))
            {
                if (!admin.IsActive) continue;
                inAppUserIds.Add(admin.Id);
                if (CustomerPhoneNormalizer.TryNormalize(admin.PhoneNumber, out var normAdmin))
                    smsTargets.TryAdd(normAdmin, $"مدیر سیستم ({admin.DisplayName})");
            }
        }

        if (rule.NotifyAssignedWorkshopManager)
        {
            var workshopIds = activeTasks.Select(t => t.WorkshopId).Distinct().ToList();
            if (workshopIds.Count > 0)
            {
                var workshopManagers = await db.Users.AsNoTracking()
                    .Where(u => u.IsActive &&
                                u.WorkshopId.HasValue &&
                                workshopIds.Contains(u.WorkshopId.Value) &&
                                u.WorkshopRole == WorkshopMemberRole.Manager)
                    .Select(u => new { u.Id, u.DisplayName, u.PhoneNumber })
                    .ToListAsync(cancellationToken);

                foreach (var wm in workshopManagers)
                {
                    inAppUserIds.Add(wm.Id);
                    if (CustomerPhoneNormalizer.TryNormalize(wm.PhoneNumber, out var normWm))
                        smsTargets.TryAdd(normWm, $"مسئول کارگاه ({wm.DisplayName})");
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(rule.CustomPhoneNumbers))
        {
            var tokens = rule.CustomPhoneNumbers.Split(
                new[] { ',', '،', ';', '\n', '\r', ' ' },
                StringSplitOptions.RemoveEmptyEntries);
            foreach (var token in tokens)
            {
                if (CustomerPhoneNormalizer.TryNormalize(token, out var normCustom))
                    smsTargets.TryAdd(normCustom, "شماره دلخواه");
            }
        }

        if (rule.SendInAppNotification && inAppUserIds.Count > 0)
        {
            await CreateInAppNotificationsAsync(
                inAppUserIds,
                $"{rule.Title} — سفارش {order.OrderNumber}",
                message,
                $"/Orders/Details/{order.Id}",
                cancellationToken);
        }

        if (rule.SendSms && smsTargets.Count > 0)
        {
            foreach (var (phone, label) in smsTargets)
            {
                await ExecuteSmsSendAndLogAsync(
                    smsSettings,
                    phone,
                    label,
                    $"زمان‌بندی: {rule.Title}",
                    message,
                    order.Id,
                    rule.Id,
                    cancellationToken);
            }
        }
    }

    public async Task<MelliPayamakSendResult> SendTestSmsAsync(
        string toPhone,
        string message,
        CancellationToken cancellationToken = default)
    {
        if (!CustomerPhoneNormalizer.TryNormalize(toPhone, out var normalized))
            return new MelliPayamakSendResult(false, null, "شماره موبایل مقصد معتبر نیست.");

        var smsSettings = await GetOrCreateSmsSettingsAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(smsSettings.Username) ||
            string.IsNullOrWhiteSpace(smsSettings.Password) ||
            string.IsNullOrWhiteSpace(smsSettings.FromNumber))
        {
            return new MelliPayamakSendResult(false, null, "نام کاربری، رمز عبور و شماره فرستنده ملی‌پیامک را وارد کنید.");
        }

        var result = await melliPayamak.SendAsync(
            smsSettings.Username,
            smsSettings.Password,
            smsSettings.FromNumber,
            normalized,
            message,
            cancellationToken);

        db.SmsLogs.Add(new SmsLog
        {
            EventType = "ارسال آزمایشی",
            RecipientPhone = normalized,
            RecipientLabel = "تست تنظیمات",
            MessageBody = Limit(message, 2000),
            Succeeded = result.Succeeded,
            ProviderResponse = Limit(result.RawResponse, 1000),
            CreatedAtUtc = DateTime.UtcNow
        });
        await db.SaveChangesAsync(cancellationToken);

        return result;
    }

    private async Task<Order?> LoadOrderForNotificationAsync(long orderId, CancellationToken cancellationToken) =>
        await db.Orders
            .AsNoTracking()
            .Include(x => x.Customer)
            .Include(x => x.ProductionBranch)
            .Include(x => x.ProductionTasks)
                .ThenInclude(t => t.Workshop)
            .FirstOrDefaultAsync(x => x.Id == orderId, cancellationToken);

    private async Task<List<string>> GetAssignedWorkshopManagerIdsAsync(Order order, CancellationToken cancellationToken)
    {
        var workshopIds = order.ProductionTasks
            .Where(t => t.Status is not (ProductionTaskStatus.Rejected or ProductionTaskStatus.Cancelled))
            .Select(t => t.WorkshopId)
            .Distinct()
            .ToList();

        if (workshopIds.Count == 0)
            return [];

        return await db.Users.AsNoTracking()
            .Where(u => u.IsActive &&
                        u.WorkshopId.HasValue &&
                        workshopIds.Contains(u.WorkshopId.Value) &&
                        u.WorkshopRole == WorkshopMemberRole.Manager)
            .Select(u => u.Id)
            .ToListAsync(cancellationToken);
    }

    private async Task TrySendCustomerSmsAsync(
        SmsSettings smsSettings,
        Order order,
        string eventType,
        string message,
        long? ruleId,
        CancellationToken cancellationToken)
    {
        var rawPhone = !string.IsNullOrWhiteSpace(order.CustomerPhone)
            ? order.CustomerPhone
            : order.Customer?.Phone;

        if (!CustomerPhoneNormalizer.TryNormalize(rawPhone, out var normalizedPhone))
            return;

        await ExecuteSmsSendAndLogAsync(
            smsSettings,
            normalizedPhone,
            $"مشتری ({order.CustomerName ?? "مشتری"})",
            eventType,
            message,
            order.Id,
            ruleId,
            cancellationToken);
    }

    private async Task ExecuteSmsSendAndLogAsync(
        SmsSettings smsSettings,
        string normalizedPhone,
        string? recipientLabel,
        string eventType,
        string message,
        long? orderId,
        long? ruleId,
        CancellationToken cancellationToken)
    {
        MelliPayamakSendResult result;
        if (!smsSettings.IsEnabled)
        {
            result = new MelliPayamakSendResult(false, null, "ارسال پیامک در تنظیمات ملی‌پیامک غیرفعال است.");
        }
        else if (string.IsNullOrWhiteSpace(smsSettings.Username) ||
                 string.IsNullOrWhiteSpace(smsSettings.Password) ||
                 string.IsNullOrWhiteSpace(smsSettings.FromNumber))
        {
            result = new MelliPayamakSendResult(false, null, "اطلاعات احراز هویت یا شماره خط ملی‌پیامک تکمیل نشده است.");
        }
        else
        {
            result = await melliPayamak.SendAsync(
                smsSettings.Username,
                smsSettings.Password,
                smsSettings.FromNumber,
                normalizedPhone,
                message,
                cancellationToken);
        }

        db.SmsLogs.Add(new SmsLog
        {
            OrderId = orderId,
            ScheduleRuleId = ruleId,
            EventType = Limit(eventType, 100),
            RecipientPhone = Limit(normalizedPhone, 30),
            RecipientLabel = recipientLabel is null ? null : Limit(recipientLabel, 150),
            MessageBody = Limit(message, 2000),
            Succeeded = result.Succeeded,
            ProviderResponse = Limit(result.RawResponse, 1000),
            CreatedAtUtc = DateTime.UtcNow
        });

        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task CreateInAppNotificationsAsync(
        IEnumerable<string> userIds,
        string title,
        string message,
        string? link,
        CancellationToken cancellationToken)
    {
        var ids = userIds.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
        if (ids.Count == 0)
            return;

        var now = DateTime.UtcNow;
        var rows = ids.Select(uid => new UserNotification
        {
            RecipientUserId = uid,
            Title = Limit(title, 200),
            Message = Limit(message, 2000),
            Link = link is null ? null : Limit(link, 500),
            CreatedAtUtc = now
        });

        await db.UserNotifications.AddRangeAsync(rows, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }

    private static string RenderTemplate(
        string template,
        Order order,
        PrintSettings printSettings,
        string workshopNames)
    {
        var localDelivery = order.DeliveryAt.Kind == DateTimeKind.Utc
            ? order.DeliveryAt.ToLocalTime()
            : order.DeliveryAt;

        var branchTitle = order.ProductionBranch is not null
            ? $"{printSettings.StoreTitle} (شعبه {order.ProductionBranch.Name})"
            : printSettings.StoreTitle;

        return template
            .Replace("{OrderNumber}", order.OrderNumber, StringComparison.OrdinalIgnoreCase)
            .Replace("{CustomerName}", string.IsNullOrWhiteSpace(order.CustomerName) ? "مشتری گرامی" : order.CustomerName.Trim(), StringComparison.OrdinalIgnoreCase)
            .Replace("{CustomerPhone}", order.CustomerPhone ?? string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("{OrderKind}", order.Kind == OrderKind.BirthdayCake ? "کیک تولد" : "شیرینی", StringComparison.OrdinalIgnoreCase)
            .Replace("{DeliveryDate}", PersianDateTime.FormatDate(localDelivery), StringComparison.OrdinalIgnoreCase)
            .Replace("{DeliveryTime}", PersianDateTime.ToPersianDigits(localDelivery.ToString("HH:mm")), StringComparison.OrdinalIgnoreCase)
            .Replace("{TotalAmount}", order.FinalAmount.ToString("N0"), StringComparison.OrdinalIgnoreCase)
            .Replace("{DepositAmount}", order.DepositAmount.ToString("N0"), StringComparison.OrdinalIgnoreCase)
            .Replace("{PaidAmount}", order.PaidAmount.ToString("N0"), StringComparison.OrdinalIgnoreCase)
            .Replace("{RemainingAmount}", order.RemainingAmount.ToString("N0"), StringComparison.OrdinalIgnoreCase)
            .Replace("{BranchName}", order.ProductionBranch?.Name ?? string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("{StoreTitle}", branchTitle, StringComparison.OrdinalIgnoreCase)
            .Replace("{WorkshopNames}", string.IsNullOrWhiteSpace(workshopNames) ? "نامشخص" : workshopNames, StringComparison.OrdinalIgnoreCase)
            .Replace("{CancellationReason}", order.CancellationReason ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    private static string Limit(string? value, int maxLen) =>
        string.IsNullOrEmpty(value)
            ? string.Empty
            : value.Length <= maxLen ? value : value[..maxLen];
}
