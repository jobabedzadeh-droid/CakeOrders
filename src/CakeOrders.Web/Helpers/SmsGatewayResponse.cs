using System.Globalization;
using System.Text.Json;

namespace CakeOrders.Web.Helpers;

public static class SmsGatewayResponse
{
    private const string Accepted = "درخواست ارسال توسط ملی‌پیامک پذیرفته شد.";
    private const string UnknownError = "ارسال پیامک ناموفق بود. پاسخ درگاه قابل تشخیص نیست.";

    public static string Describe(string? response, bool succeeded)
    {
        if (string.IsNullOrWhiteSpace(response))
            return succeeded ? Accepted : "پاسخی از درگاه ثبت نشده است.";

        response = response.Trim();
        if (response.StartsWith('{'))
        {
            try
            {
                using var document = JsonDocument.Parse(response);
                return DescribeResponse(document.RootElement, succeeded);
            }
            catch (JsonException)
            {
                return succeeded ? Accepted : UnknownError;
            }
        }

        if (succeeded)
            return Accepted;

        if (response.Length >= 8 && response.StartsWith("HTTP ", StringComparison.Ordinal) &&
            int.TryParse(response.AsSpan(5, 3), NumberStyles.None, CultureInfo.InvariantCulture, out var httpStatus))
        {
            return httpStatus switch
            {
                401 or 403 => $"دسترسی به درگاه ملی‌پیامک رد شد (HTTP {httpStatus}).",
                404 => "مسیر وب‌سرویس ملی‌پیامک پیدا نشد (HTTP 404).",
                429 => "تعداد درخواست‌ها بیش از حد مجاز درگاه بود (HTTP 429).",
                >= 500 and <= 599 => $"درگاه ملی‌پیامک خطای سرور برگرداند (HTTP {httpStatus}).",
                _ => $"درخواست به درگاه ملی‌پیامک ناموفق بود (HTTP {httpStatus}).",
            };
        }

        if (int.TryParse(response, NumberStyles.Integer, CultureInfo.InvariantCulture, out var errorCode))
            return DescribeErrorCode(errorCode);

        // Local configuration and validation errors are already written in Persian.
        return response[0] is >= '\u0600' and <= '\u06FF' ? response : UnknownError;
    }

    private static string DescribeResponse(JsonElement response, bool succeeded)
    {
        var value = ReadField(response, "Value");
        if (succeeded)
        {
            return value?.Length >= 15 && ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out _)
                ? $"{Accepted} کد رهگیری {value}"
                : Accepted;
        }

        // Value can carry a more specific provider error than RetStatus.
        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var code) &&
            code is not (0 or 1))
        {
            return DescribeErrorCode(code);
        }

        var status = ReadField(response, "RetStatus");
        if (ReadField(response, "StrRetStatus")?.Equals("UserNameAndPasswordFailed", StringComparison.OrdinalIgnoreCase) == true ||
            status == "0")
        {
            return "ملی‌پیامک اطلاعات ورود وب‌سرویس را نپذیرفت.";
        }

        return status switch
        {
            // With a zero or missing Value, 35 alone does not establish a specific cause.
            "35" => "ملی‌پیامک درخواست را رد کرد (کد ۳۵). شماره گیرنده، خط فرستنده و تنظیمات وب‌سرویس را بررسی کنید.",
            "1" => "درگاه کد رهگیری معتبر برنگرداند.",
            _ when int.TryParse(status, NumberStyles.Integer, CultureInfo.InvariantCulture, out var statusCode) =>
                DescribeErrorCode(statusCode),
            _ => UnknownError,
        };
    }

    private static string? ReadField(JsonElement response, string name) =>
        response.TryGetProperty(name, out var field) && field.ValueKind is JsonValueKind.String or JsonValueKind.Number
            ? field.ToString()
            : null;

    private static string DescribeErrorCode(int code) => code switch
    {
        -110 => "برای اتصال به ملی‌پیامک باید از کلید API استفاده شود.",
        -109 => "IP درخواست‌دهنده در فهرست مجاز وب‌سرویس ملی‌پیامک نیست.",
        -108 => "IP درخواست‌دهنده پس از تلاش‌های ناموفق مسدود شده است.",
        -10 => "ملی‌پیامک یکی از مقادیر پترن را به‌دلیل وجود لینک رد کرد.",
        -7 or -3 => "خط فرستندهٔ پترن در ملی‌پیامک در دسترس نیست.",
        -6 => "وب‌سرویس ملی‌پیامک خطای داخلی برگرداند.",
        -5 => "مقادیر ارسالی با متغیرهای پترن مطابقت ندارند.",
        -4 => "شناسهٔ پترن نامعتبر است یا الگو هنوز تأیید نشده است.",
        -2 => "ارسال پترنی در هر درخواست فقط یک گیرنده می‌پذیرد.",
        -1 => "دسترسی حساب به وب‌سرویس ارسال پترنی غیرفعال است.",
        0 => "ملی‌پیامک اطلاعات ورود وب‌سرویس را نپذیرفت.",
        2 => "اعتبار پنل ملی‌پیامک کافی نیست.",
        6 or 7 => "درگاه ملی‌پیامک موقتاً در دسترس نیست یا در حال به‌روزرسانی است.",
        8 => "متن پیامک به‌دلیل وجود عبارت فیلترشده رد شد.",
        10 => "حساب کاربری ملی‌پیامک فعال نیست.",
        11 => "ملی‌پیامک پیامک را ارسال نکرد.",
        12 => "مدارک حساب ملی‌پیامک کامل نیست.",
        16 => "درگاه شمارهٔ گیرنده‌ای در درخواست پیدا نکرد.",
        17 => "متن پیامک خالی است.",
        18 => "شمارهٔ گیرنده معتبر نیست.",
        19 => "سقف ساعتی ارسال پیامک پر شده است.",
        35 => "درگاه شمارهٔ گیرنده را در فهرست مسدود اعلام کرد (کد ۳۵).",
        _ => $"درخواست ارسال در ملی‌پیامک ناموفق بود (کد {code}).",
    };
}
