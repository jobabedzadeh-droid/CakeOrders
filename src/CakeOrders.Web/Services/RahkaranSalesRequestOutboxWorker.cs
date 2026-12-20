using System.Text;
using System.Globalization;
using CakeOrders.Domain.Entities;
using CakeOrders.Infrastructure.Data;
using CakeOrders.Infrastructure.Rahkaran;
using CakeOrders.Web.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CakeOrders.Web.Services;

public sealed class RahkaranSalesRequestOutboxWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<RahkaranOptions> options,
    ILogger<RahkaranSalesRequestOutboxWorker> logger,
    RahkaranDevelopmentLog developmentLog) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan StaleProcessingTimeout = TimeSpan.FromMinutes(10);
    private readonly RahkaranOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled || !_options.SalesRequestDispatchEnabled)
        {
            logger.LogInformation("Rahkaran sales request dispatcher is disabled (Enabled={Enabled}, SalesRequestDispatchEnabled={DispatchEnabled}).",
                _options.Enabled, _options.SalesRequestDispatchEnabled);
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessNextAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Unexpected error while polling Rahkaran sales request outbox.");
            }

            await Task.Delay(PollInterval, stoppingToken);
        }
    }

    private async Task ProcessNextAsync(CancellationToken ct)
    {
        long? outboxId = null;

        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CakeOrdersDbContext>();
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            var staleBefore = DateTime.UtcNow - StaleProcessingTimeout;
            var stale = await db.RahkaranSalesRequestOutbox
                .Where(x => x.Status == RahkaranSalesRequestSyncStatus.Processing &&
                            x.ProcessingStartedAtUtc != null &&
                            x.ProcessingStartedAtUtc < staleBefore)
                .ToListAsync(ct);

            foreach (var item in stale)
            {
                item.Status = RahkaranSalesRequestSyncStatus.NeedsReview;
                item.ProcessingStartedAtUtc = null;
                item.CompletedAtUtc = DateTime.UtcNow;
                item.LastError = "پردازش بیش از حد مجاز در وضعیت در حال اجرا ماند؛ وضعیت سمت راهکاران باید پیش از ارسال مجدد بررسی شود.";
            }

            // A manually confirmed order may still have an outstanding deposit.
            // Dispatch only when no deposit was requested or the requested deposit is fully received.
            // In Retail API mode (saveSalesOrder), deposit receipts are embedded inside the Retail request,
            // so dispatch does not wait for separate FIN RahkaranReceiptOutbox rows.
            RahkaranSalesRequestOutbox? candidate;
            if (_options.UseRetailSalesOrderApi)
            {
                candidate = await db.RahkaranSalesRequestOutbox
                    .FromSqlRaw(@"SELECT TOP (1) o.*
                                  FROM [RahkaranSalesRequestOutbox] o WITH (UPDLOCK, READPAST, ROWLOCK)
                                  INNER JOIN [Orders] ord ON ord.[Id] = o.[OrderId]
                                  WHERE o.[Status] = 1
                                    AND (o.[NextAttemptAtUtc] IS NULL OR o.[NextAttemptAtUtc] <= SYSUTCDATETIME())
                                    AND (ord.[RequestedDepositAmount] <= 0 OR ord.[DepositAmount] >= ord.[RequestedDepositAmount])
                                  ORDER BY o.[CreatedAtUtc], o.[Id]")
                    .FirstOrDefaultAsync(ct);
            }
            else
            {
                candidate = await db.RahkaranSalesRequestOutbox
                    .FromSqlInterpolated($@"SELECT TOP (1) o.*
                                  FROM [RahkaranSalesRequestOutbox] o WITH (UPDLOCK, READPAST, ROWLOCK)
                                  INNER JOIN [Orders] ord ON ord.[Id] = o.[OrderId]
                                  WHERE o.[Status] = 1
                                    AND (o.[NextAttemptAtUtc] IS NULL OR o.[NextAttemptAtUtc] <= SYSUTCDATETIME())
                                    AND (
                                        ord.[RequestedDepositAmount] <= 0
                                        OR (
                                            ord.[DepositAmount] >= ord.[RequestedDepositAmount]
                                            AND (
                                                EXISTS (
                                                    SELECT 1 FROM [OrderCashPayments] manual
                                                    WHERE manual.[OrderId] = ord.[Id]
                                                        AND manual.[Purpose] = {(int)PaymentPurpose.Deposit}
                                                        AND manual.[Method] <> {(int)ManualPaymentMethod.Cash}
                                                )
                                                OR (
                                                    EXISTS (
                                                        SELECT 1
                                                        FROM [RahkaranReceiptOutbox] r
                                                        LEFT JOIN [OrderCashPayments] cp
                                                            ON cp.[Id] = r.[OrderCashPaymentId]
                                                        LEFT JOIN [PaymentTransactions] pt
                                                            ON pt.[Id] = r.[PaymentTransactionId]
                                                        WHERE r.[OrderId] = ord.[Id]
                                                          AND (
                                                              (r.[OrderCashPaymentId] IS NOT NULL AND cp.[Purpose] = 1)
                                                              OR
                                                              (r.[PaymentTransactionId] IS NOT NULL AND pt.[Purpose] = 1)
                                                          )
                                                    )
                                                    AND NOT EXISTS (
                                                        SELECT 1
                                                        FROM [RahkaranReceiptOutbox] r
                                                        LEFT JOIN [OrderCashPayments] cp
                                                            ON cp.[Id] = r.[OrderCashPaymentId]
                                                        LEFT JOIN [PaymentTransactions] pt
                                                            ON pt.[Id] = r.[PaymentTransactionId]
                                                        WHERE r.[OrderId] = ord.[Id]
                                                          AND (
                                                              (r.[OrderCashPaymentId] IS NOT NULL AND cp.[Purpose] = 1)
                                                              OR
                                                              (r.[PaymentTransactionId] IS NOT NULL AND pt.[Purpose] = 1)
                                                          )
                                                          AND r.[Status] <> 3
                                                    )
                                                )
                                            )
                                        )
                                    )
                                  ORDER BY o.[CreatedAtUtc], o.[Id]")
                    .FirstOrDefaultAsync(ct);
            }

            if (candidate is not null)
            {
                candidate.Status = RahkaranSalesRequestSyncStatus.Processing;
                candidate.AttemptCount++;
                candidate.ProcessingStartedAtUtc = DateTime.UtcNow;
                candidate.LastAttemptAtUtc = DateTime.UtcNow;
                candidate.LastError = null;
                outboxId = candidate.Id;
            }

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        if (outboxId.HasValue)
            await DispatchAsync(outboxId.Value, ct);
    }

    private async Task DispatchAsync(long outboxId, CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CakeOrdersDbContext>();
        var masterData = scope.ServiceProvider.GetRequiredService<IRahkaranMasterDataClient>();
        var legacyClient = scope.ServiceProvider.GetRequiredService<IRahkaranSalesRequestClient>();
        var retailClient = scope.ServiceProvider.GetRequiredService<IRahkaranRetailSalesOrderClient>();

        var entry = await db.RahkaranSalesRequestOutbox
            .Include(x => x.Order)
                .ThenInclude(x => x.Customer)
            .SingleOrDefaultAsync(x => x.Id == outboxId, ct);

        if (entry is null || entry.Status != RahkaranSalesRequestSyncStatus.Processing) return;

        developmentLog.Write("sales.dispatch", entry.OrderId, entry.Id, new
        {
            entry.AttemptCount,
            retail = _options.UseRetailSalesOrderApi
        });

        try
        {
            var order = entry.Order;
            if (order.Status is OrderStatus.Cancelled or OrderStatus.Rejected ||
                (order.Status == OrderStatus.PendingReview && !order.PayAtRahkaranCashier))
                throw new InvalidOperationException("درخواست فروش فقط برای سفارش تأییدشده یا ارسال‌شده به کارگاه مجاز است.");

            if (order.PayAtRahkaranCashier &&
                (!_options.UseRetailSalesOrderApi || order.RequestedDepositAmount != 0 || order.PaidAmount != 0 || order.DepositAmount != 0))
                throw new InvalidOperationException("ارسال سفارش صندوق فقط در حالت خرده‌فروشی و بدون دریافت وجه امکان‌پذیر است.");

            if (await db.OrderCashPayments.AsNoTracking().AnyAsync(x =>
                    x.OrderId == order.Id && x.Purpose == PaymentPurpose.Deposit &&
                    x.Method != ManualPaymentMethod.Cash, ct))
            {
                throw new InvalidOperationException(
                    "این سفارش بیعانهٔ کارت‌خوان سیار یا کارت‌به‌کارت دارد. وضعیت فروش و رسیدهای آن را در راهکاران بررسی و دستی تکمیل کنید.");
            }

            var settings = await db.RahkaranIntegrationSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == 1, ct)
                ?? throw new InvalidOperationException("تنظیمات اتصال راهکاران هنوز در سیستم ثبت نشده است.");

            var localCustomer = order.Customer;
            if (localCustomer is null && !_options.UseRetailSalesOrderApi)
                throw new InvalidOperationException("پرونده مشتری داخلی به سفارش متصل نیست؛ ارسال درخواست فروش متوقف شد.");

            if (localCustomer is not null && !string.IsNullOrWhiteSpace(localCustomer.RahkaranCustomerId))
            {
                if (!string.IsNullOrWhiteSpace(order.RahkaranCustomerId) &&
                    !string.Equals(order.RahkaranCustomerId, localCustomer.RahkaranCustomerId, StringComparison.Ordinal))
                    throw new InvalidOperationException("شناسه مشتری راهکاران در سفارش با پرونده مشتری داخلی مغایرت دارد.");

                order.RahkaranCustomerId = localCustomer.RahkaranCustomerId;
            }
            else if (string.IsNullOrWhiteSpace(order.RahkaranCustomerId))
            {
                if (!_options.UseRetailSalesOrderApi)
                    throw new InvalidOperationException("این مشتری هنوز با مشتری راهکاران تطبیق داده نشده است. ابتدا همگام‌سازی مشتریان را انجام دهید و هویت مشتری را تأیید کنید؛ تطبیق خودکار صرفاً بر اساس شماره موبایل برای ارسال مالی مجاز نیست.");

                var mobile = NormalizeMobile(localCustomer?.Phone ?? order.CustomerPhone);
                if (mobile.Length != 11 || !mobile.StartsWith("09", StringComparison.Ordinal))
                    throw new InvalidOperationException("شماره موبایل مشتری معتبر نیست؛ تطبیق با راهکاران متوقف شد.");

                var customers = await masterData.GetCustomersAsync(ct);
                var matches = customers
                    .Where(x => NormalizeMobile(x.Mobile) == mobile)
                    .Select(x => x.Id)
                    .Where(id => id > 0)
                    .Distinct()
                    .ToList();

                if (matches.Count == 0)
                {
                    var retailMatches = await retailClient.FindCustomersAsync(mobile, ct);
                    matches = retailMatches
                        .Where(x => NormalizeMobile(x.Mobile) == mobile || NormalizeMobile(x.Tel) == mobile)
                        .Select(x => x.Id)
                        .Where(id => id > 0)
                        .Distinct()
                        .ToList();
                }

                if (matches.Count == 1)
                {
                    var resolvedId = matches[0].ToString(CultureInfo.InvariantCulture);
                    order.RahkaranCustomerId = resolvedId;
                    if (localCustomer is not null)
                    {
                        localCustomer.RahkaranCustomerId = resolvedId;
                        localCustomer.UpdatedAtUtc = DateTime.UtcNow;
                    }
                    await db.SaveChangesAsync(ct);
                }
                else if (matches.Count > 1)
                {
                    throw new InvalidOperationException("چند مشتری با این شماره موبایل در راهکاران یافت شد؛ شناسه مشتری باید دستی متصل شود.");
                }
                else if (_options.RetailAutoCreateCustomer)
                {
                    var firstName = localCustomer?.FirstName?.Trim();
                    var lastName = localCustomer?.LastName?.Trim();
                    if (string.IsNullOrWhiteSpace(firstName) || string.IsNullOrWhiteSpace(lastName))
                    {
                        (firstName, lastName) = SplitCustomerName(order.CustomerName);
                    }

                    var created = await retailClient.SaveCustomerAsync(new RahkaranRetailCustomerRequest
                    {
                        Id = 0,
                        FirstName = firstName ?? string.Empty,
                        LastName = lastName ?? string.Empty,
                        Mobile = mobile,
                        Tel = mobile,
                        CurrencyId = settings.SalesCurrencyId is > 0 ? settings.SalesCurrencyId.Value : 1,
                        SalesOfficeId = settings.SalesOfficeId is > 0 ? settings.SalesOfficeId : null,
                        PartyType = 0,
                        Type = 1
                    }, ct);

                    if (!created.Succeeded || created.CustomerId is not > 0)
                        throw new InvalidOperationException(created.Error ?? "ایجاد خودکار مشتری در راهکاران ناموفق بود.");

                    var resolvedId = created.CustomerId.Value.ToString(CultureInfo.InvariantCulture);
                    order.RahkaranCustomerId = resolvedId;
                    if (localCustomer is not null)
                    {
                        localCustomer.RahkaranCustomerId = resolvedId;
                        localCustomer.UpdatedAtUtc = DateTime.UtcNow;
                    }
                    await db.SaveChangesAsync(ct);
                }
                else
                {
                    throw new InvalidOperationException("مشتری در راهکاران یافت نشد؛ ابتدا مشتری را در راهکاران ایجاد یا همگام‌سازی کنید.");
                }
            }

            if (!long.TryParse(order.RahkaranCustomerId, out var customerId) || customerId <= 0)
                throw new InvalidOperationException("شناسه مشتری راهکاران روی سفارش معتبر نیست.");

            if (order.Kind != OrderKind.BirthdayCake && !_options.UseRetailSalesOrderApi)
                throw new InvalidOperationException("ارسال فروش شیرینی فقط از مسیر خرده‌فروشی پشتیبانی می‌شود.");

            var (productId, unitId) = order.CakeType switch
            {
                CakeType.Cream => (settings.CreamCakeProductId, settings.CreamCakeUnitId),
                CakeType.SemiFondant => (settings.SemiFondantCakeProductId, settings.SemiFondantCakeUnitId),
                CakeType.FullFondant => (settings.FullFondantCakeProductId, settings.FullFondantCakeUnitId),
                _ => (null, null)
            };

            if (_options.UseRetailSalesOrderApi)
            {
                await DispatchRetailSalesOrderAsync(db, entry, order, settings, retailClient, customerId, productId, unitId, ct);
            }
            else
            {
                await DispatchLegacySaleRequestAsync(db, entry, order, settings, legacyClient, customerId, productId, unitId, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // A host shutdown during HTTP may have an unknown remote outcome.
            entry.Status = RahkaranSalesRequestSyncStatus.NeedsReview;
            entry.CompletedAtUtc = DateTime.UtcNow;
            entry.ProcessingStartedAtUtc = null;
            entry.LastError = "پردازش هنگام توقف برنامه قطع شد؛ وضعیت سمت راهکاران باید پیش از هر ارسال مجدد بررسی شود.";
            await db.SaveChangesAsync(CancellationToken.None);
            throw;
        }
        catch (Exception ex)
        {
            developmentLog.Write("sales.failed", entry.OrderId, entry.Id, new
            {
                errorType = ex.GetType().Name,
                httpStatus = ex is HttpRequestException httpError ? (int?)httpError.StatusCode : null,
                reason = RahkaranDevelopmentLog.ClassifyError(ex.Message)
            });
            logger.LogWarning(ex, "Rahkaran sales request for CakeOrders outbox {OutboxId} requires review.", outboxId);
            entry.Status = RahkaranSalesRequestSyncStatus.NeedsReview;
            entry.CompletedAtUtc = DateTime.UtcNow;
            entry.ProcessingStartedAtUtc = null;
            entry.LastError = ex.Message.Length <= 2000 ? ex.Message : ex.Message[..2000];
            await db.SaveChangesAsync(ct);
        }
    }

    private async Task DispatchRetailSalesOrderAsync(
        CakeOrdersDbContext db,
        RahkaranSalesRequestOutbox entry,
        Order order,
        RahkaranIntegrationSettings settings,
        IRahkaranRetailSalesOrderClient retailClient,
        long customerId,
        long? productId,
        long? unitId,
        CancellationToken ct)
    {
        IReadOnlyList<RahkaranRetailDocumentItem>? sweetsItems = null;
        if (order.Kind == OrderKind.Sweets)
        {
            var items = await db.OrderItems.AsNoTracking().Where(x => x.OrderId == order.Id)
                .OrderBy(x => x.Id).Select(x => new
                {
                    x.ProductName, x.Quantity, x.UnitPrice, x.LineTotal,
                    x.Product.RahkaranProductId, x.Product.RahkaranUnitId,
                    CatalogUnit = x.Product.Unit, OrderUnit = x.Unit
                }).ToListAsync(ct);
            if (items.Count == 0)
                throw new InvalidOperationException("سفارش شیرینی قلمی برای ارسال ندارد.");

            var invalid = items.FirstOrDefault(x => x.RahkaranProductId is not > 0 ||
                x.RahkaranUnitId is not > 0 || x.CatalogUnit != x.OrderUnit || x.Quantity <= 0 || x.UnitPrice < 0);
            if (invalid is not null)
                throw new InvalidOperationException($"نگاشت کالا یا واحد فروش «{invalid.ProductName}» را در فهرست محصولات تکمیل کنید.");

            sweetsItems = items.Select(x => new RahkaranRetailDocumentItem
            {
                InventoryId = settings.SalesInventoryId ?? 0,
                ProductId = x.RahkaranProductId!.Value,
                UnitId = x.RahkaranUnitId!.Value,
                Quantity = x.Quantity,
                Fee = x.UnitPrice,
                Price = x.LineTotal
            }).ToArray();
        }

        var document = BuildRetailDocument(order, settings, _options, customerId, productId, unitId, sweetsItems);
        var receipts = order.PayAtRahkaranCashier ? [] : await BuildRetailReceiptsAsync(db, order, settings, ct);
        var request = new RahkaranRetailSaveSalesOrderRequest { Document = document, Receipts = receipts };
        var policy = document.Policies.SingleOrDefault();

        // Once this POST starts, every non-success/ambiguous outcome is NeedsReview.
        // There is intentionally no automatic retry because the remote server may have created the document.
        developmentLog.Write("retail.sales.request", order.Id, entry.Id, new
        {
            request.Document.CurrencyId,
            request.Document.SettlementPolicyId,
            order.FinalAmount,
            order.RequestedDepositAmount,
            order.DepositAmount,
            items = document.Items.Select(x => new { x.ProductId, x.UnitId, x.Quantity, x.Fee, x.Price }),
            prePaymentPolicyId = policy?.PolicyId,
            prePaymentPercent = policy?.Inputs.FirstOrDefault()?.NumericValue?.Percentage,
            calculatedPrePayment = policy?.Price,
            receiptTotal = receipts.Sum(receipt => receipt.Amount),
            receipts = receipts.Select(receipt => new { receipt.Key, receipt.Amount }),
            paymentCount = request.Payments.Count
        });

        var calculated = await retailClient.CalculateAmountAsync(document, ct);
        developmentLog.Write("retail.sales.calculate", order.Id, entry.Id, new
        {
            calculated.HttpStatusCode,
            calculated.Succeeded,
            order.FinalAmount,
            order.Discount,
            calculated.NetPrice,
            calculated.CalculatedPrePayment,
            calculated.CalculatedItems,
            calculated.CalculatedPolicies
        });

        if (!calculated.Succeeded && !string.IsNullOrWhiteSpace(calculated.Error))
            throw new InvalidOperationException($"محاسبهٔ سفارش در راهکاران رد شد: {calculated.Error}");

        if (!calculated.Succeeded || calculated.NetPrice is not decimal remoteNet)
            throw new InvalidOperationException(
                $"راهکاران مبلغ خالص سفارش را در مرحلهٔ محاسبه برنگرداند (HTTP {calculated.HttpStatusCode}).");

        if (order.PayAtRahkaranCashier && calculated.CalculatedPrePayment != 0)
            throw new InvalidOperationException("راهکاران پیش‌دریافت صفر را تأیید نکرد. سیاست پیش‌دریافت فروشگاه را بررسی کنید.");

        if (remoteNet != order.FinalAmount)
        {
            var message = $"مغایرت مبلغ سفارش ـ مبلغ نهایی اپ: {order.FinalAmount:N0} | مبلغ خالص راهکاران: {remoteNet:N0} ریال.";
            if (document.Items.Count == 1 && calculated.CalculatedItems.Count == 1)
            {
                var sentItem = document.Items[0];
                var remoteItem = calculated.CalculatedItems[0];
                if (remoteItem.ProductId == sentItem.ProductId && remoteItem.Fee is decimal remoteFee && remoteFee != sentItem.Fee)
                    message += $" قیمت واحد کالا ـ اپ: {sentItem.Fee:N0} | راهکاران: {remoteFee:N0} ریال.";
            }

            throw new InvalidOperationException(message);
        }

        var result = await retailClient.SaveSalesOrderAsync(request, ct);
        developmentLog.Write("retail.sales.response", order.Id, entry.Id, new
        {
            result.HttpStatusCode,
            result.Succeeded,
            result.Status,
            result.NetPrice,
            hasSalesOrderId = !string.IsNullOrWhiteSpace(result.SalesOrderId),
            reason = RahkaranDevelopmentLog.ClassifyError(result.Error)
        });
        if (!result.Succeeded || string.IsNullOrWhiteSpace(result.SalesOrderId))
            throw new InvalidOperationException(result.Error ?? "پاسخ Retail API راهکاران مبهم است؛ ارسال مجدد خودکار ممنوع است.");

        entry.Status = RahkaranSalesRequestSyncStatus.Succeeded;
        entry.RemoteSalesRequestId = result.SalesOrderId;
        entry.RemoteSalesRequestNumber = result.SalesOrderNumber;
        entry.CompletedAtUtc = DateTime.UtcNow;
        entry.ProcessingStartedAtUtc = null;
        entry.LastError = null;
        order.RahkaranSalesRequestId = result.SalesOrderId;

        var pendingDepositOutboxes = await db.RahkaranReceiptOutbox
            .Where(x => x.OrderId == order.Id &&
                        x.Purpose == PaymentPurpose.Deposit &&
                        x.Status == RahkaranReceiptSyncStatus.Pending)
            .ToListAsync(ct);
        foreach (var receiptOutbox in pendingDepositOutboxes)
        {
            receiptOutbox.Status = RahkaranReceiptSyncStatus.Succeeded;
            receiptOutbox.RemoteReceiptId = result.SalesOrderId;
            receiptOutbox.RemoteReceiptNumber = result.SalesOrderNumber;
            receiptOutbox.CompletedAtUtc = DateTime.UtcNow;
            receiptOutbox.ProcessingStartedAtUtc = null;
            receiptOutbox.LastError = null;
        }

        await db.SaveChangesAsync(ct);
    }

    internal static RahkaranRetailDocument BuildRetailDocument(
        Order order, RahkaranIntegrationSettings settings, RahkaranOptions options, long customerId,
        long? productId, long? unitId, IReadOnlyList<RahkaranRetailDocumentItem>? sweetsItems = null)
    {
        var missing = new List<string>();
        if (settings.SalesInventoryId is not > 0) missing.Add("انبار");
        if (settings.SalesAreaId is not > 0) missing.Add("حوزه فروش");
        if (settings.SalesCurrencyId is not > 0) missing.Add("ارز");
        if (sweetsItems is null)
        {
            if (productId is not > 0) missing.Add("محصول متناظر نوع کیک");
            if (unitId is not > 0) missing.Add("واحد کیلوگرم");
            if (order.RequestedWeightKg <= 0 || order.PricePerKg < 0)
                missing.Add("مقادیر معتبر وزن و قیمت کیک");
        }
        if (order.FinalAmount < 0) missing.Add("مبلغ سفارش");
        if (missing.Count > 0)
            throw new InvalidOperationException("نگاشت یا داده‌های لازم Retail API تکمیل نیست: " + string.Join("، ", missing));

        var inventoryId = settings.SalesInventoryId!.Value;
        var salesAreaId = settings.SalesAreaId!.Value;
        var currencyId = settings.SalesCurrencyId!.Value;

        var prePaymentPercent = Math.Clamp(options.RetailPrePaymentPercent, 0m, 100m);
        var calculatedPrePayment = Math.Round(order.FinalAmount * prePaymentPercent / 100m, 0, MidpointRounding.AwayFromZero);

        var policies = !order.PayAtRahkaranCashier && options.RetailIncludePrePaymentPolicy
            ? new List<RahkaranRetailPolicy>
            {
                RahkaranRetailPolicy.CreatePercentagePrePayment(
                    options.RetailPrePaymentPolicyId,
                    options.RetailPrePaymentConditionId,
                    options.RetailPrePaymentConditionRowId,
                    currencyId,
                    order.FinalAmount,
                    prePaymentPercent,
                    calculatedPrePayment)
            }
            : [];

        return new RahkaranRetailDocument
        {
            Id = 0,
            InventoryId = inventoryId,
            SalesAreaId = salesAreaId,
            DocumentPatternId = options.RetailDocumentPatternId,
            DocumentType = options.RetailDocumentType,
            CustomerId = customerId,
            Status = 1,
            CurrencyId = currencyId,
            Description = sweetsItems is null ? BuildRetailOrderDescription(order) : $"سفارش شیرینی {order.OrderNumber}",
            SettlementPolicyId = options.RetailSettlementPolicyId,
            Policies = policies,
            Data = new RahkaranRetailDocumentData
        {
                LoyaltyProgramId = options.RetailLoyaltyProgramId,
                DiscountCards = []
            },
            Items = sweetsItems ??
            [
                new RahkaranRetailDocumentItem
                {
                    Id = 0,
                    InventoryId = inventoryId,
                    ProductId = productId!.Value,
                    Quantity = order.RequestedWeightKg,
                    UnitId = unitId!.Value,
                    Fee = order.PricePerKg,
                    Price = order.FinalAmount + order.Discount,
                    Policies = []
                }
            ]
        };
    }

    private async Task<List<RahkaranRetailReceipt>> BuildRetailReceiptsAsync(
        CakeOrdersDbContext db,
        Order order,
        RahkaranIntegrationSettings settings,
        CancellationToken ct)
    {
        var receipts = new List<RahkaranRetailReceipt>();

        var cashDeposits = await db.OrderCashPayments
            .AsNoTracking()
            .Where(x => x.OrderId == order.Id && x.Purpose == PaymentPurpose.Deposit &&
                        x.Method == ManualPaymentMethod.Cash && x.Amount > 0)
            .OrderBy(x => x.ReceivedAtUtc)
            .ToListAsync(ct);

        foreach (var cash in cashDeposits)
        {
            var attrs = new Dictionary<string, string>();
            if (!string.IsNullOrWhiteSpace(cash.ReceiptReference))
                attrs["trackingNumber"] = cash.ReceiptReference.Trim();
            if (!string.IsNullOrWhiteSpace(cash.Notes))
                attrs["description"] = cash.Notes.Trim();

            receipts.Add(new RahkaranRetailReceipt
            {
                Key = "Cash",
                Amount = Math.Round(cash.Amount, 0, MidpointRounding.AwayFromZero),
                Attr = attrs.Count > 0 ? attrs : null
            });
        }

        var posDeposits = await db.PaymentTransactions
            .AsNoTracking()
            .Include(x => x.PosTerminal)
            .Where(x => x.OrderId == order.Id &&
                        x.Purpose == PaymentPurpose.Deposit &&
                        x.Status == PaymentTransactionStatus.Succeeded &&
                        x.Amount > 0)
            .OrderBy(x => x.CompletedAtUtc ?? x.CreatedAtUtc)
            .ToListAsync(ct);

        foreach (var pos in posDeposits)
        {
            var txUnix = new DateTimeOffset(pos.CompletedAtUtc ?? pos.CreatedAtUtc).ToUnixTimeSeconds();
            var bankId = _options.RetailEPaymentBankId;
            var bankAccountId = settings.PosBankAccountId is > 0
                ? settings.PosBankAccountId.Value
                : _options.RetailEPaymentBankAccountId;

            var attrs = new Dictionary<string, string>
            {
                ["bankId"] = bankId.ToString(CultureInfo.InvariantCulture),
                ["bankAccountId"] = bankAccountId.ToString(CultureInfo.InvariantCulture),
                ["eReceiptType"] = _options.RetailEReceiptType.ToString(CultureInfo.InvariantCulture),
                ["date"] = txUnix.ToString(CultureInfo.InvariantCulture)
            };

            if (!string.IsNullOrWhiteSpace(pos.TraceNumber))
                attrs["trackingNumber"] = pos.TraceNumber.Trim();
            if (!string.IsNullOrWhiteSpace(pos.Rrn))
                attrs["transactionNumber"] = pos.Rrn.Trim();
            if (!string.IsNullOrWhiteSpace(pos.PosTerminal?.TerminalCode))
                attrs["terminalNumber"] = pos.PosTerminal.TerminalCode.Trim();

            receipts.Add(new RahkaranRetailReceipt
            {
                Key = "EReceipt",
                Amount = Math.Round(pos.Amount, 0, MidpointRounding.AwayFromZero),
                Attr = attrs
            });
        }

        if (receipts.Count == 0 && order.DepositAmount > 0)
        {
            receipts.Add(new RahkaranRetailReceipt
            {
                Key = "Cash",
                Amount = Math.Round(order.DepositAmount, 0, MidpointRounding.AwayFromZero)
            });
        }

        return receipts;
    }

    private static string BuildRetailOrderDescription(Order order)
    {
        var filling = (order.HasBananaFilling, order.HasWalnutFilling) switch
        {
            (true, true) => "موز و گردو",
            (true, false) => "موز",
            (false, true) => "گردو",
            _ => "بدون فیلینگ ویژه"
        };

        var parts = new List<string>
        {
            $"سفارش کیک شماره {order.OrderNumber}",
            $"مشتری: {order.CustomerName ?? "-"} ({order.CustomerPhone ?? "-"})",
            $"تحویل: {PersianDateTime.Format(order.DeliveryAt)}",
            $"نوع: {order.CakeType}",
            $"فیلینگ: {filling}"
        };

        if (!string.IsNullOrWhiteSpace(order.CakeText))
            parts.Add($"نوشته کیک: {order.CakeText.Trim()}");
        if (!string.IsNullOrWhiteSpace(order.DesignNotes))
            parts.Add($"توضیحات: {order.DesignNotes.Trim()}");

        return string.Join(" | ", parts);
    }

    private async Task DispatchLegacySaleRequestAsync(
        CakeOrdersDbContext db,
        RahkaranSalesRequestOutbox entry,
        Order order,
        RahkaranIntegrationSettings settings,
        IRahkaranSalesRequestClient client,
        long customerId,
        long? productId,
        long? unitId,
        CancellationToken ct)
    {
        var missing = new List<string>();
        if (settings.SalesOfficeId is not > 0) missing.Add("مرکز فروش");
        if (settings.SalesAreaId is not > 0) missing.Add("حوزه فروش");
        if (settings.SalesTypeId is not > 0) missing.Add("نحوه فروش");
        if (settings.SalesInventoryId is not > 0) missing.Add("انبار");
        if (settings.SalesPlantId is not > 0) missing.Add("مرکز نگهداری");
        if (settings.SalesCurrencyId is not > 0) missing.Add("ارز");
        if (productId is not > 0) missing.Add("محصول متناظر نوع کیک");
        if (unitId is not > 0) missing.Add("واحد کیلوگرم");
        if (order.RequestedWeightKg <= 0 || order.PricePerKg < 0 || order.FinalAmount < 0)
            missing.Add("مقادیر معتبر وزن/قیمت سفارش");
        if (missing.Count > 0)
            throw new InvalidOperationException("نگاشت یا داده‌های لازم تکمیل نیست: " + string.Join("، ", missing));

        var localDate = new DateTimeOffset(order.CreatedAtUtc).ToOffset(TimeSpan.FromHours(3.5));
        var milliseconds = localDate.ToUnixTimeMilliseconds();
        var request = new RahkaranSaleRequest
        {
            CustomerId = customerId.ToString(CultureInfo.InvariantCulture),
            CurrencyId = settings.SalesCurrencyId!.Value.ToString(CultureInfo.InvariantCulture),
            Date = $"/Date({milliseconds}+0330)/",
            InventoryId = settings.SalesInventoryId!.Value.ToString(CultureInfo.InvariantCulture),
            PlantId = settings.SalesPlantId!.Value.ToString(CultureInfo.InvariantCulture),
            SalesOfficeId = settings.SalesOfficeId!.Value.ToString(CultureInfo.InvariantCulture),
            SalesAreaId = settings.SalesAreaId!.Value.ToString(CultureInfo.InvariantCulture),
            SalesTypeId = settings.SalesTypeId!.Value.ToString(CultureInfo.InvariantCulture),
            PaymentAgreementId = settings.SalesPaymentAgreementId?.ToString(CultureInfo.InvariantCulture),
            Price = order.FinalAmount,
            NetPrice = order.FinalAmount,
            Description = $"سفارش CakeOrders: {order.OrderNumber}",
            Items =
            [
                new RahkaranSaleRequestItem
                {
                    ProductId = productId!.Value.ToString(CultureInfo.InvariantCulture),
                    UnitId = unitId!.Value.ToString(CultureInfo.InvariantCulture),
                    Quantity = order.RequestedWeightKg.ToString(CultureInfo.InvariantCulture),
                    RequestedQuantity = order.RequestedWeightKg.ToString(CultureInfo.InvariantCulture),
                    SalesAreaId = settings.SalesAreaId!.Value.ToString(CultureInfo.InvariantCulture),
                    Fee = order.PricePerKg,
                    Price = order.FinalAmount,
                    NetPrice = order.FinalAmount,
                    Description = $"کیک {order.CakeType} - {order.OrderNumber}"
                }
            ]
        };

        developmentLog.Write("legacy.sales.request", order.Id, entry.Id,
            new { order.FinalAmount, order.DepositAmount, order.RequestedDepositAmount });
        var result = await client.PlacePendingAsync(request, ct);
        developmentLog.Write("legacy.sales.response", order.Id, entry.Id,
            new { result.Succeeded, reason = RahkaranDevelopmentLog.ClassifyError(result.Error) });
        if (!result.Succeeded || string.IsNullOrWhiteSpace(result.SalesRequestId))
            throw new InvalidOperationException(result.Error ?? "پاسخ راهکاران مبهم است؛ ارسال مجدد خودکار ممنوع است.");

        entry.Status = RahkaranSalesRequestSyncStatus.Succeeded;
        entry.RemoteSalesRequestId = result.SalesRequestId;
        entry.CompletedAtUtc = DateTime.UtcNow;
        entry.ProcessingStartedAtUtc = null;
        entry.LastError = null;
        order.RahkaranSalesRequestId = result.SalesRequestId;
        await db.SaveChangesAsync(ct);
    }

    private static (string FirstName, string LastName) SplitCustomerName(string? fullName)
    {
        if (string.IsNullOrWhiteSpace(fullName))
            throw new InvalidOperationException("نام مشتری برای ثبت خودکار در راهکاران خالی است.");

        var parts = fullName.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 1)
            return (parts[0], parts[0]);

        return (parts[0], string.Join(' ', parts.Skip(1)));
    }

    private static string NormalizeMobile(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var builder = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            var digit = ch switch
            {
                >= '۰' and <= '۹' => (char)('0' + ch - '۰'),
                >= '٠' and <= '٩' => (char)('0' + ch - '٠'),
                _ => ch
            };
            if (char.IsDigit(digit)) builder.Append(digit);
        }
        var result = builder.ToString();
        if (result.StartsWith("0098")) result = result[4..];
        else if (result.StartsWith("98") && result.Length == 12) result = result[2..];
        if (result.Length == 10 && result[0] == '9') result = "0" + result;
        return result;
    }

}
