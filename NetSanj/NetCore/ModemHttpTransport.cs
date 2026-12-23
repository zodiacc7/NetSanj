using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;

namespace NetSanj;

// ───────────────────────────── لایه‌ی یکپارچه‌ی HTTP مودم‌های واقعی (گزارش جدید — ایراد ۲ + گزارش ۴ — بخش ۴) ─────────────────────────────
// همه‌ی ارتباطات «واقعی» با مودم از همین‌جا ساخته می‌شوند و «سیاست مقصد در خودِ همین لایه» اعمال می‌شود —
// نه با اتکا به اعتبارسنجی فراخواننده (بند ۴.۴ گزارش چهارم):
//   • بدون پروکسی — صفحه‌ی مودم هرگز از فیلترشکن رد نمی‌شود.
//   • بدون Redirect خودکار — Redirect فقط دستی و «هم‌مبدأ» دنبال می‌شود تا کوکی نشست و X-Stok
//     هرگز به مبدأ دیگر نروند (حفاظت از Cookie و X-Stok).
//   • مقصد «پیش از هر درخواست» و «در لحظه‌ی هر اتصال» اعتبارسنجی می‌شود: فقط نشانی خصوصی/لینک‌لوکال
//     (یا نام محلی تک‌بخشی/*.local/hi.link)؛ همه‌ی IPهای حل‌شده‌ی DNS باید مجاز باشند و اتصال
//     دقیقاً به همان IP تأییدشده انجام می‌شود (بستن پنجره‌ی DNS rebinding — بند ۴.۳).
//   • TLS: گواهی خودامضا «فقط» برای مقصدی پذیرفته می‌شود که نشانی IP خصوصی/لینک‌لوکالِ تأییدشده باشد؛
//     برای نام میزبان یا مقصد عمومی، فقط گواهی کاملاً معتبر پذیرفته است (بند ۴.۵).
//   • کوکی نشست در CookieContainer همان نشست می‌ماند و با پایان نشست دور ریخته می‌شود.
//   • هدر Basic Authorization فقط برای مقصد تأییدشده ساخته/ارسال می‌شود (بند ۴.۶).

public static class ModemHttpTransport
{
    /// <summary>سقف دنبال‌کردن Redirectهای هم‌مبدأ</summary>
    public const int MaxRedirects = 3;

    /// <summary>پیشوند خطاهای سیاست مقصد — فراخوان‌ها از روی آن «ارسال‌نشده» (NotSent) را تشخیص می‌دهند</summary>
    public const string PolicyBlockedPrefix = "PolicyBlocked: ";

    /// <summary>مسیر قدیمی مودم: مقصد خصوصی/لینک‌لوکال + loopback (برای مودم محلی و سرورهای تست).
    /// پورت دلخواهِ معتبر پذیرفته می‌شود — مودم‌های واقعی روی پورت‌های غیرپیش‌فرض هم سرویس می‌دهند و
    /// فهرست پورت‌های مجازِ NMP-1 فقط در موتور پروفایل‌ها (GuardedModemHttp) اعمال می‌شود.</summary>
    public const bool LegacyAllowLoopback = true;

    /// <summary>حل‌کننده‌ی DNS — برای تست‌ها قابل تزریق است (آزمون DNS rebinding)؛ در برنامه همان DNS سیستم</summary>
    internal static Func<string, CancellationToken, Task<IPAddress[]>> DnsResolver =
        (host, ct) => Dns.GetHostAddressesAsync(host, ct);

