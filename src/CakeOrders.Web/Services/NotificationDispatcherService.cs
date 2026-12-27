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

            await TrySendCustomerSmsAsync(smsSettings, order, "ثبت سفارش", text,
                BuildPattern(smsSettings.OrderCreatedPatternId, smsSettings.OrderCreatedPatternVariables,
                    order, printSettings, string.Empty),
                cancellationToken);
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
            var text = RenderTemplate(smsSettings.DepositPaidTemplate, order, printSettings, string.Empty, depositJustPaid);

            await TrySendCustomerSmsAsync(smsSettings, order, "پرداخت بیعانه", text,
                BuildPattern(smsSettings.DepositPaidPatternId, smsSettings.DepositPaidPatternVariables,
                    order, printSettings, string.Empty, depositJustPaid),
                cancellationToken);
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
                await TrySendCustomerSmsAsync(smsSettings, order, "آماده تحویل", text,
                    BuildPattern(smsSettings.ReadyForDeliveryPatternId, smsSettings.ReadyForDeliveryPatternVariables,
                        order, printSettings, string.Empty),
                    cancellationToken);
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

            await TrySendCustomerSmsAsync(smsSettings, order, "تحویل سفارش", text,
                BuildPattern(smsSettings.DeliveredPatternId, smsSettings.DeliveredPatternVariables,
                    order, printSettings, string.Empty),
                cancellationToken);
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
                await TrySendCustomerSmsAsync(smsSettings, order, "لغو سفارش", text,
                    BuildPattern(smsSettings.CancelledPatternId, smsSettings.CancelledPatternVariables,
                        order, printSettings, string.Empty),
                    cancellationToken);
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
        var recipients = (await GetScheduleRecipientsAsync(rule, [order], cancellationToken))[order.Id];
        var message = RenderTemplate(rule.MessageTemplate, order, printSettings, GetWorkshopNames(order));

        if (rule.SendInAppNotification)
        {
            await CreateInAppNotificationsAsync(recipients.UserIds, $"{rule.Title} — سفارش {order.OrderNumber}",
                message, $"/Orders/Details/{order.Id}", cancellationToken);
        }

        if (rule.SendSms && recipients.Phones.Count > 0)
        {
            var smsSettings = await GetOrCreateSmsSettingsAsync(cancellationToken);
            await SendOrderReminderSmsAsync(rule, order, smsSettings, printSettings, message,
                recipients.Phones, cancellationToken);
        }
    }

    public async Task DispatchDailyScheduleRuleAsync(
        NotificationScheduleRule rule, DateTime localDay, IReadOnlyCollection<long> orderIds,
        CancellationToken cancellationToken = default)
    {
        var dayStartUtc = localDay.ToUniversalTime();
        var dayEndUtc = localDay.AddDays(1).ToUniversalTime();
        var orders = await db.Orders.AsNoTracking()
            .Where(order => orderIds.Contains(order.Id) &&
                order.Status != OrderStatus.Cancelled && order.Status != OrderStatus.Rejected &&
                order.Status != OrderStatus.Delivered &&
                order.DeliveryAt >= dayStartUtc && order.DeliveryAt < dayEndUtc &&
                (!rule.OrderKindFilter.HasValue || order.Kind == rule.OrderKindFilter.Value))
            .Include(order => order.Customer)
            .Include(order => order.ProductionBranch)
            .Include(order => order.Items)
            .Include(order => order.ProductionTasks).ThenInclude(task => task.Workshop)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);
        if (orders.Count == 0)
            return;

        var recipientsByOrder = await GetScheduleRecipientsAsync(rule, orders, cancellationToken);
        var ordersByUser = new Dictionary<string, List<Order>>(StringComparer.Ordinal);
        var ordersByPhone = new Dictionary<string, (string Label, List<Order> Orders)>(StringComparer.Ordinal);

        foreach (var order in orders)
        {
            var recipients = recipientsByOrder[order.Id];
            foreach (var userId in recipients.UserIds)
            {
                if (!ordersByUser.TryGetValue(userId, out var userOrders))
                    ordersByUser[userId] = userOrders = [];
                userOrders.Add(order);
            }

            foreach (var (phone, label) in recipients.Phones)
            {
                if (!ordersByPhone.TryGetValue(phone, out var target))
                    ordersByPhone[phone] = target = (label, []);
                target.Orders.Add(order);
            }
        }

        if (rule.SendInAppNotification)
        {
            foreach (var (userId, userOrders) in ordersByUser)
            {
                foreach (var (message, _) in DailyOrderReminder.CreateMessages(localDay, userOrders, rule.MessageTemplate))
                {
                    await CreateInAppNotificationsAsync([userId], rule.Title, message, null, cancellationToken);
                }
            }
        }

        if (!rule.SendSms || ordersByPhone.Count == 0)
            return;

        var smsSettings = await GetOrCreateSmsSettingsAsync(cancellationToken);
        var variables = OrderNotificationTemplate.SplitPatternVariables(rule.SmsPatternVariables);
        if (rule.SmsPatternId.HasValue && !DailyOrderReminder.IsDigestPattern(variables))
        {
            // Existing approved per-order patterns need their original variables until reconfigured.
            var printSettings = await GetOrCreatePrintSettingsAsync(cancellationToken);
            foreach (var order in orders)
            {
                var message = RenderTemplate(rule.MessageTemplate, order, printSettings, GetWorkshopNames(order));
                await SendOrderReminderSmsAsync(rule, order, smsSettings, printSettings, message,
                    recipientsByOrder[order.Id].Phones, cancellationToken);
            }
            return;
        }

        foreach (var (phone, target) in ordersByPhone)
        {
            var messages = DailyOrderReminder.CreateMessages(localDay, target.Orders, rule.MessageTemplate,
                rule.SmsPatternId, variables);
            foreach (var (message, pattern) in messages)
            {
                await ExecuteSmsSendAndLogAsync(smsSettings, phone, target.Label, $"زمان‌بندی: {rule.Title}",
                    message, null, rule.Id, cancellationToken, pattern);
            }
        }
    }

    private sealed record ScheduleUser(string Id, string? DisplayName, string? PhoneNumber, long? WorkshopId);
    private sealed record ScheduleRecipients(Dictionary<string, string> Phones, HashSet<string> UserIds);

    private async Task<Dictionary<long, ScheduleRecipients>> GetScheduleRecipientsAsync(
        NotificationScheduleRule rule, IReadOnlyCollection<Order> orders, CancellationToken cancellationToken)
    {
        var creators = new Dictionary<string, ScheduleUser>(StringComparer.Ordinal);
        if (rule.NotifyOrderCreator)
        {
            var creatorIds = orders.Select(order => order.CreatedByUserId)
                .Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().ToArray();
            creators = await db.Users.AsNoTracking()
                .Where(user => user.IsActive && creatorIds.Contains(user.Id))
                .Select(user => new ScheduleUser(user.Id, user.DisplayName, user.PhoneNumber, user.WorkshopId))
                .ToDictionaryAsync(user => user.Id, StringComparer.Ordinal, cancellationToken);
        }

        var workshopManagers = new List<ScheduleUser>();
        if (rule.NotifyAssignedWorkshopManager)
        {
            var workshopIds = orders.SelectMany(GetActiveProductionTasks)
                .Select(task => task.WorkshopId).Distinct().ToArray();
            workshopManagers = await db.Users.AsNoTracking()
                .Where(user => user.IsActive && user.WorkshopRole == WorkshopMemberRole.Manager &&
                    user.WorkshopId.HasValue && workshopIds.Contains(user.WorkshopId.Value))
                .Select(user => new ScheduleUser(user.Id, user.DisplayName, user.PhoneNumber, user.WorkshopId))
                .ToListAsync(cancellationToken);
        }

        var orderManagers = rule.NotifyOrderManagers
            ? await userManager.GetUsersInRoleAsync(AppRoles.OrderManager)
            : [];
        var admins = rule.NotifyAdmins ? await userManager.GetUsersInRoleAsync(AppRoles.Admin) : [];
        var customPhones = (rule.CustomPhoneNumbers ?? string.Empty)
            .Split([',', '،', ';', '\n', '\r', ' '], StringSplitOptions.RemoveEmptyEntries);

        var results = new Dictionary<long, ScheduleRecipients>();
        foreach (var order in orders)
        {
            var phones = new Dictionary<string, string>(StringComparer.Ordinal);
            var userIds = new HashSet<string>(StringComparer.Ordinal);

            if (rule.NotifyCustomer)
            {
                var number = string.IsNullOrWhiteSpace(order.CustomerPhone) ? order.Customer?.Phone : order.CustomerPhone;
                AddPhone(number, $"مشتری ({order.CustomerName ?? "مشتری"})");
            }

            if (order.CreatedByUserId is { } creatorId && creators.TryGetValue(creatorId, out var creator))
                AddUser(creator.Id, creator.PhoneNumber, $"کارشناس سفارش ({creator.DisplayName})");

            foreach (var manager in orderManagers.Where(user => user.IsActive))
                AddUser(manager.Id, manager.PhoneNumber, $"مسئول سفارشات ({manager.DisplayName})");

            foreach (var admin in admins.Where(user => user.IsActive))
                AddUser(admin.Id, admin.PhoneNumber, $"مدیر سیستم ({admin.DisplayName})");

            var assignedWorkshopIds = GetActiveProductionTasks(order).Select(task => task.WorkshopId).ToHashSet();
            foreach (var manager in workshopManagers.Where(user =>
                user.WorkshopId is long workshopId && assignedWorkshopIds.Contains(workshopId)))
            {
                AddUser(manager.Id, manager.PhoneNumber, $"مسئول کارگاه ({manager.DisplayName})");
            }

            foreach (var phone in customPhones)
                AddPhone(phone, "شماره دلخواه");

            results.Add(order.Id, new ScheduleRecipients(phones, userIds));

            void AddPhone(string? phone, string label)
            {
                if (CustomerPhoneNormalizer.TryNormalize(phone, out var normalized))
                    phones.TryAdd(normalized, label);
            }

            void AddUser(string userId, string? phone, string label)
            {
                userIds.Add(userId);
                AddPhone(phone, label);
            }
        }

        return results;
    }

    private static IEnumerable<ProductionTask> GetActiveProductionTasks(Order order) =>
        order.ProductionTasks.Where(task =>
            task.Status is not (ProductionTaskStatus.Rejected or ProductionTaskStatus.Cancelled));

    private static string GetWorkshopNames(Order order) =>
        string.Join("، ", GetActiveProductionTasks(order).Select(task => task.Workshop?.Name)
            .Where(name => !string.IsNullOrWhiteSpace(name)).Distinct());

    private async Task SendOrderReminderSmsAsync(
        NotificationScheduleRule rule, Order order, SmsSettings smsSettings, PrintSettings printSettings,
        string message, Dictionary<string, string> phones, CancellationToken cancellationToken)
    {
        var pattern = BuildPattern(rule.SmsPatternId, rule.SmsPatternVariables, order, printSettings, GetWorkshopNames(order));
        foreach (var (phone, label) in phones)
        {
            await ExecuteSmsSendAndLogAsync(smsSettings, phone, label, $"زمان‌بندی: {rule.Title}",
                message, order.Id, rule.Id, cancellationToken, pattern);
        }
    }

    public async Task<MelliPayamakSendResult> SendTestSmsAsync(
        string toPhone,
        string message,
        MelliPayamakPattern? pattern = null,
        CancellationToken cancellationToken = default)
    {
        if (!CustomerPhoneNormalizer.TryNormalize(toPhone, out var normalized))
            return new MelliPayamakSendResult(false, null, "شماره موبایل مقصد معتبر نیست.");

        var smsSettings = await GetOrCreateSmsSettingsAsync(cancellationToken);
        return await ExecuteSmsSendAndLogAsync(smsSettings, normalized, "تست تنظیمات", "ارسال آزمایشی",
            message, null, null, cancellationToken, pattern, isTest: true);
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
        MelliPayamakPattern? pattern,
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
            null,
            cancellationToken,
            pattern);
    }

    private async Task<MelliPayamakSendResult> ExecuteSmsSendAndLogAsync(
        SmsSettings smsSettings,
        string normalizedPhone,
        string? recipientLabel,
        string eventType,
        string message,
        long? orderId,
        long? ruleId,
        CancellationToken cancellationToken,
        MelliPayamakPattern? pattern = null,
        bool isTest = false)
    {
        MelliPayamakSendResult result;
        if (!isTest && !smsSettings.IsEnabled)
        {
            result = new MelliPayamakSendResult(false, null, "ارسال پیامک در تنظیمات ملی‌پیامک غیرفعال است.");
        }
        else if (string.IsNullOrWhiteSpace(smsSettings.Username) ||
                 string.IsNullOrWhiteSpace(smsSettings.Password) ||
                 (pattern is null && string.IsNullOrWhiteSpace(smsSettings.FromNumber)))
        {
            result = new MelliPayamakSendResult(false, null, "اطلاعات احراز هویت یا شماره خط ملی‌پیامک تکمیل نشده است.");
        }
        else if (pattern is not null)
        {
            result = await melliPayamak.SendPatternAsync(
                smsSettings.Username, smsSettings.Password, normalizedPhone, pattern, cancellationToken);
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
            MessageBody = Limit(pattern is null
                ? message
                : $"پترن {pattern.BodyId} — {string.Join(" | ", pattern.Values)}", 2000),
            Succeeded = result.Succeeded,
            ProviderResponse = Limit(result.RawResponse, 1000),
            CreatedAtUtc = DateTime.UtcNow
        });

        await db.SaveChangesAsync(cancellationToken);
        return result;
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

    private static MelliPayamakPattern? BuildPattern(
        int? bodyId, string? variables, Order order, PrintSettings printSettings, string workshopNames,
        decimal? paidNowAmount = null) =>
        bodyId is int id
            ? new MelliPayamakPattern(id, OrderNotificationTemplate.SplitPatternVariables(variables)
                .Select(name => RenderTemplate($"{{{name}}}", order, printSettings, workshopNames, paidNowAmount))
                .ToArray())
            : null;

    private static string RenderTemplate(
        string template, Order order, PrintSettings printSettings, string workshopNames,
        decimal? paidNowAmount = null) =>
        OrderNotificationTemplate.Render(template, order, printSettings, workshopNames, paidNowAmount);

    private static string Limit(string? value, int maxLen) =>
        string.IsNullOrEmpty(value)
            ? string.Empty
            : value.Length <= maxLen ? value : value[..maxLen];
}
