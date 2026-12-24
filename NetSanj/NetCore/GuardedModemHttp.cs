using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.Security;

namespace NetSanj;

// ───────────────────────────── استاندارد NMP-1: لایه‌ی مرکزی درخواست‌های موتور مودم (گزارش بازبینی ۳.۲) ─────────────────────────────
// تا وقتی موتور اجرای پروفایل‌ها (فاز بعدی) از «تنها مسیر مجاز» همین کلاس استفاده نکند، هیچ تضمینی نیست که
// همه‌ی درخواست‌های شبکه از سیاست مقصد بگذرند. این کلاس آن مسیر را می‌سازد:
//   • بررسی مقصد «پیش از هر اتصال» و روی «همه‌ی IPهای حل‌شده‌ی DNS» — داخل ConnectCallback؛
//     اتصال دقیقاً به همان IP تأییدشده انجام می‌شود، پس تعویض IP بین بررسی و اتصال (rebinding) بی‌اثر است.
//   • اگر حتی یک IP غیرمجاز در پاسخ DNS باشد، اتصال رد می‌شود.
//   • Redirect خودکار خاموش است؛ دنبال‌کردن Redirect فقط با SendWithPolicyAsync و اعتبارسنجی دوباره‌ی هر پرش.
//   • پورت فقط از فهرست مجاز؛ Loopback و شبکه‌های عمومی به‌صورت پیش‌فرض مسدود (opt-in صریح فقط برای تست).
//   • هیچ مسیر جایگزینی برای دور زدن سیاست وجود ندارد — موتور آینده فقط HttpClient همین کلاس را می‌گیرد.

/// <summary>خطای سیاست مقصد — درخواست پیش از اتصال رد شد</summary>
public sealed class ModemTargetPolicyException : Exception
{
    public ModemTargetPolicyException(string message) : base(message) { }
}

