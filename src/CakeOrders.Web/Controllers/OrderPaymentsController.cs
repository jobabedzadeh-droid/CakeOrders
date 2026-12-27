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
    [HttpGet]
    [Authorize(Roles = AppRoles.EntryRoles)]
    public async Task<IActionResult> Checkout(long orderId, ManualPaymentMethod? method, bool split,
        CancellationToken cancellationToken)
    {
        if (await IsWorkshopMemberAsync(cancellationToken)) return Forbid();

        var order = await db.Orders.AsNoTracking().SingleOrDefaultAsync(x => x.Id == orderId, cancellationToken);
        if (order is null) return NotFound();
        if (order.PayAtRahkaranCashier) return Forbid();
        if (order.Status is OrderStatus.Cancelled or OrderStatus.Rejected || order.RemainingAmount <= 0)
            return RedirectToAction("Details", "Orders", new { id = orderId });

        var openPaymentId = await db.PaymentTransactions.AsNoTracking()
            .Where(x => x.OrderId == orderId &&
                (x.Status == PaymentTransactionStatus.Created || x.Status == PaymentTransactionStatus.Processing ||
                 x.Status == PaymentTransactionStatus.Unknown || x.Status == PaymentTransactionStatus.ReconciliationRequired))
            .OrderByDescending(x => x.Id)
            .Select(x => (long?)x.Id)
            .FirstOrDefaultAsync(cancellationToken);
        var depositRemaining = Math.Max(0, order.RequestedDepositAmount - order.DepositAmount);
        return View(new OrderCheckoutViewModel(
            order.Id, order.OrderNumber, order.DeliveryAt, order.DepositAmount, order.PaidAmount, order.RemainingAmount,
            depositRemaining > 0 ? PaymentPurpose.Deposit : PaymentPurpose.Settlement,
            depositRemaining > 0 ? Math.Min(depositRemaining, order.RemainingAmount) : order.RemainingAmount,
            method, split, openPaymentId));
    }

    private static bool PaymentStageComplete(Order order, PaymentPurpose purpose) =>
        order.RemainingAmount <= 0 ||
        (purpose == PaymentPurpose.Deposit && order.DepositAmount >= order.RequestedDepositAmount);

    private RedirectToActionResult AfterPayment(Order order, PaymentPurpose purpose, bool split) =>
        PaymentStageComplete(order, purpose)
            ? RedirectToAction("Details", "Orders", new { id = order.Id })
            : RedirectToAction(nameof(Checkout), new { orderId = order.Id, split });

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = AppRoles.EntryRoles)]
    public async Task<IActionResult> ReceiveCash(long orderId, decimal amount, PaymentPurpose purpose,
        string idempotencyKey, string? notes, string? receiptReference, ManualPaymentMethod method, CancellationToken cancellationToken,
        bool checkout = false, bool split = false)
    {
        if (await IsWorkshopMemberAsync(cancellationToken)) return Forbid();
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 100)
            return Reject("کلید ثبت دریافت وجه معتبر نیست.");

        if (!ModelState.IsValid || !Enum.IsDefined(method) || !Enum.IsDefined(purpose))
            return Reject("اطلاعات دریافت وجه معتبر نیست.");

        receiptReference = string.IsNullOrWhiteSpace(receiptReference) ? null : receiptReference.Trim();
        notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        if (receiptReference?.Length > 100 || notes?.Length > 1000)
            return Reject("شماره پیگیری یا توضیحات بیش از حد طولانی است.");
        if (method != ManualPaymentMethod.Cash && receiptReference is null)
            return Reject("شماره پیگیری کارت‌خوان سیار یا کارت‌به‌کارت الزامی است.");

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var order = await db.Orders.FromSqlInterpolated(
            $"SELECT * FROM [Orders] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {orderId}")
            .SingleOrDefaultAsync(cancellationToken);
        if (order is null) return NotFound();
        if (order.PayAtRahkaranCashier) return Forbid();

        var existing = await db.OrderCashPayments.AsNoTracking()
            .FirstOrDefaultAsync(x => x.IdempotencyKey == idempotencyKey, cancellationToken);
        if (existing is not null)
        {
            if (existing.OrderId != orderId || existing.Amount != amount || existing.Purpose != purpose ||
                existing.Method != method || existing.ReceiptReference != receiptReference || existing.Notes != notes)
                return Reject("این فرم قبلاً برای دریافت دیگری استفاده شده است. صفحهٔ سفارش را دوباره باز کنید.", conflict: true);
            await transaction.CommitAsync(cancellationToken);
            TempData["Success"] = "این دریافت وجه قبلاً ثبت شده است.";
            return checkout ? AfterPayment(order, purpose, split)
                : RedirectToAction("Details", "Orders", new { id = orderId });
        }

        if (order.Status is OrderStatus.Cancelled or OrderStatus.Rejected || order.RemainingAmount <= 0)
            return Reject("برای سفارش لغوشده یا ردشده، یا سفارشی که مانده ندارد، امکان دریافت وجه وجود ندارد.");
        if (method != ManualPaymentMethod.Cash && await db.OrderCashPayments.AnyAsync(x =>
                x.OrderId == orderId && x.Method == method && x.ReceiptReference == receiptReference, cancellationToken))
            return Reject("پرداختی با همین روش و شماره پیگیری برای این سفارش ثبت شده است.", conflict: true);

        var unresolved = await db.PaymentTransactions.AnyAsync(x => x.OrderId == orderId &&
            (x.Status == PaymentTransactionStatus.Created || x.Status == PaymentTransactionStatus.Processing ||
             x.Status == PaymentTransactionStatus.Unknown || x.Status == PaymentTransactionStatus.ReconciliationRequired),
            cancellationToken);
        if (unresolved) return Reject("تراکنش کارت‌خوان باز یا نامشخص وجود دارد؛ ابتدا آن را تعیین تکلیف کنید.", conflict: true);

        var depositRemaining = Math.Max(0, order.RequestedDepositAmount - order.DepositAmount);
        if (purpose == PaymentPurpose.Deposit && depositRemaining <= 0)
            return Reject("بیعانه قبلاً کامل پرداخت شده است.");
        if (purpose == PaymentPurpose.Settlement && depositRemaining > 0)
            return Reject("تا پرداخت کامل بیعانه، تسویه مجاز نیست.");

        var limit = purpose == PaymentPurpose.Deposit
            ? Math.Min(depositRemaining, order.RemainingAmount) : order.RemainingAmount;
        if (amount <= 0 || amount > limit)
            return Reject("مبلغ باید بیشتر از صفر و حداکثر برابر مانده مجاز باشد.");
        if (decimal.Truncate(amount) != amount)
            return Reject("مبلغ پرداخت باید عدد صحیح و برحسب ریال باشد.");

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

        var useRetail = rahkaranOptions.Value.UseRetailSalesOrderApi;
        var queueRetailInvoice = useRetail && purpose == PaymentPurpose.Settlement && order.RemainingAmount <= 0;
        if (queueRetailInvoice || (!useRetail && method == ManualPaymentMethod.Cash))
        {
            db.RahkaranReceiptOutbox.Add(new RahkaranReceiptOutbox
            {
                OrderId = order.Id,
                OrderCashPaymentId = cashPayment.Id,
                Source = RahkaranReceiptSource.Cash,
                Purpose = purpose,
                IsRetailInvoice = queueRetailInvoice,
                Amount = queueRetailInvoice ? order.PaidAmount - order.DepositAmount : amount,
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
        return checkout ? AfterPayment(order, purpose, split)
            : RedirectToAction("Details", "Orders", new { id = orderId });

        IActionResult Reject(string message, bool conflict = false)
        {
            if (!checkout)
                return conflict ? Conflict(message) : BadRequest(message);

            TempData["Error"] = message;
            return RedirectToAction(nameof(Checkout), new { orderId, method, split });
        }
    }

    [HttpGet]
    [Authorize(Roles = AppRoles.EntryRoles)]
    public async Task<IActionResult> Start(long orderId, CancellationToken cancellationToken, bool split = false)
    {
        if (await IsWorkshopMemberAsync(cancellationToken))
            return Forbid();

        var order = await db.Orders.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == orderId, cancellationToken);

        if (order is null)
            return NotFound();
        if (order.PayAtRahkaranCashier)
            return Forbid();

        if (order.Status is OrderStatus.Cancelled or OrderStatus.Rejected || order.RemainingAmount <= 0)
        {
            TempData["Error"] = "این سفارش امکان دریافت وجه بیشتری ندارد.";
            return RedirectToAction("Details", "Orders", new { id = orderId });
        }

        var registers = await GetAvailableRegisters(order.ProductionBranchId, cancellationToken);

        if (registers.Count == 0)
        {
            TempData["Error"] = "هیچ صندوق فعال و متصل به کارت‌خوان ثابت پیدا نشد. صندوق، کارت‌خوان و دسترسی SadadBridge را بررسی کنید.";
            return RedirectToAction(nameof(Checkout), new { orderId, split });
        }

        var depositRemaining = Math.Max(0, order.RequestedDepositAmount - order.DepositAmount);
        var defaultPurpose = depositRemaining > 0 ? PaymentPurpose.Deposit : PaymentPurpose.Settlement;
        var model = new OrderPaymentStartViewModel
        {
            OrderId = order.Id,
            OrderNumber = order.OrderNumber,
            RemainingAmount = order.RemainingAmount,
            Purpose = defaultPurpose,
            Amount = split ? 0 : defaultPurpose == PaymentPurpose.Deposit ? Math.Min(depositRemaining, order.RemainingAmount) : order.RemainingAmount,
            Split = split,
            CashRegisterId = registers[0].Value is string value && long.TryParse(value, out var id) ? id : 0,
            CashRegisters = registers
        };

        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = AppRoles.EntryRoles)]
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
        if (order.PayAtRahkaranCashier)
            return Forbid();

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
            (order.ProductionBranchId.HasValue && register.BranchId != order.ProductionBranchId.Value) ||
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
            var registers = await GetAvailableRegisters(order.ProductionBranchId, cancellationToken);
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

        return RedirectToAction(nameof(Wait), new { paymentId = payment.Id, split = model.Split });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = AppRoles.EntryRoles)]
    public async Task<IActionResult> Retry(long paymentId, CancellationToken cancellationToken, bool split = false)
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
            return RedirectToAction(nameof(Wait), new { paymentId, split });
        }

        var order = await db.Orders
            .FromSqlInterpolated($"SELECT * FROM [Orders] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {previous.OrderId}")
            .SingleAsync(cancellationToken);

        if (order.PayAtRahkaranCashier)
            return Forbid();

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
            return RedirectToAction(nameof(Wait), new { paymentId, split });
        }

        var register = await db.CashRegisters
            .Include(x => x.Branch)
            .Include(x => x.PosTerminal)
            .FirstOrDefaultAsync(x => x.Id == previous.CashRegisterId, cancellationToken);

        if (register is null ||
            (order.ProductionBranchId.HasValue && register.BranchId != order.ProductionBranchId.Value) || !register.IsActive || !register.Branch.IsActive ||
            register.PosTerminal is null || !register.PosTerminal.IsActive ||
            string.IsNullOrWhiteSpace(register.BridgeInstallationId) ||
            string.IsNullOrWhiteSpace(register.BridgeSecretHash))
        {
            await transaction.RollbackAsync(cancellationToken);
            TempData["Error"] = "صندوق قبلی فعال نیست؛ از صفحه درخواست پرداخت، صندوق دیگری انتخاب کنید.";
            return RedirectToAction(nameof(Wait), new { paymentId, split });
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

        return RedirectToAction(nameof(Wait), new { paymentId = retry.Id, split });
    }

    [HttpGet]
    public async Task<IActionResult> Wait(long paymentId, CancellationToken cancellationToken, bool split = false)
    {
        if (await IsWorkshopMemberAsync(cancellationToken))
            return Forbid();

        var payment = await db.PaymentTransactions
            .AsNoTracking()
            .Include(x => x.Order)
            .FirstOrDefaultAsync(x => x.Id == paymentId, cancellationToken);

        if (payment is null)
            return NotFound();

        ViewBag.StatusUrl = Url.Action(nameof(Status), new { paymentId, split });
        ViewBag.CheckoutUrl = Url.Action(nameof(Checkout), new { orderId = payment.OrderId, split });
        ViewBag.Split = split;
        return View(payment);
    }

    [HttpGet]
    public async Task<IActionResult> Status(long paymentId, CancellationToken cancellationToken, bool split = false)
    {
        if (await IsWorkshopMemberAsync(cancellationToken))
            return Forbid();

        Response.Headers.CacheControl = "no-store";
        Response.Headers.Pragma = "no-cache";

        var payment = await db.PaymentTransactions
            .AsNoTracking()
            .Include(x => x.Order)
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
            isFinal,
            nextUrl = payment.Status == PaymentTransactionStatus.Succeeded
                ? PaymentStageComplete(payment.Order, payment.Purpose)
                    ? Url.Action("Details", "Orders", new { id = payment.OrderId })
                    : Url.Action(nameof(Checkout), new { orderId = payment.OrderId, split })
                : null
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
        long? branchId, CancellationToken cancellationToken)
    {
        return await db.CashRegisters
            .AsNoTracking()
            .Include(x => x.Branch)
            .Include(x => x.PosTerminal)
            .Where(x =>
                (!branchId.HasValue || x.BranchId == branchId.Value) &&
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