using System.Globalization;
using System.Text.Json;
using CakeOrders.Domain.Entities;
using CakeOrders.Infrastructure.Data;
using CakeOrders.Infrastructure.Rahkaran;
using CakeOrders.Web.ViewModels.ProductManagement;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CakeOrders.Web.Controllers;

[Authorize(Roles = "Admin")]
public sealed class ProductsController(
    CakeOrdersDbContext db,
    IRahkaranMasterDataClient rahkaran,
    IRahkaranRetailSalesOrderClient retail,
    IOptions<RahkaranOptions> rahkaranOptions,
    ILogger<ProductsController> logger) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(
    string? search,
    long? categoryId,
    bool? isActive,
    int page = 1,
    int pageSize = 20,
    CancellationToken cancellationToken = default)
    {
        // محدود کردن تعداد رکوردهای هر صفحه
        pageSize = pageSize switch
        {
            10 or 20 or 50 or 100 => pageSize,
            _ => 20
        };

        page = Math.Max(1, page);

        var query = db.Products.AsNoTracking();

        // جست‌وجو بر اساس نام یا کد محصول
        if (!string.IsNullOrWhiteSpace(search))
        {
            search = search.Trim();

            query = query.Where(x =>
                x.Name.Contains(search) ||
                x.Code.Contains(search));
        }

        // فیلتر گروه محصول
        if (categoryId.HasValue && categoryId.Value > 0)
        {
            query = query.Where(x => x.CategoryId == categoryId.Value);
        }

        // فیلتر وضعیت
        if (isActive.HasValue)
        {
            query = query.Where(x => x.IsActive == isActive.Value);
        }

        // تعداد کل محصولات پس از اعمال فیلترها
        var totalCount = await query.CountAsync(cancellationToken);

        var totalPages = Math.Max(
            1,
            (int)Math.Ceiling(totalCount / (double)pageSize));

        if (page > totalPages)
            page = totalPages;

        // دریافت محصولات صفحه جاری
        var products = await query
            .OrderBy(x => x.Category.Name)
            .ThenBy(x => x.Name)
            .Select(x => new ProductListItemViewModel
            {
                Id = x.Id,
                Code = x.Code,
                Name = x.Name,
                CategoryName = x.Category.Name,
                Unit = x.Unit,
                PiecesPerKg = x.PiecesPerKg,
                IsActive = x.IsActive,
                RoutingCount = x.WorkshopRoutings.Count,
                RahkaranProductId = x.RahkaranProductId,
                RahkaranUnitId = x.RahkaranUnitId,
                LastRahkaranSyncAtUtc = x.LastRahkaranSyncAtUtc
            })
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        // اطلاعات گروه‌ها برای فیلتر
        var categories = await db.ProductCategories
            .AsNoTracking()
            .OrderBy(x => x.Name)
            .Select(x => new SelectListItem
            {
                Text = x.Name,
                Value = x.Id.ToString()
            })
            .ToListAsync(cancellationToken);

        categories.Insert(0, new SelectListItem
        {
            Text = "همه گروه‌ها",
            Value = "",
            Selected = !categoryId.HasValue || categoryId.Value <= 0
        });

        foreach (var category in categories.Where(x => !string.IsNullOrEmpty(x.Value)))
        {
            category.Selected = category.Value == categoryId?.ToString();
        }

        // اطلاعات صفحه برای View
        ViewBag.Search = search;
        ViewBag.CategoryId = categoryId;
        ViewBag.IsActive = isActive;
        ViewBag.Page = page;
        ViewBag.PageSize = pageSize;
        ViewBag.TotalCount = totalCount;
        ViewBag.TotalPages = totalPages;
        ViewBag.Categories = categories;
        ViewBag.SyncCategories = await db.ProductCategories
            .AsNoTracking()
            .Where(x => x.IsActive)
            .OrderBy(x => x.Name)
            .Select(x => new SelectListItem
            {
                Text = x.Name,
                Value = x.Id.ToString()
            })
            .ToListAsync(cancellationToken);
        var settings = await db.RahkaranIntegrationSettings.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == 1, cancellationToken);
        ViewBag.SalesInventoryId = settings?.SalesInventoryId;
        await LoadRetailPricesAsync(products, settings, cancellationToken);

        ViewBag.RahkaranLinkedCount = await db.Products
            .AsNoTracking()
            .CountAsync(x => x.RahkaranProductId != null, cancellationToken);

        return View(products);
    }

    private async Task LoadRetailPricesAsync(
        List<ProductListItemViewModel> products, RahkaranIntegrationSettings? settings, CancellationToken ct)
    {
        var mapped = products.Where(x => x.RahkaranProductId is > 0 && x.RahkaranUnitId is > 0).ToArray();
        if (mapped.Length == 0)
            return;

        var options = rahkaranOptions.Value;
        if (!options.Enabled || settings?.SalesInventoryId is not > 0 ||
            settings.SalesAreaId is not > 0 || settings.SalesCurrencyId is not > 0)
        {
            ViewBag.RetailPriceWarning = "برای دریافت قیمت، اتصال راهکاران و انبار، حوزهٔ فروش و ارز فروش را در تنظیمات تکمیل کنید.";
            return;
        }

        var groups = mapped.GroupBy(x => (Product: x.RahkaranProductId!.Value, Unit: x.RahkaranUnitId!.Value))
            .ToDictionary(x => x.Key, x => x.ToArray());
        var pending = new Queue<(long Product, long Unit)[]>(groups.Keys.Chunk(20));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));

        try
        {
            while (pending.TryDequeue(out var batch))
            {
                var result = await retail.CalculateAmountAsync(new RahkaranRetailDocument
                {
                    InventoryId = settings.SalesInventoryId.Value,
                    SalesAreaId = settings.SalesAreaId.Value,
                    CurrencyId = settings.SalesCurrencyId.Value,
                    DocumentPatternId = options.RetailDocumentPatternId,
                    DocumentType = options.RetailDocumentType,
                    SettlementPolicyId = options.RetailSettlementPolicyId,
                    Data = new RahkaranRetailDocumentData { LoyaltyProgramId = options.RetailLoyaltyProgramId },
                    Items = batch.Select(key => new RahkaranRetailDocumentItem
                    {
                        InventoryId = settings.SalesInventoryId.Value,
                        ProductId = key.Product,
                        UnitId = key.Unit,
                        Quantity = 1
                    }).ToArray()
                }, timeout.Token);

                if (!result.Succeeded && result.HttpStatusCode != 200)
                {
                    ViewBag.RetailPriceWarning = "راهکاران پاسخ قابل استفاده‌ای برای دریافت قیمت نداد.";
                    break;
                }

                // A rejected product or unit can prevent calculation for every item in the batch.
                if (!result.Succeeded && batch.Length > 1)
                {
                    var middle = batch.Length / 2;
                    pending.Enqueue(batch[..middle]);
                    pending.Enqueue(batch[middle..]);
                    continue;
                }

                foreach (var key in batch)
                {
                    var line = result.CalculatedItems.FirstOrDefault(x =>
                        x.ProductId == key.Product && x.UnitId == key.Unit && x.Quantity == 1);
                    foreach (var product in groups[key])
                    {
                        product.RetailUnitPrice = line?.Fee is > 0 ? line.Fee : null;
                        product.RetailPriceChecked = true;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException ||
            ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning("Rahkaran product prices could not be fully loaded ({ErrorType}).", ex.GetType().Name);
            ViewBag.RetailPriceWarning = "دریافت بعضی قیمت‌ها از راهکاران کامل نشد. صفحه را دوباره بارگذاری کنید.";
        }
    }

    [HttpGet]
    public async Task<IActionResult> Create(CancellationToken cancellationToken)
    {
        var model = new ProductEditViewModel();
        await PopulateFormAsync(model, cancellationToken);
        return View("Edit", model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(ProductEditViewModel model, CancellationToken cancellationToken)
    {
        await ValidateProductAsync(model, null, cancellationToken);
        if (!ModelState.IsValid)
        {
            await PopulateFormAsync(model, cancellationToken);
            return View("Edit", model);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var product = new Product
        {
            CategoryId = model.CategoryId,
            Code = model.Code.Trim(),
            Name = model.Name.Trim(),
            Unit = model.Unit,
            PiecesPerKg = model.PiecesPerKg,
            Description = Normalize(model.Description),
            IsActive = model.IsActive,
            CreatedAtUtc = DateTime.UtcNow
        };

        db.Products.Add(product);
        await db.SaveChangesAsync(cancellationToken);

        SaveRoutings(product.Id, model.BranchRoutings);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        TempData["Success"] = "محصول جدید با موفقیت ثبت شد.";
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> Edit(long id, CancellationToken cancellationToken)
    {
        var product = await db.Products
            .AsNoTracking()
            .Include(x => x.WorkshopRoutings)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

        if (product is null)
            return NotFound();

        var model = new ProductEditViewModel
        {
            Id = product.Id,
            CategoryId = product.CategoryId,
            Code = product.Code,
            Name = product.Name,
            Unit = product.Unit,
            PiecesPerKg = product.PiecesPerKg,
            Description = product.Description,
            IsActive = product.IsActive,
            RahkaranProductId = product.RahkaranProductId,
            RahkaranUnitId = product.RahkaranUnitId,
            LastRahkaranSyncAtUtc = product.LastRahkaranSyncAtUtc,
            BranchRoutings = product.WorkshopRoutings
                .Select(x => new ProductBranchRoutingViewModel
                {
                    BranchId = x.BranchId,
                    WorkshopId = x.WorkshopId
                }).ToList()
        };

        await PopulateFormAsync(model, cancellationToken);
        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(long id, ProductEditViewModel model, CancellationToken cancellationToken)
    {
        if (id != model.Id)
            return BadRequest();

        var product = await db.Products
            .Include(x => x.WorkshopRoutings)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

        if (product is null)
            return NotFound();

        await ValidateProductAsync(model, id, cancellationToken);
        if (!ModelState.IsValid)
        {
            await PopulateFormAsync(model, cancellationToken);
            return View(model);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        product.CategoryId = model.CategoryId;
        product.Code = model.Code.Trim();
        product.Name = model.Name.Trim();
        product.Unit = model.Unit;
        product.PiecesPerKg = model.PiecesPerKg;
        product.Description = Normalize(model.Description);
        product.IsActive = model.IsActive;

        SaveRoutings(product.Id, model.BranchRoutings, product.WorkshopRoutings);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        TempData["Success"] = "اطلاعات محصول و کارگاه‌های پیش‌فرض به‌روزرسانی شد.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SyncFromRahkaran(
        long? inventoryId = null,
        long? defaultCategoryId = null,
        ProductUnit defaultUnit = ProductUnit.Kilogram,
        int? partNature = null,
        string? returnTo = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(rahkaranOptions.Value.ServiceBaseUrl) ||
            !Uri.TryCreate(rahkaranOptions.Value.ServiceBaseUrl, UriKind.Absolute, out _))
        {
            TempData["Error"] = "نشانی سرویس راهکاران در تنظیمات برنامه تعریف نشده است.";
            return RedirectAfterSync(returnTo);
        }

        if (!Enum.IsDefined(defaultUnit))
            defaultUnit = ProductUnit.Kilogram;

        try
        {
            var settings = await db.RahkaranIntegrationSettings
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == 1, cancellationToken);

            var remoteProducts = await rahkaran.GetProductsAsync(
                inventoryId,
                partNature,
                cancellationToken);

            if (remoteProducts.Count == 0)
            {
                TempData["Error"] =
                    "راهکاران هیچ محصولی برنگرداند؛ تنظیمات انبار یا نوع کالا را بررسی کنید. اطلاعات داخلی تغییری نکرد.";
                return RedirectAfterSync(returnTo);
            }

            var now = DateTime.UtcNow;
            var categories = await db.ProductCategories.ToListAsync(cancellationToken);
            var categoriesById = categories.ToDictionary(x => x.Id);
            var categoriesByName = categories
                .GroupBy(x => x.Name.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            ProductCategory? pinnedCategory = null;
            if (defaultCategoryId is > 0 && categoriesById.TryGetValue(defaultCategoryId.Value, out var matchedPinned))
                pinnedCategory = matchedPinned;

            // Ensure all target categories exist with valid IDs before importing products.
            if (pinnedCategory is null)
            {
                var neededCategoryNames = remoteProducts
                    .Select(GetRemoteCategoryName)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var createdCategories = false;
                foreach (var catName in neededCategoryNames)
                {
                    if (!categoriesByName.ContainsKey(catName))
                    {
                        var category = new ProductCategory
                        {
                            Name = catName,
                            IsActive = true,
                            CreatedAtUtc = now
                        };
                        db.ProductCategories.Add(category);
                        categoriesByName[catName] = category;
                        createdCategories = true;
                    }
                }

                if (createdCategories)
                    await db.SaveChangesAsync(cancellationToken);
            }

            var localProducts = await db.Products.ToListAsync(cancellationToken);
            var byRahkaranId = localProducts
                .Where(x => x.RahkaranProductId.HasValue)
                .GroupBy(x => x.RahkaranProductId!.Value)
                .ToDictionary(g => g.Key, g => g.First());

            var byCode = localProducts
                .Where(x => !string.IsNullOrWhiteSpace(x.Code))
                .GroupBy(x => x.Code.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var usedCodes = new HashSet<string>(
                localProducts.Select(x => x.Code.Trim()),
                StringComparer.OrdinalIgnoreCase);

            var usedCategoryNames = new HashSet<(long CategoryId, string Name)>(
                localProducts.Select(x => (x.CategoryId, x.Name.Trim())),
                new CategoryNamePairComparer());

            var createdCount = 0;
            var updatedCount = 0;
            var skippedCount = 0;

            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

            foreach (var remote in remoteProducts)
            {
                var code = BuildProductCode(remote);
                var name = BuildProductName(remote, code);
                if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(name))
                {
                    skippedCount++;
                    continue;
                }

                var rahkaranUnitId = ResolveRahkaranUnitId(remote);
                var resolvedUnit = ResolveProductUnit(remote, rahkaranUnitId, settings, defaultUnit);
                var isActive = ResolveIsActive(remote);
                var description = BuildProductDescription(remote);

                Product? existing = null;
                if (remote.Id > 0)
                    byRahkaranId.TryGetValue(remote.Id, out existing);
                if (existing is null)
                    byCode.TryGetValue(code, out existing);

                if (existing is not null)
                {
                    usedCategoryNames.Remove((existing.CategoryId, existing.Name.Trim()));
                    if (!usedCategoryNames.Contains((existing.CategoryId, name)))
                    {
                        existing.Name = name;
                    }
                    usedCategoryNames.Add((existing.CategoryId, existing.Name.Trim()));

                    if (!string.Equals(existing.Code, code, StringComparison.OrdinalIgnoreCase) &&
                        !usedCodes.Contains(code))
                    {
                        usedCodes.Remove(existing.Code.Trim());
                        existing.Code = code;
                        usedCodes.Add(code);
                    }

                    existing.IsActive = isActive;
                    if (remote.Id > 0)
                    {
                        existing.RahkaranProductId = remote.Id;
                        byRahkaranId[remote.Id] = existing;
                    }
                    if (rahkaranUnitId is > 0)
                        existing.RahkaranUnitId = rahkaranUnitId;
                    if (string.IsNullOrWhiteSpace(existing.Description) && description is not null)
                        existing.Description = description;
                    existing.LastRahkaranSyncAtUtc = now;

                    updatedCount++;
                    continue;
                }

                var targetCategory = pinnedCategory ?? categoriesByName[GetRemoteCategoryName(remote)];

                var uniqueCode = EnsureUniqueCode(code, remote.Id, usedCodes);
                if (uniqueCode is null)
                {
                    skippedCount++;
                    continue;
                }

                var uniqueName = EnsureUniqueName(targetCategory.Id, name, uniqueCode, usedCategoryNames);

                var created = new Product
                {
                    CategoryId = targetCategory.Id,
                    Code = uniqueCode,
                    Name = uniqueName,
                    Unit = resolvedUnit,
                    Description = description,
                    IsActive = isActive,
                    RahkaranProductId = remote.Id > 0 ? remote.Id : null,
                    RahkaranUnitId = rahkaranUnitId,
                    LastRahkaranSyncAtUtc = now,
                    CreatedAtUtc = now
                };

                db.Products.Add(created);
                usedCodes.Add(uniqueCode);
                usedCategoryNames.Add((targetCategory.Id, uniqueName));
                byCode[uniqueCode] = created;
                if (remote.Id > 0)
                    byRahkaranId[remote.Id] = created;

                createdCount++;
            }

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            var summary = $"همگام‌سازی محصولات از راهکاران انجام شد: {createdCount} محصول جدید وارد و {updatedCount} محصول موجود به‌روزرسانی شد.";
            if (skippedCount > 0)
                summary += $" ({skippedCount} ردیف فاقد کد یا نام معتبر نادیده گرفته شد.)";

            TempData["Success"] = summary;
        }
        catch (HttpRequestException ex)
        {
            logger.LogError(ex, "HTTP error while syncing products from Rahkaran.");
            TempData["Error"] = "ارتباط با وب‌سرویس محصولات راهکاران برقرار نشد: " + ex.Message;
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(ex, "Timeout while syncing products from Rahkaran.");
            TempData["Error"] = "پاسخ‌گویی وب‌سرویس محصولات راهکاران بیش از حد طول کشید (Timeout).";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Unexpected error while syncing products from Rahkaran.");
            TempData["Error"] = "دریافت و ثبت محصولات از راهکاران با خطا مواجه شد: " + ex.Message;
        }

        return RedirectAfterSync(returnTo);
    }

    private IActionResult RedirectAfterSync(string? returnTo) =>
        string.Equals(returnTo, "RahkaranSettings", StringComparison.OrdinalIgnoreCase)
            ? RedirectToAction("Index", "RahkaranSettings")
            : RedirectToAction(nameof(Index));

    private static string GetRemoteCategoryName(RahkaranProductDto remote)
    {
        var candidate = ReadExtensionString(remote.AdditionalFields,
            "productGroupTitle", "ProductGroupTitle", "categoryTitle", "CategoryTitle", "groupTitle", "GroupTitle")
            ?? remote.PartNatureTitle?.Trim();

        if (string.IsNullOrWhiteSpace(candidate))
            candidate = "محصولات راهکاران";

        return Truncate(candidate, 100);
    }

    private static string BuildProductCode(RahkaranProductDto remote)
    {
        var raw = !string.IsNullOrWhiteSpace(remote.Number)
            ? remote.Number.Trim()
            : (remote.Id > 0 ? $"RK-{remote.Id.ToString(CultureInfo.InvariantCulture)}" : string.Empty);
        return Truncate(raw, 50);
    }

    private static string BuildProductName(RahkaranProductDto remote, string fallbackCode)
    {
        var raw = !string.IsNullOrWhiteSpace(remote.Name)
            ? remote.Name.Trim()
            : (!string.IsNullOrWhiteSpace(remote.PartLatinName) ? remote.PartLatinName.Trim() : fallbackCode);
        return Truncate(raw, 150);
    }

    private static string? BuildProductDescription(RahkaranProductDto remote)
    {
        var parts = new[] { remote.PartTechnicalSpecification?.Trim(), remote.PartLatinName?.Trim() }
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (parts.Count == 0)
            return null;

        return Truncate(string.Join(" | ", parts), 500);
    }

    private static long? ResolveRahkaranUnitId(RahkaranProductDto remote)
    {
        if (remote.DefaultUnitRef is > 0)
            return remote.DefaultUnitRef.Value;

        var major = remote.Units.FirstOrDefault(u => u.IsMajor == true && u.IsInActive != true && u.UnitRef is > 0);
        if (major?.UnitRef is > 0)
            return major.UnitRef.Value;

        var active = remote.Units.FirstOrDefault(u => u.IsInActive != true && u.UnitRef is > 0);
        if (active?.UnitRef is > 0)
            return active.UnitRef.Value;

        return remote.Units.FirstOrDefault(u => u.UnitRef is > 0)?.UnitRef;
    }

    private static ProductUnit ResolveProductUnit(
        RahkaranProductDto remote,
        long? rahkaranUnitId,
        RahkaranIntegrationSettings? settings,
        ProductUnit fallbackUnit)
    {
        if (rahkaranUnitId is > 0 && settings is not null &&
            (rahkaranUnitId == settings.CreamCakeUnitId ||
             rahkaranUnitId == settings.SemiFondantCakeUnitId ||
             rahkaranUnitId == settings.FullFondantCakeUnitId))
        {
            return ProductUnit.Kilogram;
        }

        var unitTitle = ReadExtensionString(remote.AdditionalFields,
            "defaultUnitTitle", "DefaultUnitTitle", "unitTitle", "UnitTitle", "partUnitTitle", "PartUnitTitle");

        if (string.IsNullOrWhiteSpace(unitTitle))
        {
            var matchedUnit = remote.Units.FirstOrDefault(u => rahkaranUnitId.HasValue && u.UnitRef == rahkaranUnitId)
                ?? remote.Units.FirstOrDefault(u => u.IsMajor == true)
                ?? remote.Units.FirstOrDefault();

            unitTitle = ReadExtensionString(matchedUnit?.AdditionalFields,
                "unitTitle", "UnitTitle", "title", "Title", "name", "Name");
        }

        if (!string.IsNullOrWhiteSpace(unitTitle))
        {
            if (unitTitle.Contains("کیلو", StringComparison.OrdinalIgnoreCase) ||
                unitTitle.Contains("kg", StringComparison.OrdinalIgnoreCase))
                return ProductUnit.Kilogram;
            if (unitTitle.Contains("سینی", StringComparison.OrdinalIgnoreCase))
                return ProductUnit.Tray;
            if (unitTitle.Contains("جعبه", StringComparison.OrdinalIgnoreCase) ||
                unitTitle.Contains("بسته", StringComparison.OrdinalIgnoreCase) ||
                unitTitle.Contains("کارتن", StringComparison.OrdinalIgnoreCase))
                return ProductUnit.Box;
            if (unitTitle.Contains("عدد", StringComparison.OrdinalIgnoreCase) ||
                unitTitle.Contains("دانه", StringComparison.OrdinalIgnoreCase))
                return ProductUnit.Piece;
        }

        return fallbackUnit;
    }

    private static bool ResolveIsActive(RahkaranProductDto remote)
    {
        if (remote.IsInActive == true)
            return false;

        if (!string.IsNullOrWhiteSpace(remote.StateTitle) &&
            (remote.StateTitle.Contains("غیرفعال", StringComparison.OrdinalIgnoreCase) ||
             remote.StateTitle.Contains("غیر فعال", StringComparison.OrdinalIgnoreCase) ||
             remote.StateTitle.Contains("ابطال", StringComparison.OrdinalIgnoreCase) ||
             remote.StateTitle.Contains("بایگانی", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        return true;
    }

    private static string? EnsureUniqueCode(string code, long remoteId, HashSet<string> usedCodes)
    {
        if (!usedCodes.Contains(code))
            return code;

        var withId = remoteId > 0 ? Truncate($"{code}-{remoteId}", 50) : null;
        if (!string.IsNullOrWhiteSpace(withId) && !usedCodes.Contains(withId))
            return withId;

        for (var i = 1; i <= 99; i++)
        {
            var candidate = Truncate($"{code}-{i}", 50);
            if (!usedCodes.Contains(candidate))
                return candidate;
        }

        return null;
    }

    private static string EnsureUniqueName(
        long categoryId,
        string name,
        string code,
        HashSet<(long CategoryId, string Name)> usedCategoryNames)
    {
        if (!usedCategoryNames.Contains((categoryId, name)))
            return name;

        var withCode = Truncate($"{name} ({code})", 150);
        if (!usedCategoryNames.Contains((categoryId, withCode)))
            return withCode;

        for (var i = 2; i <= 99; i++)
        {
            var candidate = Truncate($"{name} ({code}-{i})", 150);
            if (!usedCategoryNames.Contains((categoryId, candidate)))
                return candidate;
        }

        return withCode;
    }

    private static string? ReadExtensionString(
        Dictionary<string, JsonElement>? fields,
        params string[] keys)
    {
        if (fields is null || fields.Count == 0)
            return null;

        foreach (var key in keys)
        {
            if (fields.TryGetValue(key, out var element) &&
                element.ValueKind == JsonValueKind.String)
            {
                var value = element.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(value))
                    return value;
            }
        }

        return null;
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength].TrimEnd();

    private sealed class CategoryNamePairComparer : IEqualityComparer<(long CategoryId, string Name)>
    {
        public bool Equals((long CategoryId, string Name) x, (long CategoryId, string Name) y) =>
            x.CategoryId == y.CategoryId &&
            string.Equals(x.Name, y.Name, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((long CategoryId, string Name) obj) =>
            HashCode.Combine(obj.CategoryId, StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Name));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> BulkChangeCategory(
        List<long>? productIds,
        long targetCategoryId,
        string? search = null,
        long? categoryId = null,
        bool? isActive = null,
        int page = 1,
        int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var selectedIds = (productIds ?? [])
            .Where(x => x > 0)
            .Distinct()
            .ToList();

        if (selectedIds.Count == 0)
        {
            TempData["Error"] = "لطفاً حداقل یک محصول را برای تغییر دسته‌بندی انتخاب کنید.";
            return RedirectToAction(nameof(Index), new { search, categoryId, isActive, page, pageSize });
        }

        var targetCategory = await db.ProductCategories
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == targetCategoryId && x.IsActive, cancellationToken);

        if (targetCategory is null)
        {
            TempData["Error"] = "گروه محصول مقصد معتبر یا فعال نیست.";
            return RedirectToAction(nameof(Index), new { search, categoryId, isActive, page, pageSize });
        }

        var products = await db.Products
            .Where(x => selectedIds.Contains(x.Id))
            .ToListAsync(cancellationToken);

        if (products.Count == 0)
        {
            TempData["Error"] = "هیچ محصول معتبری برای تغییر دسته‌بندی پیدا نشد.";
            return RedirectToAction(nameof(Index), new { search, categoryId, isActive, page, pageSize });
        }

        var existingNamesInTarget = (await db.Products
            .AsNoTracking()
            .Where(x => x.CategoryId == targetCategoryId)
            .Select(x => x.Name)
            .ToListAsync(cancellationToken))
            .Select(x => x.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var updatedCount = 0;
        var unchangedCount = 0;
        var conflicts = new List<string>();

        foreach (var product in products)
        {
            if (product.CategoryId == targetCategoryId)
            {
                unchangedCount++;
                continue;
            }

            var trimmedName = product.Name.Trim();
            if (existingNamesInTarget.Contains(trimmedName))
            {
                conflicts.Add($"{product.Name} ({product.Code})");
                continue;
            }

            product.CategoryId = targetCategoryId;
            existingNamesInTarget.Add(trimmedName);
            updatedCount++;
        }

        if (updatedCount > 0)
            await db.SaveChangesAsync(cancellationToken);

        if (updatedCount > 0 || (unchangedCount > 0 && conflicts.Count == 0))
        {
            var message = updatedCount > 0
                ? $"دسته‌بندی {updatedCount} محصول با موفقیت به «{targetCategory.Name}» تغییر یافت."
                : $"محصولات انتخاب‌شده از قبل در گروه «{targetCategory.Name}» قرار داشتند.";

            if (updatedCount > 0 && unchangedCount > 0)
                message += $" ({unchangedCount} محصول از قبل در این گروه بود.)";

            TempData["Success"] = message;
        }

        if (conflicts.Count > 0)
        {
            var listed = string.Join("، ", conflicts.Take(8));
            if (conflicts.Count > 8)
                listed += $" و {conflicts.Count - 8} مورد دیگر";
            TempData["Error"] = $"به‌دلیل تکراری بودن نام در گروه «{targetCategory.Name}»، این محصولات منتقل نشدند: {listed}";
        }

        return RedirectToAction(nameof(Index), new { search, categoryId, isActive, page, pageSize });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleActive(long id, CancellationToken cancellationToken)
    {
        var product = await db.Products.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (product is null)
            return NotFound();

        product.IsActive = !product.IsActive;
        await db.SaveChangesAsync(cancellationToken);

        TempData["Success"] = product.IsActive ? "محصول فعال شد." : "محصول غیرفعال شد.";
        return RedirectToAction(nameof(Index));
    }

    private async Task ValidateProductAsync(
    ProductEditViewModel model,
    long? excludeId,
    CancellationToken cancellationToken)
    {
        model.Code = model.Code?.Trim() ?? string.Empty;
        model.Name = model.Name?.Trim() ?? string.Empty;

        model.BranchRoutings ??= [];
        var routes = model.BranchRoutings;

        if (!Enum.IsDefined(model.Unit))
        {
            ModelState.AddModelError(
                nameof(model.Unit),
                "واحد انتخاب‌شده معتبر نیست.");
        }

        var validCategory = await db.ProductCategories.AnyAsync(
            x => x.Id == model.CategoryId &&
                 (x.IsActive ||
                  (excludeId.HasValue &&
                   db.Products.Any(p =>
                       p.Id == excludeId.Value &&
                       p.CategoryId == x.Id))),
            cancellationToken);

        if (!validCategory)
        {
            ModelState.AddModelError(
                nameof(model.CategoryId),
                "گروه محصول انتخاب‌شده معتبر یا غیرفعال است.");
        }

        var duplicateCode = await db.Products.AnyAsync(
            x => x.Code == model.Code &&
                 (!excludeId.HasValue || x.Id != excludeId.Value),
            cancellationToken);

        if (duplicateCode)
        {
            ModelState.AddModelError(
                nameof(model.Code),
                "کد محصول تکراری است.");
        }

        var duplicateName = await db.Products.AnyAsync(
            x => x.CategoryId == model.CategoryId &&
                 x.Name == model.Name &&
                 (!excludeId.HasValue || x.Id != excludeId.Value),
            cancellationToken);

        if (duplicateName)
        {
            ModelState.AddModelError(
                nameof(model.Name),
                "محصولی با این نام در گروه انتخاب‌شده وجود دارد.");
        }

        // اعتبارسنجی شعبه‌ها
        var activeBranchIds = await db.Branches
            .Where(x => x.IsActive)
            .Select(x => x.Id)
            .ToListAsync(cancellationToken);

        var submittedBranchIds = routes
            .Select(x => x.BranchId)
            .ToList();

        if (activeBranchIds.Except(submittedBranchIds).Any() ||
            submittedBranchIds.Except(activeBranchIds).Any() ||
            submittedBranchIds.Distinct().Count() != submittedBranchIds.Count)
        {
            ModelState.AddModelError(
                string.Empty,
                "اطلاعات تخصیص کارگاه‌ها معتبر نیست؛ صفحه را تازه‌سازی کنید.");
        }

        // اعتبارسنجی کارگاه‌های انتخاب‌شده
        var selectedRoutes = routes
            .Where(x => x.WorkshopId.HasValue)
            .Select(x => new
            {
                x.BranchId,
                WorkshopId = x.WorkshopId!.Value
            })
            .ToList();

        var selectedWorkshopIds = selectedRoutes
            .Select(x => x.WorkshopId)
            .Distinct()
            .ToList();

        var validWorkshopPairs = await db.Workshops
            .Where(x => selectedWorkshopIds.Contains(x.Id) && x.IsActive)
            .Select(x => new
            {
                x.BranchId,
                WorkshopId = x.Id
            })
            .ToListAsync(cancellationToken);

        var validWorkshopSet = validWorkshopPairs
            .Select(x => (x.BranchId, x.WorkshopId))
            .ToHashSet();

        foreach (var route in selectedRoutes)
        {
            if (!validWorkshopSet.Contains(
                    (route.BranchId, route.WorkshopId)))
            {
                var branchName = routes
                    .First(x => x.BranchId == route.BranchId)
                    .BranchName;

                ModelState.AddModelError(
                    string.Empty,
                    $"کارگاه انتخاب‌شده برای شعبه {branchName} معتبر یا فعال نیست.");
            }
        }
    }

    private void SaveRoutings(
    long productId,
    IEnumerable<ProductBranchRoutingViewModel> routes,
    ICollection<ProductWorkshopRouting>? existingRoutings = null)
    {
        var submittedRoutes = routes.ToDictionary(x => x.BranchId);

        var existingByBranch = (existingRoutings ?? [])
            .ToDictionary(x => x.BranchId);

        // حذف تخصیص‌هایی که از فرم حذف شده‌اند
        // یا دیگر برای آن شعبه کارگاهی انتخاب نشده است.
        foreach (var existing in existingByBranch.Values.ToList())
        {
            if (!submittedRoutes.TryGetValue(existing.BranchId, out var submitted) ||
                !submitted.WorkshopId.HasValue)
            {
                db.ProductWorkshopRoutings.Remove(existing);
            }
        }

        // افزودن تخصیص‌های جدید یا به‌روزرسانی تخصیص‌های قبلی
        foreach (var route in routes)
        {
            if (route.WorkshopId is not long workshopId)
                continue;

            if (existingByBranch.TryGetValue(route.BranchId, out var existing))
            {
                if (existing.WorkshopId != workshopId)
                {
                    existing.WorkshopId = workshopId;
                    existing.UpdatedAtUtc = DateTime.UtcNow;
                }
            }
            else
            {
                db.ProductWorkshopRoutings.Add(new ProductWorkshopRouting
                {
                    ProductId = productId,
                    BranchId = route.BranchId,
                    WorkshopId = workshopId,
                    CreatedAtUtc = DateTime.UtcNow
                });
            }
        }
    }

    private async Task PopulateFormAsync(
    ProductEditViewModel model,
    CancellationToken cancellationToken)
    {
        model.Categories = await db.ProductCategories
            .AsNoTracking()
            .Where(x => x.IsActive || x.Id == model.CategoryId)
            .OrderBy(x => x.Name)
            .Select(x => new SelectListItem(
                x.Name,
                x.Id.ToString(),
                x.Id == model.CategoryId))
            .ToListAsync(cancellationToken);

        var branches = await db.Branches
            .AsNoTracking()
            .Where(x => x.IsActive)
            .Include(x => x.Workshops)
            .OrderBy(x => x.Name)
            .ToListAsync(cancellationToken);

        var existing = (model.BranchRoutings ?? [])
            .GroupBy(x => x.BranchId)
            .ToDictionary(
                group => group.Key,
                group => group.First().WorkshopId);

        model.BranchRoutings = branches.Select(branch =>
        {
            existing.TryGetValue(branch.Id, out var selectedWorkshopId);

            return new ProductBranchRoutingViewModel
            {
                BranchId = branch.Id,
                BranchName = branch.Name,
                WorkshopId = selectedWorkshopId,

                Workshops = branch.Workshops
                    .Where(x => x.IsActive || x.Id == selectedWorkshopId)
                    .OrderBy(x => x.Name)
                    .Select(x => new SelectListItem(
                        x.IsActive ? x.Name : $"{x.Name} (غیرفعال)",
                        x.Id.ToString(),
                        x.Id == selectedWorkshopId))
                    .ToList()
            };
        }).ToList();
    }

    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
