using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace CakeOrders.Infrastructure.Rahkaran;

/// <summary>
/// Owns one authenticated Rahkaran session and the CookieContainer shared by
/// every Rahkaran HTTP client in this application process.
/// Performs RSA PKCS#1 v1.5 login plus Retail CashierLogin activation.
/// </summary>
public sealed class RahkaranAuthenticationSession : IDisposable
{
    private const string SessionPath = "Services/Framework/AuthenticationService.svc/session";
    private const string LoginPath = "Services/Framework/AuthenticationService.svc/login";
    private const string AuthenticationProbePath =
        "ReceiptAndPayment/TreasuryStructure/Services/TreasuryStructureService.svc/GetAllCashes";
    private const string CashierLoginPath =
        "Services/Retail/RetailAuthenticationService.svc/CashierLogin";

    private static readonly TimeSpan SessionLifetime = TimeSpan.FromMinutes(20);
    private static readonly TimeSpan CashierRefreshInterval = TimeSpan.FromMinutes(5);

    private readonly RahkaranOptions _options;
    private readonly HttpClient _authenticationClient;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile bool _authenticated;
    private DateTimeOffset _authenticatedAtUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _cashierActivatedAtUtc = DateTimeOffset.MinValue;

    private readonly IRahkaranCredentialSource? _credentialSource;

    public CookieContainer Cookies { get; }

