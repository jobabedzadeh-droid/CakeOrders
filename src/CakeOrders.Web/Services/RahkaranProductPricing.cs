using CakeOrders.Domain.Entities;
using CakeOrders.Infrastructure.Data;
using CakeOrders.Infrastructure.Rahkaran;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Text.Json;

namespace CakeOrders.Web.Services;

public sealed class RahkaranProductPricing(
    CakeOrdersDbContext db,
    IRahkaranRetailSalesOrderClient retail,
    IOptions<RahkaranOptions> options,
    ILogger<RahkaranProductPricing> logger)
{
    public async Task<Dictionary<(long Product, long Unit), decimal?>> ReadAsync(
        IEnumerable<(long Product, long Unit)> keys, CancellationToken ct)
    {
        var prices = new Dictionary<(long Product, long Unit), decimal?>();
        var pending = new Queue<(long Product, long Unit)[]>(keys.Distinct().Chunk(20));
        if (pending.Count == 0 || !options.Value.Enabled)
            return prices;

        var settings = await db.RahkaranIntegrationSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == 1, ct);
        if (settings?.SalesInventoryId is not > 0 || settings.SalesAreaId is not > 0 || settings.SalesCurrencyId is not > 0)
            return prices;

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
                    DocumentPatternId = options.Value.RetailDocumentPatternId,
                    DocumentType = options.Value.RetailDocumentType,
                    SettlementPolicyId = options.Value.RetailSettlementPolicyId,
                    Data = new RahkaranRetailDocumentData { LoyaltyProgramId = options.Value.RetailLoyaltyProgramId },
                    Items = batch.Select(key => new RahkaranRetailDocumentItem
                    {
                        InventoryId = settings.SalesInventoryId.Value,
                        ProductId = key.Product,
                        UnitId = key.Unit,
                        Quantity = 1
                    }).ToArray()
                }, timeout.Token);

                if (!result.Succeeded && result.HttpStatusCode != 200)
                    break;

                // One rejected product or unit can prevent calculation of the entire batch.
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
                    prices[key] = line?.Fee is > 0 ? Math.Round(line.Fee.Value, 0, MidpointRounding.AwayFromZero) : null;
                }
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException ||
            ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning("Rahkaran product prices could not be fully loaded ({ErrorType}).", ex.GetType().Name);
        }

        return prices;
    }
}
