using CakeOrders.Infrastructure.Rahkaran;
using Microsoft.Extensions.Options;
using CakeOrders.Domain.Entities;
using CakeOrders.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace CakeOrders.Web.Services;

public sealed class OrderProductionRoutingService(CakeOrdersDbContext db, IOptions<RahkaranOptions>? options = null)
    : IOrderProductionRoutingService
{
    public Task<bool> TryRouteBirthdayCakeAsync(
        Order order,
        string? actorUserId,
        DateTime now,
        CancellationToken cancellationToken) =>
        TryRouteOrderAsync(order, actorUserId, now, cancellationToken);

    public async Task<bool> TryRouteOrderAsync(
        Order order,
        string? actorUserId,
        DateTime now,
        CancellationToken cancellationToken)
    {
        if (order.Status is OrderStatus.Cancelled or OrderStatus.Rejected)
            return false;

        var routeCashierOrder = order.PayAtRahkaranCashier &&
            await db.PrintSettings.AsNoTracking().Where(x => x.Id == 1)
                .Select(x => x.AllowRahkaranCashierOrders && x.RouteRahkaranCashierOrdersToWorkshop)
                .SingleOrDefaultAsync(cancellationToken);
        if (order.PayAtRahkaranCashier && !routeCashierOrder)
            return false;

        var hasRequiredDeposit = order.RequestedDepositAmount > 0 &&
            order.DepositAmount >= order.RequestedDepositAmount;

        var hasZeroDepositReferral = order.RequestedDepositAmount == 0 &&
            !string.IsNullOrWhiteSpace(order.ReferrerCode) &&
            await db.Referrers.AnyAsync(x => x.IsActive && x.Code == order.ReferrerCode.Trim(), cancellationToken);

        if (!routeCashierOrder && !hasRequiredDeposit && !hasZeroDepositReferral)
            return false;

        if (!routeCashierOrder && order.Status == OrderStatus.PendingReview)
        {
            ChangeOrderStatus(
                order,
                OrderStatus.Confirmed,
                actorUserId,
                now,
                hasZeroDepositReferral
                    ? "تأیید خودکار سفارش به‌دلیل ثبت کد معرف معتبر برای سفارش بدون بیعانه."
                    : "تأیید خودکار سفارش پس از تکمیل پرداخت بیعانه.");
        }

        if ((order.Kind == OrderKind.BirthdayCake || options?.Value.UseRetailSalesOrderApi == true) &&
            order.Status != OrderStatus.PendingReview &&
            order.Status is not (OrderStatus.Cancelled or OrderStatus.Rejected))
        {
            await RahkaranSalesRequestOutboxEnqueuer.EnqueueIfMissingAsync(
                db, order.Id, now, cancellationToken);
        }

        var routingTimestamp = now.AddMilliseconds(10);
        var routedOk = order.Kind == OrderKind.BirthdayCake
            ? await EnsureBirthdayCakeTaskAsync(order, actorUserId, routingTimestamp, cancellationToken)
            : await EnsureSweetsTasksAsync(order, actorUserId, routingTimestamp, cancellationToken);

        if (!routedOk)
            return false;

        // Check Local first because Ensure*TaskAsync adds new ProductionTask entities before SaveChangesAsync.
        var taskExists =
            db.ProductionTasks.Local.Any(x => x.OrderId == order.Id && x.Status != ProductionTaskStatus.Rejected) ||
            await db.ProductionTasks.AnyAsync(
                x => x.OrderId == order.Id && x.Status != ProductionTaskStatus.Rejected,
                cancellationToken);

        if (taskExists && order.Status is OrderStatus.PendingReview or OrderStatus.Confirmed)
        {
            ChangeOrderStatus(
                order,
                OrderStatus.SentToWorkshop,
                actorUserId,
                routingTimestamp,
                routeCashierOrder
                    ? "ارجاع به کارگاه پیش از دریافت وجه، طبق تنظیمات صندوق راهکاران."
                    : hasZeroDepositReferral
                    ? "ارجاع خودکار به کارگاه به‌دلیل ثبت کد معرف معتبر برای سفارش بدون بیعانه."
                    : "ارجاع خودکار به کارگاه پس از تکمیل پرداخت بیعانه.");
        }

        return true;
    }

    public void MarkDeliveredIfSettled(Order order, string? actorUserId, DateTime now)
    {
        if (order.Status == OrderStatus.ReadyForDelivery && order.RemainingAmount <= 0)
        {
            ChangeOrderStatus(
                order,
                OrderStatus.Delivered,
                actorUserId,
                now,
                "تحویل خودکار ثبت شد؛ تولید تکمیل شده و کل مبلغ سفارش تسویه شده است.");
        }
    }

    public void ChangeOrderStatus(
        Order order,
        OrderStatus newStatus,
        string? actorUserId,
        DateTime now,
        string note)
    {
        if (order.Status == newStatus)
            return;

        var previousStatus = order.Status;
        order.Status = newStatus;
        order.UpdatedByUserId = actorUserId;

        order.StatusHistory.Add(new OrderStatusHistory
        {
            PreviousStatus = previousStatus,
            NewStatus = newStatus,
            ChangedAtUtc = now,
            ChangedByUserId = actorUserId,
            Note = note
        });
    }

    private async Task<bool> EnsureSweetsTasksAsync(
        Order order,
        string? actorUserId,
        DateTime now,
        CancellationToken cancellationToken)
    {
        if (order.ProductionBranchId is not long branchId)
            return false;

        var items = order.Items.Count > 0
            ? order.Items.ToList()
            : await db.OrderItems
                .Where(x => x.OrderId == order.Id)
                .ToListAsync(cancellationToken);

        if (items.Count == 0)
            return false;

        var workshopIds = items.Select(x => x.WorkshopId).Distinct().ToList();
        var activeWorkshops = await db.Workshops
            .Where(x => workshopIds.Contains(x.Id) && x.BranchId == branchId && x.IsActive)
            .Select(x => x.Id)
            .ToListAsync(cancellationToken);

        if (activeWorkshops.Count != workshopIds.Count)
            return false;

        var existingTasks = await db.ProductionTasks
            .Include(x => x.Items)
            .Include(x => x.History)
            .Where(x => x.OrderId == order.Id)
            .OrderByDescending(x => x.CreatedAtUtc)
            .ThenByDescending(x => x.Id)
            .ToListAsync(cancellationToken);

        foreach (var group in items.GroupBy(x => x.WorkshopId))
        {
            var latestForWorkshop = existingTasks.FirstOrDefault(x => x.WorkshopId == group.Key);
            if (latestForWorkshop is not null && latestForWorkshop.Status != ProductionTaskStatus.Rejected)
                continue;

            var isNew = latestForWorkshop is null;
            var task = latestForWorkshop;
            if (isNew)
            {
                task = new ProductionTask
                {
                    OrderId = order.Id,
                    BranchId = branchId,
                    WorkshopId = group.Key,
                    Status = ProductionTaskStatus.AwaitingWorkshopReview,
                    CreatedAtUtc = now,
                    CreatedByUserId = actorUserId
                };
                db.ProductionTasks.Add(task);
            }
            else
            {
                task!.Status = ProductionTaskStatus.AwaitingWorkshopReview;
                task.BranchId = branchId;
                task.UpdatedAtUtc = now;
                task.UpdatedByUserId = actorUserId;
                task.Items.Clear();
            }

            foreach (var item in group)
            {
                var noteParts = new List<string>();
                if (item.RequestedPieces.HasValue)
                    noteParts.Add($"تعداد درخواستی: {item.RequestedPieces.Value:0.##} عدد");
                if (item.PiecesPerKgSnapshot.HasValue)
                    noteParts.Add($"تعداد در کیلو: {item.PiecesPerKgSnapshot.Value:0.##}");
                if (item.EstimatedWeightKg.HasValue)
                    noteParts.Add($"وزن تخمینی: {item.EstimatedWeightKg.Value:0.###} کیلوگرم");
                if (!string.IsNullOrWhiteSpace(item.Notes))
                    noteParts.Add(item.Notes.Trim());

                task!.Items.Add(new ProductionTaskItem
                {
                    OrderItemId = item.Id > 0 ? item.Id : null,
                    ProductName = item.ProductName,
                    Unit = item.Unit,
                    Quantity = item.Quantity,
                    Notes = noteParts.Count > 0 ? string.Join(" | ", noteParts) : null
                });
            }

            task!.History.Add(new ProductionTaskHistory
            {
                PreviousStatus = isNew ? null : ProductionTaskStatus.Rejected,
                NewStatus = ProductionTaskStatus.AwaitingWorkshopReview,
                ChangedAtUtc = now,
                ChangedByUserId = actorUserId,
                Note = isNew
                    ? "وظیفه تولید سفارش شیرینی پس از تکمیل بیعانه ایجاد و به کارگاه ارجاع شد."
                    : "وظیفه تولید ردشده پس از تکمیل بیعانه مجدداً به کارگاه ارجاع شد."
            });
        }

        return true;
    }

    public async Task<bool> EnsureBirthdayCakeTaskAsync(
        Order order,
        string? actorUserId,
        DateTime now,
        CancellationToken cancellationToken)
    {
        if (order.Kind != OrderKind.BirthdayCake)
            return true;

        if (order.ProductionBranchId is not long branchId)
            return false;

        var workshopId = await db.Workshops
            .Where(x => x.BranchId == branchId && x.IsActive && (x.Name == "کیک‌سازی" || x.Name == "کیک سازی"))
            .OrderByDescending(x => x.Name == "کیک‌سازی")
            .Select(x => (long?)x.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (!workshopId.HasValue)
            return false;

        var task = await db.ProductionTasks
            .Include(x => x.Items)
            .Include(x => x.History)
            .Where(x => x.OrderId == order.Id)
            .OrderByDescending(x => x.CreatedAtUtc)
            .ThenByDescending(x => x.Id)
            .FirstOrDefaultAsync(cancellationToken);

        // Completed and all other non-rejected tasks are terminal/current and must
        // never be reset by a payment callback.
        if (task is not null && task.Status != ProductionTaskStatus.Rejected)
            return true;

        var cakeTypeText = order.CakeType switch
        {
            CakeType.Cream => "خامه‌ای",
            CakeType.SemiFondant => "نیمه فوندانت",
            CakeType.FullFondant => "تمام فوندانت",
            _ => "نامشخص"
        };

        var notes = string.Join(" | ", new[]
        {
            $"نوع سفارش: {order.OrderType}",
            $"نوع کیک: {cakeTypeText}",
            $"وزن درخواستی: {order.RequestedWeightKg:0.##} کیلوگرم",
            string.IsNullOrWhiteSpace(order.BackgroundColor) ? null : $"رنگ زمینه: {order.BackgroundColor}",
            string.IsNullOrWhiteSpace(order.MoldType) ? null : $"قالب: {order.MoldType}",
            string.IsNullOrWhiteSpace(order.PrintType) ? null : $"نوع چاپ: {order.PrintType}",
            order.HasBananaFilling ? "فیلینگ موز" : null,
            order.HasWalnutFilling ? "فیلینگ گردو" : null,
            string.IsNullOrWhiteSpace(order.CakeText) ? null : $"متن روی کیک: {order.CakeText}",
            string.IsNullOrWhiteSpace(order.DesignNotes) ? null : $"توضیحات طرح: {order.DesignNotes}"
        }.Where(x => !string.IsNullOrWhiteSpace(x)));

        var isNew = task is null;
        if (isNew)
        {
            task = new ProductionTask
            {
                OrderId = order.Id,
                BranchId = branchId,
                WorkshopId = workshopId.Value,
                Status = ProductionTaskStatus.AwaitingWorkshopReview,
                CreatedAtUtc = now,
                CreatedByUserId = actorUserId
            };
            db.ProductionTasks.Add(task);
        }
        else
        {
            task!.Status = ProductionTaskStatus.AwaitingWorkshopReview;
            task.BranchId = branchId;
            task.WorkshopId = workshopId.Value;
            task.UpdatedAtUtc = now;
            task.UpdatedByUserId = actorUserId;
            task.Items.Clear();
        }

        task!.Items.Add(new ProductionTaskItem
        {
            ProductName = "کیک تولد",
            Unit = ProductUnit.Piece,
            Quantity = 1,
            Notes = notes
        });

        task.History.Add(new ProductionTaskHistory
        {
            PreviousStatus = isNew ? null : ProductionTaskStatus.Rejected,
            NewStatus = ProductionTaskStatus.AwaitingWorkshopReview,
            ChangedAtUtc = now,
            ChangedByUserId = actorUserId,
            Note = isNew
                ? "وظیفه تولید پس از تکمیل بیعانه ایجاد و برای بررسی به کارگاه ارجاع شد."
                : "وظیفه تولید ردشده پس از تکمیل بیعانه مجدداً برای بررسی ارجاع شد."
        });

        return true;
    }
}