    public RahkaranAuthenticationSession(
        CookieContainer cookies,
        IOptions<RahkaranOptions> options,
        IRahkaranCredentialSource? credentialSource = null)
    {
        Cookies = cookies;
        _options = options.Value;
        _credentialSource = credentialSource;
        var handler = new HttpClientHandler
        {
            CookieContainer = Cookies,
            UseCookies = true,
            AllowAutoRedirect = true
        };
        _authenticationClient = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(Math.Clamp(_options.TimeoutSeconds, 5, 120))
        };
    }

    public async Task EnsureAuthenticatedAsync(CancellationToken cancellationToken)
    {
        if (IsSessionFresh())
            return;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (IsSessionFresh())
                return;

            var baseUri = ValidateConfiguration();
            var (username, password) = _credentialSource?.Read() ?? (_options.Username, _options.Password);
            if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
                throw new InvalidOperationException("Rahkaran credentials are not configured. Enter them in Rahkaran settings.");

            // Step 1: obtain a fresh server session and its RSA public key.
            using var sessionResponse = await _authenticationClient.GetAsync(
                new Uri(baseUri, SessionPath), cancellationToken);
            sessionResponse.EnsureSuccessStatusCode();

            var session = await sessionResponse.Content.ReadFromJsonAsync<RahkaranSessionResponse>(
                cancellationToken: cancellationToken);
            if (session is null ||
                string.IsNullOrWhiteSpace(session.Id) ||
                string.IsNullOrWhiteSpace(session.Rsa?.M) ||
                string.IsNullOrWhiteSpace(session.Rsa?.E))
                throw new InvalidOperationException("Rahkaran session response did not contain id and RSA public key values.");

            // Step 2: encrypt sessionId + "**" + password using RSA PKCS#1 v1.5.
            byte[] encryptedPassword;
            using (var rsa = RSA.Create())
            {
                rsa.ImportParameters(new RSAParameters
                {
                    Modulus = FromHexSafe(session.Rsa.M),
                    Exponent = FromHexSafe(session.Rsa.E)
                });

                var plainText = session.Id + "**" + password;
                encryptedPassword = rsa.Encrypt(
                    Encoding.UTF8.GetBytes(plainText),
                    RSAEncryptionPadding.Pkcs1);
            }

            var loginPayload = new RahkaranLoginRequest
            {
                SessionId = session.Id,
                Username = username,
                Password = Convert.ToHexString(encryptedPassword)
            };

            // Step 3: login. HttpClientHandler stores Set-Cookie headers automatically.
            using var loginResponse = await _authenticationClient.PostAsJsonAsync(
                new Uri(baseUri, LoginPath), loginPayload, cancellationToken);
            var loginHeaderErr = ExtractHeaderErrorSummary(loginResponse.Headers);
            if (!loginResponse.IsSuccessStatusCode || !string.IsNullOrWhiteSpace(loginHeaderErr))
            {
                var bodyText = await loginResponse.Content.ReadAsStringAsync(cancellationToken);
                throw new HttpRequestException(
                    $"Rahkaran login returned {(int)loginResponse.StatusCode}: {loginHeaderErr ?? bodyText}");
            }

            // Step 4: verify the authenticated cookie against a protected endpoint.
            using var probeResponse = await _authenticationClient.GetAsync(
                new Uri(baseUri, AuthenticationProbePath), cancellationToken);
            if (probeResponse.StatusCode == HttpStatusCode.Unauthorized ||
                probeResponse.StatusCode == HttpStatusCode.Forbidden)
                throw new HttpRequestException(
                    $"Rahkaran login returned {(int)loginResponse.StatusCode}, but the protected GetAllCashes verification returned {(int)probeResponse.StatusCode}.");
            probeResponse.EnsureSuccessStatusCode();

            _cashierActivatedAtUtc = DateTimeOffset.MinValue;
            _authenticatedAtUtc = DateTimeOffset.UtcNow;
            _authenticated = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task EnsureCashierSessionAsync(CancellationToken cancellationToken)
    {
        await EnsureAuthenticatedAsync(cancellationToken);

        if (string.IsNullOrWhiteSpace(_options.MachineName))
            return;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if ((DateTimeOffset.UtcNow - _cashierActivatedAtUtc) < CashierRefreshInterval)
                return;

            var baseUri = ValidateConfiguration();
            await ActivateCashierCoreAsync(baseUri, _options.MachineName.Trim(), cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task ActivateCashierCoreAsync(
        Uri baseUri,
        string machineName,
        CancellationToken cancellationToken)
    {
        using var cashierResponse = await _authenticationClient.PostAsJsonAsync(
            new Uri(baseUri, CashierLoginPath),
            new RahkaranCashierLoginRequest { MachineName = machineName },
            cancellationToken);

        var bodyText = await cashierResponse.Content.ReadAsStringAsync(cancellationToken);
        var headerError = ExtractHeaderErrorSummary(cashierResponse.Headers);

        if (!cashierResponse.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"Rahkaran CashierLogin (machineName={machineName}) failed with HTTP {(int)cashierResponse.StatusCode}: {headerError ?? bodyText}");
        }

        if (!string.IsNullOrWhiteSpace(headerError))
        {
            throw new HttpRequestException(
                $"Rahkaran CashierLogin (machineName={machineName}) returned header error: {headerError}");
        }

        _cashierActivatedAtUtc = DateTimeOffset.UtcNow;
    }

    private bool IsSessionFresh() =>
        _authenticated && (DateTimeOffset.UtcNow - _authenticatedAtUtc) < SessionLifetime;

    private Uri ValidateConfiguration()
    {
        // Read-only master-data access is independently configurable via Rahkaran:MasterDataEnabled.
        // Financial receipt and sales-request workers still require Rahkaran:Enabled.
        if (!_options.Enabled && !_options.MasterDataEnabled)
            throw new InvalidOperationException(
                "Rahkaran access is disabled. Enable Rahkaran:MasterDataEnabled for read-only master data, or Rahkaran:Enabled only after validating financial integration.");

        if (!Uri.TryCreate(_options.ServiceBaseUrl, UriKind.Absolute, out var baseUri) ||
            (baseUri.Scheme != Uri.UriSchemeHttps && baseUri.Scheme != Uri.UriSchemeHttp))
            throw new InvalidOperationException("Rahkaran:ServiceBaseUrl is not a valid absolute HTTP(S) URL.");

        return baseUri;
    }

    public static string? ExtractHeaderErrorSummary(HttpResponseHeaders headers)
    {
        string? rawCode = null;
        string? rawMsg = null;

        if (headers.TryGetValues("ERROR_CODE", out var codes) || headers.TryGetValues("error_code", out codes))
            rawCode = codes.FirstOrDefault();

        if (headers.TryGetValues("ERROR_MESSAGE", out var msgs) || headers.TryGetValues("error_message", out msgs))
            rawMsg = msgs.FirstOrDefault();

        if (string.IsNullOrWhiteSpace(rawMsg) && string.IsNullOrWhiteSpace(rawCode))
            return null;

        var decoded = DecodeBase64Utf8IfApplicable(rawMsg);
        if (!string.IsNullOrWhiteSpace(rawCode) && !string.IsNullOrWhiteSpace(decoded))
            return $"[کد {rawCode}] {decoded}";

        return decoded ?? rawCode;
    }

    private static string? DecodeBase64Utf8IfApplicable(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return raw;

        var trimmed = raw.Trim();
        try
        {
            var bytes = Convert.FromBase64String(trimmed);
            var text = Encoding.UTF8.GetString(bytes);
            if (!string.IsNullOrEmpty(text) && !text.Contains('�'))
                return text;
        }
        catch (FormatException)
        {
            // Value is plain text rather than Base64.
        }

        return trimmed;
    }

    public async Task UpdateCredentialsAsync(Action save, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            save();
            Invalidate();
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Invalidate()
    {
        _authenticated = false;
        _authenticatedAtUtc = DateTimeOffset.MinValue;
        _cashierActivatedAtUtc = DateTimeOffset.MinValue;
    }

    public void Dispose()
    {
        _authenticationClient.Dispose();
        _gate.Dispose();
    }

    private sealed class RahkaranSessionResponse
    {
        public string? Id { get; init; }
        public RahkaranRsaKey? Rsa { get; init; }
    }

    private sealed class RahkaranRsaKey
    {
        public string? M { get; init; }
        public string? E { get; init; }
    }

    private static byte[] FromHexSafe(string hex)
    {
        var clean = hex.Trim();
        if (clean.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            clean = clean[2..];
        if (clean.Length % 2 == 1)
            clean = "0" + clean;
        return Convert.FromHexString(clean);
    }

    private sealed class RahkaranLoginRequest
    {
        [JsonPropertyName("sessionId")] public string SessionId { get; init; } = string.Empty;
        [JsonPropertyName("username")] public string Username { get; init; } = string.Empty;
        [JsonPropertyName("password")] public string Password { get; init; } = string.Empty;
    }

    private sealed class RahkaranCashierLoginRequest
    {
        [JsonPropertyName("machineName")] public string MachineName { get; init; } = string.Empty;
    }
}