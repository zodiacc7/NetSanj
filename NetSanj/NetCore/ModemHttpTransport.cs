using System.Net;
using System.Net.Http;

namespace NetSanj;

// ───────────────────────────── لایه‌ی یکپارچه‌ی HTTP مودم‌های واقعی (گزارش جدید — ایراد ۲) ─────────────────────────────
// همه‌ی ارتباطات «واقعی» با مودم از همین‌جا ساخته می‌شوند:
//   • بدون پروکسی — صفحه‌ی مودم هرگز از فیلترشکن رد نمی‌شود.
//   • بدون Redirect خودکار — Redirect فقط دستی و «هم‌مبدأ» دنبال می‌شود تا کوکی نشست و X-Stok
//     هرگز به مبدأ دیگر نروند (حفاظت از Cookie و X-Stok).
//   • TLS: گواهی خودامضا فقط در همین لایه پذیرفته می‌شود و مقصد طبق سیاست همیشه خصوصی/محلی است.
//   • کوکی نشست در CookieContainer همان نشست می‌ماند و با پایان نشست دور ریخته می‌شود.

public static class ModemHttpTransport
{
    /// <summary>سقف دنبال‌کردن Redirectهای هم‌مبدأ</summary>
    public const int MaxRedirects = 3;

    /// <summary>سازنده‌ی Handler یکپارچه برای همه‌ی ارتباطات واقعی مودم</summary>
    public static SocketsHttpHandler NewHandler(CookieContainer? jar, int timeoutMs)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,                 // هرگز از پروکسی/فیلترشکن رد نشود
            AllowAutoRedirect = false,        // Redirect فقط دستی و هم‌مبدأ (به SendSameOriginAsync در درایورها)
            ConnectTimeout = TimeSpan.FromMilliseconds(Math.Max(400, timeoutMs)),
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        };
        if (jar != null) handler.CookieContainer = jar;   // کوکی نشست فقط در ظرف همین نشست
        // گواهی مودم‌های خصوصی self-signed است — پذیرش فقط در همین لایه؛ مقصد پیش از اتصال
        // خصوصی/محلی اعتبارسنجی می‌شود (سیاست مقصد — مسیر ریبوت و پیکربندی کاربر)
        handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        return handler;
    }

    /// <summary>کلاینت یکپارچه‌ی مودم — تنها سازنده‌ی مجاز HttpClient برای ارتباط واقعی با مودم</summary>
    public static HttpClient NewClient(CookieContainer? jar, int timeoutMs, string userAgent = "NetSanj/2.0")
    {
        var http = new HttpClient(NewHandler(jar, timeoutMs), disposeHandler: true)
        {
            Timeout = TimeSpan.FromMilliseconds(Math.Max(800, timeoutMs))
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        return http;
    }

    /// <summary>هم‌مبدأ؟ (scheme + host + port) — معیار دنبال‌کردن امن Redirect؛ غیرهم‌مبدأ هرگز دنبال نمی‌شود</summary>
    public static bool IsSameOrigin(Uri? a, Uri? b) =>
        a != null && b != null &&
        string.Equals(a.Scheme, b.Scheme, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(a.Host, b.Host, StringComparison.OrdinalIgnoreCase) &&
        a.Port == b.Port;
}
