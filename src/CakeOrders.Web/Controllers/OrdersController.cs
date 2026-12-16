using CakeOrders.Domain.Entities;
using CakeOrders.Infrastructure.Data;
using CakeOrders.Infrastructure.Identity;
using CakeOrders.Infrastructure.Rahkaran;
using CakeOrders.Web.ViewModels.Orders;
using CakeOrders.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Data;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;

namespace CakeOrders.Web.Controllers;

[Authorize(Roles = AppRoles.OperatorRoles)]
public sealed class OrdersController(CakeOrdersDbContext db, IWebHostEnvironment environment, IOrderProductionRoutingService productionRouting, IOptions<RahkaranOptions> rahkaranOptions, IUserPermissionService permissions, INotificationDispatcherService notificationDispatcher, OrderNumberAllocator orderNumbers, ILogger<OrdersController> logger) : Controller
{
    private const long MaxImageBytes = 5 * 1024 * 1024;

    [HttpGet]
    public async Task<IActionResult> Index(
      string? search,
      OrderStatus? status,
      OrderChannel? channel,
      OrderKind? kind,
      DateTime? deliveryFrom,
      DateTime? deliveryTo,
      int page = 1,
      int pageSize = 20,
      CancellationToken cancellationToken = default)
    {
        pageSize = pageSize is 10 or 20 or 50 or 100 ? pageSize : 20;

        page = Math.Max(1, page);

        var query = db.Orders.AsNoTracking();

        var perms = await permissions.GetCurrentAsync(cancellationToken);
        if (perms.IsWorkshopMember && perms.WorkshopId.HasValue)
        {
            query = query.Where(x => x.ProductionTasks.Any(t => t.WorkshopId == perms.WorkshopId.Value));
        }

        // جست‌وجو بر اساس شماره سفارش، نام مشتری یا موبایل
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();

            query = query.Where(x =>
                x.OrderNumber.Contains(term) ||
                (x.CustomerName != null && x.CustomerName.Contains(term)) ||
                (x.CustomerPhone != null && x.CustomerPhone.Contains(term)));
        }

        // فیلتر وضعیت
        if (status.HasValue)
            query = query.Where(x => x.Status == status.Value);

        // فیلتر کانال سفارش
        if (channel.HasValue)
            query = query.Where(x => x.Channel == channel.Value);

        // فیلتر نوع سفارش
        if (kind.HasValue)
            query = query.Where(x => x.Kind == kind.Value);

        // فیلتر تاریخ تحویل از
        if (deliveryFrom.HasValue)
        {
            var fromLocal = DateTime.SpecifyKind(
                deliveryFrom.Value.Date,
                DateTimeKind.Local);

            var fromUtc = fromLocal.ToUniversalTime();

            query = query.Where(x => x.DeliveryAt >= fromUtc);
        }

        // فیلتر تاریخ تحویل تا
        if (deliveryTo.HasValue)
        {
            var toLocalExclusive = DateTime.SpecifyKind(
                deliveryTo.Value.Date.AddDays(1),
                DateTimeKind.Local);

            var toUtcExclusive = toLocalExclusive.ToUniversalTime();

            query = query.Where(x => x.DeliveryAt < toUtcExclusive);
        }

        var totalCount = await query.CountAsync(cancellationToken);

        var totalPages = (int)Math.Ceiling(totalCount / (double)pageSize);

        if (totalPages > 0)
            page = Math.Min(page, totalPages);
        else
            page = 1;

        var orders = await query
            .OrderByDescending(x => x.CreatedAtUtc)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        var model = new OrderListViewModel
        {
            Search = search,
            Status = status,
            Channel = channel,
            Kind = kind,
            DeliveryFrom = deliveryFrom,
            DeliveryTo = deliveryTo,
            Orders = orders,
            Page = page,
            PageSize = pageSize,
            TotalCount = totalCount
        };