    /// <summary>سازنده‌ی Handler یکپارچه برای همه‌ی ارتباطات واقعی مودم — با نگهبان مقصد در خود لایه</summary>
    public static SocketsHttpHandler NewHandler(CookieContainer? jar, int timeoutMs)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,                 // هرگز از پروکسی/فیلترشکن رد نشود
            AllowAutoRedirect = false,        // Redirect فقط دستی و هم‌مبدأ (به SendAsync در درایورها)
            ConnectTimeout = TimeSpan.FromMilliseconds(Math.Max(400, timeoutMs)),
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        };
        if (jar != null) handler.CookieContainer = jar;   // کوکی نشست فقط در ظرف همین نشست

        // ── بند ۴.۵ گزارش چهارم: پذیرش گواهی خودامضا فقط برای مقصد محلی تأییدشده ──
        // خطای گواهی فقط وقتی پذیرفته می‌شود که مقصد، «نشانی IP خصوصی/لینک‌لوکال» باشد؛
        // برای نام میزبان (حتی محلی) یا هر مقصد دیگر، گواهی باید کاملاً معتبر باشد.
        handler.SslOptions.RemoteCertificateValidationCallback = (sender, certificate, chain, errors) =>
            errors == SslPolicyErrors.None ||
            IsLocalSelfSignedCertificateAcceptable(
                (sender as SslStream)?.TargetHostName, certificate, chain, errors);

        // ── بند ۴.۳ و ۴.۴: سیاست مقصد «در خود لایه»، در لحظه‌ی هر اتصال ──
        // نام میزبان پیش از DNS رد می‌شود؛ همه‌ی IPهای حل‌شده باید مجاز باشند؛ و اتصال
        // دقیقاً به همان IP تأییدشده انجام می‌شود تا تعویض IP بین بررسی و اتصال (rebinding) بی‌اثر شود.
        handler.ConnectCallback = async (context, ct) =>
        {
            var ep = context.DnsEndPoint;
            if (ep.Port < 1 || ep.Port > 65535)
                throw new ModemTargetPolicyException("پورت مقصد نامعتبر است");
            if (!ModemTargetPolicy.IsAllowedHostString(ep.Host, LegacyAllowLoopback))
                throw new ModemTargetPolicyException(
                    "میزبان «" + ep.Host + "» مجاز نیست — فقط نشانی خصوصی/لینک‌لوکال یا نام محلی");
            IPAddress[] addresses;
            if (IPAddress.TryParse(ep.Host.Trim('[', ']'), out var literal))
                addresses = new[] { literal };
            else
                addresses = await DnsResolver(ep.Host, ct);
            if (!ModemTargetPolicy.AreAllResolvedAddressesAllowed(addresses, LegacyAllowLoopback))
                throw new ModemTargetPolicyException(
                    "نشانی‌های حل‌شده‌ی «" + ep.Host + "» مجاز نیستند — فقط خصوصی/لینک‌لوکال (ضد DNS rebinding)");
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(addresses, ep.Port, ct);   // اتصال به همان IP تأییدشده
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        };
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

    /// <summary>
    /// اعتبارسنجی کامل مقصد «پیش از ساخت هر درخواست» (بند ۴.۱ و ۴.۲ گزارش چهارم):
    /// فقط http/https، میزبان خصوصی/لینک‌لوکال (یا نام محلی مجاز) و بررسی همه‌ی IPهای حل‌شده‌ی DNS
    /// (ضد DNS rebinding). خروجی دوم دلیل فارسیِ رد است — برای پیام کاربر و لاگ امن (بدون رمز/توکن).
    /// </summary>
    public static async Task<(bool ok, string reason)> ValidateTargetAsync(
        Uri? uri, bool allowLoopback, CancellationToken ct = default)
    {
        if (uri == null || !uri.IsAbsoluteUri)
            return (false, "آدرس درخواست نامعتبر است");
        if (uri.Scheme is not ("http" or "https"))
            return (false, "پروتکل «" + uri.Scheme + "» مجاز نیست — فقط http/https");
        if (uri.Port < 1 || uri.Port > 65535)
            return (false, "پورت مقصد نامعتبر است");
        if (!ModemTargetPolicy.IsAllowedHostString(uri.Host, allowLoopback))
            return (false, "میزبان «" + uri.Host + "» مجاز نیست — فقط نشانی خصوصی/لینک‌لوکال یا نام محلی");
        IPAddress[] addresses;
        if (IPAddress.TryParse(uri.Host.Trim('[', ']'), out var literal))
            addresses = new[] { literal };
        else
        {
            try { addresses = await DnsResolver(uri.Host, ct); }
            catch { return (false, "حل نام میزبان «" + uri.Host + "» ناموفق بود"); }
        }
        if (!ModemTargetPolicy.AreAllResolvedAddressesAllowed(addresses, allowLoopback))
            return (false, "نشانی‌های حل‌شده‌ی «" + uri.Host + "» مجاز نیستند — فقط خصوصی/لینک‌لوکال (ضد DNS rebinding)");
        return (true, "");
    }

    /// <summary>
    /// بند ۴.۵: گواهی خودامضا فقط وقتی پذیرفته می‌شود که مقصدِ اتصال، «نشانی IP» خصوصی/لینک‌لوکال
    /// تأییدشده باشد. نام میزبان (حثل modem.local) یا نشانی عمومی → فقط گواهی معتبر.
    /// </summary>
    internal static bool IsSelfSignedAcceptableFor(string? targetHost)
    {
        if (string.IsNullOrWhiteSpace(targetHost)) return false;
        string bare = targetHost.Trim('[', ']');
        return IPAddress.TryParse(bare, out var ip) && ModemTargetPolicy.IsPrivateIp(ip, LegacyAllowLoopback);
    }

    /// <summary>
    /// Accept only a genuinely self-signed, currently-valid certificate for a private IP literal.
    /// The only tolerated validation findings are UntrustedRoot and (for modem IP endpoints)
    /// name mismatch. Expiry, revocation, partial chains, invalid signatures and all other
    /// chain/policy errors remain fatal.
    /// </summary>
    internal static bool IsLocalSelfSignedCertificateAcceptable(
        string? targetHost, System.Security.Cryptography.X509Certificates.X509Certificate? certificate,
        X509Chain? chain, SslPolicyErrors errors)
    {
        if (!IsSelfSignedAcceptableFor(targetHost) || certificate == null || chain == null)
            return false;

        const SslPolicyErrors allowedErrors =
            SslPolicyErrors.RemoteCertificateChainErrors |
            SslPolicyErrors.RemoteCertificateNameMismatch;
        if ((errors & ~allowedErrors) != 0 ||
            (errors & SslPolicyErrors.RemoteCertificateChainErrors) == 0)
            return false;

        using var cert = certificate as X509Certificate2 ?? new X509Certificate2(certificate);
        var now = DateTime.UtcNow;
        if (now < cert.NotBefore.ToUniversalTime() || now > cert.NotAfter.ToUniversalTime())
            return false;
        if (!cert.SubjectName.RawData.SequenceEqual(cert.IssuerName.RawData))
            return false;
        if (chain.ChainElements.Count != 1 ||
            !chain.ChainElements[0].Certificate.RawData.SequenceEqual(cert.RawData))
            return false;
        if (chain.ChainStatus.Length == 0 ||
            chain.ChainStatus.Any(status => status.Status != X509ChainStatusFlags.UntrustedRoot))
            return false;

        return true;
    }

    /// <summary>هم‌مبدأ؟ (scheme + host + port) — معیار دنبال‌کردن امن Redirect؛ غیرهم‌مبدأ هرگز دنبال نمی‌شود</summary>
    public static bool IsSameOrigin(Uri? a, Uri? b) =>
        a != null && b != null &&
        string.Equals(a.Scheme, b.Scheme, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(a.Host, b.Host, StringComparison.OrdinalIgnoreCase) &&
        a.Port == b.Port;
}
