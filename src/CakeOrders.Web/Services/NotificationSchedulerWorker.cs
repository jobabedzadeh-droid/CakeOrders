using CakeOrders.Domain.Entities;
using CakeOrders.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace CakeOrders.Web.Services;

public sealed class NotificationSchedulerWorker(
    IServiceScopeFactory scopeFactory,
    ILogger<NotificationSchedulerWorker> logger) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(60);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessDueSchedulesAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Unexpected error while evaluating notification schedule rules.");
            }

            await Task.Delay(PollInterval, stoppingToken);
        }
    }

    private async Task ProcessDueSchedulesAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CakeOrdersDbContext>();
        var dispatcher = scope.ServiceProvider.GetRequiredService<INotificationDispatcherService>();

        var rules = await db.NotificationScheduleRules
            .AsNoTracking()
            .Where(x => x.IsEnabled)
            .ToListAsync(ct);

        if (rules.Count == 0)
            return;

        var nowLocal = DateTime.Now;
        var windowStartUtc = DateTime.SpecifyKind(nowLocal.Date.AddDays(-1), DateTimeKind.Local).ToUniversalTime();
        var windowEndUtc = DateTime.SpecifyKind(nowLocal.Date.AddDays(30), DateTimeKind.Local).ToUniversalTime();

        var candidateOrders = await db.Orders
            .AsNoTracking()
            .Where(x => x.Status != OrderStatus.Cancelled &&
                        x.Status != OrderStatus.Rejected &&
                        x.Status != OrderStatus.Delivered &&
                        x.DeliveryAt >= windowStartUtc &&
                        x.DeliveryAt <= windowEndUtc)
            .Select(x => new
            {
                x.Id,
                x.Kind,
                x.DeliveryAt
            })
            .ToListAsync(ct);

        if (candidateOrders.Count == 0)
            return;

        foreach (var rule in rules)
        {
            var dueItems = new List<(long OrderId, string OccurrenceKey)>();

            foreach (var order in candidateOrders)
            {
                if (rule.OrderKindFilter.HasValue && order.Kind != rule.OrderKindFilter.Value)
                    continue;

                var localDelivery = order.DeliveryAt.Kind == DateTimeKind.Utc
                    ? order.DeliveryAt.ToLocalTime()
                    : order.DeliveryAt;

                if (rule.TriggerType == NotificationScheduleTriggerType.StartOfDay)
                {
                    var dailyMinutes = Math.Clamp(rule.DailyTimeMinutes ?? 480, 0, 1439);
                    if (localDelivery.Date == nowLocal.Date &&
                        nowLocal.TimeOfDay >= TimeSpan.FromMinutes(dailyMinutes))
                    {
                        dueItems.Add((order.Id, $"DAY:{nowLocal:yyyy-MM-dd}"));
                    }
                }
                else if (rule.TriggerType == NotificationScheduleTriggerType.BeforeDelivery)
                {
                    var leadMinutes = Math.Clamp(rule.MinutesBeforeDelivery ?? 60, 1, 10080);
                    var triggerAt = localDelivery.AddMinutes(-leadMinutes);
                    if (nowLocal >= triggerAt && localDelivery > nowLocal)
                    {
                        dueItems.Add((order.Id, $"BEFORE:{leadMinutes}"));
                    }
                }
            }

            if (dueItems.Count == 0)
                continue;

            var orderIds = dueItems.Select(x => x.OrderId).Distinct().ToList();
            var existingKeys = (await db.NotificationScheduleDispatches
                    .AsNoTracking()
                    .Where(x => x.ScheduleRuleId == rule.Id && orderIds.Contains(x.OrderId))
                    .Select(x => new { x.OrderId, x.OccurrenceKey })
                    .ToListAsync(ct))
                .Select(x => $"{x.OrderId}:{x.OccurrenceKey}")
                .ToHashSet(StringComparer.Ordinal);

            foreach (var (orderId, occurrenceKey) in dueItems)
            {
                if (existingKeys.Contains($"{orderId}:{occurrenceKey}"))
                    continue;

                db.NotificationScheduleDispatches.Add(new NotificationScheduleDispatch
                {
                    ScheduleRuleId = rule.Id,
                    OrderId = orderId,
                    OccurrenceKey = occurrenceKey,
                    DispatchedAtUtc = DateTime.UtcNow
                });

                try
                {
                    await db.SaveChangesAsync(ct);
                    await dispatcher.DispatchScheduleRuleAsync(rule, orderId, ct);
                }
                catch (DbUpdateException)
                {
                    // Already recorded concurrently; skip duplicate dispatch.
                    db.ChangeTracker.Clear();
                }
            }
        }
    }
}
