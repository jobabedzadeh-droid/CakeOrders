using System.Globalization;
using System.Text.Json;

namespace CakeOrders.Web.Services;

public sealed class MelliPayamakClient(
    HttpClient httpClient,
    ILogger<MelliPayamakClient> logger) : IMelliPayamakClient
{
    private const string EndpointUrl = "https://rest.payamak-panel.com/api/SendSMS/SendSMS";

    public Task<MelliPayamakSendResult> SendAsync(
        string username,
        string password,
        string from,
        string to,
        string text,
        CancellationToken cancellationToken = default) =>
        PostAsync(EndpointUrl, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["username"] = username.Trim(),
            ["password"] = password,
            ["to"] = to.Trim(),
            ["from"] = from.Trim(),
            ["text"] = text,
            ["isFlash"] = "false"
        }), to, isPattern: false, cancellationToken);

    public Task<MelliPayamakSendResult> SendPatternAsync(
        string username,
        string password,
        string to,
        MelliPayamakPattern pattern,
        CancellationToken cancellationToken = default)
    {
        if (pattern.BodyId <= 0 || pattern.Values.Any(value => value.Contains(';')))
        {
            return Task.FromResult(new MelliPayamakSendResult(
                false, null, "شناسه پترن باید مثبت باشد و مقدار متغیرها نباید شامل ; باشد."));
        }

        var payload = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["username"] = username.Trim(),
            ["password"] = password,
            ["to"] = to.Trim(),
            ["bodyId"] = pattern.BodyId.ToString(CultureInfo.InvariantCulture),
            ["text"] = string.Join(';', pattern.Values)
        });

        return PostAsync("https://rest.payamak-panel.com/api/SendSMS/BaseServiceNumber2",
            payload, to, isPattern: true, cancellationToken);
    }

    private async Task<MelliPayamakSendResult> PostAsync(
        string endpoint,
        HttpContent payload,
        string to,
        bool isPattern,
        CancellationToken cancellationToken)
    {
        using var requestContent = payload;
        try
        {
            using var response = await httpClient.PostAsync(endpoint, requestContent, cancellationToken);
            var raw = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                return new MelliPayamakSendResult(false, null, $"HTTP {(int)response.StatusCode}: {Limit(raw, 500)}");
            }

            try
            {
                using var doc = JsonDocument.Parse(raw);
                var root = doc.RootElement;
                int? retStatus = null;
                string? strStatus = null;
                string? value = null;

                if (root.ValueKind != JsonValueKind.Object)
                    return new MelliPayamakSendResult(false, null, Limit(raw, 500));

                if (root.TryGetProperty("RetStatus", out var retProp) &&
                    int.TryParse(retProp.ToString(), CultureInfo.InvariantCulture, out var status))
                    retStatus = status;
                if (root.TryGetProperty("StrRetStatus", out var strProp) && strProp.ValueKind == JsonValueKind.String)
                    strStatus = strProp.GetString();
                if (root.TryGetProperty("Value", out var valProp))
                    value = valProp.ToString();

                var providerAccepted = retStatus == 1 ||
                    string.Equals(strStatus, "Ok", StringComparison.OrdinalIgnoreCase);

                // On the shared line, short numbers in Value are provider error codes, not receipt IDs.
                var hasReceiptId = value?.Length >= 15 &&
                    ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out _);
                var ok = providerAccepted && (!isPattern || hasReceiptId);
                var hint = !ok && !isPattern && retStatus == 35 && value == "0"
                    ? "ملی‌پیامک درخواست ارسال عادی را رد کرد (کد ۳۵). اطلاعات ورود وب‌سرویس و شماره فرستنده اختصاصی را بررسی کنید. اگر این شماره دریافت پیامک تبلیغاتی را بسته است، با یک شماره دیگر یا با پترن تأییدشده آزمایش کنید."
                    : null;
                return new MelliPayamakSendResult(ok, ok || !isPattern ? value : null, Limit(raw, 500))
                {
                    ErrorHint = hint
                };
            }
            catch (JsonException)
            {
                return new MelliPayamakSendResult(false, null, Limit(raw, 500));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "MelliPayamak SMS request failed for recipient {To}", to);
            return new MelliPayamakSendResult(false, null, Limit(ex.Message, 500));
        }
    }

    private static string Limit(string? value, int maxLen) =>
        string.IsNullOrEmpty(value)
            ? string.Empty
            : value.Length <= maxLen ? value : value[..maxLen];
}
