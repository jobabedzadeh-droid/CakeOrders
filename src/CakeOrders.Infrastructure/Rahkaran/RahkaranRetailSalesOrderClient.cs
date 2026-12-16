using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CakeOrders.Infrastructure.Rahkaran;

public sealed record RahkaranRetailSalesOrderResult(
    bool Succeeded,
    string? SalesOrderId,
    string? SalesOrderNumber,
    int? Status,
    decimal? NetPrice,
    string? Error,
    int HttpStatusCode)
{
    public decimal? CalculatedPrePayment { get; init; }
    public string? ResponseShape { get; init; }
    public bool? BusinessSucceeded { get; init; }
    public IReadOnlyList<RahkaranCalculatedItem> CalculatedItems { get; init; } = [];
    public IReadOnlyList<RahkaranCalculatedPolicy> CalculatedPolicies { get; init; } = [];
}

public sealed record RahkaranCalculatedItem(decimal? ProductId, decimal? UnitId, decimal? Quantity,
    decimal? Fee, decimal? Price, decimal? NetPrice, IReadOnlyList<RahkaranCalculatedPolicy> Policies);

public sealed record RahkaranCalculatedPolicy(decimal? PolicyId, decimal? Price);

public interface IRahkaranRetailSalesOrderClient
{
    Task<RahkaranRetailSalesOrderResult> CalculateAmountAsync(
        RahkaranRetailDocument document,
        CancellationToken cancellationToken);

    Task<RahkaranRetailSalesOrderResult> SaveSalesOrderAsync(
        RahkaranRetailSaveSalesOrderRequest request,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<RahkaranEPaymentBankAccountDto>> GetEPaymentBankAccountsAsync(
        CancellationToken cancellationToken);

    Task<IReadOnlyList<RahkaranRetailCustomerDto>> FindCustomersAsync(
        string query,
        CancellationToken cancellationToken);

    Task<RahkaranRetailCustomerResult> SaveCustomerAsync(
        RahkaranRetailCustomerRequest request,
        CancellationToken cancellationToken);
    Task<RahkaranRetailSalesOrderResult> SaveSettlementInvoiceAsync(
        JsonElement document, IReadOnlyList<RahkaranRetailReceipt> receipts, CancellationToken cancellationToken);

    Task<JsonElement> ReadRegisteredInvoiceAsync(long invoiceId, CancellationToken cancellationToken);

    Task<JsonElement> PreviewInvoiceAsync(object document, CancellationToken cancellationToken);

    Task<JsonElement> ReadInvoiceBaseItemsAsync(long salesOrderId, CancellationToken cancellationToken);

    Task<RahkaranRetailSalesOrderProjectionResult> GetSalesOrderAsync(
        long salesOrderId,
        CancellationToken cancellationToken);
}

public sealed class RahkaranRetailSalesOrderClient(
    HttpClient httpClient,
    RahkaranAuthenticationSession session) : IRahkaranRetailSalesOrderClient
{
    private const string CalculateAmountEndpoint = "Retail/Api/RetailDocuments/SalesOrderService.svc/CalculateAmount";
    private const string SaveSalesOrderEndpoint = "Retail/Api/RetailDocuments/SalesOrderService.svc/saveSalesOrder";
    private const string GetSalesOrderEndpoint = "Retail/Api/RetailDocuments/SalesOrderService.svc/GetSalesOrder";
    private const string EPaymentBankAccountsEndpoint = "Services/Retail/RetailShopService.svc/GetEPaymentBankAccounts";
    private const string RetailGetCustomerEndpoint = "Retail/Api/Structure/CustomerService.svc/Customer";
    private const string RetailSaveCustomerEndpoint = "Retail/Api/Structure/CustomerService.svc/Customer";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<RahkaranRetailSalesOrderResult> CalculateAmountAsync(
        RahkaranRetailDocument document,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        await session.EnsureCashierSessionAsync(cancellationToken);

        using var response = await httpClient.PostAsJsonAsync(CalculateAmountEndpoint, document, JsonOptions, cancellationToken);
        return await ParseResponseAsync(response, cancellationToken, calculation: true);
    }

    public async Task<RahkaranRetailSalesOrderResult> SaveSalesOrderAsync(
        RahkaranRetailSaveSalesOrderRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await session.EnsureCashierSessionAsync(cancellationToken);

        using var response = await httpClient.PostAsJsonAsync(SaveSalesOrderEndpoint, request, JsonOptions, cancellationToken);
        return await ParseResponseAsync(response, cancellationToken);
    }

    public async Task<IReadOnlyList<RahkaranEPaymentBankAccountDto>> GetEPaymentBankAccountsAsync(
        CancellationToken cancellationToken)
    {
        await session.EnsureCashierSessionAsync(cancellationToken);
        using var response = await httpClient.GetAsync(EPaymentBankAccountsEndpoint, cancellationToken);
        response.EnsureSuccessStatusCode();

        var wrapper = await response.Content.ReadFromJsonAsync<RahkaranRetailListWrapper<RahkaranEPaymentBankAccountDto>>(
            JsonOptions, cancellationToken);
        return wrapper?.Result ?? [];
    }

    public async Task<IReadOnlyList<RahkaranRetailCustomerDto>> FindCustomersAsync(
        string query,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(query))
            return [];

        await session.EnsureCashierSessionAsync(cancellationToken);
        var url = $"{RetailGetCustomerEndpoint}?input={Uri.EscapeDataString(query.Trim())}&searchMode=0&page=1&count=20";
        using var response = await httpClient.GetAsync(url, cancellationToken);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            session.Invalidate();
        if (!response.IsSuccessStatusCode)
            return [];

        var wrapper = await response.Content.ReadFromJsonAsync<RahkaranRetailListWrapper<RahkaranRetailCustomerDto>>(
            JsonOptions, cancellationToken);
        return wrapper?.Result ?? [];
    }

