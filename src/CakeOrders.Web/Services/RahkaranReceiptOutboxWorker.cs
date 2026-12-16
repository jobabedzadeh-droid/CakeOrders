using System.Globalization;
using CakeOrders.Domain.Entities;
using CakeOrders.Infrastructure.Data;
using CakeOrders.Infrastructure.Rahkaran;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CakeOrders.Web.Services;

public sealed record RahkaranReceiptRetryOutcome(
    RahkaranReceiptSyncStatus Status,
    bool AlreadyRegisteredInRahkaran,
    string DocumentNumber,
    string? ErrorMessage);

/// <summary>
/// Dispatches treasury receipts and retail invoices from the durable financial queue.
/// Ambiguous outcomes are never retried automatically.
/// </summary>
public sealed class RahkaranReceiptOutboxWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<RahkaranOptions> options,
    ILogger<RahkaranReceiptOutboxWorker> logger,
    RahkaranDevelopmentLog developmentLog, IWebHostEnvironment environment) : BackgroundService
{
    private readonly RahkaranOptions _options = options.Value;

    public static string BuildDocumentNumber(
        string orderNumber,
        long? orderCashPaymentId,
        long? paymentTransactionId,
        long outboxId) =>
        $"CO-{orderNumber}-{(orderCashPaymentId ?? paymentTransactionId ?? outboxId).ToString(CultureInfo.InvariantCulture)}";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (_options.Enabled)
                    await ProcessOneAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogError(ex, "Rahkaran receipt outbox cycle failed.");
            }
            await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);
        }
    }

    public async Task<RahkaranReceiptSyncStatus?> DispatchSpecificAsync(
        long outboxId,
        CancellationToken cancellationToken = default)
    {
        var outcome = await ClaimAndDispatchAsync(outboxId, allowRetryNeedsReview: false, cancellationToken);
        return outcome?.Status;
    }

    public async Task<RahkaranReceiptSyncStatus?> RetryAndDispatchAsync(
        long outboxId,
        CancellationToken cancellationToken = default)
    {
        var outcome = await ClaimAndDispatchAsync(outboxId, allowRetryNeedsReview: true, cancellationToken);
        return outcome?.Status;
    }

    public Task<RahkaranReceiptRetryOutcome?> RetryWithVerificationAsync(
        long outboxId,
        CancellationToken cancellationToken = default,
        bool confirmedInvoiceAbsent = false) =>
        ClaimAndDispatchAsync(outboxId, allowRetryNeedsReview: true, cancellationToken, confirmedInvoiceAbsent);

    private async Task<RahkaranReceiptRetryOutcome?> ClaimAndDispatchAsync(
        long outboxId,
        bool allowRetryNeedsReview,
        CancellationToken cancellationToken,
        bool confirmedInvoiceAbsent = false)
    {
        if (outboxId <= 0)
            throw new ArgumentOutOfRangeException(nameof(outboxId));

        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CakeOrdersDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

            var candidate = allowRetryNeedsReview
                ? await db.RahkaranReceiptOutbox
                    .FromSqlInterpolated($@"SELECT * FROM [RahkaranReceiptOutbox] WITH (UPDLOCK, READPAST, ROWLOCK)
                                            WHERE [Id] = {outboxId} AND [Status] IN ({(int)RahkaranReceiptSyncStatus.Pending}, {(int)RahkaranReceiptSyncStatus.NeedsReview})")
                    .SingleOrDefaultAsync(cancellationToken)
                : await db.RahkaranReceiptOutbox
                    .FromSqlInterpolated($@"SELECT * FROM [RahkaranReceiptOutbox] WITH (UPDLOCK, READPAST, ROWLOCK)
                                            WHERE [Id] = {outboxId} AND [Status] = {(int)RahkaranReceiptSyncStatus.Pending}")
                    .SingleOrDefaultAsync(cancellationToken);

            if (candidate is null)
                return null;
            if (candidate.IsRetailInvoice && candidate.InvoiceSubmissionUncertain &&
                (!confirmedInvoiceAbsent || candidate.Status != RahkaranReceiptSyncStatus.NeedsReview ||
                 !string.IsNullOrWhiteSpace(candidate.RemoteReceiptId) ||
                 !string.IsNullOrWhiteSpace(candidate.RemoteReceiptNumber)))
            {
                return new RahkaranReceiptRetryOutcome(candidate.Status, false, "",
                    "نتیجهٔ ثبت قبلی فاکتور نامشخص است. سند را در راهکاران بررسی کنید.");
            }

            candidate.Status = RahkaranReceiptSyncStatus.Processing;
            candidate.ProcessingStartedAtUtc = DateTime.UtcNow;
            candidate.LastError = null;
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        var alreadyRegistered = await DispatchAsync(outboxId, verifyBeforeSend: allowRetryNeedsReview, cancellationToken);

        await using var resultScope = scopeFactory.CreateAsyncScope();
        var resultDb = resultScope.ServiceProvider.GetRequiredService<CakeOrdersDbContext>();
        var finalRow = await resultDb.RahkaranReceiptOutbox
            .AsNoTracking()
            .Include(x => x.Order)
            .SingleOrDefaultAsync(x => x.Id == outboxId, cancellationToken);

        if (finalRow is null)
            return null;

        var docNo = BuildDocumentNumber(
            finalRow.Order.OrderNumber,
            finalRow.OrderCashPaymentId,
            finalRow.PaymentTransactionId,
            finalRow.Id);

        return new RahkaranReceiptRetryOutcome(
            finalRow.Status,
            alreadyRegistered,
            docNo,
            finalRow.LastError);
    }

    private async Task ProcessOneAsync(CancellationToken ct)
    {
        long? outboxId = null;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CakeOrdersDbContext>();
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            var stale = await db.RahkaranReceiptOutbox
                .Where(x => x.Status == RahkaranReceiptSyncStatus.Processing &&
                            x.ProcessingStartedAtUtc < DateTime.UtcNow.AddMinutes(-10))
                .ToListAsync(ct);

            foreach (var item in stale)
            {
                item.Status = RahkaranReceiptSyncStatus.NeedsReview;
                item.CompletedAtUtc = DateTime.UtcNow;
                item.LastError = "پردازش قبلی بیش از ۱۰ دقیقه بدون نتیجه مانده است؛ برای جلوگیری از ثبت رسید تکراری، بررسی دستی راهکاران الزامی است.";
            }

            var candidate = await db.RahkaranReceiptOutbox
                .FromSqlInterpolated($@"SELECT TOP (1) r.* FROM [RahkaranReceiptOutbox] r WITH (UPDLOCK, READPAST, ROWLOCK)
                              INNER JOIN [Orders] o ON o.[Id] = r.[OrderId]
                              WHERE r.[Status] = 1 AND r.[IsRetailInvoice] = {_options.UseRetailSalesOrderApi}
                                AND (r.[IsRetailInvoice] = 0 OR o.[RahkaranSalesRequestId] IS NOT NULL
                                    OR NOT EXISTS (SELECT 1 FROM [RahkaranSalesRequestOutbox] s
                                        WHERE s.[OrderId] = r.[OrderId] AND s.[Status] IN (1, 2)))
                              ORDER BY r.[CreatedAtUtc], r.[Id]")
                .FirstOrDefaultAsync(ct);

            if (candidate is not null)
            {
                candidate.Status = RahkaranReceiptSyncStatus.Processing;
                candidate.ProcessingStartedAtUtc = DateTime.UtcNow;
                outboxId = candidate.Id;
            }

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        if (outboxId.HasValue)
            await DispatchAsync(outboxId.Value, verifyBeforeSend: false, ct);
    }

    private async Task<bool> DispatchAsync(long outboxId, bool verifyBeforeSend, CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CakeOrdersDbContext>();
        var cashClient = scope.ServiceProvider.GetRequiredService<IRahkaranReceiptClient>();
        var posClient = scope.ServiceProvider.GetRequiredService<IRahkaranDepositReceiptClient>();
        var masterData = scope.ServiceProvider.GetRequiredService<IRahkaranMasterDataClient>();
        var retailClient = scope.ServiceProvider.GetRequiredService<IRahkaranRetailSalesOrderClient>();

        var entry = await db.RahkaranReceiptOutbox
            .Include(x => x.Order)
                .ThenInclude(x => x.Customer)
            .SingleOrDefaultAsync(x => x.Id == outboxId, ct);

        if (entry is null || entry.Status != RahkaranReceiptSyncStatus.Processing)
            return false;

        developmentLog.Write("receipt.dispatch", entry.OrderId, entry.Id, new
        {
            entry.Amount,
            purpose = entry.Purpose.ToString(),
            source = entry.Source.ToString()
        });

        try
        {
            if (entry.IsRetailInvoice)
            {
                await DispatchRetailInvoiceAsync(db, entry, retailClient, ct);
                return false;
            }

            var order = entry.Order;
            var documentNumber = BuildDocumentNumber(
                order.OrderNumber,
                entry.OrderCashPaymentId,
                entry.PaymentTransactionId,
                entry.Id);

            // Mandatory pre-dispatch duplicate verification (local outbox + Rahkaran Retail SalesOrder when linked).
            if (verifyBeforeSend || !string.IsNullOrWhiteSpace(entry.RemoteReceiptId) || !string.IsNullOrWhiteSpace(entry.RemoteReceiptNumber))
            {
                if (!string.IsNullOrWhiteSpace(entry.RemoteReceiptId) || !string.IsNullOrWhiteSpace(entry.RemoteReceiptNumber))
                {
                    entry.Status = RahkaranReceiptSyncStatus.Succeeded;
                    entry.CompletedAtUtc ??= DateTime.UtcNow;
                    entry.ProcessingStartedAtUtc = null;
                    entry.LastError = null;
                    await db.SaveChangesAsync(ct);
                    return true;
                }

                var duplicateOutbox = await db.RahkaranReceiptOutbox
                    .AsNoTracking()
                    .Where(x => x.Id != entry.Id &&
                                x.Status == RahkaranReceiptSyncStatus.Succeeded &&
                                ((entry.OrderCashPaymentId.HasValue && x.OrderCashPaymentId == entry.OrderCashPaymentId) ||
                                 (entry.PaymentTransactionId.HasValue && x.PaymentTransactionId == entry.PaymentTransactionId)))
                    .OrderByDescending(x => x.Id)
                    .FirstOrDefaultAsync(ct);

                if (duplicateOutbox is not null)
                {
                    entry.Status = RahkaranReceiptSyncStatus.Succeeded;
                    entry.RemoteReceiptId = duplicateOutbox.RemoteReceiptId;
                    entry.RemoteReceiptNumber = duplicateOutbox.RemoteReceiptNumber ?? documentNumber;
                    entry.CompletedAtUtc = DateTime.UtcNow;
                    entry.ProcessingStartedAtUtc = null;
                    entry.LastError = null;
                    await db.SaveChangesAsync(ct);
                    return true;
                }

                if (long.TryParse(order.RahkaranSalesRequestId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var remoteSalesOrderId) &&
                    remoteSalesOrderId > 0)
                {
                    var remoteOrder = await retailClient.GetSalesOrderAsync(remoteSalesOrderId, ct);
                    if (remoteOrder.Succeeded && remoteOrder.Order is not null)
                    {
                        var remoteSettlements = (remoteOrder.Order.Receipts ?? [])
                            .Concat(remoteOrder.Order.Payments ?? [])
                            .ToList();

                        var paymentRefs = new List<string> { documentNumber };
                        if (entry.OrderCashPaymentId.HasValue)
                        {
                            var cashRef = await db.OrderCashPayments.AsNoTracking()
                                .Where(x => x.Id == entry.OrderCashPaymentId.Value)
                                .Select(x => x.ReceiptReference)
                                .SingleOrDefaultAsync(ct);
                            if (!string.IsNullOrWhiteSpace(cashRef))
                                paymentRefs.Add(cashRef.Trim());
                        }
                        if (entry.PaymentTransactionId.HasValue)
                        {
                            var posRefs = await db.PaymentTransactions.AsNoTracking()
                                .Where(x => x.Id == entry.PaymentTransactionId.Value)
                                .Select(x => new { x.TraceNumber, x.Rrn })
                                .SingleOrDefaultAsync(ct);
                            if (!string.IsNullOrWhiteSpace(posRefs?.TraceNumber))
                                paymentRefs.Add(posRefs.TraceNumber.Trim());
                            if (!string.IsNullOrWhiteSpace(posRefs?.Rrn))
                                paymentRefs.Add(posRefs.Rrn.Trim());
                        }

                        var alreadyInRetail = remoteSettlements.Any(s =>
                            !string.IsNullOrWhiteSpace(s.Description) &&
                            paymentRefs.Any(r => s.Description.Contains(r, StringComparison.OrdinalIgnoreCase)));

                        if (!alreadyInRetail)
                        {
                            var priorSucceededSum = await db.RahkaranReceiptOutbox
                                .AsNoTracking()
                                .Where(x => x.OrderId == order.Id &&
                                            x.Id != entry.Id &&
                                            x.Status == RahkaranReceiptSyncStatus.Succeeded)
                                .SumAsync(x => (decimal?)x.Amount, ct) ?? 0m;

                            var remoteTotalSettled = remoteSettlements.Sum(s => s.Amount);
                            if (remoteTotalSettled >= priorSucceededSum + entry.Amount &&
                                remoteSettlements.Any(s => Math.Abs(s.Amount - entry.Amount) < 1m))
                            {
                                alreadyInRetail = true;
                            }
                        }

                        if (alreadyInRetail)
                        {
                            entry.Status = RahkaranReceiptSyncStatus.Succeeded;
                            entry.RemoteReceiptId = order.RahkaranSalesRequestId;
                            entry.RemoteReceiptNumber = documentNumber;
                            entry.CompletedAtUtc = DateTime.UtcNow;
                            entry.ProcessingStartedAtUtc = null;
                            entry.LastError = null;
                            await db.SaveChangesAsync(ct);
                            return true;
                        }
                    }
                }
            }

            var customer = order.Customer
                ?? throw new InvalidOperationException("مشتری داخلی سفارش به یک رکورد مشتری متصل نیست؛ ابتدا اطلاعات مشتریان راهکاران را همگام‌سازی و سفارش را بررسی کنید.");

            var storedCustomerId = customer.RahkaranCustomerId;
            if (!long.TryParse(storedCustomerId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var customerId) || customerId <= 0)
                throw new InvalidOperationException("مشتری سفارش به مشتری راهکاران متصل نیست؛ پس از تکمیل شناسه مشتری می‌توان رسید را دوباره بررسی کرد.");

            if (string.IsNullOrWhiteSpace(customer.RahkaranDLCode))
            {
                try
                {
                    var fromDate = new DateTimeOffset(1900, 1, 1, 0, 0, 0, TimeSpan.Zero);
                    var changes = await masterData.GetCustomerChangesAsync(fromDate, DateTimeOffset.UtcNow, customerId, 1, 100, ct);
                    var matched = changes.FirstOrDefault(x => x.Id == customerId) ?? changes.FirstOrDefault();

                    if (matched is null || string.IsNullOrWhiteSpace(matched.DLCode))
                    {
                        var list = await masterData.GetCustomersAsync(ct);
                        var fromList = list.FirstOrDefault(x => x.Id == customerId);
                        if (fromList is not null && !string.IsNullOrWhiteSpace(fromList.DLCode))
                            matched = fromList;
                    }

                    if (matched is not null && !string.IsNullOrWhiteSpace(matched.DLCode))
                    {
                        customer.RahkaranDLCode = matched.DLCode.Trim();
                        customer.LastRahkaranSyncAtUtc = DateTime.UtcNow;
                        customer.UpdatedAtUtc = DateTime.UtcNow;
                    }
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Could not auto-fetch DLCode for customer {CustomerId} while dispatching receipt {OutboxId}.", customerId, outboxId);
                }
            }

            if (string.IsNullOrWhiteSpace(customer.RahkaranDLCode))
            {
                throw new InvalidOperationException(_options.UseRetailSalesOrderApi
                    ? "مشتری در حالت Retail فاقد کد تفصیلی مالی (DLCode) در راهکاران است؛ ثبت رسید جداگانه در خزانه‌داری نیاز به کد تفصیلی مشتری و تکمیل تنظیمات خزانه‌داری دارد."
                    : "کد تفصیلی مشتری در پایگاه داده CakeOrders و پاسخ راهکاران موجود نیست؛ کد تفصیلی را در پروفایل مشتری راهکاران بررسی کنید.");
            }

            order.RahkaranCustomerId = customerId.ToString(CultureInfo.InvariantCulture);

            var settings = await db.RahkaranIntegrationSettings.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == 1, ct)
                ?? throw new InvalidOperationException("تنظیمات مالی راهکاران ثبت نشده است.");

            if (settings.BranchId is not > 0 || settings.CashId is not > 0)
                throw new InvalidOperationException("شناسه شعبه و صندوق راهکاران باید در تنظیمات ثبت شود.");

            var customerCode = customer.RahkaranDLCode.Trim();
            var localDate = new DateTimeOffset(DateTime.SpecifyKind(entry.CreatedAtUtc, DateTimeKind.Utc))
                .ToOffset(TimeSpan.FromHours(3.5));

            var isSettlement = entry.Purpose == PaymentPurpose.Settlement;
            var paymentPurposeTitle = isSettlement ? "تسویه" : "بیعانه";
            var description = $"دریافت {paymentPurposeTitle} سفارش {order.OrderNumber} - {(entry.Source == RahkaranReceiptSource.Cash ? "نقدی" : "کارت‌خوان")}";

            var cashOperationId = isSettlement
                ? settings.SettlementCashAccountingOperationId
                : settings.CashAccountingOperationId;
            var cashFlowFactorId = isSettlement
                ? settings.SettlementCashFlowFactorId
                : settings.CashFlowFactorId;

            var posBankAccountId = isSettlement
                ? settings.SettlementPosBankAccountId
                : settings.PosBankAccountId;
            var posOperationId = isSettlement
                ? settings.SettlementPosAccountingOperationId
                : settings.PosAccountingOperationId;
            var posCashFlowFactorId = isSettlement
                ? settings.SettlementPosCashFlowFactorId
                : settings.PosCashFlowFactorId;

            RahkaranReceiptResult result;
            if (entry.Source == RahkaranReceiptSource.Cash)
            {
                if (cashOperationId is not > 0 || cashFlowFactorId is not > 0)
                    throw new InvalidOperationException($"عملیات حسابداری و عامل گردش نقدینگی دریافت نقدی {paymentPurposeTitle} در تنظیمات راهکاران تکمیل نشده است.");

                result = await cashClient.RegisterCashReceiptAsync(_options.ServiceBaseUrl,
                    new RahkaranCashReceiptRequest
                    {
                        BranchID = settings.BranchId.Value,
                        CashID = settings.CashId.Value,
                        CounterPartDLCode = customerCode,
                        Date = localDate,
                        Description = description,
                        Description_En = $"{(isSettlement ? "Settlement" : "Deposit")} for order {order.OrderNumber} - Cash",
                        IsApproved = true,
                        Number = documentNumber,
                        ReceiptCashMoneys =
                        [
                            new RahkaranCashReceiptItem
                            {
                                AccountingOperationID = cashOperationId.Value,
                                Amount = entry.Amount,
                                CashFlowFactorID = cashFlowFactorId.Value,
                                CounterPartDLCode = customerCode,
                                Description = description,
                                Description_En = $"{(isSettlement ? "Settlement" : "Deposit")} for order {order.OrderNumber}"
                            }
                        ]
                    }, ct);
            }
            else if (entry.Source == RahkaranReceiptSource.PointOfSale)
            {
                if (posBankAccountId is not > 0 ||
                    posOperationId is not > 0 ||
                    posCashFlowFactorId is not > 0)
                {
                    throw new InvalidOperationException(
                        $"حساب بانکی، عملیات حسابداری و عامل گردش نقدینگی کارت‌خوان {paymentPurposeTitle} باید در تنظیمات راهکاران تکمیل شوند.");
                }

                result = await posClient.RegisterDepositReceiptAsync(_options.ServiceBaseUrl,
                    new RahkaranDepositReceiptRequest
                    {
                        BranchID = settings.BranchId.Value,
                        CashID = settings.CashId.Value,
                        CounterPartDLCode = customerCode,
                        Date = localDate,
                        Description = description,
                        Description_En = $"{(isSettlement ? "Settlement" : "Deposit")} for order {order.OrderNumber} - POS",
                        IsApproved = true,
                        Number = documentNumber,
                        ReceiptDeposits =
                        [
                            new RahkaranDepositReceiptItem
                            {
                                AccountingOperationID = posOperationId.Value,
                                Amount = entry.Amount,
                                BankAccountID = posBankAccountId.Value,
                                CashFlowFactorID = posCashFlowFactorId.Value,
                                CounterPartDLCode = customerCode,
                                Date = localDate,
                                Description = description,
                                Description_En = $"Payment for order {order.OrderNumber}",
                                Number = documentNumber
                            }
                        ]
                    }, ct);
            }
            else
            {
                throw new InvalidOperationException("روش دریافت وجه در صف راهکاران معتبر نیست.");
            }

            developmentLog.Write("receipt.response", entry.OrderId, entry.Id, new
            {
                result.Succeeded,
                hasReceiptId = result.ReceiptId is > 0,
                reason = RahkaranDevelopmentLog.ClassifyError(result.Error)
            });
            if (!result.Succeeded || result.ReceiptId is not > 0)
            {
                var errMsg = result.Error ?? "پاسخ راهکاران برای ثبت رسید معتبر نبود؛ ارسال مجدد خودکار انجام نمی‌شود.";
                if (errMsg.Contains("تکراری", StringComparison.Ordinal) ||
                    errMsg.Contains("موجود است", StringComparison.Ordinal) ||
                    errMsg.Contains("قبلا", StringComparison.Ordinal) ||
                    errMsg.Contains("قبلاً", StringComparison.Ordinal) ||
                    errMsg.Contains("duplicate", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException($"شماره رسید «{documentNumber}» قبلاً در راهکاران ثبت شده است ({errMsg}).");
                }
                throw new InvalidOperationException(errMsg);
            }

            entry.Status = RahkaranReceiptSyncStatus.Succeeded;
            entry.RemoteReceiptId = result.ReceiptId.Value.ToString(CultureInfo.InvariantCulture);
            entry.RemoteReceiptNumber = string.IsNullOrWhiteSpace(result.ReceiptNumber) ? documentNumber : result.ReceiptNumber;
            entry.CompletedAtUtc = DateTime.UtcNow;
            entry.ProcessingStartedAtUtc = null;
            entry.LastError = null;
            await db.SaveChangesAsync(ct);
            return false;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            entry.Status = RahkaranReceiptSyncStatus.NeedsReview;
            entry.CompletedAtUtc = DateTime.UtcNow;
            entry.ProcessingStartedAtUtc = null;
            entry.LastError = "پردازش هنگام توقف برنامه قطع شد؛ نتیجه سمت راهکاران نامشخص است و باید دستی بررسی شود.";
            await db.SaveChangesAsync(CancellationToken.None);
            throw;
        }
        catch (Exception ex)
        {
            developmentLog.Write("receipt.failed", entry.OrderId, entry.Id, new
            {
                errorType = ex.GetType().Name,
                reason = RahkaranDevelopmentLog.ClassifyError(ex.Message)
            });
            logger.LogWarning(ex, "Rahkaran receipt outbox {OutboxId} requires review.", outboxId);
            entry.Status = RahkaranReceiptSyncStatus.NeedsReview;
            entry.CompletedAtUtc = DateTime.UtcNow;
            entry.ProcessingStartedAtUtc = null;
            entry.LastError = ex.Message.Length <= 2000 ? ex.Message : ex.Message[..2000];
            await db.SaveChangesAsync(ct);
            return false;
        }
    }
    private async Task DispatchRetailInvoiceAsync(CakeOrdersDbContext db, RahkaranReceiptOutbox entry,
        IRahkaranRetailSalesOrderClient client, CancellationToken ct)
    {
        var order = entry.Order;
        if (!_options.Enabled || !_options.UseRetailSalesOrderApi ||
            order.Status is OrderStatus.Cancelled or OrderStatus.Rejected || order.RemainingAmount > 0)
            throw new InvalidOperationException("صدور فاکتور خرده‌فروشی برای وضعیت فعلی سفارش امکان‌پذیر نیست.");

        if (!long.TryParse(order.RahkaranSalesRequestId, out var remoteId) || remoteId <= 0)
            throw new InvalidOperationException("فروش خرده‌فروشی هنوز شناسهٔ راهکاران ندارد. ابتدا فروش مبنا را ارسال یا بررسی کنید.");

        // Preserve the attempts created by earlier development versions during upgrades.
        var priorAttempt = Path.Combine(environment.ContentRootPath, "App_Data", "retail-invoice-pilots", $"{order.Id}-{remoteId}.jsonl");
        if (File.Exists(priorAttempt) || await db.RahkaranReceiptOutbox.AsNoTracking().AnyAsync(x =>
                x.OrderId == order.Id && x.Id != entry.Id && x.Purpose == PaymentPurpose.Settlement, ct))
            throw new InvalidOperationException("برای این سفارش سابقهٔ ثبت تسویه وجود دارد. فاکتور و دریافت‌های قبلی را در راهکاران بررسی کنید.");

        var cash = await db.OrderCashPayments.AsNoTracking().Where(x => x.OrderId == order.Id &&
            x.Purpose == PaymentPurpose.Settlement && x.Method == ManualPaymentMethod.Cash)
            .SumAsync(x => x.Amount, ct);
        var pos = await db.PaymentTransactions.AsNoTracking().Include(x => x.PosTerminal)
            .Where(x => x.OrderId == order.Id && x.Purpose == PaymentPurpose.Settlement &&
                x.Status == PaymentTransactionStatus.Succeeded)
            .OrderBy(x => x.Id).ToListAsync(ct);
        var settlementAmount = cash + pos.Sum(x => x.Amount);
        if (settlementAmount <= 0 || settlementAmount != entry.Amount ||
            settlementAmount != order.PaidAmount - order.DepositAmount)
            throw new InvalidOperationException("مانده شامل پرداختی است که نگاشت خرده‌فروشی ندارد یا با سوابق دریافت تطبیق ندارد.");

        var booking = (await client.GetSalesOrderAsync(remoteId, ct)).Order;
        if (booking is null || (booking.Receipts?.Sum(x => x.Amount) ?? 0) != order.DepositAmount ||
            booking.Payments?.Any(x => x.Amount != 0) == true)
            throw new InvalidOperationException("بیعانه یا پرداخت‌های ثبت‌شده در راهکاران با سوابق سفارش مطابقت ندارند.");

        var result = await client.ReadInvoiceBaseItemsAsync(remoteId, ct);
        if (InvoiceNumber(result, "orderStatus") != 2)
            throw new InvalidOperationException("سفارش مبنا برای صدور فاکتور باز نیست. فاکتورهای موجود را بررسی کنید.");
        if (!result.TryGetProperty("items", out var items) || items.ValueKind != System.Text.Json.JsonValueKind.Array)
            throw new InvalidOperationException("راهکاران فهرست اقلام مبنای فاکتور را برنگرداند.");

        var lines = items.EnumerateArray().Where(x => InvoiceNumber(x, "salesOrderId") == remoteId)
            .Select(x => new
            {
                referenceId = InvoiceNumber(x, "salesOrderItemId"),
                quantity = InvoiceNumber(x, "remainingQuantity"),
                productId = InvoiceNumber(x, "productId"),
                unitId = InvoiceNumber(x, "unitId"),
                inventoryId = InvoiceNumber(x, "inventoryId"),
                customerId = InvoiceNumber(x, "customerId"),
                currencyId = InvoiceNumber(x, "currencyId"),
                salesAreaId = InvoiceNumber(x, "salesAreaId"),
                settlementPolicyId = InvoiceNumber(x, "settlementPolicyId"),
                netPrice = InvoiceNumber(x, "netPrice"),
                fee = InvoiceNumber(x, "fee")
            }).ToList();
        var first = lines.FirstOrDefault();
        if (first is null || lines.Any(x => x.referenceId is null or <= 0 || x.quantity is null or <= 0 ||
            x.productId is null or <= 0 || x.unitId is null or <= 0 || x.fee is null or < 0 ||
            x.customerId != first.customerId || x.currencyId != first.currencyId ||
            x.salesAreaId != first.salesAreaId || x.inventoryId != first.inventoryId) ||
            first.customerId is null or <= 0 || first.salesAreaId is null or <= 0 ||
            first.inventoryId is null or <= 0 || first.currencyId is null or <= 0)
            throw new InvalidOperationException("اقلام مانده با ارجاع‌های لازم برای همین سفارش در پاسخ راهکاران پیدا نشد.");

        var useDiscountedFee = order.Discount > 0;
        if (useDiscountedFee &&
            (booking.NetPrice != order.FinalAmount || lines.Any(x => x.netPrice is null or < 0) ||
             lines.Sum(x => x.netPrice) != order.FinalAmount))
            throw new InvalidOperationException("قیمت خالص اقلام راهکاران با تخفیف ثبت‌شدهٔ سفارش تطبیق ندارد.");

        var document = new
        {
            id = 0, documentPatternId = _options.RetailInvoicePatternId, documentType = 1,
            first.customerId, first.currencyId, first.salesAreaId, first.inventoryId,
            settlementPolicyId = first.settlementPolicyId ?? _options.RetailSettlementPolicyId,
            status = 1, policies = Array.Empty<object>(),
            data = new { loyaltyProgramID = _options.RetailLoyaltyProgramId, discountCards = Array.Empty<object>() },
            items = lines.Select(x => new
            {
                id = 0, x.referenceId, referenceType = 1,
                x.productId, x.unitId, x.quantity, x.inventoryId,
                fee = useDiscountedFee ? Math.Round(x.netPrice!.Value / x.quantity!.Value, 6, MidpointRounding.AwayFromZero) : x.fee,
                price = useDiscountedFee ? x.netPrice : x.quantity * x.fee,
                policies = Array.Empty<object>(), toppings = Array.Empty<object>()
            }).ToArray()
        };
        var calculated = await client.PreviewInvoiceAsync(document, ct);
        if (!calculated.TryGetProperty("items", out var calculatedItems) ||
            calculatedItems.ValueKind != System.Text.Json.JsonValueKind.Array ||
            calculatedItems.EnumerateArray().Any(item => InvoiceNumber(item, "referenceType") != 1) ||
            !lines.Select(x => x.referenceId).Order()
                .SequenceEqual(calculatedItems.EnumerateArray().Select(x => InvoiceNumber(x, "referenceId")).Order()))
            throw new InvalidOperationException("راهکاران ارجاع اقلام سفارش را در پیش‌نمایش حفظ نکرد.");

        var net = InvoiceNumber(calculated, "netPrice");

        if (net != booking.NetPrice || net != order.PaidAmount || settlementAmount != net - order.DepositAmount)
            throw new InvalidOperationException("خالص فاکتور، خالص سفارش راهکاران و مجموع دریافتی تطبیق ندارند.");

        if (!calculated.TryGetProperty("settlmentPolicyMethods", out var groups) ||
            groups.ValueKind != System.Text.Json.JsonValueKind.Array)
            throw new InvalidOperationException("راهکاران روش‌های تسویهٔ فاکتور را برنگرداند.");

        var methods = groups.EnumerateArray()
            .Where(x => x.TryGetProperty("settlementMethods", out var methods) &&
                        methods.ValueKind == System.Text.Json.JsonValueKind.Array)
            .SelectMany(x => x.GetProperty("settlementMethods").EnumerateArray()).ToArray();
        var consumedPrePayment = methods.Where(x => Nature(x) == "PrePayment")
            .Sum(x => InvoiceNumber(x, "amount") ?? 0);
        if (consumedPrePayment != order.DepositAmount ||
            (cash > 0 && !methods.Any(x => Nature(x) == "Cash")) ||
            (pos.Count > 0 && !methods.Any(x => Nature(x) == "EReceipt")))
            throw new InvalidOperationException("راهکاران اعمال کل بیعانه یا روش دریافت مانده را تأیید نکرد.");

        var receipts = new List<RahkaranRetailReceipt>();
        if (consumedPrePayment > 0)
            receipts.Add(new RahkaranRetailReceipt { Key = "PrePayment", Amount = consumedPrePayment });
        if (cash > 0)
            receipts.Add(new RahkaranRetailReceipt { Key = "Cash", Amount = cash });
        if (pos.Count > 0)
        {
            var bankAccountId = await db.RahkaranIntegrationSettings.AsNoTracking().Where(x => x.Id == 1)
                .Select(x => x.SettlementPosBankAccountId).SingleOrDefaultAsync(ct);
            if (bankAccountId is not > 0 || _options.RetailEPaymentBankId <= 0)
                throw new InvalidOperationException("حساب بانکی تسویهٔ کارت‌خوان در تنظیمات راهکاران تکمیل نشده است.");

            foreach (var payment in pos)
            {
                var terminalCode = payment.PosTerminal?.TerminalCode?.Trim();
                if (string.IsNullOrWhiteSpace(terminalCode))
                    throw new InvalidOperationException(
                        $"شناسهٔ پایانهٔ دستگاه «{payment.PosTerminal?.Name}» ثبت نشده است. در مدیریت دستگاه‌های کارت‌خوان، شناسهٔ پایانه را از روی رسید وارد کنید.");

                if (string.IsNullOrWhiteSpace(payment.TraceNumber))
                    throw new InvalidOperationException($"شمارهٔ پیگیری تراکنش کارت‌خوان {payment.Id} در پاسخ دستگاه ثبت نشده است.");

                if (string.IsNullOrWhiteSpace(payment.Rrn))
                    throw new InvalidOperationException($"شمارهٔ مرجع بانکی (RRN) تراکنش کارت‌خوان {payment.Id} در پاسخ دستگاه ثبت نشده است.");

                receipts.Add(new RahkaranRetailReceipt
                {
                    Key = "EReceipt",
                    Amount = payment.Amount,
                    Attr =
                    [
                        new() { Key = "bankId", Value = _options.RetailEPaymentBankId.ToString(CultureInfo.InvariantCulture) },
                        new() { Key = "bankAccountId", Value = bankAccountId.Value.ToString(CultureInfo.InvariantCulture) },
                        new() { Key = "type", Value = _options.RetailEReceiptType.ToString(CultureInfo.InvariantCulture) },
                        new() { Key = "date", Value = new DateTimeOffset(DateTime.SpecifyKind(
                            payment.CompletedAtUtc ?? payment.CreatedAtUtc, DateTimeKind.Utc))
                            .ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture) },
                        new() { Key = "trackingNumber", Value = payment.TraceNumber },
                        new() { Key = "transactionNumber", Value = payment.Rrn },
                        new() { Key = "terminalNumber", Value = terminalCode }
                    ]
                });
            }
        }

        entry.InvoiceSubmissionUncertain = true;
        await db.SaveChangesAsync(ct);
        var saved = await client.SaveSettlementInvoiceAsync(calculated, receipts, ct);
        developmentLog.Write("retail.invoice.response", order.Id, entry.Id, new
        {
            remoteId, settlementAmount, consumedPrePayment, saved.Succeeded, saved.SalesOrderId,
            saved.HttpStatusCode, saved.BusinessSucceeded, saved.ResponseShape
        });

        if (!saved.Succeeded || string.IsNullOrWhiteSpace(saved.SalesOrderId))
        {
            entry.RemoteReceiptId = saved.SalesOrderId;
            entry.RemoteReceiptNumber = saved.SalesOrderNumber;
            // Keep the duplicate guard when the response contains evidence of a document.
            if (saved.BusinessSucceeded == false && saved.SalesOrderId is null && saved.SalesOrderNumber is null)
                entry.InvoiceSubmissionUncertain = false;
            var detail = string.IsNullOrWhiteSpace(saved.Error)
                ? "پاسخ راهکاران جزئیات خطا یا شناسهٔ قابل تأیید فاکتور نداشت."
                : saved.Error;
            throw new InvalidOperationException($"ثبت فاکتور فروش مبنای {remoteId} تأیید نشد (HTTP {saved.HttpStatusCode}). {detail}");
        }

        entry.RemoteReceiptId = saved.SalesOrderId;
        entry.RemoteReceiptNumber = saved.SalesOrderNumber;
        await db.SaveChangesAsync(ct);

        if (!long.TryParse(saved.SalesOrderId, out var invoiceId) || invoiceId <= 0)
            throw new InvalidOperationException("راهکاران شناسهٔ قابل استعلام برای فاکتور برنگرداند.");

        var registeredInvoice = await client.ReadRegisteredInvoiceAsync(invoiceId, ct);
        if (InvoiceNumber(registeredInvoice, "NetPrice") != net ||
            InvoiceNumber(registeredInvoice, "CustomerSettlementRef") is null or <= 0 ||
            !registeredInvoice.TryGetProperty("RmsInvoiceItems", out var registeredItems) ||
            registeredItems.ValueKind != System.Text.Json.JsonValueKind.Array ||
            !lines.Select(x => x.referenceId).Order()
                .SequenceEqual(registeredItems.EnumerateArray().Select(x => InvoiceNumber(x, "ReferenceRef")).Order()))
            throw new InvalidOperationException("فاکتور ایجاد شده است. اتصال سند دریافت و مبنای اقلام را در راهکاران بررسی کنید.");

        entry.InvoiceSubmissionUncertain = false;
        entry.CompletedAtUtc = DateTime.UtcNow;
        entry.ProcessingStartedAtUtc = null;
        entry.LastError = null;
        entry.Status = RahkaranReceiptSyncStatus.Succeeded;
        await db.SaveChangesAsync(ct);

        static string? Nature(System.Text.Json.JsonElement item) =>
            item.TryGetProperty("natureKey", out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String
                ? value.GetString() : null;
    }

    private static decimal? InvoiceNumber(System.Text.Json.JsonElement element, string name)
    {
        if (element.ValueKind != System.Text.Json.JsonValueKind.Object ||
            !element.TryGetProperty(name, out var property))
            return null;

        return decimal.TryParse(property.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

}
