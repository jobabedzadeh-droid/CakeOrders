using System.Net.Http.Json;
using System.Text.Json;

namespace CakeOrders.Web.Services;

public sealed class MelliPayamakClient(
    HttpClient httpClient,
    ILogger<MelliPayamakClient> logger) : IMelliPayamakClient
{
    private const string EndpointUrl = "https://rest.payamak-panel.com/api/SendSMS/SendSMS";

    public async Task<MelliPayamakSendResult> SendAsync(
        string username,
        string password,
        string from,
        string to,
        string text,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var payload = new
            {
                username = username.Trim(),
                password,
                to = to.Trim(),
                from = from.Trim(),
                text,
                isFlash = false
            };

            using var response = await httpClient.PostAsJsonAsync(EndpointUrl, payload, cancellationToken);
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

                if (root.TryGetProperty("RetStatus", out var retProp) && retProp.ValueKind == JsonValueKind.Number)
                    retStatus = retProp.GetInt32();
                if (root.TryGetProperty("StrRetStatus", out var strProp))
                    strStatus = strProp.GetString();
                if (root.TryGetProperty("Value", out var valProp))
                    value = valProp.ToString();

                var ok = retStatus == 1 ||
                         string.Equals(strStatus, "Ok", StringComparison.OrdinalIgnoreCase);

                return new MelliPayamakSendResult(ok, value, Limit(raw, 500));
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