    public async Task<RahkaranRetailCustomerResult> SaveCustomerAsync(
        RahkaranRetailCustomerRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await session.EnsureCashierSessionAsync(cancellationToken);

        // Try bare CustomerRequestContract first; if WCF expects wrapped { "customer": ... } due to null-param error, retry once.
        var first = await SendSaveCustomerAsync(request, cancellationToken);
        if (!first.Succeeded &&
            first.Error is not null &&
            (first.Error.Contains("cannot be null", StringComparison.OrdinalIgnoreCase) ||
             first.Error.Contains("Object reference not set", StringComparison.OrdinalIgnoreCase)))
        {
            return await SendSaveCustomerAsync(new { customer = request }, cancellationToken);
        }

        return first;
    }

    private async Task<RahkaranRetailCustomerResult> SendSaveCustomerAsync(
        object payload,
        CancellationToken cancellationToken)
    {
        using var response = await httpClient.PostAsJsonAsync(RetailSaveCustomerEndpoint, payload, JsonOptions, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        var headerError = RahkaranAuthenticationSession.ExtractHeaderErrorSummary(response.Headers);

        if (response.StatusCode == HttpStatusCode.Unauthorized)
            session.Invalidate();

        RahkaranRetailCustomerSaveResponse? parsed = null;
        if (!string.IsNullOrWhiteSpace(body))
        {
            try
            {
                parsed = JsonSerializer.Deserialize<RahkaranRetailCustomerSaveResponse>(body, JsonOptions);
            }
            catch (JsonException)
            {
                parsed = null;
            }
        }

        var metadataError = parsed?.Metadata?.ErrorMessage;
        if (!string.IsNullOrWhiteSpace(metadataError) &&
            (metadataError.Contains("صندوق برای مدتی بدون استفاده مانده است", StringComparison.Ordinal) ||
             metadataError.Contains("دوباره وارد سیستم شوید", StringComparison.Ordinal)))
        {
            session.Invalidate();
        }

        var fallbackBody = body.TrimStart().StartsWith('<')
            ? $"سرویس مشتری راهکاران خطای HTTP {(int)response.StatusCode} برگرداند."
            : body;

        if (!response.IsSuccessStatusCode || parsed?.Metadata?.IsSuccessfull == false)
        {
            return new RahkaranRetailCustomerResult(
                false,
                null,
                null,
                null,
                headerError ?? metadataError ?? fallbackBody,
                (int)response.StatusCode);
        }

        var customerId = parsed?.Result?.Id ?? 0;
        if (customerId <= 0)
        {
            return new RahkaranRetailCustomerResult(
                false,
                null,
                null,
                parsed?.Result?.Mobile,
                headerError ?? metadataError ?? ("پاسخ SaveCustomer فاقد شناسه معتبر مشتری بود: " + fallbackBody),
                (int)response.StatusCode);
        }

        return new RahkaranRetailCustomerResult(
            true,
            customerId,
            parsed?.Result?.PartyId,
            parsed?.Result?.Mobile,
            null,
            (int)response.StatusCode);
    }

    public async Task<RahkaranRetailSalesOrderResult> SaveSettlementInvoiceAsync(
        JsonElement document, IReadOnlyList<RahkaranRetailReceipt> receipts, CancellationToken cancellationToken)
    {
        await session.EnsureCashierSessionAsync(cancellationToken);
        var request = new { document, receipts, payments = Array.Empty<object>() };
        using var response = await httpClient.PostAsJsonAsync(
            "Retail/Api/RetailDocuments/InvoiceService.svc/saveInvoice", request, JsonOptions, cancellationToken);
        return await ParseInvoiceSaveResponseAsync(response, cancellationToken);
    }

    private static async Task<RahkaranRetailSalesOrderResult> ParseInvoiceSaveResponseAsync(
        HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var shape = response.Content.Headers.ContentType?.MediaType ?? "unspecified";
        var headerError = RahkaranAuthenticationSession.ExtractHeaderErrorSummary(response.Headers);
        string? error = headerError;
        string? id = null;
        string? number = null;
        bool? businessSuccess = null;
        try
        {
            using var json = await response.Content.ReadFromJsonAsync<JsonDocument>(JsonOptions, cancellationToken);
            if (json is not null)
            {
                var root = json.RootElement;
                if (TryProperty(root, "SaveInvoiceResponse", out var wrapper))
                    root = wrapper;
                if (TryProperty(root, "SaveInvoiceResult", out var operation))
                    root = operation;
                var hasMetadata = TryProperty(root, "metadata", out var metadata);
                var hasResult = TryProperty(root, "result", out var result);
                var invoice = hasResult ? result : root;
                var hasId = TryProperty(invoice, "id", out var identity);
                var hasNumber = TryProperty(invoice, "number", out var invoiceNumber);
                shape = $"{shape}, body={root.ValueKind}, metadata={hasMetadata}, result={(hasResult ? result.ValueKind.ToString() : "missing")}, id={hasId}";
                if (hasMetadata && TryProperty(metadata, "isSuccessfull", out var success) &&
                    success.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    businessSuccess = success.GetBoolean();
                if (string.IsNullOrWhiteSpace(error) && hasMetadata &&
                    TryProperty(metadata, "errorMessage", out var message) && message.ValueKind == JsonValueKind.String)
                    error = message.GetString();
                if (hasId && long.TryParse(identity.ToString(), out var parsedId) && parsedId > 0)
                    id = parsedId.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (hasNumber && invoiceNumber.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                    number = invoiceNumber.ToString();
            }
        }
        catch (JsonException)
        {
            shape += ", invalid JSON";
        }
        catch (NotSupportedException)
        {
            shape += ", unsupported content type";
        }

        var succeeded = response.IsSuccessStatusCode && businessSuccess != false &&
            string.IsNullOrWhiteSpace(error) && id is not null;
        return new RahkaranRetailSalesOrderResult(succeeded, id, number, null, null, error,
            (int)response.StatusCode)
        {
            ResponseShape = $"{shape}, businessSuccess={businessSuccess?.ToString() ?? "missing"}",
            BusinessSucceeded = businessSuccess
        };

        static bool TryProperty(JsonElement element, string name, out JsonElement value)
        {
            if (element.ValueKind == JsonValueKind.Object)
                foreach (var property in element.EnumerateObject())
                    if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        value = property.Value;
                        return true;
                    }

            value = default;
            return false;
        }
    }

    public async Task<JsonElement> ReadRegisteredInvoiceAsync(long invoiceId, CancellationToken cancellationToken)
    {
        await session.EnsureCashierSessionAsync(cancellationToken);
        return await ReadReferenceAsync("RetailInvoiceService", "GetInvoiceById",
            new { id = invoiceId, lockDocument = false }, cancellationToken);
    }

    public Task<JsonElement> PreviewInvoiceAsync(object document, CancellationToken cancellationToken) =>
        ReadInvoiceResultAsync("CalculateAmount", document, cancellationToken);

    public async Task<JsonElement> ReadInvoiceBaseItemsAsync(long salesOrderId, CancellationToken cancellationToken)
    {
        await session.EnsureCashierSessionAsync(cancellationToken);
        var order = await ReadReferenceAsync("SalesOrderService", "GetRemainingSalesOrderById",
            new { id = salesOrderId }, cancellationToken);
        var items = await ReadReferenceAsync("RetailInvoiceService", "GetAllSalesOrderReferenceItems",
            new { referenceRefs = new[] { salesOrderId } }, cancellationToken);

        var rows = items.EnumerateArray().Where(item =>
            Number(item, "DocumentRef") == salesOrderId).Select(item => new
            {
                salesOrderId,
                salesOrderItemId = Number(item, "Id"),
                remainingQuantity = Number(item, "Quantity"),
                productId = Number(item, "ProductRef"),
                unitId = Number(item, "UnitRef"),
                inventoryId = Number(item, "InventoryRef"),
                customerId = Number(order, "CustomerRef"),
                currencyId = Number(order, "CurrencyRef"),
                salesAreaId = Number(order, "SalesAreaRef"),
                settlementPolicyId = Number(item, "SettlementPolicyRef"),
                netPrice = Number(item, "NetPrice"),
                fee = Number(item, "RoundedFee") ?? Number(item, "OriginalFee")
            }).ToArray();
        return JsonSerializer.SerializeToElement(new { orderStatus = Number(order, "Status"), items = rows });

        static decimal? Number(JsonElement item, string name) =>
            item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) &&
            decimal.TryParse(value.ToString(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : null;
    }

    private async Task<JsonElement> ReadReferenceAsync(string service, string operation, object payload,
        CancellationToken cancellationToken)
    {
        using var response = await httpClient.PostAsJsonAsync(
            $"Retail/RetailDocuments/WebServices/{service}.svc/{operation}", payload, JsonOptions, cancellationToken);
        response.EnsureSuccessStatusCode();
        using var body = await response.Content.ReadFromJsonAsync<JsonDocument>(JsonOptions, cancellationToken);
        if (body is null || !body.RootElement.TryGetProperty(operation + "Result", out var result) ||
            result.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
            throw new InvalidOperationException("راهکاران اطلاعات مبنای فاکتور را برنگرداند.");

        return result.Clone();
    }

    private async Task<JsonElement> ReadInvoiceResultAsync(
        string operation, object payload, CancellationToken cancellationToken)
    {
        await session.EnsureCashierSessionAsync(cancellationToken);
        using var response = await httpClient.PostAsJsonAsync(
            $"Retail/Api/RetailDocuments/InvoiceService.svc/{operation}", payload, JsonOptions, cancellationToken);
        response.EnsureSuccessStatusCode();
        if (!string.IsNullOrWhiteSpace(RahkaranAuthenticationSession.ExtractHeaderErrorSummary(response.Headers)))
            throw new InvalidOperationException("راهکاران درخواست پیش‌نمایش فاکتور را رد کرد.");

        using var body = await response.Content.ReadFromJsonAsync<JsonDocument>(JsonOptions, cancellationToken);
        if (body is null || !body.RootElement.TryGetProperty("result", out var result) ||
            result.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("پاسخ پیش‌نمایش فاکتور ساختار مورد انتظار را ندارد.");

        if (body.RootElement.TryGetProperty("metadata", out var metadata) &&
            metadata.ValueKind == JsonValueKind.Object &&
            metadata.TryGetProperty("isSuccessfull", out var succeeded) && succeeded.ValueKind == JsonValueKind.False)
            throw new InvalidOperationException("راهکاران درخواست پیش‌نمایش فاکتور را رد کرد.");

        return result.Clone();
    }

    public async Task<RahkaranRetailSalesOrderProjectionResult> GetSalesOrderAsync(
        long salesOrderId,
        CancellationToken cancellationToken)
    {
        if (salesOrderId <= 0)
            return new RahkaranRetailSalesOrderProjectionResult(false, null, "شناسه سفارش فروش راهکاران معتبر نیست.");

        await session.EnsureCashierSessionAsync(cancellationToken);
        var url = $"{GetSalesOrderEndpoint}?salesOrderId={salesOrderId}";
        using var response = await httpClient.GetAsync(url, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        var headerError = RahkaranAuthenticationSession.ExtractHeaderErrorSummary(response.Headers);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            session.Invalidate();

        RahkaranRetailSalesOrderProjectionResponse? parsed = null;
        if (!string.IsNullOrWhiteSpace(body))
        {
            try
            {
                parsed = JsonSerializer.Deserialize<RahkaranRetailSalesOrderProjectionResponse>(body, JsonOptions);
            }
            catch (JsonException)
            {
                parsed = null;
            }
        }

        var metadataError = parsed?.Metadata?.ErrorMessage;
        if (!string.IsNullOrWhiteSpace(metadataError) &&
            (metadataError.Contains("صندوق برای مدتی بدون استفاده مانده است", StringComparison.Ordinal) ||
             metadataError.Contains("دوباره وارد سیستم شوید", StringComparison.Ordinal)))
        {
            session.Invalidate();
        }

        if (!response.IsSuccessStatusCode || parsed?.Metadata?.IsSuccessfull == false || parsed?.Result is null)
        {
            return new RahkaranRetailSalesOrderProjectionResult(
                false,
                null,
                headerError ?? metadataError ?? $"استعلام سفارش فروش از راهکاران ناموفق بود (HTTP {(int)response.StatusCode}).");
        }

        return new RahkaranRetailSalesOrderProjectionResult(true, parsed.Result, null);
    }

    private static IReadOnlyList<RahkaranCalculatedItem> DocumentItems(JsonElement items)
    {
        if (items.ValueKind != JsonValueKind.Array)
            return [];

        return items.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object)
            .Select(item => new RahkaranCalculatedItem(
                Number(item, "productId"), Number(item, "unitId"), Number(item, "quantity"),
                Number(item, "fee"), Number(item, "price"), Number(item, "netPrice"),
                item.TryGetProperty("policies", out var policies) && policies.ValueKind == JsonValueKind.Array
                    ? policies.EnumerateArray().Select(policy =>
                        new RahkaranCalculatedPolicy(Number(policy, "policyId"), Number(policy, "price"))).ToArray()
                    : []))
            .ToArray();

        static decimal? Number(JsonElement item, string name)
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(name, out var value))
                return null;

            if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number))
                return number;

            return value.ValueKind == JsonValueKind.String &&
                decimal.TryParse(value.GetString(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out number) ? number : null;
        }
    }

    private async Task<RahkaranRetailSalesOrderResult> ParseResponseAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken, bool calculation = false)
    {
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        var headerError = RahkaranAuthenticationSession.ExtractHeaderErrorSummary(response.Headers);

        if (response.StatusCode == HttpStatusCode.Unauthorized)
            session.Invalidate();

        RahkaranRetailServiceResponse? parsed = null;
        if (!string.IsNullOrWhiteSpace(body))
        {
            try
            {
                parsed = JsonSerializer.Deserialize<RahkaranRetailServiceResponse>(body, JsonOptions);
            }
            catch (JsonException)
            {
                parsed = null;
            }
        }

        var metadataError = parsed?.Metadata?.ErrorMessage;
        if (!string.IsNullOrWhiteSpace(metadataError) &&
            (metadataError.Contains("صندوق برای مدتی بدون استفاده مانده است", StringComparison.Ordinal) ||
             metadataError.Contains("دوباره وارد سیستم شوید", StringComparison.Ordinal)))
        {
            session.Invalidate();
        }

        if (!response.IsSuccessStatusCode)
        {
            return new RahkaranRetailSalesOrderResult(
                false,
                null,
                null,
                null,
                null,
                headerError ?? metadataError ?? body,
                (int)response.StatusCode);
        }

        if (parsed?.Metadata?.IsSuccessfull == false || (calculation &&
            (!string.IsNullOrWhiteSpace(headerError) || !string.IsNullOrWhiteSpace(metadataError))))
        {
            return new RahkaranRetailSalesOrderResult(
                false,
                null,
                null,
                null,
                null,
                headerError ?? metadataError ?? body,
                (int)response.StatusCode);
        }

        var doc = parsed?.Result;
        if (calculation && doc is not null)
        {
            var prePayment = doc.Policies?.FirstOrDefault(policy =>
                string.Equals(policy.Type, "PrePayment", StringComparison.OrdinalIgnoreCase))?.Price;
            if (doc.NetPrice.HasValue || prePayment.HasValue)
                return new RahkaranRetailSalesOrderResult(true, null, null, doc.Status, doc.NetPrice, null,
                    (int)response.StatusCode)
                {
                    CalculatedPrePayment = prePayment,
                    CalculatedPolicies = doc.Policies?.Select(p => new RahkaranCalculatedPolicy(p.PolicyId, p.Price)).ToArray() ?? [],
                    CalculatedItems = DocumentItems(doc.Items)
                };
        }

        if (doc is null || doc.Id <= 0)
        {
            return new RahkaranRetailSalesOrderResult(
                false,
                null,
                doc?.Number,
                doc?.Status,
                doc?.NetPrice,
                headerError ?? metadataError ?? ("پاسخ راهکاران فاقد شناسه معتبر سند بود: " + body),
                (int)response.StatusCode);
        }

        return new RahkaranRetailSalesOrderResult(
            true,
            doc.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            doc.Number,
            doc.Status,
            doc.NetPrice,
            null,
            (int)response.StatusCode);
    }
}

public sealed class RahkaranRetailSaveSalesOrderRequest
{
    [JsonPropertyName("document")] public RahkaranRetailDocument Document { get; init; } = new();
    [JsonPropertyName("receipts")] public IReadOnlyList<RahkaranRetailReceipt> Receipts { get; init; } = [];
    [JsonPropertyName("payments")] public IReadOnlyList<object> Payments { get; init; } = [];
}

public sealed class RahkaranRetailDocument
{
    [JsonPropertyName("id")] public long Id { get; init; }
    [JsonPropertyName("inventoryId")] public long InventoryId { get; init; }
    [JsonPropertyName("salesAreaId")] public long SalesAreaId { get; init; }
    [JsonPropertyName("documentPatternId")] public long DocumentPatternId { get; init; } = 4;
    [JsonPropertyName("documentType")] public int DocumentType { get; init; } = 2;
    [JsonPropertyName("customerId")] public long CustomerId { get; init; }
    [JsonPropertyName("Status")] public int Status { get; init; } = 1;
    [JsonPropertyName("currencyId")] public long CurrencyId { get; init; } = 1;
    [JsonPropertyName("description")] public string? Description { get; init; }
    [JsonPropertyName("items")] public IReadOnlyList<RahkaranRetailDocumentItem> Items { get; init; } = [];
    [JsonPropertyName("settlementPolicyId")] public long SettlementPolicyId { get; init; } = 2;
    [JsonPropertyName("policies")] public IReadOnlyList<RahkaranRetailPolicy> Policies { get; init; } = [];
    [JsonPropertyName("data")] public RahkaranRetailDocumentData Data { get; init; } = new();
}

public sealed class RahkaranRetailDocumentItem
{
    [JsonPropertyName("Id")] public long Id { get; init; }
    [JsonPropertyName("inventoryId")] public long InventoryId { get; init; }
    [JsonPropertyName("productId")] public long ProductId { get; init; }
    [JsonPropertyName("quantity")] public decimal Quantity { get; init; }
    [JsonPropertyName("unitId")] public long UnitId { get; init; }
    [JsonPropertyName("fee")] public decimal Fee { get; init; }
    [JsonPropertyName("price")] public decimal Price { get; init; }
    [JsonPropertyName("policies")] public IReadOnlyList<object> Policies { get; init; } = [];
}

public sealed class RahkaranRetailDocumentData
{
    [JsonPropertyName("loyaltyProgramID")] public long LoyaltyProgramId { get; init; } = 1;
    [JsonPropertyName("discountCards")] public IReadOnlyList<object> DiscountCards { get; init; } = [];
}

public sealed class RahkaranRetailPolicy
{
    [JsonPropertyName("policyId")] public long PolicyId { get; init; } = 47;
    [JsonPropertyName("policyConditionId")] public long PolicyConditionId { get; init; } = 45;
    [JsonPropertyName("policyConditionRowId")] public long PolicyConditionRowId { get; init; } = 47;
    [JsonPropertyName("title")] public string Title { get; init; } = "پیش دریافت";
    [JsonPropertyName("type")] public string Type { get; init; } = "PrePayment";
    [JsonPropertyName("typeTitle")] public string TypeTitle { get; init; } = "پیش دریافت";
    [JsonPropertyName("price")] public decimal Price { get; init; }
    [JsonPropertyName("effect")] public int Effect { get; init; }
    [JsonPropertyName("isIncluded")] public bool IsIncluded { get; init; } = true;
    [JsonPropertyName("definitiveness")] public int Definitiveness { get; init; } = 2;
    [JsonPropertyName("enforcement")] public int Enforcement { get; init; } = 4;
    [JsonPropertyName("isReadOnly")] public bool IsReadOnly { get; init; }
    [JsonPropertyName("isHeaderPolicy")] public bool IsHeaderPolicy { get; init; } = true;
    [JsonPropertyName("isVisible")] public bool IsVisible { get; init; } = true;
    [JsonPropertyName("isInternal")] public bool IsInternal { get; init; }
    [JsonPropertyName("outputs")] public IReadOnlyList<RahkaranRetailPolicyIo> Outputs { get; init; } = [];
    [JsonPropertyName("inputs")] public IReadOnlyList<RahkaranRetailPolicyIo> Inputs { get; init; } = [];

