using System.Globalization;
using System.Text.Json;

namespace CakeOrders.Web.Services;

public sealed class RahkaranDevelopmentLog(
    IWebHostEnvironment environment, ILogger<RahkaranDevelopmentLog> logger)
{
    private readonly object _writeLock = new();

    // Callers pass only selected diagnostic fields. Keep provider bodies and credentials out of this log.
    public void Write(string eventName, long orderId, long? outboxId, object data)
    {
        if (!environment.IsDevelopment())
            return;

        var now = DateTimeOffset.UtcNow;
        var fileName = $"rahkaran-{now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.jsonl";
        try
        {
            var directory = Path.Combine(environment.ContentRootPath, "App_Data", "logs");
            var line = JsonSerializer.Serialize(new { timestampUtc = now, eventName, orderId, outboxId, data });
            lock (_writeLock)
            {
                Directory.CreateDirectory(directory);
                File.AppendAllText(Path.Combine(directory, fileName), line + Environment.NewLine);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Could not write Rahkaran development log ({ErrorType}).", ex.GetType().Name);
        }
    }

    public static string ClassifyError(string? error)
    {
        if (error is null)
            return "no_error_text";
        var normalized = error.Replace("\u200c", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal);
        if (normalized.Contains("حداقلدرصدپیشدریافت", StringComparison.Ordinal))
            return "minimum_pre_payment";
        if (error.Contains("CashierLogin", StringComparison.OrdinalIgnoreCase))
            return "cashier_login";
        return "see_outbox_for_details";
    }
}
