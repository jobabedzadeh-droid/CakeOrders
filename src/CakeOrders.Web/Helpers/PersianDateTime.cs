using System.Globalization;
using System.Text;

namespace CakeOrders.Web.Helpers;

public static class PersianDateTime
{
    private static readonly PersianCalendar Calendar = new();

    private static readonly TimeZoneInfo TehranTime = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tehran");

    public static string FormatTehranDelivery(DateTime utc)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), TehranTime);
        return $"{FormatDayOfWeek(local)} {FormatDate(local)}، ساعت {ToPersianDigits(local.ToString("HH:mm", CultureInfo.InvariantCulture))}";
    }

    public static string Format(DateTime value)
    {
        var local = value.Kind == DateTimeKind.Utc ? value.ToLocalTime() : value;
        var text = $"{Calendar.GetYear(local):0000}/{Calendar.GetMonth(local):00}/{Calendar.GetDayOfMonth(local):00} {local.Hour:00}:{local.Minute:00}";
        return ToPersianDigits(text);
    }

    public static string FormatUtc(DateTime value) =>
        Format(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    public static string FormatDate(DateTime value, bool usePersianDigits = true)
    {
        var local = value.Kind == DateTimeKind.Utc
            ? value.ToLocalTime()
            : value;
        var text = $"{Calendar.GetYear(local):0000}/{Calendar.GetMonth(local):00}/{Calendar.GetDayOfMonth(local):00}";
        return usePersianDigits ? ToPersianDigits(text) : text;
    }

    public static string FormatDayOfWeek(DateTime value)
    {
        var local = value.Kind == DateTimeKind.Utc ? value.ToLocalTime() : value;
        return local.DayOfWeek switch
        {
            DayOfWeek.Saturday => "شنبه",
            DayOfWeek.Sunday => "یکشنبه",
            DayOfWeek.Monday => "دوشنبه",
            DayOfWeek.Tuesday => "سه‌شنبه",
            DayOfWeek.Wednesday => "چهارشنبه",
            DayOfWeek.Thursday => "پنج‌شنبه",
            DayOfWeek.Friday => "جمعه",
            _ => string.Empty
        };
    }

    public static string ToPersianDigits(string value)
    {
        var digits = new[] { '۰', '۱', '۲', '۳', '۴', '۵', '۶', '۷', '۸', '۹' };
        var builder = new StringBuilder(value.Length);
        foreach (var c in value)
            builder.Append(c is >= '0' and <= '9' ? digits[c - '0'] : c);
        return builder.ToString();
    }
}
