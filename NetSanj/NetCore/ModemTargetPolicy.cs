using System.Net;
using System.Net.Sockets;

namespace NetSanj;

// ───────────────────────────── استاندارد NMP-1: سیاست مقصد شبکه (بند ۳.۲ گزارش بازبینی) ─────────────────────────────
// مقصد درخواست‌های مودم فقط می‌تواند خصوصی/لینک‌لوکال باشد؛ پروفایل نمی‌تواند این سیاست را ضعیف یا غیرفعال کند —
// این کلاس در «موتور» اجرا می‌شود نه در پروفایل. IPv4 و IPv6 هر دو پوشش داده می‌شوند.

public static class ModemTargetPolicy
{
    /// <summary>پورت‌های مجاز مدیریت مودم</summary>
    public static readonly int[] AllowedPorts = { 22, 23, 80, 161, 443, 8080, 8443 };

    public static bool IsAllowedPort(int port) => AllowedPorts.Contains(port);

    /// <summary>نشانی خصوصی/لینک‌لوکال؟ IPv4: 10/8، 172.16/12، 192.168/16، 127/8، 169.254/16 —
    /// IPv6: ::1، fe80::/10، fc00::/7 (شامل fd00) — نشانی IPv4-نگاشته‌شده در IPv6 باز می‌شود</summary>
    public static bool IsPrivateIp(IPAddress? ip)
    {
        if (ip == null) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (AddressFamily.InterNetwork == ip.AddressFamily)
        {
            byte[] b = ip.GetAddressBytes();
            if (b[0] == 10) return true;                       // 10.0.0.0/8
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true; // 172.16.0.0/12
            if (b[0] == 192 && b[1] == 168) return true;        // 192.168.0.0/16
            if (b[0] == 127) return true;                       // loopback
            if (b[0] == 169 && b[1] == 254) return true;        // link-local
            return false;
        }
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (IPAddress.IsLoopback(ip)) return true;          // ::1
            byte[] b = ip.GetAddressBytes();
            if (b[0] == 0xFE && (b[1] & 0xC0) == 0x80) return true; // fe80::/10 link-local
            if ((b[0] & 0xFE) == 0xFC) return true;                // fc00::/7 unique local
            return false;
        }
        return false;
    }

    private static readonly System.Text.RegularExpressions.Regex HostnameRx =
        new("^[a-zA-Z0-9]([a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?$", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>نام میزبان مجاز برای پروفایل/کاربر: نشانی خصوصی به‌صورت متنی، یا نام محلی تک‌بخشی
    /// (مثل modem)، یا ‎*.local‎، یا hi.link — نام عمومی اینترنتی و هر چیز مشکوک رد می‌شود</summary>
    public static bool IsAllowedHostString(string? host)
    {
        if (string.IsNullOrWhiteSpace(host) || host.Length > 253) return false;
        if (host.IndexOfAny(new[] { '\r', '\n', '\0', ' ', '/', '\\', '@', '?' , '#' }) >= 0) return false;
        if (IPAddress.TryParse(host, out var ip)) return IsPrivateIp(ip);
        if (host.Equals("hi.link", StringComparison.OrdinalIgnoreCase)) return true;
        if (host.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
        {
            string label = host[..^6];
            return label.Length > 0 && label.Contains('.') == false && HostnameRx.IsMatch(label);
        }
        // نام تک‌بخشی بدون نقطه — فقط hostname محلی
        if (!host.Contains('.')) return HostnameRx.IsMatch(host);
        return false; // هر نام چندبخشی دیگر (FQDN عمومی) رد می‌شود
    }

    /// <summary>همه‌ی نشانی‌های حل‌شده‌ی DNS باید خصوصی باشند — بررسی پس از DNS (ضد rebinding، بند ۳.۲).
    /// فهرست خالی = رد (هیچ مقصد قابل اتصالی تأیید نشده)</summary>
    public static bool AreAllResolvedAddressesAllowed(IEnumerable<IPAddress>? addresses)
    {
        if (addresses == null) return false;
        bool any = false;
        foreach (var a in addresses)
        {
            any = true;
            if (!IsPrivateIp(a)) return false;
        }
        return any;
    }
}