        return View(model);
    }

    [HttpGet]
    public async Task<IActionResult> Create(CancellationToken cancellationToken)
    {
        if (await IsWorkshopMemberAsync(cancellationToken))
            return Forbid();

        return View();
    }

    [HttpGet]
    public async Task<IActionResult> CreateBirthdayCake(
    CancellationToken cancellationToken)
    {
        if (await IsWorkshopMemberAsync(cancellationToken))
            return Forbid();

        var model = new OrderCreateViewModel();

        await PopulateProductionBranchesAsync(model, cancellationToken);

        return View(model);
    }

    private async Task PopulateProductionBranchesAsync(
        OrderCreateViewModel model,
        CancellationToken cancellationToken)
    {
        model.DraftImageBaseUrl = GetDraftImageBaseUrl();
        model.ProductionBranches = await db.Branches
            .AsNoTracking()
            .Where(x => x.IsActive)
            .OrderBy(x => x.Name)
            .Select(x => new Microsoft.AspNetCore.Mvc.Rendering.SelectListItem
            {
                Value = x.Id.ToString(),
                Text = x.Name,
                Selected = x.Id == model.ProductionBranchId
            })
            .ToListAsync(cancellationToken);
    }

    [HttpGet]
    public async Task<IActionResult> LookupReferrer(string? code, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(code))
            return Json(new { found = false, fullName = "" });

        var referrer = await db.Referrers.AsNoTracking()
            .Where(x => x.IsActive && x.Code == code.Trim())
            .Select(x => new { x.FirstName, x.LastName })
            .FirstOrDefaultAsync(cancellationToken);

        return referrer is null
            ? Json(new { found = false, fullName = "" })
            : Json(new { found = true, fullName = (referrer.FirstName + " " + referrer.LastName).Trim() });
    }

    [HttpGet]
    public async Task<IActionResult> DraftImage(string? token, CancellationToken cancellationToken)
    {
        if (await IsWorkshopMemberAsync(cancellationToken))
            return Forbid();

        if (string.IsNullOrWhiteSpace(token))
            return NotFound();

        var fileName = Path.GetFileName(token);
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        if (!string.Equals(fileName, token, StringComparison.Ordinal) ||
            !Guid.TryParseExact(Path.GetFileNameWithoutExtension(fileName), "N", out _) ||
            extension is not (".jpg" or ".jpeg" or ".png" or ".webp"))
            return NotFound();

        var path = Path.Combine(GetDraftImageFolderPath(), fileName);
        if (!System.IO.File.Exists(path))
            return NotFound();

        var contentType = extension switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".webp" => "image/webp",
            _ => "application/octet-stream"
        };
        return PhysicalFile(path, contentType);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(6 * 1024 * 1024)]
    public async Task<IActionResult> UploadDraftImage(IFormFile? file, CancellationToken cancellationToken)
    {
        if (await IsWorkshopMemberAsync(cancellationToken))
            return Forbid();

        if (file is null || file.Length == 0)
            return BadRequest(new { success = false, message = "فایلی برای بارگذاری انتخاب نشده است." });
        if (file.Length > MaxImageBytes)
            return BadRequest(new { success = false, message = "حجم هر تصویر حداکثر باید ۵ مگابایت باشد." });

        var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (extension is not (".jpg" or ".jpeg" or ".png" or ".webp"))
            return BadRequest(new { success = false, message = "فرمت تصویر باید JPG، PNG یا WebP باشد." });

        await using var input = file.OpenReadStream();
        var header = new byte[12];
        var read = await input.ReadAsync(header.AsMemory(0, header.Length), cancellationToken);
        if (!IsSupportedImage(header, read, extension))
            return BadRequest(new { success = false, message = "محتوای فایل انتخاب‌شده تصویر معتبر نیست." });

        var folder = GetDraftImageFolderPath();
        Directory.CreateDirectory(folder);
        foreach (var oldDraft in new DirectoryInfo(folder).GetFiles())
        {
            if (oldDraft.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-7))
            {
                try { oldDraft.Delete(); }
                catch (IOException) { /* A currently viewed draft will be cleaned up on a later upload. */ }
            }
        }
        var token = $"{Guid.NewGuid():N}{extension}";
        var fullPath = Path.Combine(folder, token);
        input.Position = 0;
        await using (var output = System.IO.File.Create(fullPath))
            await input.CopyToAsync(output, cancellationToken);

        return Json(new
        {
            success = true,
            token,
            url = GetDraftImageBaseUrl() + Uri.EscapeDataString(token)
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(11 * 1024 * 1024)]
    public async Task<IActionResult> CreateBirthdayCake(OrderCreateViewModel model, CancellationToken cancellationToken)
    {
        if (await IsWorkshopMemberAsync(cancellationToken))
            return Forbid();

        Customer? selectedCustomer = null;

        if (!model.CustomerId.HasValue || model.CustomerId.Value <= 0)
        {
            ModelState.AddModelError(nameof(model.CustomerId), "ابتدا مشتری را با جست‌وجوی نام، نام خانوادگی یا شماره موبایل انتخاب کنید.");
        }
        else
        {
            selectedCustomer = await db.Customers
                .FirstOrDefaultAsync(x => x.Id == model.CustomerId.Value && x.IsActive, cancellationToken);

            if (selectedCustomer is null)
            {
                ModelState.AddModelError(nameof(model.CustomerId), "مشتری انتخاب‌شده معتبر یا فعال نیست؛ دوباره جست‌وجو و انتخاب کنید.");
                selectedCustomer = null;
            }
            else if ((!string.IsNullOrWhiteSpace(selectedCustomer.Phone) &&
                      (!CustomerPhoneNormalizer.TryNormalize(model.CustomerPhone, out var normalizedPhone) ||
                       !string.Equals(normalizedPhone, selectedCustomer.NormalizedPhone, StringComparison.Ordinal))) ||
                     (string.IsNullOrWhiteSpace(selectedCustomer.Phone) && !string.IsNullOrWhiteSpace(model.CustomerPhone)))
            {
                ModelState.AddModelError(nameof(model.CustomerPhone), "شماره موبایل با مشتری انتخاب‌شده مطابقت ندارد؛ دوباره مشتری را جست‌وجو و انتخاب کنید.");
                selectedCustomer = null;
            }
            else
            {
                model.CustomerName = selectedCustomer.FullName;
                model.CustomerFirstName = selectedCustomer.FirstName;
                model.CustomerLastName = selectedCustomer.LastName;
                model.CustomerPhone = string.IsNullOrWhiteSpace(selectedCustomer.Phone) ? string.Empty : selectedCustomer.Phone;
                ModelState.Remove(nameof(model.CustomerName));
                ModelState.Remove(nameof(model.CustomerFirstName));
                ModelState.Remove(nameof(model.CustomerLastName));
                ModelState.Remove(nameof(model.CustomerPhone));
            }
        }

        // Every new order must already have all Rahkaran sales-request prerequisites.
        // This prevents an order from entering the workflow with incomplete remote mappings.
        var rahkaranSettings = await db.RahkaranIntegrationSettings
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == 1, cancellationToken);

        var rahkaranConfig = rahkaranOptions.Value;
        var isRetailMode = rahkaranConfig.UseRetailSalesOrderApi;

        if (selectedCustomer is not null)
        {
            var hasCustomerId = long.TryParse(selectedCustomer.RahkaranCustomerId, out var rahkaranCustomerId) &&
                rahkaranCustomerId > 0;

            if (!hasCustomerId && (!isRetailMode || !rahkaranConfig.RetailAutoCreateCustomer))
            {
                ModelState.AddModelError(nameof(model.CustomerId),
                    "مشتری انتخاب‌شده باید ابتدا با مشتری متناظر در راهکاران تطبیق داده شود.");
            }

            if (!isRetailMode && string.IsNullOrWhiteSpace(selectedCustomer.RahkaranDLCode))
            {
                ModelState.AddModelError(nameof(model.CustomerId),
                    "کد تفصیلی مشتری در راهکاران موجود نیست؛ اطلاعات مشتری را همگام‌سازی و تکمیل کنید.");
            }
        }

        if (rahkaranSettings is null)
        {
            ModelState.AddModelError(string.Empty,
                "تنظیمات درخواست فروش راهکاران هنوز ثبت نشده است؛ ابتدا نگاشت‌های راهکاران را تکمیل کنید.");
        }
        else
        {
            if (rahkaranSettings.SalesAreaId is not > 0)
                ModelState.AddModelError(string.Empty, "حوزه فروش راهکاران تعیین نشده است.");
            if (rahkaranSettings.SalesInventoryId is not > 0)
                ModelState.AddModelError(string.Empty, "انبار راهکاران تعیین نشده است.");
            if (rahkaranSettings.SalesCurrencyId is not > 0)
                ModelState.AddModelError(string.Empty, "ارز درخواست فروش راهکاران تعیین نشده است.");

            if (!isRetailMode)
            {
                if (rahkaranSettings.SalesOfficeId is not > 0)
                    ModelState.AddModelError(string.Empty, "مرکز فروش راهکاران تعیین نشده است.");
                if (rahkaranSettings.SalesTypeId is not > 0)
                    ModelState.AddModelError(string.Empty, "نحوه فروش راهکاران تعیین نشده است.");
                if (rahkaranSettings.SalesPlantId is not > 0)
                    ModelState.AddModelError(string.Empty, "مرکز نگهداری راهکاران تعیین نشده است.");

                // Deposit and settlement receipts are posted via FIN Treasury when not in Retail API mode.
                if (rahkaranSettings.BranchId is not > 0)
                    ModelState.AddModelError(string.Empty, "شعبه مالی راهکاران تعیین نشده است.");
                if (rahkaranSettings.CashId is not > 0)
                    ModelState.AddModelError(string.Empty, "صندوق راهکاران تعیین نشده است.");
                if (rahkaranSettings.CashAccountingOperationId is not > 0)
                    ModelState.AddModelError(string.Empty, "عملیات حسابداری دریافت نقدی راهکاران تعیین نشده است.");
                if (rahkaranSettings.CashFlowFactorId is not > 0)
                    ModelState.AddModelError(string.Empty, "عامل گردش نقدینگی دریافت نقدی راهکاران تعیین نشده است.");
                if (rahkaranSettings.PosBankAccountId is not > 0)
                    ModelState.AddModelError(string.Empty, "حساب بانکی مقصد کارت‌خوان در راهکاران تعیین نشده است.");
                if (rahkaranSettings.PosAccountingOperationId is not > 0)
                    ModelState.AddModelError(string.Empty, "عملیات حسابداری کارت‌خوان راهکاران تعیین نشده است.");
                if (rahkaranSettings.PosCashFlowFactorId is not > 0)
                    ModelState.AddModelError(string.Empty, "عامل گردش نقدینگی کارت‌خوان راهکاران تعیین نشده است.");

                if (rahkaranSettings.SettlementCashAccountingOperationId is not > 0)
                    ModelState.AddModelError(string.Empty, "عملیات حسابداری تسویه نقدی راهکاران تعیین نشده است.");
                if (rahkaranSettings.SettlementCashFlowFactorId is not > 0)
                    ModelState.AddModelError(string.Empty, "عامل گردش نقدینگی تسویه نقدی راهکاران تعیین نشده است.");
                if (rahkaranSettings.SettlementPosBankAccountId is not > 0)
                    ModelState.AddModelError(string.Empty, "حساب بانکی مقصد تسویه کارت‌خوان راهکاران تعیین نشده است.");
                if (rahkaranSettings.SettlementPosAccountingOperationId is not > 0)
                    ModelState.AddModelError(string.Empty, "عملیات حسابداری تسویه کارت‌خوان راهکاران تعیین نشده است.");
                if (rahkaranSettings.SettlementPosCashFlowFactorId is not > 0)
                    ModelState.AddModelError(string.Empty, "عامل گردش نقدینگی تسویه کارت‌خوان راهکاران تعیین نشده است.");
            }

            var (rahkaranProductId, rahkaranUnitId) = model.CakeType switch
            {
                CakeType.Cream => (rahkaranSettings.CreamCakeProductId, rahkaranSettings.CreamCakeUnitId),
                CakeType.SemiFondant => (rahkaranSettings.SemiFondantCakeProductId, rahkaranSettings.SemiFondantCakeUnitId),
                CakeType.FullFondant => (rahkaranSettings.FullFondantCakeProductId, rahkaranSettings.FullFondantCakeUnitId),
                _ => (null, null)
            };

            if (rahkaranProductId is not > 0)
                ModelState.AddModelError(nameof(model.CakeType), "محصول متناظر این نوع کیک در راهکاران تعیین نشده است.");
            if (rahkaranUnitId is not > 0)
                ModelState.AddModelError(nameof(model.CakeType), "واحد سنجش کیلوگرم این محصول در راهکاران تعیین نشده است.");
        }

        var selectedBranchExists = await db.Branches.AnyAsync(
            x => x.Id == model.ProductionBranchId && x.IsActive,
            cancellationToken);
        if (!selectedBranchExists)
            ModelState.AddModelError(nameof(model.ProductionBranchId), "شعبه انتخاب‌شده معتبر یا فعال نیست.");

        var cakeWorkshopExists = await db.Workshops.AnyAsync(
            x => x.BranchId == model.ProductionBranchId &&
                 x.IsActive &&
                 (x.Name == "کیک‌سازی" || x.Name == "کیک سازی"),
            cancellationToken);

        if (!cakeWorkshopExists)
        {
            ModelState.AddModelError(
                nameof(model.ProductionBranchId),
                "برای شعبه انتخاب‌شده کارگاه فعال «کیک‌سازی» تعریف نشده است.");
        }

        var autoDepositAmount = Math.Round(Math.Max(0m, model.CalculatedTotal) * 0.5m, 0, MidpointRounding.AwayFromZero);
        model.RequestedDepositAmount = autoDepositAmount;
        ModelState.Remove(nameof(model.RequestedDepositAmount));

        long? referrerId = null;
        if (!string.IsNullOrWhiteSpace(model.ReferrerCode))
        {
            referrerId = await db.Referrers.AsNoTracking()
                .Where(x => x.IsActive && x.Code == model.ReferrerCode.Trim())
                .Select(x => (long?)x.Id)
                .FirstOrDefaultAsync(cancellationToken);

            if (!referrerId.HasValue)
                ModelState.AddModelError(nameof(model.ReferrerCode), "کد معرف معتبر نیست یا در فهرست کارکنان وجود ندارد.");
        }

        ValidateImage(model.SampleImage, nameof(model.SampleImage));
        ValidateImage(model.PrintImage, nameof(model.PrintImage));

        if (!ModelState.IsValid)
        {
            await PopulateProductionBranchesAsync(model, cancellationToken);
            return View(model);
        }

        string? sampleImagePath = null;
        string? printImagePath = null;
        try
        {
            sampleImagePath = await PromoteDraftImageAsync(model.SampleImageDraftToken, cancellationToken)
                ?? await SaveImageAsync(model.SampleImage, cancellationToken);
            printImagePath = await PromoteDraftImageAsync(model.PrintImageDraftToken, cancellationToken)
                ?? await SaveImageAsync(model.PrintImage, cancellationToken);
        }
        catch (InvalidDataException ex)
        {
            model.SampleImageDraftToken = ReturnImageToDraft(sampleImagePath) ?? model.SampleImageDraftToken;
            model.PrintImageDraftToken = ReturnImageToDraft(printImagePath) ?? model.PrintImageDraftToken;
            ModelState.Remove(nameof(model.SampleImageDraftToken));
            ModelState.Remove(nameof(model.PrintImageDraftToken));
            ModelState.AddModelError(string.Empty, ex.Message);
            await PopulateProductionBranchesAsync(model, cancellationToken);
            return View(model);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Could not prepare birthday cake order images.");
            model.SampleImageDraftToken = ReturnImageToDraft(sampleImagePath) ?? model.SampleImageDraftToken;
            model.PrintImageDraftToken = ReturnImageToDraft(printImagePath) ?? model.PrintImageDraftToken;
            ModelState.Remove(nameof(model.SampleImageDraftToken));
            ModelState.Remove(nameof(model.PrintImageDraftToken));
            ModelState.AddModelError(string.Empty,
                "آماده‌سازی تصاویر سفارش انجام نشد. اطلاعات فرم حفظ شده است؛ لطفاً وضعیت فضای ذخیره‌سازی تصاویر را بررسی کنید.");
            await PopulateProductionBranchesAsync(model, cancellationToken);
            return View(model);
        }

        var order = new Order
        {
            Kind = OrderKind.BirthdayCake,
            // This screen is for manually entered, in-person orders.
            Channel = OrderChannel.InPerson,
            // No order is auto-confirmed at creation; confirmation follows a successful deposit or an authorized manual decision.
            Status = OrderStatus.PendingReview,
            CreatedByUserId = User.FindFirstValue(ClaimTypes.NameIdentifier),
            UpdatedByUserId = null,
            CreatedAtUtc = DateTime.UtcNow,
            ProductionBranchId = model.ProductionBranchId,
            DeliveryAt = DateTime.SpecifyKind(model.DeliveryAt, DateTimeKind.Local).ToUniversalTime(),
            CustomerId = selectedCustomer!.Id,
            CustomerName = selectedCustomer.FullName,
            CustomerPhone = selectedCustomer.Phone,
            RahkaranCustomerId = selectedCustomer.RahkaranCustomerId,
            OrderType = model.OrderType,
            CakeType = model.CakeType,
            RequestedWeightKg = model.RequestedWeightKg,
            PricePerKg = model.PricePerKg,
            PrintType = model.PrintType,
            BackgroundColor = model.BackgroundColor?.Trim(),
            MoldType = model.MoldType,
            HasBananaFilling = model.HasBananaFilling,
            HasWalnutFilling = model.HasWalnutFilling,
            WritingLocation = model.WritingLocation,
            CakeText = model.CakeText?.Trim(),
            DesignNotes = model.DesignNotes?.Trim(),
            SampleImagePath = sampleImagePath,
            PrintImagePath = printImagePath,
            FinalAmount = model.CalculatedTotal,
            RequestedDepositAmount = model.RequestedDepositAmount,
            DepositAmount = 0,
            ReferrerCode = model.ReferrerCode?.Trim(),
            ReferrerId = referrerId
        };
        order.StatusHistory.Add(new OrderStatusHistory
        {
            PreviousStatus = OrderStatus.PendingReview,
            NewStatus = order.Status,
            ChangedAtUtc = DateTime.UtcNow,
            ChangedByUserId = User.FindFirstValue(ClaimTypes.NameIdentifier),
            Note = model.RequestedDepositAmount > 0
                ? "ثبت سفارش؛ در انتظار پرداخت کامل بیعانه و ارجاع خودکار به کارگاه"
                : "ثبت سفارش بدون بیعانه؛ تا ثبت معرف معتبر به کارگاه ارجاع نمی‌شود"
        });

        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

            order.OrderNumber = await orderNumbers.ReserveAsync(order.CreatedAtUtc, cancellationToken);
            db.Orders.Add(order);
            await db.SaveChangesAsync(cancellationToken);

            if (order.RequestedDepositAmount == 0 && !string.IsNullOrWhiteSpace(order.ReferrerCode))
            {
                var routed = await productionRouting.TryRouteBirthdayCakeAsync(
                    order,
                    User.FindFirstValue(ClaimTypes.NameIdentifier),
                    DateTime.UtcNow,
                    cancellationToken);
                if (!routed)
                    TempData["Warning"] = "سفارش ثبت شد، اما کارگاه فعال کیک‌سازی پیدا نشد؛ پس از اصلاح تنظیمات شعبه، ارجاع را دوباره از طریق ویرایش اطلاعات سفارش بررسی کنید.";
            }

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Failed to save birthday cake order. CustomerId={CustomerId}", selectedCustomer?.Id);
            model.SampleImageDraftToken = ReturnImageToDraft(sampleImagePath) ?? model.SampleImageDraftToken;
            model.PrintImageDraftToken = ReturnImageToDraft(printImagePath) ?? model.PrintImageDraftToken;
            ModelState.Remove(nameof(model.SampleImageDraftToken));
            ModelState.Remove(nameof(model.PrintImageDraftToken));
            ModelState.AddModelError(string.Empty,
                "ذخیره سفارش در پایگاه داده انجام نشد. اطلاعات واردشده و تصاویر حفظ شده‌اند؛ لطفاً پیام خطا را به مدیر سامانه اعلام کنید و دوباره تلاش کنید.");
            await PopulateProductionBranchesAsync(model, cancellationToken);
            return View(model);
        }

        await notificationDispatcher.NotifyOrderCreatedAsync(order.Id, cancellationToken);

        TempData["Success"] = order.Status == OrderStatus.SentToWorkshop
            ? $"سفارش {order.OrderNumber} ثبت و به کارگاه کیک‌سازی ارجاع شد."
            : order.RequestedDepositAmount == 0 && string.IsNullOrWhiteSpace(order.ReferrerCode)
                ? $"سفارش {order.OrderNumber} ثبت شد؛ تا ثبت کد معرف معتبر به کارگاه ارجاع نمی‌شود."
                : $"سفارش {order.OrderNumber} ثبت شد؛ پس از پرداخت کامل بیعانه به کارگاه ارجاع خواهد شد.";
        return RedirectToAction("Checkout", "OrderPayments", new { orderId = order.Id });
    }

    [HttpGet]
    public async Task<IActionResult> Details(
    long id,
    CancellationToken cancellationToken)
    {
        var perms = await permissions.GetCurrentAsync(cancellationToken);

        var order = await db.Orders
            .AsNoTracking()
            .Include(x => x.StatusHistory)
            .Include(x => x.Referrer)
            .Include(x => x.ProductionBranch)
            .Include(x => x.Items)
                .ThenInclude(x => x.Workshop)
            .FirstOrDefaultAsync(x => x.Id == id &&
                (!perms.IsWorkshopMember || (perms.WorkshopId.HasValue && x.ProductionTasks.Any(t => t.WorkshopId == perms.WorkshopId.Value))), cancellationToken);

        if (order is null)
            return NotFound();

        ViewBag.IsWorkshopMember = perms.IsWorkshopMember;
        ViewBag.UserPermissions = perms;

        if (!string.IsNullOrWhiteSpace(order.CreatedByUserId))
        {
            ViewBag.CreatorDisplayName = await db.Users
                .AsNoTracking()
                .Where(u => u.Id == order.CreatedByUserId)
                .Select(u => u.DisplayName)
                .FirstOrDefaultAsync(cancellationToken) ?? "نامشخص";
        }
        else
        {
            ViewBag.CreatorDisplayName = "نامشخص";
        }

        // دریافت شناسه کاربران ثبت‌شده در تاریخچه
        var userIds = order.StatusHistory
            .Where(x => !string.IsNullOrWhiteSpace(x.ChangedByUserId))
            .Select(x => x.ChangedByUserId!)
            .Distinct()
            .ToList();

        // دریافت نام نمایشی کاربران
        var userNames = await db.Users
            .AsNoTracking()
            .Where(x => userIds.Contains(x.Id))
            .ToDictionaryAsync(
                x => x.Id,
                x => x.DisplayName,
                cancellationToken);

        // دریافت تاریخچه تغییرات سفارش
        var changeLogs = await db.OrderChangeLogs
            .Where(x => x.OrderId == id)
            .OrderByDescending(x => x.ChangedAtUtc)
            .ThenByDescending(x => x.Id)
            .ToListAsync(cancellationToken);

        // دریافت نام کاربران تغییر‌دهنده
        var changeLogUserIds = changeLogs
            .Where(x => !string.IsNullOrEmpty(x.ChangedByUserId))
            .Select(x => x.ChangedByUserId!)
            .Distinct()
            .ToList();

        var changeLogUserNames = await db.Users
            .Where(x => changeLogUserIds.Contains(x.Id))
            .ToDictionaryAsync(
                x => x.Id,
                x => x.DisplayName,
                cancellationToken);

        var cashPayments = await db.OrderCashPayments
            .AsNoTracking()
            .Where(x => x.OrderId == id)
            .OrderByDescending(x => x.ReceivedAtUtc)
            .ThenByDescending(x => x.Id)
            .ToListAsync(cancellationToken);

        var cashReceiverIds = cashPayments
            .Select(x => x.ReceivedByUserId)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct()
            .ToList();

        var cashReceiverNames = await db.Users
            .AsNoTracking()
            .Where(x => cashReceiverIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.DisplayName, cancellationToken);

        ViewBag.RahkaranSalesRequestOutbox = await db.RahkaranSalesRequestOutbox
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.OrderId == id, cancellationToken);
        ViewBag.RahkaranReceiptOutboxes = await db.RahkaranReceiptOutbox
            .AsNoTracking()
            .Where(x => x.OrderId == id)
            .OrderByDescending(x => x.CreatedAtUtc)
            .ThenByDescending(x => x.Id)
            .ToListAsync(cancellationToken);

        ViewBag.PosPayments = await db.PaymentTransactions
            .AsNoTracking()
            .Where(x => x.OrderId == id)
            .OrderByDescending(x => x.CreatedAtUtc)
            .ThenByDescending(x => x.Id)
            .ToListAsync(cancellationToken);

        ViewBag.CashPayments = cashPayments;
        ViewBag.CashReceiverNames = cashReceiverNames;
        ViewBag.OrderChangeLogs = changeLogs;
        ViewBag.OrderChangeLogUserNames = changeLogUserNames;

        ViewBag.StatusHistoryUserNames = userNames;

        return View(order);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult UpdateStatus(OrderStatusUpdateViewModel model) =>
        Forbid();

    private string GetDraftImageFolderName()
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "anonymous";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(userId)))[..16];
    }

    private string GetDraftImageFolderPath() =>
        Path.Combine(environment.ContentRootPath, "App_Data", "order-drafts", GetDraftImageFolderName());

    private string GetDraftImageBaseUrl() =>
        (Url.Action(nameof(DraftImage), "Orders") ?? "/Orders/DraftImage") + "?token=";

    private string? ReturnImageToDraft(string? imagePath)
    {
        const string allowedFolder = "/uploads/orders/";
        if (string.IsNullOrWhiteSpace(imagePath) ||
            !imagePath.StartsWith(allowedFolder, StringComparison.OrdinalIgnoreCase))
            return null;

        var fileName = Path.GetFileName(imagePath);
        if (string.IsNullOrWhiteSpace(fileName))
            return null;

        var source = Path.Combine(environment.WebRootPath, "uploads", "orders", fileName);
        if (!System.IO.File.Exists(source))
            return null;

        var draftFolder = GetDraftImageFolderPath();
        Directory.CreateDirectory(draftFolder);
        var destination = Path.Combine(draftFolder, fileName);
        if (System.IO.File.Exists(destination))
        {
            var extension = Path.GetExtension(fileName);
            destination = Path.Combine(draftFolder, $"{Guid.NewGuid():N}{extension}");
            fileName = Path.GetFileName(destination);
        }

        System.IO.File.Move(source, destination);
        return fileName;
    }

    private async Task<string?> PromoteDraftImageAsync(string? token, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(token))
            return null;

        var fileName = Path.GetFileName(token);
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        if (!string.Equals(fileName, token, StringComparison.Ordinal) ||
            !Guid.TryParseExact(Path.GetFileNameWithoutExtension(fileName), "N", out _) ||
            extension is not (".jpg" or ".jpeg" or ".png" or ".webp"))
            throw new InvalidDataException("شناسه تصویر بارگذاری‌شده معتبر نیست؛ تصویر را دوباره انتخاب کنید.");

        var source = Path.Combine(GetDraftImageFolderPath(), fileName);
        if (!System.IO.File.Exists(source))
            throw new InvalidDataException("تصویر موقت پیدا نشد یا منقضی شده است؛ تصویر را دوباره انتخاب کنید.");

        var destinationFolder = Path.Combine(environment.WebRootPath, "uploads", "orders");
        Directory.CreateDirectory(destinationFolder);
        var destinationName = $"{Guid.NewGuid():N}{extension}";
        var destination = Path.Combine(destinationFolder, destinationName);

        await using (var input = System.IO.File.OpenRead(source))
        {
            var header = new byte[12];
            var read = await input.ReadAsync(header.AsMemory(0, header.Length), cancellationToken);
            if (!IsSupportedImage(header, read, extension))
                throw new InvalidDataException("محتوای تصویر بارگذاری‌شده معتبر نیست؛ تصویر را دوباره انتخاب کنید.");
        }

        System.IO.File.Move(source, destination);
        return $"/uploads/orders/{destinationName}";
    }

    private void ValidateImage(Microsoft.AspNetCore.Http.IFormFile? file, string key)
    {
        if (file is null || file.Length == 0)
            return;

        if (file.Length > MaxImageBytes)
            ModelState.AddModelError(key, "حجم هر تصویر حداکثر باید ۵ مگابایت باشد.");

        var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (extension is not (".jpg" or ".jpeg" or ".png" or ".webp"))
            ModelState.AddModelError(key, "فرمت تصویر باید JPG، PNG یا WebP باشد.");
    }

    private async Task<string?> SaveImageAsync(Microsoft.AspNetCore.Http.IFormFile? file, CancellationToken cancellationToken)
    {
        if (file is null || file.Length == 0)
            return null;

        var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
        var folder = Path.Combine(environment.WebRootPath, "uploads", "orders");
        Directory.CreateDirectory(folder);

        await using var stream = file.OpenReadStream();
        var header = new byte[12];
        var read = await stream.ReadAsync(header.AsMemory(0, header.Length), cancellationToken);
        if (!IsSupportedImage(header, read, extension))
            throw new InvalidDataException("محتوای فایل انتخاب‌شده تصویر معتبر نیست.");

        stream.Position = 0;
        var fileName = $"{Guid.NewGuid():N}{extension}";
        var fullPath = Path.Combine(folder, fileName);
        await using (var output = System.IO.File.Create(fullPath))
            await stream.CopyToAsync(output, cancellationToken);

        return $"/uploads/orders/{fileName}";
    }

    private static bool IsSupportedImage(byte[] header, int length, string extension)
    {
        var jpeg = length >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF;
        var png = length >= 8 && header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47;
        var webp = length >= 12 && header[0] == 0x52 && header[1] == 0x49 && header[2] == 0x46 && header[3] == 0x46 &&
                   header[8] == 0x57 && header[9] == 0x45 && header[10] == 0x42 && header[11] == 0x50;
        return (jpeg && extension is ".jpg" or ".jpeg") || (png && extension == ".png") || (webp && extension == ".webp");
    }

    [HttpGet]
    public async Task<IActionResult> Edit(
    long id,
    CancellationToken cancellationToken)
    {
        var perms = await permissions.GetCurrentAsync(cancellationToken);
        if (perms.IsWorkshopMember || !perms.CanEditOrders)
            return Forbid();

        var order = await db.Orders
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

        if (order is null)
            return NotFound();

        if (order.Kind == OrderKind.Sweets)
        {
            return RedirectToAction(nameof(EditSweets), new { id });
        }

        if (order.Kind != OrderKind.BirthdayCake)
        {
            return BadRequest("این سفارش از نوع کیک تولد نیست.");
        }

        var model = new OrderEditViewModel
        {
            Id = order.Id,
            ProductionBranchId = order.ProductionBranchId ?? 0,
            CustomerName = order.CustomerName,
            CustomerPhone = order.CustomerPhone,
            OrderType = order.OrderType,
            CakeType = order.CakeType,
            RequestedWeightKg = order.RequestedWeightKg,
            PricePerKg = order.PricePerKg,
            PrintType = order.PrintType,
            BackgroundColor = order.BackgroundColor,
            MoldType = order.MoldType,
            HasBananaFilling = order.HasBananaFilling,
            HasWalnutFilling = order.HasWalnutFilling,
            WritingLocation = order.WritingLocation,
            CakeText = order.CakeText,
            DesignNotes = order.DesignNotes,
            CurrentSampleImagePath = order.SampleImagePath,
            CurrentPrintImagePath = order.PrintImagePath,
            RequestedDepositAmount = order.RequestedDepositAmount,
            ReferrerCode = order.ReferrerCode,
            DeliveryAt = DateTime.SpecifyKind(order.DeliveryAt, DateTimeKind.Utc).ToLocalTime()
        };

        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(11 * 1024 * 1024)]
    public async Task<IActionResult> Edit(
    long id,
    OrderEditViewModel model,
    CancellationToken cancellationToken)
    {
        var perms = await permissions.GetCurrentAsync(cancellationToken);
        if (perms.IsWorkshopMember || !perms.CanEditOrders)
            return Forbid();

        if (id != model.Id)
            return BadRequest();

        // ProductionBranchId is required for creating an order, but is not editable here.
        // Keep the persisted value unchanged and do not validate the hidden edit-form value.
        ModelState.Remove(nameof(model.ProductionBranchId));

        var order = await db.Orders
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

        if (order is null)
            return NotFound();

        if (order.Kind != OrderKind.BirthdayCake)
            return BadRequest("این سفارش از نوع کیک تولد نیست.");

        // مبلغ نهایی باید حداقل برابر مجموع پرداخت‌های موفق باشد.
        if (model.CalculatedTotal < order.PaidAmount)
        {
            ModelState.AddModelError(
                nameof(model.PricePerKg),
                "مبلغ نهایی نمی‌تواند از مجموع پرداخت‌های موفق سفارش کمتر باشد.");
        }

        // بیعانه درخواستی باید حداقل برابر بیعانه پرداخت‌شده و حداکثر برابر مبلغ نهایی باشد.
        if (model.RequestedDepositAmount < order.DepositAmount ||
            model.RequestedDepositAmount > model.CalculatedTotal)
        {
            ModelState.AddModelError(
                nameof(model.RequestedDepositAmount),
                "بیعانه درخواستی نمی‌تواند از بیعانه پرداخت‌شده کمتر یا از مبلغ نهایی بیشتر باشد.");
        }

        long? referrerId = null;
        if (!string.IsNullOrWhiteSpace(model.ReferrerCode))
        {
            referrerId = await db.Referrers.AsNoTracking()
                .Where(x => x.IsActive && x.Code == model.ReferrerCode.Trim())
                .Select(x => (long?)x.Id)
                .FirstOrDefaultAsync(cancellationToken);

            if (!referrerId.HasValue)
                ModelState.AddModelError(nameof(model.ReferrerCode), "کد معرف معتبر نیست یا در فهرست کارکنان وجود ندارد.");
        }

        // اعتبارسنجی تصاویر جدید
        ValidateImage(model.SampleImage, nameof(model.SampleImage));
        ValidateImage(model.PrintImage, nameof(model.PrintImage));

        // مسیر تصاویر فعلی برای نمایش مجدد فرم
        model.CurrentSampleImagePath = order.SampleImagePath;
        model.CurrentPrintImagePath = order.PrintImagePath;

        if (!ModelState.IsValid)
            return View(model);

        string? newSampleImagePath = null;
        string? newPrintImagePath = null;

        try
        {
            newSampleImagePath = await SaveImageAsync(
                model.SampleImage,
                cancellationToken);

            newPrintImagePath = await SaveImageAsync(
                model.PrintImage,
                cancellationToken);
        }
        catch (InvalidDataException ex)
        {
            DeleteOrderImage(newSampleImagePath);
            DeleteOrderImage(newPrintImagePath);

            ModelState.AddModelError(string.Empty, ex.Message);
            return View(model);
        }
        catch
        {
            DeleteOrderImage(newSampleImagePath);
            DeleteOrderImage(newPrintImagePath);
            throw;
        }

        // مسیر تصاویر قبلی را نگه می‌داریم تا پس از ذخیره موفق حذف شوند.
        var oldSampleImagePath = order.SampleImagePath;
        var oldPrintImagePath = order.PrintImagePath;

        // تبدیل زمان محلی به UTC
        var deliveryAtUtc = DateTime.SpecifyKind(
            model.DeliveryAt,
            DateTimeKind.Local
        ).ToUniversalTime();

        var changedAtUtc = DateTime.UtcNow;
        var changedByUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);

        void AddChangeLog(string fieldName, object? oldValue, object? newValue)
        {
            var oldText = FormatChangeLogValue(oldValue);
            var newText = FormatChangeLogValue(newValue);

            if (string.Equals(oldText, newText, StringComparison.Ordinal))
                return;

            db.OrderChangeLogs.Add(new OrderChangeLog
            {
                OrderId = order.Id,
                FieldName = fieldName,
                OldValue = oldText,
                NewValue = newText,
                ChangedAtUtc = changedAtUtc,
                ChangedByUserId = changedByUserId
            });
        }

        // اطلاعات پایه
        AddChangeLog("نام مشتری", order.CustomerName, model.CustomerName?.Trim());
        AddChangeLog("شماره تماس", order.CustomerPhone, model.CustomerPhone?.Trim());
        AddChangeLog("نوع سفارش", order.OrderType, model.OrderType);
        AddChangeLog("نوع کیک", order.CakeType, model.CakeType);
        AddChangeLog("زمان تحویل", order.DeliveryAt, deliveryAtUtc);

        // مشخصات کیک
        AddChangeLog("وزن درخواستی", order.RequestedWeightKg, model.RequestedWeightKg);
        AddChangeLog("قیمت هر کیلو", order.PricePerKg, model.PricePerKg);
        AddChangeLog("نوع چاپ", order.PrintType, model.PrintType);
        AddChangeLog("رنگ زمینه", order.BackgroundColor, model.BackgroundColor?.Trim());
        AddChangeLog("نوع قالب", order.MoldType, model.MoldType);
        AddChangeLog("فیلینگ موز", order.HasBananaFilling, model.HasBananaFilling);
        AddChangeLog("فیلینگ گردو", order.HasWalnutFilling, model.HasWalnutFilling);
        AddChangeLog("محل نوشته", order.WritingLocation, model.WritingLocation);
        AddChangeLog("متن روی کیک", order.CakeText, model.CakeText?.Trim());
        AddChangeLog("توضیحات طرح", order.DesignNotes, model.DesignNotes?.Trim());

        // تصاویر
        if (newSampleImagePath is not null)
        {
            AddChangeLog(
                "تصویر نمونه کیک",
                string.IsNullOrWhiteSpace(oldSampleImagePath) ? "ثبت نشده" : "تصویر قبلی",
                "تصویر جدید");
        }

        if (newPrintImagePath is not null)
        {
            AddChangeLog(
                "تصویر چاپی",
                string.IsNullOrWhiteSpace(oldPrintImagePath) ? "ثبت نشده" : "تصویر قبلی",
                "تصویر جدید");
        }

        // هزینه‌ها و پرداخت
        AddChangeLog("مبلغ نهایی", order.FinalAmount, model.CalculatedTotal);
        AddChangeLog("بیعانه درخواستی", order.RequestedDepositAmount, model.RequestedDepositAmount);
        AddChangeLog("کد معرف", order.ReferrerCode, model.ReferrerCode?.Trim());

        // به‌روزرسانی اطلاعات قابل ویرایش
        order.DeliveryAt = deliveryAtUtc;

        order.CustomerName = model.CustomerName?.Trim();
        order.CustomerPhone = model.CustomerPhone?.Trim();

        order.OrderType = model.OrderType;
        order.CakeType = model.CakeType;

        order.RequestedWeightKg = model.RequestedWeightKg;
        order.PricePerKg = model.PricePerKg;

        order.PrintType = model.PrintType;
        order.BackgroundColor = model.BackgroundColor?.Trim();
        order.MoldType = model.MoldType;

        order.HasBananaFilling = model.HasBananaFilling;
        order.HasWalnutFilling = model.HasWalnutFilling;

        order.WritingLocation = model.WritingLocation;
        order.CakeText = model.CakeText?.Trim();
        order.DesignNotes = model.DesignNotes?.Trim();

        // فقط در صورت انتخاب تصویر جدید، مسیر تصویر تغییر می‌کند.
        if (newSampleImagePath is not null)
            order.SampleImagePath = newSampleImagePath;

        if (newPrintImagePath is not null)
            order.PrintImagePath = newPrintImagePath;

        order.FinalAmount = model.CalculatedTotal;
        order.RequestedDepositAmount = model.RequestedDepositAmount;

        order.ReferrerCode = model.ReferrerCode?.Trim();
        order.ReferrerId = referrerId;

        order.UpdatedByUserId =
            User.FindFirstValue(ClaimTypes.NameIdentifier);

        try
        {
            if (order.Status is OrderStatus.PendingReview or OrderStatus.Confirmed &&
                ((order.RequestedDepositAmount > 0 && order.DepositAmount >= order.RequestedDepositAmount) ||
                 (order.RequestedDepositAmount == 0 && order.ReferrerId.HasValue)))
            {
                var routed = await productionRouting.TryRouteBirthdayCakeAsync(
                    order,
                    changedByUserId,
                    changedAtUtc,
                    cancellationToken);
                if (!routed)
                    TempData["Warning"] = "اطلاعات سفارش و کد معرف ذخیره شد، اما کارگاه فعال کیک‌سازی پیدا نشد؛ پس از اصلاح تنظیمات شعبه، ویرایش سفارش را دوباره ذخیره کنید.";
            }

            await db.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            // اگر ذخیره اطلاعات سفارش شکست خورد، تصاویر جدید حذف شوند.
            DeleteOrderImage(newSampleImagePath);
            DeleteOrderImage(newPrintImagePath);
            throw;
        }

        // پس از ذخیره موفق، تصاویر قبلی حذف می‌شوند.
        if (newSampleImagePath is not null)
            DeleteOrderImage(oldSampleImagePath);

        if (newPrintImagePath is not null)
            DeleteOrderImage(oldPrintImagePath);

        TempData["Success"] = "اطلاعات سفارش با موفقیت ویرایش شد.";

        return RedirectToAction(nameof(Details), new { id = order.Id });
    }



    [HttpGet]
    public async Task<IActionResult> CreateSweets(CancellationToken cancellationToken)
    {
        if (await IsWorkshopMemberAsync(cancellationToken))
            return Forbid();

        var model = new SweetsOrderFormViewModel();
        await PopulateSweetsFormAsync(model, cancellationToken);
        return View("SweetsForm", model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateSweets(
        SweetsOrderFormViewModel model,
        CancellationToken cancellationToken)
    {
        if (await IsWorkshopMemberAsync(cancellationToken))
            return Forbid();

        Customer? selectedCustomer = null;
        if (!model.CustomerId.HasValue || model.CustomerId.Value <= 0)
        {
            ModelState.AddModelError(nameof(model.CustomerId),
                "ابتدا مشتری را با جست‌وجوی نام، نام خانوادگی یا شماره موبایل انتخاب کنید.");
        }
        else
        {
            selectedCustomer = await db.Customers
                .FirstOrDefaultAsync(x => x.Id == model.CustomerId.Value, cancellationToken);

            if (selectedCustomer is null || !selectedCustomer.IsActive)
            {
                ModelState.AddModelError(nameof(model.CustomerId),
                    "مشتری انتخاب‌شده معتبر یا فعال نیست؛ دوباره مشتری را جست‌وجو و انتخاب کنید.");
                selectedCustomer = null;
            }
            else if ((!string.IsNullOrWhiteSpace(selectedCustomer.Phone) &&
                      (!CustomerPhoneNormalizer.TryNormalize(model.CustomerPhone, out var normalizedPhone) ||
                       !string.Equals(normalizedPhone, selectedCustomer.NormalizedPhone, StringComparison.Ordinal))) ||
                     (string.IsNullOrWhiteSpace(selectedCustomer.Phone) && !string.IsNullOrWhiteSpace(model.CustomerPhone)))
            {
                ModelState.AddModelError(nameof(model.CustomerPhone),
                    "شماره موبایل با مشتری انتخاب‌شده مطابقت ندارد؛ دوباره مشتری را جست‌وجو و انتخاب کنید.");
                selectedCustomer = null;
            }
            else
            {
                model.CustomerName = selectedCustomer.FullName;
                model.CustomerFirstName = selectedCustomer.FirstName;
                model.CustomerLastName = selectedCustomer.LastName;
                model.CustomerPhone = string.IsNullOrWhiteSpace(selectedCustomer.Phone) ? string.Empty : selectedCustomer.Phone;
                ModelState.Remove(nameof(model.CustomerName));
                ModelState.Remove(nameof(model.CustomerFirstName));
                ModelState.Remove(nameof(model.CustomerLastName));
                ModelState.Remove(nameof(model.CustomerPhone));
            }
        }

        var selectedBranchExists = await db.Branches.AnyAsync(
            x => x.Id == model.ProductionBranchId && x.IsActive,
            cancellationToken);
        if (!selectedBranchExists)
            ModelState.AddModelError(nameof(model.ProductionBranchId), "شعبه انتخاب‌شده معتبر یا فعال نیست.");

        long? referrerId = null;
        if (!string.IsNullOrWhiteSpace(model.ReferrerCode))
        {
            referrerId = await db.Referrers.AsNoTracking()
                .Where(x => x.IsActive && x.Code == model.ReferrerCode.Trim())
                .Select(x => (long?)x.Id)
                .FirstOrDefaultAsync(cancellationToken);

            if (!referrerId.HasValue)
                ModelState.AddModelError(nameof(model.ReferrerCode), "کد معرف معتبر نیست یا در فهرست کارکنان وجود ندارد.");
        }

        var orderItems = await PrepareSweetsItemsAsync(
            model,
            model.ProductionBranchId,
            allowedInactiveProductIds: null,
            allowedInactiveWorkshopIds: null,
            cancellationToken);

        var finalAmount = orderItems.Sum(x => x.LineTotal);
        var autoDepositAmount = Math.Round(Math.Max(0m, finalAmount) * 0.5m, 0, MidpointRounding.AwayFromZero);
        model.RequestedDepositAmount = autoDepositAmount;
        ModelState.Remove(nameof(model.RequestedDepositAmount));

        if (!ModelState.IsValid)
        {
            await PopulateSweetsFormAsync(model, cancellationToken);
            return View("SweetsForm", model);
        }

        var now = DateTime.UtcNow;
        var actorUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var order = new Order
        {
            Kind = OrderKind.Sweets,
            Channel = OrderChannel.InPerson,
            Status = OrderStatus.PendingReview,
            CreatedByUserId = actorUserId,
            UpdatedByUserId = null,
            CreatedAtUtc = now,
            ProductionBranchId = model.ProductionBranchId,
            DeliveryAt = DateTime.SpecifyKind(model.DeliveryAt, DateTimeKind.Local).ToUniversalTime(),
            CustomerId = selectedCustomer!.Id,
            CustomerName = selectedCustomer.FullName,
            CustomerPhone = selectedCustomer.Phone,
            RahkaranCustomerId = selectedCustomer.RahkaranCustomerId,
            OrderType = "شیرینی",
            CakeType = CakeType.Cream,
            RequestedWeightKg = Math.Round(orderItems.Sum(x => x.EstimatedWeightKg ?? (x.Unit == ProductUnit.Kilogram ? x.Quantity : 0m)), 2, MidpointRounding.AwayFromZero),
            PricePerKg = 0m,
            DesignNotes = string.IsNullOrWhiteSpace(model.DesignNotes) ? null : model.DesignNotes.Trim(),
            FinalAmount = finalAmount,
            RequestedDepositAmount = autoDepositAmount,
            DepositAmount = 0m,
            ReferrerCode = string.IsNullOrWhiteSpace(model.ReferrerCode) ? null : model.ReferrerCode.Trim(),
            ReferrerId = referrerId,
            Items = orderItems
        };

        order.StatusHistory.Add(new OrderStatusHistory
        {
            PreviousStatus = OrderStatus.PendingReview,
            NewStatus = order.Status,
            ChangedAtUtc = now,
            ChangedByUserId = actorUserId,
            Note = autoDepositAmount > 0
                ? "ثبت سفارش شیرینی؛ در انتظار پرداخت کامل بیعانه و ارجاع خودکار به کارگاه"
                : "ثبت سفارش شیرینی بدون بیعانه؛ تا ثبت معرف معتبر به کارگاه ارجاع نمی‌شود"
        });

        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            order.OrderNumber = await orderNumbers.ReserveAsync(order.CreatedAtUtc, cancellationToken);
            db.Orders.Add(order);
            await db.SaveChangesAsync(cancellationToken);

            if (order.RequestedDepositAmount == 0 && !string.IsNullOrWhiteSpace(order.ReferrerCode))
            {
                var routed = await productionRouting.TryRouteOrderAsync(
                    order,
                    actorUserId,
                    DateTime.UtcNow,
                    cancellationToken);

                if (!routed)
                {
                    TempData["Warning"] = "سفارش شیرینی ثبت شد، اما ارجاع خودکار به کارگاه کامل نشد؛ تنظیمات کارگاه‌های شعبه را بررسی کنید.";
                }
            }

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Failed to save sweets order. CustomerId={CustomerId}", selectedCustomer?.Id);
            ModelState.AddModelError(string.Empty,
                "ذخیره سفارش شیرینی در پایگاه داده انجام نشد. اطلاعات واردشده حفظ شده‌اند؛ لطفاً دوباره تلاش کنید.");
            await PopulateSweetsFormAsync(model, cancellationToken);
            return View("SweetsForm", model);
        }

        await notificationDispatcher.NotifyOrderCreatedAsync(order.Id, cancellationToken);

        TempData["Success"] = order.Status == OrderStatus.SentToWorkshop
            ? $"سفارش شیرینی {order.OrderNumber} ثبت و به کارگاه‌های مربوطه ارجاع شد."
            : order.RequestedDepositAmount == 0 && string.IsNullOrWhiteSpace(order.ReferrerCode)
                ? $"سفارش شیرینی {order.OrderNumber} ثبت شد؛ تا ثبت کد معرف معتبر به کارگاه ارجاع نمی‌شود."
                : $"سفارش شیرینی {order.OrderNumber} ثبت شد؛ پس از پرداخت کامل بیعانه به کارگاه‌های مربوطه ارجاع خواهد شد.";

        return RedirectToAction("Checkout", "OrderPayments", new { orderId = order.Id });
    }

    [HttpGet]
    public async Task<IActionResult> EditSweets(
        long id,
        CancellationToken cancellationToken)
    {
        var perms = await permissions.GetCurrentAsync(cancellationToken);
        if (perms.IsWorkshopMember || !perms.CanEditOrders)
            return Forbid();

        var order = await db.Orders
            .AsNoTracking()
            .Include(x => x.Items)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

        if (order is null)
            return NotFound();

        if (order.Kind != OrderKind.Sweets)
            return RedirectToAction(nameof(Edit), new { id });

        var model = new SweetsOrderFormViewModel
        {
            Id = order.Id,
            OrderNumber = order.OrderNumber,
            ProductionBranchId = order.ProductionBranchId ?? 0,
            CustomerId = order.CustomerId,
            CustomerName = order.CustomerName,
            CustomerPhone = order.CustomerPhone,
            DeliveryAt = DateTime.SpecifyKind(order.DeliveryAt, DateTimeKind.Utc).ToLocalTime(),
            DesignNotes = order.DesignNotes,
            RequestedDepositAmount = order.RequestedDepositAmount,
            ReferrerCode = order.ReferrerCode,
            ExistingDepositAmount = order.DepositAmount,
            ExistingPaidAmount = order.PaidAmount,
            Items = order.Items
                .OrderBy(x => x.Id)
                .Select(x => new SweetsOrderItemInputViewModel
                {
                    ProductId = x.ProductId,
                    WorkshopId = x.WorkshopId,
                    RequestedPieces = x.RequestedPieces,
                    Quantity = x.Quantity,
                    UnitPrice = x.UnitPrice,
                    Notes = x.Notes
                })
                .ToList()
        };

        await PopulateSweetsFormAsync(model, cancellationToken);
        return View("SweetsForm", model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> EditSweets(
        long id,
        SweetsOrderFormViewModel model,
        CancellationToken cancellationToken)
    {
        var perms = await permissions.GetCurrentAsync(cancellationToken);
        if (perms.IsWorkshopMember || !perms.CanEditOrders)
            return Forbid();

        if (id != model.Id)
            return BadRequest();

        ModelState.Remove(nameof(model.ProductionBranchId));

        var order = await db.Orders
            .Include(x => x.Items)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

        if (order is null)
            return NotFound();

        if (order.Kind != OrderKind.Sweets)
            return BadRequest("این سفارش از نوع شیرینی نیست.");

        var branchId = order.ProductionBranchId ?? 0;
        model.ProductionBranchId = branchId;
        model.OrderNumber = order.OrderNumber;
        model.ExistingDepositAmount = order.DepositAmount;
        model.ExistingPaidAmount = order.PaidAmount;

        if (string.IsNullOrWhiteSpace(model.CustomerName))
            ModelState.AddModelError(nameof(model.CustomerName), "نام مشتری را وارد کنید.");

        long? referrerId = null;
        if (!string.IsNullOrWhiteSpace(model.ReferrerCode))
        {
            referrerId = await db.Referrers.AsNoTracking()
                .Where(x => x.IsActive && x.Code == model.ReferrerCode.Trim())
                .Select(x => (long?)x.Id)
                .FirstOrDefaultAsync(cancellationToken);

            if (!referrerId.HasValue)
                ModelState.AddModelError(nameof(model.ReferrerCode), "کد معرف معتبر نیست یا در فهرست کارکنان وجود ندارد.");
        }

        var existingProductIds = order.Items.Select(x => x.ProductId).ToHashSet();
        var existingWorkshopIds = order.Items.Select(x => x.WorkshopId).ToHashSet();

        var newOrderItems = await PrepareSweetsItemsAsync(
            model,
            branchId,
            existingProductIds,
            existingWorkshopIds,
            cancellationToken);

        var finalAmount = newOrderItems.Sum(x => x.LineTotal);
        if (finalAmount < order.PaidAmount)
        {
            ModelState.AddModelError(string.Empty,
                "مبلغ نهایی سفارش نمی‌تواند از مجموع پرداخت‌های موفق ثبت‌شده کمتر باشد.");
        }

        var autoDeposit = Math.Round(Math.Max(0m, finalAmount) * 0.5m, 0, MidpointRounding.AwayFromZero);
        var effectiveDeposit = Math.Max(order.DepositAmount, Math.Min(finalAmount, autoDeposit));
        model.RequestedDepositAmount = effectiveDeposit;
        ModelState.Remove(nameof(model.RequestedDepositAmount));

        if (!ModelState.IsValid)
        {
            await PopulateSweetsFormAsync(model, cancellationToken);
            return View("SweetsForm", model);
        }

        var changedByUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var changedAtUtc = DateTime.UtcNow;
        var deliveryAtUtc = DateTime.SpecifyKind(model.DeliveryAt, DateTimeKind.Local).ToUniversalTime();

        void AddChangeLog(string fieldName, object? oldValue, object? newValue)
        {
            var oldText = FormatChangeLogValue(oldValue);
            var newText = FormatChangeLogValue(newValue);
            if (string.Equals(oldText, newText, StringComparison.Ordinal))
                return;

            db.OrderChangeLogs.Add(new OrderChangeLog
            {
                OrderId = order.Id,
                FieldName = fieldName,
                OldValue = oldText,
                NewValue = newText,
                ChangedAtUtc = changedAtUtc,
                ChangedByUserId = changedByUserId
            });
        }

        static string SummarizeItems(IEnumerable<OrderItem> items) =>
            string.Join("، ", items.Select(x =>
            {
                var piecesPart = x.RequestedPieces.HasValue ? $" ({x.RequestedPieces.Value:0.##} عدد)" : string.Empty;
                return $"{x.ProductName}: {x.Quantity:0.###} {SweetsOrderFormViewModel.GetUnitLabel(x.Unit)}{piecesPart} × {x.UnitPrice:N0}";
            }));

        AddChangeLog("نام مشتری", order.CustomerName, model.CustomerName?.Trim());
        AddChangeLog("شماره تماس", order.CustomerPhone, string.IsNullOrWhiteSpace(model.CustomerPhone) ? null : model.CustomerPhone.Trim());
        AddChangeLog("زمان تحویل", order.DeliveryAt, deliveryAtUtc);
        AddChangeLog("توضیحات سفارش", order.DesignNotes, string.IsNullOrWhiteSpace(model.DesignNotes) ? null : model.DesignNotes.Trim());
        AddChangeLog("اقلام سفارش شیرینی", SummarizeItems(order.Items.OrderBy(x => x.Id)), SummarizeItems(newOrderItems));
        AddChangeLog("مبلغ نهایی", order.FinalAmount, finalAmount);
        AddChangeLog("بیعانه درخواستی", order.RequestedDepositAmount, effectiveDeposit);
        AddChangeLog("کد معرف", order.ReferrerCode, string.IsNullOrWhiteSpace(model.ReferrerCode) ? null : model.ReferrerCode.Trim());

        order.CustomerName = model.CustomerName?.Trim();
        order.CustomerPhone = string.IsNullOrWhiteSpace(model.CustomerPhone) ? null : model.CustomerPhone.Trim();
        order.DeliveryAt = deliveryAtUtc;
        order.DesignNotes = string.IsNullOrWhiteSpace(model.DesignNotes) ? null : model.DesignNotes.Trim();
        order.RequestedWeightKg = Math.Round(newOrderItems.Sum(x => x.EstimatedWeightKg ?? (x.Unit == ProductUnit.Kilogram ? x.Quantity : 0m)), 2, MidpointRounding.AwayFromZero);
        order.FinalAmount = finalAmount;
        order.RequestedDepositAmount = effectiveDeposit;
        order.ReferrerCode = string.IsNullOrWhiteSpace(model.ReferrerCode) ? null : model.ReferrerCode.Trim();
        order.ReferrerId = referrerId;
        order.UpdatedByUserId = changedByUserId;

        var oldItemIds = order.Items.Select(x => x.Id).ToList();
        if (oldItemIds.Count > 0)
        {
            var linkedTaskItems = await db.ProductionTaskItems
                .Where(x => x.OrderItemId.HasValue && oldItemIds.Contains(x.OrderItemId.Value))
                .ToListAsync(cancellationToken);

            foreach (var taskItem in linkedTaskItems)
                taskItem.OrderItemId = null;
        }

        db.OrderItems.RemoveRange(order.Items);
        order.Items.Clear();
        foreach (var newItem in newOrderItems)
            order.Items.Add(newItem);

        await db.SaveChangesAsync(cancellationToken);

        if (order.Status is OrderStatus.PendingReview or OrderStatus.Confirmed &&
            ((order.RequestedDepositAmount > 0 && order.DepositAmount >= order.RequestedDepositAmount) ||
             (order.RequestedDepositAmount == 0 && order.ReferrerId.HasValue)))
        {
            var routed = await productionRouting.TryRouteOrderAsync(
                order,
                changedByUserId,
                changedAtUtc,
                cancellationToken);

            if (!routed)
                TempData["Warning"] = "اطلاعات سفارش شیرینی ذخیره شد، اما ارجاع به کارگاه تکمیل نشد؛ تنظیمات کارگاه‌های شعبه را بررسی کنید.";

            await db.SaveChangesAsync(cancellationToken);
        }

        TempData["Success"] = "اطلاعات سفارش شیرینی با موفقیت ویرایش شد.";
        return RedirectToAction(nameof(Details), new { id = order.Id });
    }

    private async Task PopulateSweetsFormAsync(
        SweetsOrderFormViewModel model,
        CancellationToken cancellationToken)
    {
        var branches = await db.Branches
            .AsNoTracking()
            .Where(x => x.IsActive)
            .OrderBy(x => x.Name)
            .Select(x => new { x.Id, x.Name })
            .ToListAsync(cancellationToken);

        if (model.Id == 0 && model.ProductionBranchId <= 0 && branches.Count == 1)
            model.ProductionBranchId = branches[0].Id;

        if (model.Id > 0 && model.ProductionBranchId > 0)
        {
            model.ProductionBranchName = await db.Branches
                .AsNoTracking()
                .Where(x => x.Id == model.ProductionBranchId)
                .Select(x => x.Name)
                .FirstOrDefaultAsync(cancellationToken);
        }

        model.ProductionBranches = branches
            .Select(x => new Microsoft.AspNetCore.Mvc.Rendering.SelectListItem
            {
                Value = x.Id.ToString(CultureInfo.InvariantCulture),
                Text = x.Name,
                Selected = x.Id == model.ProductionBranchId
            })
            .ToList();

        var categories = await db.ProductCategories
            .AsNoTracking()
            .Where(x => x.IsActive)
            .OrderBy(x => x.Name)
            .Select(x => new { x.Id, x.Name })
            .ToListAsync(cancellationToken);

        var workshops = await db.Workshops
            .AsNoTracking()
            .Where(x => x.IsActive)
            .OrderBy(x => x.Name)
            .Select(x => new { x.Id, x.Name, x.BranchId })
            .ToListAsync(cancellationToken);

        var rawProducts = await db.Products
            .AsNoTracking()
            .Where(x => x.IsActive && x.Category.IsActive)
            .OrderBy(x => x.Name)
            .Select(x => new
            {
                x.Id,
                x.Code,
                x.Name,
                x.CategoryId,
                CategoryName = x.Category.Name,
                x.Unit,
                x.PiecesPerKg,
                Routings = x.WorkshopRoutings
                    .Where(r => r.Branch.IsActive && r.Workshop.IsActive)
                    .Select(r => new { r.BranchId, r.WorkshopId })
                    .ToList()
            })
            .ToListAsync(cancellationToken);

        // Also include any products already referenced on an existing order being edited.
        if (model.Id > 0)
        {
            var itemProductIds = model.Items
                .Where(x => x.ProductId.HasValue)
                .Select(x => x.ProductId!.Value)
                .Distinct()
                .Except(rawProducts.Select(x => x.Id))
                .ToList();

            if (itemProductIds.Count > 0)
            {
                var extraProducts = await db.Products
                    .AsNoTracking()
                    .Where(x => itemProductIds.Contains(x.Id))
                    .Select(x => new
                    {
                        x.Id,
                        x.Code,
                        x.Name,
                        x.CategoryId,
                        CategoryName = x.Category.Name,
                        x.Unit,
                        x.PiecesPerKg,
                        Routings = x.WorkshopRoutings
                            .Select(r => new { r.BranchId, r.WorkshopId })
                            .ToList()
                    })
                    .ToListAsync(cancellationToken);

                rawProducts.AddRange(extraProducts);
            }
        }

        var products = rawProducts.Select(p => new
        {
            p.Id,
            p.Code,
            p.Name,
            p.CategoryId,
            p.CategoryName,
            Unit = (int)p.Unit,
            UnitLabel = SweetsOrderFormViewModel.GetUnitLabel(p.Unit),
            p.PiecesPerKg,
            Routings = p.Routings
                .GroupBy(r => r.BranchId)
                .ToDictionary(g => g.Key.ToString(CultureInfo.InvariantCulture), g => g.First().WorkshopId)
        }).ToList();

        model.CatalogJson = JsonSerializer.Serialize(
            new { categories, workshops, products },
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
    }

    private async Task<List<OrderItem>> PrepareSweetsItemsAsync(
        SweetsOrderFormViewModel model,
        long branchId,
        HashSet<long>? allowedInactiveProductIds,
        HashSet<long>? allowedInactiveWorkshopIds,
        CancellationToken cancellationToken)
    {
        var nonEmptyItems = (model.Items ?? new List<SweetsOrderItemInputViewModel>())
            .Where(x =>
                x.ProductId.HasValue ||
                x.WorkshopId.HasValue ||
                x.RequestedPieces.HasValue ||
                x.Quantity > 0 ||
                x.UnitPrice > 0 ||
                !string.IsNullOrWhiteSpace(x.Notes))
            .ToList();

        model.Items = nonEmptyItems;

        if (nonEmptyItems.Count == 0)
        {
            ModelState.AddModelError(nameof(model.Items), "حداقل یک قلم شیرینی برای سفارش وارد کنید.");
            return new List<OrderItem>();
        }

        var productIds = nonEmptyItems
            .Where(x => x.ProductId is > 0)
            .Select(x => x.ProductId!.Value)
            .Distinct()
            .ToList();

        var productsById = await db.Products
            .AsNoTracking()
            .Include(x => x.WorkshopRoutings)
            .Where(x => productIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, cancellationToken);

        var branchWorkshopsById = branchId > 0
            ? await db.Workshops
                .AsNoTracking()
                .Where(x => x.BranchId == branchId)
                .ToDictionaryAsync(x => x.Id, cancellationToken)
            : new Dictionary<long, Workshop>();

        var result = new List<OrderItem>(nonEmptyItems.Count);

        for (var i = 0; i < nonEmptyItems.Count; i++)
        {
            var row = nonEmptyItems[i];
            var rowNumber = i + 1;

            if (row.ProductId is not > 0 || !productsById.TryGetValue(row.ProductId.Value, out var product) ||
                (!product.IsActive && (allowedInactiveProductIds is null || !allowedInactiveProductIds.Contains(product.Id))))
            {
                ModelState.AddModelError($"Items[{i}].ProductId", $"محصول معتبر برای ردیف {rowNumber} انتخاب نشده است.");
                continue;
            }

            var workshopId = row.WorkshopId;
            if (workshopId is not > 0 && branchId > 0)
            {
                workshopId = product.WorkshopRoutings
                    .FirstOrDefault(r => r.BranchId == branchId)?.WorkshopId;
            }

            if (workshopId is not > 0 ||
                !branchWorkshopsById.TryGetValue(workshopId.Value, out var workshop) ||
                (!workshop.IsActive && (allowedInactiveWorkshopIds is null || !allowedInactiveWorkshopIds.Contains(workshop.Id))))
            {
                ModelState.AddModelError($"Items[{i}].WorkshopId", $"کارگاه معتبر در شعبه انتخاب‌شده برای ردیف {rowNumber} انتخاب نشده است.");
                continue;
            }

            decimal? requestedPieces = row.RequestedPieces is > 0
                ? Math.Round(row.RequestedPieces.Value, 2, MidpointRounding.AwayFromZero)
                : null;

            decimal? piecesPerKg = product.PiecesPerKg is > 0 ? product.PiecesPerKg.Value : null;
            decimal? estimatedWeightKg = requestedPieces.HasValue && piecesPerKg.HasValue
                ? Math.Round(requestedPieces.Value / piecesPerKg.Value, 3, MidpointRounding.AwayFromZero)
                : null;

            var quantity = row.Quantity;
            if (quantity <= 0 && requestedPieces.HasValue)
            {
                if (product.Unit == ProductUnit.Kilogram && estimatedWeightKg.HasValue)
                    quantity = estimatedWeightKg.Value;
                else if (product.Unit == ProductUnit.Piece)
                    quantity = requestedPieces.Value;
            }

            if (product.Unit == ProductUnit.Kilogram && quantity > 0 && !estimatedWeightKg.HasValue)
                estimatedWeightKg = Math.Round(quantity, 3, MidpointRounding.AwayFromZero);

            quantity = Math.Round(Math.Max(0m, quantity), 3, MidpointRounding.AwayFromZero);
            row.Quantity = quantity;
            row.WorkshopId = workshop.Id;

            if (quantity <= 0)
            {
                ModelState.AddModelError($"Items[{i}].Quantity", $"مقدار یا وزن ردیف {rowNumber} باید بزرگ‌تر از صفر باشد.");
                continue;
            }

            var unitPrice = Math.Round(Math.Max(0m, row.UnitPrice), 0, MidpointRounding.AwayFromZero);
            var lineTotal = Math.Round(quantity * unitPrice, 0, MidpointRounding.AwayFromZero);

            result.Add(new OrderItem
            {
                ProductId = product.Id,
                ProductName = product.Name,
                Unit = product.Unit,
                WorkshopId = workshop.Id,
                RequestedPieces = requestedPieces,
                PiecesPerKgSnapshot = piecesPerKg,
                EstimatedWeightKg = estimatedWeightKg,
                Notes = string.IsNullOrWhiteSpace(row.Notes) ? null : row.Notes.Trim(),
                Quantity = quantity,
                UnitPrice = unitPrice,
                LineTotal = lineTotal
            });
        }

        return result;
    }

    [HttpGet]
    public async Task<IActionResult> Print(
        long id,
        CancellationToken cancellationToken)
    {
        var perms = await permissions.GetCurrentAsync(cancellationToken);
        if (!perms.IsWorkshopMember && !perms.CanPrintOrderSlip)
            return Forbid();

        var order = await db.Orders
            .AsNoTracking()
            .Include(x => x.ProductionBranch)
            .Include(x => x.Customer)
            .Include(x => x.Referrer)
            .Include(x => x.Items)
                .ThenInclude(x => x.Workshop)
            .FirstOrDefaultAsync(x => x.Id == id &&
                (!perms.IsWorkshopMember || (perms.WorkshopId.HasValue && x.ProductionTasks.Any(t => t.WorkshopId == perms.WorkshopId.Value))),
                cancellationToken);

        if (order is null)
            return NotFound();

        var creatorDisplayName = "نامشخص";
        if (!string.IsNullOrWhiteSpace(order.CreatedByUserId))
        {
            var foundName = await db.Users
                .AsNoTracking()
                .Where(u => u.Id == order.CreatedByUserId)
                .Select(u => u.DisplayName)
                .FirstOrDefaultAsync(cancellationToken);
            if (!string.IsNullOrWhiteSpace(foundName))
                creatorDisplayName = foundName.Trim();
        }

        var printSettings = await notificationDispatcher.GetOrCreatePrintSettingsAsync(cancellationToken);

        string? customerAddress = null;
        if (!string.IsNullOrWhiteSpace(order.Customer?.AddressesJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(order.Customer.AddressesJson);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in doc.RootElement.EnumerateArray())
                    {
                        if (el.TryGetProperty("Address", out var addrProp) && !string.IsNullOrWhiteSpace(addrProp.GetString()))
                        {
                            customerAddress = addrProp.GetString();
                            break;
                        }
                        if (el.TryGetProperty("FullAddress", out var fullProp) && !string.IsNullOrWhiteSpace(fullProp.GetString()))
                        {
                            customerAddress = fullProp.GetString();
                            break;
                        }
                    }
                }
            }
            catch (JsonException)
            {
            }
        }

        return View(new OrderPrintViewModel
        {
            Order = order,
            Settings = printSettings,
            CreatorDisplayName = creatorDisplayName,
            CustomerAddress = customerAddress
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelOrder(
        long id,
        string? reason,
        CancellationToken cancellationToken)
    {
        var perms = await permissions.GetCurrentAsync(cancellationToken);
        if (perms.IsWorkshopMember || !perms.CanCancelOrders)
            return Forbid();

        if (string.IsNullOrWhiteSpace(reason))
        {
            TempData["Error"] = "وارد کردن دلیل لغو سفارش الزامی است.";
            return RedirectToAction(nameof(Details), new { id });
        }

        var trimmedReason = reason.Trim();
        if (trimmedReason.Length > 1000)
        {
            TempData["Error"] = "دلیل لغو سفارش نمی‌تواند بیشتر از ۱۰۰۰ نویسه باشد.";
            return RedirectToAction(nameof(Details), new { id });
        }

        await using var transaction = await db.Database.BeginTransactionAsync(
            IsolationLevel.Serializable,
            cancellationToken);

        var order = await db.Orders
            .Include(x => x.StatusHistory)
            .Include(x => x.ProductionTasks)
                .ThenInclude(t => t.History)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

        if (order is null)
            return NotFound();

        if (order.Status == OrderStatus.Cancelled)
        {
            TempData["Warning"] = "این سفارش قبلاً لغو شده است.";
            return RedirectToAction(nameof(Details), new { id });
        }

        if (order.Status == OrderStatus.Delivered)
        {
            TempData["Error"] = "امکان لغو سفارش تحویل‌شده وجود ندارد.";
            return RedirectToAction(nameof(Details), new { id });
        }

        var now = DateTime.UtcNow;
        var previousStatus = order.Status;
        order.Status = OrderStatus.Cancelled;
        order.CancellationReason = trimmedReason;
        order.CancelledAtUtc = now;
        order.CancelledByUserId = perms.UserId;
        order.UpdatedByUserId = perms.UserId;

        order.StatusHistory.Add(new OrderStatusHistory
        {
            PreviousStatus = previousStatus,
            NewStatus = OrderStatus.Cancelled,
            ChangedAtUtc = now,
            ChangedByUserId = perms.UserId,
            Note = $"لغو سفارش: {trimmedReason}"
        });

        db.OrderChangeLogs.Add(new OrderChangeLog
        {
            OrderId = order.Id,
            FieldName = "وضعیت سفارش",
            OldValue = previousStatus.ToString(),
            NewValue = $"لغو شده ({trimmedReason})",
            ChangedAtUtc = now,
            ChangedByUserId = perms.UserId
        });

        foreach (var task in order.ProductionTasks)
        {
            if (task.Status is ProductionTaskStatus.Pending or ProductionTaskStatus.InProgress or ProductionTaskStatus.AwaitingWorkshopReview)
            {
                var prevTaskStatus = task.Status;
                task.Status = ProductionTaskStatus.Cancelled;
                task.UpdatedAtUtc = now;
                task.UpdatedByUserId = perms.UserId;
                task.History.Add(new ProductionTaskHistory
                {
                    PreviousStatus = prevTaskStatus,
                    NewStatus = ProductionTaskStatus.Cancelled,
                    ChangedAtUtc = now,
                    ChangedByUserId = perms.UserId,
                    Note = $"لغو خودکار وظیفه در پی لغو سفارش: {trimmedReason}"
                });
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await notificationDispatcher.NotifyOrderCancelledAsync(order.Id, trimmedReason, cancellationToken);

        TempData["Success"] = $"سفارش {order.OrderNumber} با موفقیت لغو شد.";
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ConfirmAndRoute(
        long id,
        CancellationToken cancellationToken)
    {
        if (await IsWorkshopMemberAsync(cancellationToken))
            return Forbid();

        await using var transaction = await db.Database.BeginTransactionAsync(
            IsolationLevel.Serializable,
            cancellationToken);

        var order = await db.Orders
            .FromSqlInterpolated($"SELECT * FROM [Orders] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {id}")
            .SingleOrDefaultAsync(cancellationToken);

        if (order is null)
            return NotFound();

        if (order.Status is OrderStatus.Cancelled or OrderStatus.Rejected)
        {
            TempData["Error"] = "امکان تأیید سفارش لغوشده یا ردشده وجود ندارد.";
            return RedirectToAction(nameof(Details), new { id });
        }

        var actorUserId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var routed = await productionRouting.TryRouteBirthdayCakeAsync(
            order,
            actorUserId,
            DateTime.UtcNow,
            cancellationToken);

        if (!routed && order.Status == OrderStatus.PendingReview)
        {
            await transaction.RollbackAsync(cancellationToken);
            TempData["Error"] = "شرط بیعانه کامل یا کد معرف معتبر برقرار نیست یا کارگاه فعال کیک‌سازی پیدا نشد.";
            return RedirectToAction(nameof(Details), new { id });
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        TempData[routed ? "Success" : "Warning"] = routed
            ? "سفارش تأیید شد، به کارگاه ارجاع گردید و در صف ارسال به راهکاران قرار گرفت."
            : "سفارش تأیید شد، اما ارجاع به کارگاه تکمیل نشد؛ تنظیمات کارگاه شعبه را بررسی کنید.";
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> PreviewRahkaranInvoice(
        long id, long invoicePatternId, int invoiceType, int salesOrderReferenceType, decimal? receivedCash,
        [FromServices] IRahkaranRetailSalesOrderClient client,
        [FromServices] RahkaranDevelopmentLog developmentLog, CancellationToken cancellationToken)
    {
        if (!environment.IsDevelopment())
            return NotFound();

        var order = await db.Orders.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (order is null)
            return NotFound();

        if (!rahkaranOptions.Value.Enabled || !rahkaranOptions.Value.UseRetailSalesOrderApi ||
            !long.TryParse(order.RahkaranSalesRequestId, out var remoteId) || remoteId <= 0 ||
            invoicePatternId <= 0 || invoiceType <= 0 || salesOrderReferenceType < 0 ||
            !ModelState.IsValid)
        {
            TempData["Error"] = "شناسه فروش و مقادیر الگو، نوع فاکتور و نوع مبنا را بررسی کنید.";
            return RedirectToAction(nameof(Details), new { id });
        }

        try
        {
            var result = await client.ReadInvoiceBaseItemsAsync(remoteId, cancellationToken);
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

            var document = new
            {
                id = 0, documentPatternId = invoicePatternId, documentType = invoiceType,
                first.customerId, first.currencyId, first.salesAreaId, first.inventoryId,
                settlementPolicyId = first.settlementPolicyId ?? rahkaranOptions.Value.RetailSettlementPolicyId,
                status = 1, policies = Array.Empty<object>(),
                data = new { loyaltyProgramID = rahkaranOptions.Value.RetailLoyaltyProgramId, discountCards = Array.Empty<object>() },
                items = lines.Select(x => new
                {
                    id = 0, x.referenceId, referenceType = salesOrderReferenceType,
                    x.productId, x.unitId, x.quantity, x.inventoryId, x.fee, price = x.quantity * x.fee,
                    policies = Array.Empty<object>(), toppings = Array.Empty<object>()
                }).ToArray()
            };
            var calculated = await client.PreviewInvoiceAsync(document, cancellationToken);
            if (!calculated.TryGetProperty("items", out var calculatedItems) ||
                calculatedItems.ValueKind != System.Text.Json.JsonValueKind.Array ||
                !lines.Select(x => x.referenceId).Order()
                    .SequenceEqual(calculatedItems.EnumerateArray().Select(x => InvoiceNumber(x, "referenceId")).Order()))
                throw new InvalidOperationException("راهکاران ارجاع اقلام سفارش را در پیش‌نمایش حفظ نکرد.");

            var net = InvoiceNumber(calculated, "netPrice");
            if (receivedCash.HasValue)
            {
                TempData["RahkaranSettlementCheck"] = await SaveTestCashInvoiceAsync(
                    order, remoteId, calculated, receivedCash.Value, client, developmentLog, cancellationToken);
                return RedirectToAction(nameof(Details), new { id });
            }
            developmentLog.Write("retail.invoice.preview", id, null, new
            {
                salesOrderId = remoteId, invoicePatternId, invoiceType, salesOrderReferenceType,
                baseItems = document.items.Select(x => new { x.referenceId, x.productId, x.quantity }),
                returnedItems = calculatedItems.EnumerateArray().Select(item => new
                {
                    referenceId = InvoiceNumber(item, "referenceId"),
                    referenceType = InvoiceNumber(item, "referenceType")
                }).ToArray(),
                netPrice = net
            });
            TempData["RahkaranSettlementCheck"] =
                $"پیش‌نمایش فاکتور سفارش {remoteId} | تعداد اقلام مبنا: {lines.Count} | خالص فاکتور: {net?.ToString("N0") ?? "اعلام نشد"} ریال";
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = ex.Message;
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or IOException or UnauthorizedAccessException ||
            ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Rahkaran invoice preview failed for order {OrderId} ({ErrorType}).", id, ex.GetType().Name);
            TempData["Error"] = "راهکاران پیش‌نمایش فاکتور مبنادار را برنگرداند.";
        }

        return RedirectToAction(nameof(Details), new { id });
    }

    private async Task<string> SaveTestCashInvoiceAsync(Order order, long remoteId,
        System.Text.Json.JsonElement calculated, decimal cash, IRahkaranRetailSalesOrderClient client,
        RahkaranDevelopmentLog developmentLog, CancellationToken cancellationToken)
    {
        var remote = await client.GetSalesOrderAsync(remoteId, cancellationToken);
        var booking = remote.Order;
        var net = InvoiceNumber(calculated, "netPrice");
        if (!remote.Succeeded || booking is null || net is null || booking.NetPrice != net ||
            booking.Receipts is null || booking.Receipts.Sum(x => x.Amount) != order.DepositAmount ||
            booking.Payments?.Any(x => x.Amount != 0) == true ||
            order.PaidAmount != order.DepositAmount || order.DepositAmount <= 0 ||
            cash <= 0 || cash != net - order.DepositAmount ||
            await db.RahkaranReceiptOutbox.AsNoTracking().AnyAsync(
                x => x.OrderId == order.Id && x.Purpose == PaymentPurpose.Settlement, cancellationToken))
            throw new InvalidOperationException("مبلغ سفارش، بیعانه، مانده نقدی یا وضعیت دریافت قبلی برای ثبت آزمایشی تطبیق ندارد.");

        if (!calculated.TryGetProperty("settlmentPolicyMethods", out var groups) ||
            groups.ValueKind != System.Text.Json.JsonValueKind.Array)
            throw new InvalidOperationException("روش‌های تسویه از راهکاران دریافت نشد.");

        var methods = groups.EnumerateArray()
            .Where(x => x.TryGetProperty("settlementMethods", out var methods) &&
                        methods.ValueKind == System.Text.Json.JsonValueKind.Array)
            .SelectMany(x => x.GetProperty("settlementMethods").EnumerateArray()).ToArray();
        var consumedPrePayment = methods.Where(x => Nature(x) == "PrePayment")
            .Sum(x => InvoiceNumber(x, "amount") ?? 0);
        if (consumedPrePayment != order.DepositAmount || !methods.Any(x => Nature(x) == "Cash"))
            throw new InvalidOperationException("راهکاران اعمال کل بیعانه و امکان دریافت نقدی را تأیید نکرد.");

        var directory = Path.Combine(environment.ContentRootPath, "App_Data", "retail-invoice-pilots");
        Directory.CreateDirectory(directory);
        var marker = Path.Combine(directory, $"{order.Id}-{remoteId}.jsonl");
        FileStream attempt;
        try
        {
            attempt = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        }
        catch (IOException) when (System.IO.File.Exists(marker))
        {
            throw new InvalidOperationException("قبلاً برای این سفارش تلاش ثبت انجام شده است. وضعیت فاکتور را در راهکاران بررسی کنید.");
        }

        await using var writer = new StreamWriter(attempt);
        await writer.WriteLineAsync(System.Text.Json.JsonSerializer.Serialize(new { remoteId, cash, net, order.DepositAmount }));
        await writer.FlushAsync(cancellationToken);

        developmentLog.Write("retail.invoice.pilot.request", order.Id, null, new
        {
            remoteId, net, cash, consumedPrePayment
        });
        var result = await client.SaveCashSettlementInvoiceAsync(
            calculated, cash, consumedPrePayment, cancellationToken);
        await writer.WriteLineAsync(System.Text.Json.JsonSerializer.Serialize(new
        {
            result.Succeeded, result.SalesOrderId, result.SalesOrderNumber, result.HttpStatusCode, result.ResponseShape
        }));
        await writer.FlushAsync(CancellationToken.None);
        developmentLog.Write("retail.invoice.pilot.response", order.Id, null, new
        {
            remoteId, cash, result.Succeeded, result.SalesOrderId, result.SalesOrderNumber, result.HttpStatusCode, result.ResponseShape
        });

        if (!result.Succeeded || string.IsNullOrWhiteSpace(result.SalesOrderId))
        {
            var detail = result.Error?.Trim();
            // The common response parser can fall back to raw JSON or HTML; show only a short service message.
            if (string.IsNullOrWhiteSpace(detail) || detail.StartsWith('{') || detail.StartsWith('<'))
                detail = $"شناسهٔ معتبر فاکتور دریافت نشد (HTTP {result.HttpStatusCode}، {result.ResponseShape}).";
            if (detail.Length > 300)
                detail = detail[..300];

            throw new InvalidOperationException($"ثبت فاکتور تأیید نشد. {detail}");
        }

        return $"فاکتور آزمایشی ثبت شد. شناسه: {result.SalesOrderId} | شماره: {result.SalesOrderNumber ?? "اعلام نشد"}";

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

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> CheckRahkaranSettlement(
        long id, [FromServices] IRahkaranRetailSalesOrderClient client, CancellationToken cancellationToken)
    {
        if (!environment.IsDevelopment())
            return NotFound();

        var order = await db.Orders.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (order is null)
            return NotFound();
        if (!rahkaranOptions.Value.Enabled || !rahkaranOptions.Value.UseRetailSalesOrderApi ||
            !long.TryParse(order.RahkaranSalesRequestId, out var remoteOrderId) || remoteOrderId <= 0)
        {
            TempData["Error"] = "ابتدا فروش خرده‌فروشی باید در راهکاران ثبت شده باشد.";
            return RedirectToAction(nameof(Details), new { id });
        }

        try
        {
            var result = await client.GetSalesOrderAsync(remoteOrderId, cancellationToken);
            if (!result.Succeeded || result.Order is null)
            {
                TempData["Error"] = "خواندن سفارش خرده‌فروشی از راهکاران ناموفق بود.";
                return RedirectToAction(nameof(Details), new { id });
            }

            var remote = result.Order;
            var receipts = remote.Receipts?.Sum(x => x.Amount);
            var payments = remote.Payments?.Sum(x => x.Amount);
            var net = remote.NetPrice;
            TempData["RahkaranSettlementCheck"] =
                $"شناسهٔ فروش: {remoteOrderId} | مبلغ خالص: {Money(net)} | جمع رسیدهای برگشتی: {Money(receipts)} | جمع پرداخت‌های برگشتی: {Money(payments)} | بیعانهٔ ثبت‌شده در اپ: {Money(order.DepositAmount)} | شناسهٔ دریافت سفارش: {remote.CustomerSettlementId?.ToString() ?? "اعلام نشد"}";
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException ||
            ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Rahkaran settlement check failed for order {OrderId} ({ErrorType}).", id, ex.GetType().Name);
            TempData["Error"] = "بررسی تسویه انجام نشد. اتصال صندوق راهکاران را بررسی کنید.";
        }

        return RedirectToAction(nameof(Details), new { id });

        static string Money(decimal? amount) => amount.HasValue ? $"{amount.Value:N0} ریال" : "اعلام نشد";
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> CalculateRahkaranSale(
        long id, [FromServices] IRahkaranRetailSalesOrderClient client,
        [FromServices] RahkaranDevelopmentLog developmentLog, CancellationToken cancellationToken)
    {
        var order = await db.Orders.AsNoTracking().Include(x => x.Customer)
            .SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (order is null)
            return NotFound();

        var options = rahkaranOptions.Value;
        var settings = await db.RahkaranIntegrationSettings.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == 1, cancellationToken);
        var customer = order.Customer?.RahkaranCustomerId;
        if (string.IsNullOrWhiteSpace(customer))
            customer = order.RahkaranCustomerId;

        if (!options.Enabled || !options.UseRetailSalesOrderApi || settings is null ||
            order.Kind != OrderKind.BirthdayCake ||
            !long.TryParse(customer, out var customerId) || customerId <= 0 ||
            (!string.IsNullOrWhiteSpace(order.RahkaranCustomerId) &&
             !string.Equals(customer, order.RahkaranCustomerId, StringComparison.Ordinal)))
        {
            TempData["Error"] = "برای محاسبه، اتصال فروش خرده‌فروشی، تنظیمات فروش و شناسهٔ معتبر و منطبق مشتری لازم است.";
            return RedirectToAction(nameof(Details), new { id });
        }

        var (productId, unitId) = order.CakeType switch
        {
            CakeType.Cream => (settings.CreamCakeProductId, settings.CreamCakeUnitId),
            CakeType.SemiFondant => (settings.SemiFondantCakeProductId, settings.SemiFondantCakeUnitId),
            CakeType.FullFondant => (settings.FullFondantCakeProductId, settings.FullFondantCakeUnitId),
            _ => (null, null)
        };

        try
        {
            var document = RahkaranSalesRequestOutboxWorker.BuildRetailDocument(
                order, settings, options, customerId, productId, unitId);
            developmentLog.Write("retail.calculate.request", id, null, new
            {
                order.FinalAmount,
                order.DepositAmount,
                document.CurrencyId,
                document.SalesAreaId,
                document.InventoryId,
                document.SettlementPolicyId,
                items = document.Items.Select(item => new { item.ProductId, item.UnitId, item.Quantity, item.Fee, item.Price }),
                policies = document.Policies.Select(policy => new { policy.PolicyId, policy.Price })
            });
            var result = await client.CalculateAmountAsync(document, cancellationToken);
            developmentLog.Write("retail.calculate.response", id, null, new
            {
                result.HttpStatusCode,
                result.Succeeded,
                result.NetPrice,
                result.CalculatedPrePayment,
                result.CalculatedItems,
                result.CalculatedPolicies,
                reason = RahkaranDevelopmentLog.ClassifyError(result.Error)
            });
            if (result.Succeeded && (result.NetPrice.HasValue || result.CalculatedPrePayment.HasValue))
            {
                var net = result.NetPrice?.ToString("N0") ?? "اعلام نشد";
                var prePayment = result.CalculatedPrePayment?.ToString("N0") ?? "اعلام نشد";
                TempData["RahkaranCalculation"] =
                    $"مبلغ اپ: {order.FinalAmount:N0} | بیعانهٔ ثبت‌شده: {order.DepositAmount:N0} | مبلغ خالص راهکاران: {net} | پیش‌دریافت اعلام‌شده: {prePayment} (ریال)";
            }
            else
            {
                TempData["Error"] = $"راهکاران مبلغ محاسبه‌شده را برنگرداند (HTTP {result.HttpStatusCode}).";
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException ||
            ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            developmentLog.Write("retail.calculate.failed", id, null, new
            {
                errorType = ex.GetType().Name,
                reason = RahkaranDevelopmentLog.ClassifyError(ex.Message)
            });
            logger.LogWarning("Rahkaran calculation failed for order {OrderId} ({ErrorType}).", id, ex.GetType().Name);
            TempData["Error"] = "محاسبه انجام نشد. اتصال صندوق و نگاشت محصول و واحد را بررسی کنید.";
        }

        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> RetryRahkaranSync(
        long id,
        string? rahkaranCustomerId,
        CancellationToken cancellationToken)
    {
        var order = await db.Orders.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (order is null)
            return NotFound();

        if (!string.IsNullOrWhiteSpace(rahkaranCustomerId))
        {
            var trimmedCustomerId = rahkaranCustomerId.Trim();
            if (!long.TryParse(trimmedCustomerId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedCustomerId) ||
                parsedCustomerId <= 0)
            {
                TempData["Error"] = "شناسه مشتری راهکاران باید یک عدد صحیح مثبت باشد.";
                return RedirectToAction(nameof(Details), new { id });
            }

            order.RahkaranCustomerId = parsedCustomerId.ToString(CultureInfo.InvariantCulture);
        }

        if (order.Status is OrderStatus.PendingReview or OrderStatus.Cancelled or OrderStatus.Rejected)
        {
            TempData["Error"] = "ارسال مجدد به راهکاران فقط برای سفارش تأییدشده یا ارسال‌شده به کارگاه مجاز است.";
            return RedirectToAction(nameof(Details), new { id });
        }

        var outbox = await db.RahkaranSalesRequestOutbox
            .FirstOrDefaultAsync(x => x.OrderId == id, cancellationToken);
        if (outbox is null)
        {
            await RahkaranSalesRequestOutboxEnqueuer.EnqueueIfMissingAsync(
                db, id, DateTime.UtcNow, cancellationToken);
        }
        else if (outbox.Status == RahkaranSalesRequestSyncStatus.Succeeded)
        {
            TempData["Error"] = "این سفارش قبلاً با موفقیت در راهکاران ثبت شده است.";
            return RedirectToAction(nameof(Details), new { id });
        }
        else
        {
            outbox.Status = RahkaranSalesRequestSyncStatus.Pending;
            outbox.NextAttemptAtUtc = DateTime.UtcNow;
            outbox.ProcessingStartedAtUtc = null;
            outbox.LastError = null;
        }

        await db.SaveChangesAsync(cancellationToken);
        TempData["Success"] = "سفارش دوباره در صف ارسال به راهکاران قرار گرفت و ظرف چند ثانیه پردازش می‌شود.";
        return RedirectToAction(nameof(Details), new { id });
    }

    private async Task<long?> GetCurrentWorkshopIdAsync(CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return await db.Users.AsNoTracking()
            .Where(x => x.Id == userId && x.IsActive)
            .Select(x => x.WorkshopId)
            .SingleOrDefaultAsync(cancellationToken);
    }

    private async Task<bool> IsWorkshopMemberAsync(CancellationToken cancellationToken)
    {
        if (User.IsInRole(AppRoles.Admin) || User.IsInRole(AppRoles.OrderManager))
            return false;

        return await db.Users.AsNoTracking()
            .AnyAsync(x => x.Id == User.FindFirstValue(ClaimTypes.NameIdentifier) &&
                           x.IsActive && x.WorkshopId != null,
                cancellationToken);
    }

    private void DeleteOrderImage(string? imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath))
            return;

        const string allowedFolder = "/uploads/orders/";

        if (!imagePath.StartsWith(
            allowedFolder,
            StringComparison.OrdinalIgnoreCase))
            return;

        var fileName = Path.GetFileName(imagePath);

        if (string.IsNullOrWhiteSpace(fileName))
            return;

        var fullPath = Path.Combine(
            environment.WebRootPath,
            "uploads",
            "orders",
            fileName);

        if (System.IO.File.Exists(fullPath))
            System.IO.File.Delete(fullPath);
    }

    private static string? FormatChangeLogValue(object? value)
    {
        if (value is null)
            return null;

        if (value is DateTime dateTime)
        {
            var utcDateTime = DateTime.SpecifyKind(
                dateTime,
                DateTimeKind.Utc);

            return utcDateTime
                .ToLocalTime()
                .ToString("yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture);
        }

        if (value is bool boolean)
            return boolean ? "بله" : "خیر";

        if (value is IFormattable formattable)
            return formattable.ToString(null, CultureInfo.InvariantCulture);

        return value.ToString();
    }
}