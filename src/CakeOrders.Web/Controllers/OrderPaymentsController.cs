using System.Data;
using System.Security.Claims;
using CakeOrders.Domain.Entities;
using CakeOrders.Infrastructure.Data;
using CakeOrders.Infrastructure.Identity;
using CakeOrders.Infrastructure.Rahkaran;
using CakeOrders.Web.ViewModels.Orders;
using CakeOrders.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CakeOrders.Web.Controllers;

[Authorize(Roles = AppRoles.OperatorRoles)]
public sealed class OrderPaymentsController(
    CakeOrdersDbContext db,
    IOrderProductionRoutingService productionRouting,
    IOptions<RahkaranOptions> rahkaranOptions,
    INotificationDispatcherService notificationDispatcher) : Controller
{
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ReceiveCash(long orderId, decimal amount, PaymentPurpose purpose,
        string idempotencyKey, string? notes, string? receiptReference, ManualPaymentMethod method, CancellationToken cancellationToken)
    {
        if (await IsWorkshopMemberAsync(cancellationToken)) return Forbid();
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 100)
            return BadRequest("کلید ثبت دریافت وجه معتبر نیست.");

        if (!ModelState.IsValid || !Enum.IsDefined(method) || !Enum.IsDefined(purpose))
            return BadRequest("اطلاعات دریافت وجه معتبر نیست.");

        receiptReference = string.IsNullOrWhiteSpace(receiptReference) ? null : receiptReference.Trim();
        notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        if (receiptReference?.Length > 100 || notes?.Length > 1000)
            return BadRequest("شماره پیگیری یا توضیحات بیش از حد طولانی است.");
        if (method != ManualPaymentMethod.Cash && receiptReference is null)
            return BadRequest("شماره پیگیری کارت‌خوان سیار یا کارت‌به‌کارت الزامی است.");

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var order = await db.Orders.FromSqlInterpolated(
            $"SELECT * FROM [Orders] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {orderId}")
            .SingleOrDefaultAsync(cancellationToken);
        if (order is null) return NotFound();

        var existing = await db.OrderCashPayments.AsNoTracking()
            .FirstOrDefaultAsync(x => x.IdempotencyKey == idempotencyKey, cancellationToken);
        if (existing is not null)
        {
            if (existing.OrderId != orderId || existing.Amount != amount || existing.Purpose != purpose ||
                existing.Method != method || existing.ReceiptReference != receiptReference || existing.Notes != notes)
                return Conflict("این فرم قبلاً برای دریافت دیگری استفاده شده است. صفحهٔ سفارش را دوباره باز کنید.");
            await transaction.CommitAsync(cancellationToken);
            TempData["Success"] = "این دریافت وجه قبلاً ثبت شده است.";
            return RedirectToAction("Details", "Orders", new { id = orderId });
        }

        if (order.Status is OrderStatus.Cancelled or OrderStatus.Rejected || order.RemainingAmount <= 0)
            return BadRequest("برای سفارش لغوشده یا ردشده، یا سفارشی که مانده ندارد، امکان دریافت وجه وجود ندارد.");
        if (method != ManualPaymentMethod.Cash && await db.OrderCashPayments.AnyAsync(x =>
                x.OrderId == orderId && x.Method == method && x.ReceiptReference == receiptReference, cancellationToken))
            return Conflict("پرداختی با همین روش و شماره پیگیری برای این سفارش ثبت شده است.");

        var unresolved = await db.PaymentTransactions.AnyAsync(x => x.OrderId == orderId &&
            (x.Status == PaymentTransactionStatus.Created || x.Status == PaymentTransactionStatus.Processing ||
             x.Status == PaymentTransactionStatus.Unknown || x.Status == PaymentTransactionStatus.ReconciliationRequired),
            cancellationToken);
        if (unresolved) return Conflict("تراکنش کارت‌خوان باز یا نامشخص وجود دارد؛ ابتدا آن را تعیین تکلیف کنید.");

        var depositRemaining = Math.Max(0, order.RequestedDepositAmount - order.DepositAmount);
        if (purpose == PaymentPurpose.Deposit && depositRemaining <= 0)
            return BadRequest("بیعانه قبلاً کامل پرداخت شده است.");
        if (purpose == PaymentPurpose.Settlement && depositRemaining > 0)
            return BadRequest("تا پرداخت کامل بیعانه، تسویه مجاز نیست.");

        var limit = purpose == PaymentPurpose.Deposit
            ? Math.Min(depositRemaining, order.RemainingAmount) : order.RemainingAmount;
        if (amount <= 0 || amount > limit)
            return BadRequest("مبلغ باید بیشتر از صفر و حداکثر برابر مانده مجاز باشد.");
        if (decimal.Truncate(amount) != amount)
            return BadRequest("مبلغ پرداخت باید عدد صحیح و برحسب ریال باشد.");

        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId)) return Forbid();
        var now = DateTime.UtcNow;

        var cashPayment = new OrderCashPayment
        {
            OrderId = orderId, Amount = amount, Purpose = purpose, Method = method,
            ReceivedByUserId = userId, ReceivedAtUtc = now,
            Notes = notes,
            ReceiptReference = receiptReference,
            IdempotencyKey = idempotencyKey
        };
        db.OrderCashPayments.Add(cashPayment);
        await db.SaveChangesAsync(cancellationToken); // Generate payment ID before linking its receipt outbox row.
        order.PaidAmount += amount;
        if (purpose == PaymentPurpose.Deposit)
            order.DepositAmount += amount;

        productionRouting.MarkDeliveredIfSettled(order, userId, now);

        // In Retail mode, deposits are sent inside saveSalesOrder.
        // Settlements only queue a FIN Treasury receipt when FIN settings and customer DLCode are configured.
        var shouldQueueFinReceipt = !rahkaranOptions.Value.UseRetailSalesOrderApi;
        if (method == ManualPaymentMethod.Cash && !shouldQueueFinReceipt && purpose == PaymentPurpose.Settlement)
        {
            var finConfigured = await db.RahkaranIntegrationSettings
                .AsNoTracking()
                .AnyAsync(x =>
                    x.Id == 1 &&
                    x.BranchId > 0 &&
                    x.CashId > 0 &&
                    x.SettlementCashAccountingOperationId > 0 &&
                    x.SettlementCashFlowFactorId > 0,
                    cancellationToken);

            if (finConfigured && order.CustomerId.HasValue)
            {
                shouldQueueFinReceipt = await db.Customers
                    .AsNoTracking()
                    .AnyAsync(x =>
                        x.Id == order.CustomerId.Value &&
                        x.RahkaranDLCode != null &&
                        x.RahkaranDLCode != "",
                        cancellationToken);
            }
        }

        if (method == ManualPaymentMethod.Cash && shouldQueueFinReceipt)
        {
            db.RahkaranReceiptOutbox.Add(new RahkaranReceiptOutbox
            {
                OrderId = order.Id,
                OrderCashPaymentId = cashPayment.Id,
                Source = RahkaranReceiptSource.Cash,
                Purpose = purpose,
                Amount = amount,
                Status = RahkaranReceiptSyncStatus.Pending,
                CreatedAtUtc = now
            });
        }

        if (order.Status is OrderStatus.PendingReview or OrderStatus.Confirmed &&
            ((order.RequestedDepositAmount > 0 && order.DepositAmount >= order.RequestedDepositAmount) ||
             (order.RequestedDepositAmount == 0 && !string.IsNullOrWhiteSpace(order.ReferrerCode))))
        {
            var routed = await productionRouting.TryRouteBirthdayCakeAsync(
                order, userId, now, cancellationToken);
            if (!routed)
                TempData["Warning"] = "دریافت وجه ثبت شد، اما ارجاع خودکار به‌دلیل آماده نبودن اطلاعات کارگاه انجام نشد.";
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        if (purpose == PaymentPurpose.Deposit)
            await notificationDispatcher.NotifyDepositPaidAsync(order.Id, amount, cancellationToken);
        if (order.Status == OrderStatus.Delivered)
            await notificationDispatcher.NotifyOrderDeliveredAsync(order.Id, cancellationToken);
        TempData["Success"] = "دریافت وجه با موفقیت ثبت شد.";
        return RedirectToAction("Details", "Orders", new { id = orderId });
    }

    [HttpGet]
    public async Task<IActionResult> Start(long orderId, CancellationToken cancellationToken)
    {
        if (await IsWorkshopMemberAsync(cancellationToken))
            return Forbid();

        var order = await db.Orders.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == orderId, cancellationToken);

        if (order is null)
            return NotFound();

        if (order.Status is OrderStatus.Cancelled or OrderStatus.Rejected || order.RemainingAmount <= 0)
        {
            TempData["Error"] = "این سفارش امکان دریافت وجه بیشتری ندارد.";
            return RedirectToAction("Details", "Orders", new { id = orderId });
        }

        var registers = await GetAvailableRegisters(cancellationToken);

        if (registers.Count == 0)
        {
            TempData["Error"] = "هیچ صندوق فعال و دارای دسترسی SadadBridge پیدا نشد. ابتدا صندوق، کارت‌خوان و دسترسی بریج را بررسی کنید.";
            return RedirectToAction("Details", "Orders", new { id = orderId });
        }

        var depositRemaining = Math.Max(0, order.RequestedDepositAmount - order.DepositAmount);
        var defaultPurpose = depositRemaining > 0 ? PaymentPurpose.Deposit : PaymentPurpose.Settlement;
        var model = new OrderPaymentStartViewModel
        {
            OrderId = order.Id,
            OrderNumber = order.OrderNumber,
            RemainingAmount = order.RemainingAmount,
            Purpose = defaultPurpose,
            Amount = defaultPurpose == PaymentPurpose.Deposit ? Math.Min(depositRemaining, order.RemainingAmount) : order.RemainingAmount,
            CashRegisterId = registers[0].Value is string value && long.TryParse(value, out var id) ? id : 0,
            CashRegisters = registers
        };

        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Start(
        OrderPaymentStartViewModel model,
        CancellationToken cancellationToken)
    {
        if (await IsWorkshopMemberAsync(cancellationToken))
            return Forbid();

        await using var transaction = await db.Database.BeginTransactionAsync(
            IsolationLevel.Serializable,
            cancellationToken);

        // قفل ردیف سفارش تا دو درخواست هم‌زمان نتوانند برای یک مانده، پرداخت موازی بسازند.
        var order = await db.Orders
            .FromSqlInterpolated($"SELECT * FROM [Orders] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {model.OrderId}")
            .SingleOrDefaultAsync(cancellationToken);

        if (order is null)
            return NotFound();

        if (order.Status is OrderStatus.Cancelled or OrderStatus.Rejected || order.RemainingAmount <= 0)
        {
            TempData["Error"] = "این سفارش امکان دریافت وجه بیشتری ندارد.";
            return RedirectToAction("Details", "Orders", new { id = order.Id });
        }

        var register = await db.CashRegisters
            .Include(x => x.Branch)
            .Include(x => x.PosTerminal)
            .FirstOrDefaultAsync(x => x.Id == model.CashRegisterId, cancellationToken);

        if (register is null ||
            !register.IsActive ||
            !register.Branch.IsActive ||
            register.PosTerminal is null ||
            !register.PosTerminal.IsActive ||
            string.IsNullOrWhiteSpace(register.BridgeInstallationId) ||
            string.IsNullOrWhiteSpace(register.BridgeSecretHash))
        {
            ModelState.AddModelError(
                nameof(model.CashRegisterId),
                "صندوق انتخاب‌شده فعال نیست یا دسترسی معتبر SadadBridge ندارد.");
        }

        if (!Enum.IsDefined(typeof(PaymentPurpose), model.Purpose))
            ModelState.AddModelError(nameof(model.Purpose), "نوع پرداخت معتبر نیست.");

        var hasUnresolvedPayment = await db.PaymentTransactions.AnyAsync(
            x => x.OrderId == order.Id &&
                 (x.Status == PaymentTransactionStatus.Created ||
                  x.Status == PaymentTransactionStatus.Processing ||
                  x.Status == PaymentTransactionStatus.Unknown ||
                  x.Status == PaymentTransactionStatus.ReconciliationRequired),
            cancellationToken);

        if (hasUnresolvedPayment)
        {
            ModelState.AddModelError(
                string.Empty,
                "برای این سفارش یک تراکنش در انتظار یا با نتیجه نامشخص وجود دارد. ابتدا آن را تعیین تکلیف کنید.");
        }

        var depositRemaining = Math.Max(0, order.RequestedDepositAmount - order.DepositAmount);
        if (model.Purpose == PaymentPurpose.Settlement && depositRemaining > 0)
            ModelState.AddModelError(nameof(model.Purpose), "تا زمان پرداخت کامل بیعانه، امکان تسویه سفارش وجود ندارد.");

        var amount = model.Amount;

        if (model.Purpose == PaymentPurpose.Deposit && depositRemaining <= 0)
            ModelState.AddModelError(nameof(model.Purpose), "بیعانه درخواستی قبلاً به‌طور کامل پرداخت شده است.");

        var purposeLimit = model.Purpose == PaymentPurpose.Deposit
            ? Math.Min(depositRemaining, order.RemainingAmount)
            : order.RemainingAmount;

        if (amount <= 0 || amount > purposeLimit)
            ModelState.AddModelError(nameof(model.Amount), "مبلغ پرداخت باید بیشتر از صفر و حداکثر برابر مانده مجاز این نوع پرداخت باشد.");

        if (decimal.Truncate(amount) != amount)
            ModelState.AddModelError(nameof(model.Amount), "مبلغ کارت‌خوان باید عدد صحیح و برحسب ریال باشد.");

        if (!ModelState.IsValid)
        {
            await transaction.RollbackAsync(cancellationToken);
            var registers = await GetAvailableRegisters(cancellationToken);
            model.CashRegisters = registers;
            model.OrderNumber = order.OrderNumber;
            model.RemainingAmount = order.RemainingAmount;
            return View(model);
        }

        var now = DateTime.UtcNow;
        var payment = new PaymentTransaction
        {
            OrderId = order.Id,
            CashRegisterId = register!.Id,
            PosTerminalId = register.PosTerminal!.Id,
            Purpose = model.Purpose,
            Amount = amount,
            IdempotencyKey = Guid.NewGuid().ToString("N"),
            MerchantReference = Guid.NewGuid().ToString("N"),
            Status = PaymentTransactionStatus.Created,
            CreatedByUserId = User.FindFirstValue(ClaimTypes.NameIdentifier),
            CreatedAtUtc = now
        };

        db.PaymentTransactions.Add(payment);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return RedirectToAction(nameof(Wait), new { paymentId = payment.Id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Retry(long paymentId, CancellationToken cancellationToken)
    {
        if (await IsWorkshopMemberAsync(cancellationToken))
            return Forbid();

        await using var transaction = await db.Database.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);

        var previous = await db.PaymentTransactions
            .FromSqlInterpolated($"SELECT * FROM [PaymentTransactions] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {paymentId}")
            .FirstOrDefaultAsync(cancellationToken);

        if (previous is null)
            return NotFound();

        if (previous.Status is not (PaymentTransactionStatus.Failed or PaymentTransactionStatus.Cancelled))
        {
            TempData["Error"] = "ارسال مجدد فقط برای تراکنش ناموفق یا لغوشده مجاز است.";
            return RedirectToAction(nameof(Wait), new { paymentId });
        }

        var order = await db.Orders
            .FromSqlInterpolated($"SELECT * FROM [Orders] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {previous.OrderId}")
            .SingleAsync(cancellationToken);

        var hasUnresolved = await db.PaymentTransactions.AnyAsync(x =>
            x.OrderId == order.Id &&
            (x.Status == PaymentTransactionStatus.Created ||
             x.Status == PaymentTransactionStatus.Processing ||
             x.Status == PaymentTransactionStatus.Unknown ||
             x.Status == PaymentTransactionStatus.ReconciliationRequired), cancellationToken);

        var available = previous.Purpose == PaymentPurpose.Deposit
            ? Math.Max(0, order.RequestedDepositAmount - order.DepositAmount)
            : order.RemainingAmount;

        if (hasUnresolved || order.Status is OrderStatus.Cancelled or OrderStatus.Rejected || previous.Amount > available)
        {
            await transaction.RollbackAsync(cancellationToken);
            TempData["Error"] = "به دلیل وجود تراکنش باز یا تغییر مانده سفارش، امکان ارسال مجدد وجود ندارد.";
            return RedirectToAction(nameof(Wait), new { paymentId });
        }

        var register = await db.CashRegisters
            .Include(x => x.Branch)
            .Include(x => x.PosTerminal)
            .FirstOrDefaultAsync(x => x.Id == previous.CashRegisterId, cancellationToken);

        if (register is null || !register.IsActive || !register.Branch.IsActive ||
            register.PosTerminal is null || !register.PosTerminal.IsActive ||
            string.IsNullOrWhiteSpace(register.BridgeInstallationId) ||
            string.IsNullOrWhiteSpace(register.BridgeSecretHash))
        {
            await transaction.RollbackAsync(cancellationToken);
            TempData["Error"] = "صندوق قبلی فعال نیست؛ از صفحه درخواست پرداخت، صندوق دیگری انتخاب کنید.";
            return RedirectToAction(nameof(Wait), new { paymentId });
        }

        var now = DateTime.UtcNow;
        var retry = new PaymentTransaction
        {
            OrderId = order.Id,
            CashRegisterId = register.Id,
            PosTerminalId = register.PosTerminal.Id,
            Purpose = previous.Purpose,
            Amount = previous.Amount,
            IdempotencyKey = Guid.NewGuid().ToString("N"),
            MerchantReference = Guid.NewGuid().ToString("N"),
            Status = PaymentTransactionStatus.Created,
            CreatedByUserId = User.FindFirstValue(ClaimTypes.NameIdentifier),
            CreatedAtUtc = now
        };

        db.PaymentTransactions.Add(retry);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return RedirectToAction(nameof(Wait), new { paymentId = retry.Id });
    }

    [HttpGet]
    public async Task<IActionResult> Wait(long paymentId, CancellationToken cancellationToken)
    {
        if (await IsWorkshopMemberAsync(cancellationToken))
            return Forbid();

        var payment = await db.PaymentTransactions
            .AsNoTracking()
            .Include(x => x.Order)
            .FirstOrDefaultAsync(x => x.Id == paymentId, cancellationToken);

        if (payment is null)
            return NotFound();

        ViewBag.StatusUrl = Url.Action(nameof(Status), new { paymentId });
        ViewBag.OrderDetailsUrl = Url.Action("Details", "Orders", new { id = payment.OrderId });
        return View(payment);
    }

    [HttpGet]
    public async Task<IActionResult> Status(long paymentId, CancellationToken cancellationToken)
    {
        if (await IsWorkshopMemberAsync(cancellationToken))
            return Forbid();

        Response.Headers.CacheControl = "no-store";
        Response.Headers.Pragma = "no-cache";

        var payment = await db.PaymentTransactions
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == paymentId, cancellationToken);

        if (payment is null)
            return NotFound();

        var isFinal = payment.Status is
            PaymentTransactionStatus.Succeeded or
            PaymentTransactionStatus.Failed or
            PaymentTransactionStatus.Cancelled or
            PaymentTransactionStatus.ReconciliationRequired;

        var message = payment.Status switch
        {
            PaymentTransactionStatus.Created => "درخواست ثبت شده و در انتظار دریافت توسط برنامه صندوق است.",
            PaymentTransactionStatus.Processing => "درخواست به کارت‌خوان ارسال شده است؛ منتظر پاسخ مشتری و دستگاه هستیم.",
            PaymentTransactionStatus.Succeeded => "پرداخت با موفقیت تأیید شد.",
            PaymentTransactionStatus.Failed => "پرداخت ناموفق بود.",
            PaymentTransactionStatus.Cancelled => "تراکنش توسط کاربر کارت‌خوان لغو شد.",
            PaymentTransactionStatus.Unknown => "هنوز نتیجه قطعی دریافت نشده است. تا روشن شدن نتیجه، درخواست پرداخت دیگری ثبت نکنید.",
            PaymentTransactionStatus.ReconciliationRequired => "این تراکنش نیازمند بررسی و تطبیق دستی است.",
            _ => "وضعیت تراکنش قابل تشخیص نیست."
        };

        return Ok(new
        {
            paymentId = payment.Id,
            status = payment.Status.ToString(),
            message,
            responseMessage = payment.ResponseMessage,
            amount = payment.Amount,
            purpose = payment.Purpose.ToString(),
            rrn = payment.Rrn,
            traceNumber = payment.TraceNumber,
            completedAtUtc = payment.CompletedAtUtc,
            isFinal
        });
    }

    [HttpGet]
    public async Task<IActionResult> History(long orderId, CancellationToken cancellationToken)
    {
        if (await IsWorkshopMemberAsync(cancellationToken))
            return Forbid();

        var order = await db.Orders.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == orderId, cancellationToken);

        if (order is null)
            return NotFound();

        var posPayments = await db.PaymentTransactions
            .AsNoTracking()
            .Where(x => x.OrderId == orderId)
            .OrderByDescending(x => x.CreatedAtUtc)
            .ThenByDescending(x => x.Id)
            .ToListAsync(cancellationToken);

        var cashPayments = await db.OrderCashPayments
            .AsNoTracking()
            .Where(x => x.OrderId == orderId)
            .OrderByDescending(x => x.ReceivedAtUtc)
            .ThenByDescending(x => x.Id)
            .ToListAsync(cancellationToken);

        var receiverIds = cashPayments
            .Select(x => x.ReceivedByUserId)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct()
            .ToList();

        var cashReceiverNames = receiverIds.Count == 0
            ? new Dictionary<string, string>()
            : await db.Users
                .AsNoTracking()
                .Where(x => receiverIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.DisplayName, cancellationToken);

        var model = new OrderPaymentHistoryViewModel
        {
            OrderId = order.Id,
            OrderNumber = order.OrderNumber,
            FinalAmount = order.FinalAmount,
            RequestedDepositAmount = order.RequestedDepositAmount,
            DepositAmount = order.DepositAmount,
            PaidAmount = order.PaidAmount,
            RemainingAmount = order.RemainingAmount,
            CashPayments = cashPayments,
            CashReceiverNames = cashReceiverNames,
            PosPayments = posPayments
        };

        return View(model);
    }

    private async Task<bool> IsWorkshopMemberAsync(CancellationToken cancellationToken)
    {
        if (User.IsInRole(AppRoles.Admin) || User.IsInRole(AppRoles.OrderManager))
            return false;

        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return await db.Users.AsNoTracking()
            .AnyAsync(x => x.Id == userId && x.IsActive && x.WorkshopId != null,
                cancellationToken);
    }

    private async Task<List<SelectListItem>> GetAvailableRegisters(
        CancellationToken cancellationToken)
    {
        return await db.CashRegisters
            .AsNoTracking()
            .Include(x => x.Branch)
            .Include(x => x.PosTerminal)
            .Where(x =>
                x.IsActive &&
                x.Branch.IsActive &&
                x.PosTerminal != null &&
                x.PosTerminal.IsActive &&
                x.BridgeInstallationId != null &&
                x.BridgeSecretHash != null)
            .OrderBy(x => x.Branch.Name)
            .ThenBy(x => x.Name)
            .Select(x => new SelectListItem
            {
                Value = x.Id.ToString(),
                Text = x.Branch.Name + " / " + x.Name + " / " + x.PosTerminal!.Name
            })
            .ToListAsync(cancellationToken);
    }
}