    public static RahkaranRetailPolicy CreatePercentagePrePayment(
        long policyId,
        long conditionId,
        long conditionRowId,
        long currencyId,
        decimal baseValue,
        decimal percentage,
        decimal calculatedAmount)
    {
        var io = new RahkaranRetailPolicyIo
        {
            Type = 3,
            IsMandatory = true,
            Title = "پیش دریافت",
            TitleSecondLanguage = "Percentage PrePayment",
            NumericValue = new RahkaranRetailPolicyNumericValue
            {
                IsPercentageBased = true,
                Value = percentage,
                BaseValue = baseValue,
                Percentage = percentage,
                CurrencyId = currencyId,
                CanChangeValue = true,
                ValueChanged = true,
                Description = calculatedAmount.ToString(System.Globalization.CultureInfo.InvariantCulture)
            }
        };

        return new RahkaranRetailPolicy
        {
            PolicyId = policyId,
            PolicyConditionId = conditionId,
            PolicyConditionRowId = conditionRowId,
            Price = calculatedAmount,
            Outputs = [io],
            Inputs = [io]
        };
    }
}

public sealed class RahkaranRetailPolicyIo
{
    [JsonPropertyName("type")] public int Type { get; init; } = 3;
    [JsonPropertyName("isMandatory")] public bool? IsMandatory { get; init; }
    [JsonPropertyName("ismultiValue")] public bool? IsMultiValue { get; init; }
    [JsonPropertyName("title")] public string? Title { get; init; }
    [JsonPropertyName("titleSecondLanguage")] public string? TitleSecondLanguage { get; init; }
    [JsonPropertyName("stringValue")] public string? StringValue { get; init; }
    [JsonPropertyName("referenceValue")] public object? ReferenceValue { get; init; }
    [JsonPropertyName("numericValue")] public RahkaranRetailPolicyNumericValue? NumericValue { get; init; }
    [JsonPropertyName("lookupValue")] public object? LookupValue { get; init; }
    [JsonPropertyName("dateTimeValue")] public object? DateTimeValue { get; init; }
    [JsonPropertyName("booleanValue")] public bool? BooleanValue { get; init; }
    [JsonPropertyName("multiValue")] public object? MultiValue { get; init; }
}

public sealed class RahkaranRetailPolicyNumericValue
{
    [JsonPropertyName("isPercentageBased")] public bool IsPercentageBased { get; init; } = true;
    [JsonPropertyName("value")] public decimal Value { get; init; }
    [JsonPropertyName("baseValue")] public decimal BaseValue { get; init; }
    [JsonPropertyName("percentage")] public decimal Percentage { get; init; }
    [JsonPropertyName("currencyID")] public long? CurrencyId { get; init; }
    [JsonPropertyName("canChangeValue")] public bool CanChangeValue { get; init; } = true;
    [JsonPropertyName("valueChanged")] public bool ValueChanged { get; init; } = true;
    [JsonPropertyName("description")] public string? Description { get; init; }
}

public sealed class RahkaranRetailReceipt
{
    [JsonPropertyName("key")] public string Key { get; init; } = "Cash";
    [JsonPropertyName("amount")] public decimal Amount { get; init; }

