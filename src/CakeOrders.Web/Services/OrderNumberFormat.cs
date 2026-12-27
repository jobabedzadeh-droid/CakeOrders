using System.Globalization;
using System.Text.RegularExpressions;
using CakeOrders.Domain.Entities;

namespace CakeOrders.Web.Services;

internal static partial class OrderNumberFormat
{
    private static readonly PersianCalendar Calendar = new();
    private static readonly TimeZoneInfo Tehran = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tehran");
    private const string SequenceToken = "{Seq}";

    internal static string? Validate(string pattern, OrderNumberReset reset)
    {
        if (pattern.Length > OrderNumberSettings.MaxPatternLength || !PatternSyntax().IsMatch(pattern))
            return "از حروف انگلیسی، اعداد، خط تیره و زیرخط به همراه متغیرهای مجاز استفاده کنید.";

        var sequenceIndex = pattern.IndexOf(SequenceToken, StringComparison.Ordinal);
        if (sequenceIndex < 0 || sequenceIndex != pattern.LastIndexOf(SequenceToken, StringComparison.Ordinal))
            return "قالب باید دقیقاً یک متغیر {Seq} داشته باشد.";

        if (!pattern.Contains("{Date}", StringComparison.Ordinal) && !pattern.Contains("{Period}", StringComparison.Ordinal))
            return "برای تشخیص دورهٔ شمارنده، {Date} یا {Period} را در قالب بگذارید.";

        if (!Enum.IsDefined(reset))
            return "دورهٔ بازنشانی شمارنده معتبر نیست.";

        var (date, period, _) = GetPeriod(DateTime.UnixEpoch, reset);
        var maxLength = ResolveDateTokens(pattern, date, period)
            .Replace(SequenceToken, int.MaxValue.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal).Length;
        return maxLength > OrderNumberSettings.MaxNumberLength
            ? "قالب را کوتاه‌تر کنید تا شمارهٔ سفارش حداکثر ۳۲ نویسه باشد."
            : null;
    }

    internal static (string BeforeSequence, string AfterSequence, string PeriodKey) Resolve(
        string pattern, OrderNumberReset reset, DateTime utc)
    {
        var (date, period, periodKey) = GetPeriod(utc, reset);
        var resolved = ResolveDateTokens(pattern, date, period);
        var position = resolved.IndexOf(SequenceToken, StringComparison.Ordinal);
        return (resolved[..position].ToUpperInvariant(),
            resolved[(position + SequenceToken.Length)..].ToUpperInvariant(), periodKey);
    }

    internal static string FormatSequence(int sequence, int minimumDigits) =>
        sequence.ToString($"D{minimumDigits}", CultureInfo.InvariantCulture);

    internal static (string Date, string Period, string Key) GetPeriod(DateTime utc, OrderNumberReset reset)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(utc, Tehran);
        var date = FormattableString.Invariant(
            $"{Calendar.GetYear(local):0000}{Calendar.GetMonth(local):00}{Calendar.GetDayOfMonth(local):00}");

        return reset switch
        {
            OrderNumberReset.Daily => (date, date, $"D:{date}"),
            OrderNumberReset.Monthly => (date, date[..6], $"M:{date[..6]}"),
            OrderNumberReset.Yearly => (date, date[..4], $"Y:{date[..4]}"),
            _ => throw new ArgumentOutOfRangeException(nameof(reset)),
        };
    }

    private static string ResolveDateTokens(string pattern, string date, string period) =>
        pattern.Replace("{Date}", date, StringComparison.Ordinal)
            .Replace("{Period}", period, StringComparison.Ordinal);

    [GeneratedRegex(@"\A(?:[A-Za-z0-9_-]|\{(?:Date|Period|Seq)\})+\z")]
    private static partial Regex PatternSyntax();
}