public static class GuardedModemHttp
{
    /// <summary>
    /// کلاینت HTTP موتور مودم — هر اتصال از ConnectCallback می‌گذرد و در لحظه‌ی اتصال اعتبارسنجی می‌شود.
    /// <paramref name="allowLoopbackForTesting"/> فقط برای تست‌هاست: هم loopback و هم پورت دلخواه سرور تست را
    /// باز می‌کند؛ در برنامه همیشه false است.
    /// </summary>
    public static HttpClient CreateClient(int timeoutMs, bool allowLoopbackForTesting = false)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,                 // هرگز از فیلترشکن/پروکسی رد نشود
            AllowAutoRedirect = false,        // Redirect فقط با اعتبارسنجی دستی (SendWithPolicyAsync)
            ConnectTimeout = TimeSpan.FromMilliseconds(Math.Max(400, timeoutMs)),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            AutomaticDecompression = DecompressionMethods.None
        };
        // گواهی مودم‌های خصوصی self-signed است؛ چون مقصد به نشانی خصوصی محدود شده، پذیرش آن فقط همین‌جا مجاز است
        handler.SslOptions.RemoteCertificateValidationCallback = (sender, certificate, chain, errors) =>
            errors == SslPolicyErrors.None ||
            ModemHttpTransport.IsLocalSelfSignedCertificateAcceptable(
                (sender as SslStream)?.TargetHostName, certificate, chain, errors);
        handler.ConnectCallback = async (context, ct) =>
        {
            var ep = context.DnsEndPoint;
            // ۱) پورت — فقط فهرست مجاز (در حالت تست، پورت دلخواه سرور محلی پذیرفته می‌شود)
            if (!allowLoopbackForTesting && !ModemTargetPolicy.IsAllowedPort(ep.Port))
                throw new ModemTargetPolicyException($"پورت {ep.Port} در فهرست پورت‌های مجاز نیست");
            // ۲) نام میزبان — پیش از DNS (نام عمومی اینترنتی همین‌جا رد می‌شود)
            if (!ModemTargetPolicy.IsAllowedHostString(ep.Host, allowLoopbackForTesting))
                throw new ModemTargetPolicyException($"میزبان «{ep.Host}» مجاز نیست — فقط نشانی خصوصی/لینک‌لوکال یا نام محلی");
            // ۳) DNS و بررسی «همه‌ی» IPهای حل‌شده در لحظه‌ی اتصال
            IPAddress[] addresses;
            if (IPAddress.TryParse(ep.Host, out var literal))
                addresses = new[] { literal };
            else
                addresses = await Dns.GetHostAddressesAsync(ep.Host, ct);
            if (!ModemTargetPolicy.AreAllResolvedAddressesAllowed(addresses, allowLoopbackForTesting))
                throw new ModemTargetPolicyException($"نشانی‌های حل‌شده‌ی «{ep.Host}» مجاز نیستند (Loopback/عمومی — ضد DNS rebinding)");
            // ۴) اتصال به همان IP تأییدشده — پنجره‌ی rebinding بسته می‌شود
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(addresses, ep.Port, ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        };
        var http = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = TimeSpan.FromMilliseconds(Math.Max(800, timeoutMs))
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("NetSanj");
        return http;
    }

    /// <summary>
    /// ارسال درخواست با سیاست کامل — Redirectها (حداکثر <paramref name="maxRedirects"/>) دستی دنبال
    /// می‌شوند و مقصد «هر پرش» از نو با همان سیاست مقصد اعتبارسنجی می‌شود (گزارش ۳.۲).
    /// </summary>
    public static async Task<HttpResponseMessage> SendWithPolicyAsync(
        HttpClient http, HttpRequestMessage request, bool allowLoopbackForTesting = false,
        int maxRedirects = 3, CancellationToken ct = default)
    {
        var current = request;
        for (int hop = 0; ; hop++)
        {
            // لایه‌ی اول: خودِ مقصد همین پرش، پیش از ارسال
            ValidateUri(current.RequestUri, allowLoopbackForTesting);
            var resp = await http.SendAsync(current, HttpCompletionOption.ResponseContentRead, ct);
            int code = (int)resp.StatusCode;
            if (code is 301 or 302 or 303 or 307 or 308 && resp.Headers.Location != null)
            {
                if (hop >= maxRedirects)
                {
                    resp.Dispose();
                    throw new ModemTargetPolicyException("تعداد Redirectها بیش از حد مجاز است");
                }
                Uri next;
                try { next = new Uri(current.RequestUri!, resp.Headers.Location); }
                catch (Exception)
                {
                    resp.Dispose();
                    throw new ModemTargetPolicyException("مقصد Redirect نامعتبر است");
                }
                resp.Dispose();
                // مقصد Redirect باید از همان سیاست بگذرد — وگرنه کل درخواست رد می‌شود
                ValidateUri(next, allowLoopbackForTesting);
                current = new HttpRequestMessage(HttpMethod.Get, next);
                continue;
            }
            return resp;
        }
    }

    private static void ValidateUri(Uri? uri, bool allowLoopbackForTesting)
    {
        if (uri == null || !uri.IsAbsoluteUri)
            throw new ModemTargetPolicyException("آدرس درخواست نامعتبر است");
        if (uri.Scheme is not ("http" or "https"))
            throw new ModemTargetPolicyException($"پروتکل «{uri.Scheme}» مجاز نیست — فقط http/https");
        if (!allowLoopbackForTesting && !ModemTargetPolicy.IsAllowedPort(uri.Port))
            throw new ModemTargetPolicyException($"پورت {uri.Port} در فهرست پورت‌های مجاز نیست");
        if (!ModemTargetPolicy.IsAllowedHostString(uri.Host, allowLoopbackForTesting))
            throw new ModemTargetPolicyException($"میزبان «{uri.Host}» مجاز نیست — فقط نشانی خصوصی/لینک‌لوکال یا نام محلی");
    }
}