    [JsonPropertyName("attr")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<RahkaranRetailReceiptAttr>? Attr { get; init; }
}

public sealed class RahkaranRetailReceiptAttr
{
    [JsonPropertyName("Key")] public string Key { get; init; } = string.Empty;
    [JsonPropertyName("Value")] public string Value { get; init; } = string.Empty;
}

public sealed class RahkaranEPaymentBankAccountDto
{
    [JsonPropertyName("bankAccountID")] public long BankAccountId { get; init; }
    [JsonPropertyName("bankAccountNumber")] public string? BankAccountNumber { get; init; }
    [JsonPropertyName("bankID")] public long BankId { get; init; }
    [JsonPropertyName("bankName")] public string? BankName { get; init; }
}

internal sealed class RahkaranRetailListWrapper<T>
{
    [JsonPropertyName("result")] public IReadOnlyList<T>? Result { get; init; }
}

internal sealed class RahkaranRetailServiceResponse
{
    [JsonPropertyName("metadata")] public RahkaranRetailMetadata? Metadata { get; init; }
    [JsonPropertyName("result")] public RahkaranRetailDocumentResult? Result { get; init; }
}

internal sealed class RahkaranRetailMetadata
{
    [JsonPropertyName("isSuccessfull")] public bool? IsSuccessfull { get; init; }
    [JsonPropertyName("errorMessage")] public string? ErrorMessage { get; init; }
}

internal sealed class RahkaranRetailDocumentResult
{
    [JsonPropertyName("id")] public long Id { get; init; }
    [JsonPropertyName("number")] public string? Number { get; init; }
    [JsonPropertyName("status")] public int? Status { get; init; }
    [JsonPropertyName("netPrice")] public decimal? NetPrice { get; init; }
    [JsonPropertyName("policies")] public IReadOnlyList<RahkaranRetailCalculatedPolicy>? Policies { get; init; }
    [JsonPropertyName("items")] public JsonElement Items { get; init; }
}

internal sealed class RahkaranRetailCalculatedPolicy
{
    [JsonPropertyName("policyId")] public decimal? PolicyId { get; init; }
    [JsonPropertyName("type")] public string? Type { get; init; }
    [JsonPropertyName("price")] public decimal? Price { get; init; }
}

public sealed record RahkaranRetailCustomerResult(
    bool Succeeded,
    long? CustomerId,
    long? PartyId,
    string? Mobile,
    string? Error,
    int HttpStatusCode);

public sealed class RahkaranRetailCustomerRequest
{
    [JsonPropertyName("Id")] public long Id { get; init; }
    [JsonPropertyName("firstName")] public string FirstName { get; init; } = string.Empty;
    [JsonPropertyName("lastName")] public string LastName { get; init; } = string.Empty;
    [JsonPropertyName("mobile")] public string Mobile { get; init; } = string.Empty;
    [JsonPropertyName("tel")] public string? Tel { get; init; }
    [JsonPropertyName("currencyId")] public long? CurrencyId { get; init; } = 1;
    [JsonPropertyName("salesOfficeId")] public long? SalesOfficeId { get; init; }
    [JsonPropertyName("partyType")] public int PartyType { get; init; }
    [JsonPropertyName("type")] public int Type { get; init; } = 1;
}

public sealed class RahkaranRetailCustomerDto
{
    [JsonPropertyName("Id"), JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public long Id { get; init; }
    [JsonPropertyName("partyId"), JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public long? PartyId { get; init; }
    [JsonPropertyName("customerName")] public string? CustomerName { get; init; }
    [JsonPropertyName("firstName")] public string? FirstName { get; init; }
    [JsonPropertyName("lastName")] public string? LastName { get; init; }
    [JsonPropertyName("mobile")] public string? Mobile { get; init; }
    [JsonPropertyName("tel")] public string? Tel { get; init; }
    [JsonPropertyName("number")] public string? Number { get; init; }
}

internal sealed class RahkaranRetailCustomerSaveResponse
{
    [JsonPropertyName("metadata")] public RahkaranRetailMetadata? Metadata { get; init; }
    [JsonPropertyName("result")] public RahkaranRetailCustomerDto? Result { get; init; }
}

public sealed record RahkaranRetailSalesOrderProjectionResult(
    bool Succeeded,
    RahkaranRetailSalesOrderProjectionDto? Order,
    string? Error);

public sealed class RahkaranRetailSalesOrderProjectionDto
{
    [JsonPropertyName("netPrice"), JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public decimal? NetPrice { get; init; }

    [JsonPropertyName("customerId"), JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public long? CustomerId { get; init; }
    [JsonPropertyName("customerSettlementId"), JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public long? CustomerSettlementId { get; init; }
    [JsonPropertyName("status"), JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public int? Status { get; init; }
    [JsonPropertyName("payments")] public IReadOnlyList<RahkaranRetailSettlementDto>? Payments { get; init; }
    [JsonPropertyName("receipts")] public IReadOnlyList<RahkaranRetailSettlementDto>? Receipts { get; init; }
}

public sealed class RahkaranRetailSettlementDto
{
    [JsonPropertyName("amount"), JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public decimal Amount { get; init; }
    [JsonPropertyName("description")] public string? Description { get; init; }
    [JsonPropertyName("settlementMethodTitle")] public string? SettlementMethodTitle { get; init; }
    [JsonPropertyName("settlementNature")] public string? SettlementNature { get; init; }
}

internal sealed class RahkaranRetailSalesOrderProjectionResponse
{
    [JsonPropertyName("metadata")] public RahkaranRetailMetadata? Metadata { get; init; }
    [JsonPropertyName("result")] public RahkaranRetailSalesOrderProjectionDto? Result { get; init; }
}
