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
/// Posts one FIN receipt for every successfully recorded payment.
/// Ambiguous outcomes are never retried automatically.
/// </summary>
public sealed class RahkaranReceiptOutboxWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<RahkaranOptions> options,
    ILogger<RahkaranReceiptOutboxWorker> logger,
    RahkaranDevelopmentLog developmentLog) : BackgroundService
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
                if (_options.Enabled && !_options.UseRetailSalesOrderApi)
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
        CancellationToken cancellationToken = default) =>
        ClaimAndDispatchAsync(outboxId, allowRetryNeedsReview: true, cancellationToken);

    private async Task<RahkaranReceiptRetryOutcome?> ClaimAndDispatchAsync(
        long outboxId,
        bool allowRetryNeedsReview,
        CancellationToken cancellationToken)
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
                .FromSqlRaw(@"SELECT TOP (1) * FROM [RahkaranReceiptOutbox] WITH (UPDLOCK, READPAST, ROWLOCK)
                              WHERE [Status] = 1
                              ORDER BY [CreatedAtUtc], [Id]")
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

            var englishDescription = $"{(isSettlement ? "Settlement" : "Deposit")} for order {order.OrderNumber}";
            if (isSettlement)
            {
                var salesNumber = await db.RahkaranSalesRequestOutbox.AsNoTracking()
                    .Where(x => x.OrderId == order.Id && x.Status == RahkaranSalesRequestSyncStatus.Succeeded)
                    .Select(x => x.RemoteSalesRequestNumber)
                    .FirstOrDefaultAsync(ct);
                if (!string.IsNullOrWhiteSpace(salesNumber))
                {
                    description += $" | شماره فروش راهکاران: {salesNumber}";
                    englishDescription += $" | Rahkaran sales no. {salesNumber}";
                }
                else if (!string.IsNullOrWhiteSpace(order.RahkaranSalesRequestId))
                {
                    description += $" | شناسه فروش راهکاران: {order.RahkaranSalesRequestId}";
                    englishDescription += $" | Rahkaran sales ID {order.RahkaranSalesRequestId}";
                }
            }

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
                        Description_En = $"{englishDescription} - Cash",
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
                                Description_En = englishDescription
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
                        Description_En = $"{englishDescription} - POS",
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
                                Description_En = isSettlement ? englishDescription : $"Payment for order {order.OrderNumber}",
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
}
