using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;

namespace NetSanj;

/// <summary>اتصال از مسیر پروکسی — هم SOCKS5 هم HTTP CONNECT</summary>
public static class Proxy
{
    /// <summary>یک تونل به مقصد برمی‌گرداند (TLS روی آن برقرار می‌شود اگر مقصد ۴۴۳ باشد)</summary>
    private static async Task<Stream> OpenTunnelAsync(
        string type, string host, int port, string destHost, int destPort, int timeoutMs, CancellationToken ct)
    {
        var tcp = new TcpClient { NoDelay = true };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeoutMs);
        await tcp.ConnectAsync(host, port, cts.Token);
        Stream s = tcp.GetStream();

        if (string.Equals(type, "HTTP", StringComparison.OrdinalIgnoreCase))
        {
            string req = $"CONNECT {destHost}:{destPort} HTTP/1.1\r\nHost: {destHost}:{destPort}\r\nProxy-Connection: keep-alive\r\n\r\n";
            await s.WriteAsync(Encoding.ASCII.GetBytes(req), cts.Token);
            await s.FlushAsync(cts.Token);
            var buf = new byte[4096];
            int n = await s.ReadAsync(buf.AsMemory(), cts.Token);
            if (n <= 0) throw new IOException("پروکسی HTTP پاسخ نداد");
            string resp = Encoding.ASCII.GetString(buf, 0, n);
            if (!resp.StartsWith("HTTP/1.1 200", StringComparison.Ordinal) &&
                !resp.StartsWith("HTTP/1.0 200", StringComparison.Ordinal))
            {
                var line = resp.Split('\r')[0];
                throw new IOException("پروکسی رد کرد: " + line);
            }
        }
        else // SOCKS5
        {
            // greeting: نسخه ۵، ۱ روش: بدون احراز هویت
            await s.WriteAsync(new byte[] { 0x05, 0x01, 0x00 }, cts.Token);
            await s.FlushAsync(cts.Token);
            var g = new byte[2];
            await ReadExactAsync(s, g, cts.Token);
            if (g[0] != 0x05 || g[1] != 0x00) throw new IOException("SOCKS5: روش احراز هویت پشتیبانی نمی‌شود");

            var req = new List<byte> { 0x05, 0x01, 0x00 };
            if (IPAddress.TryParse(destHost, out var ip))
            {
                if (ip.AddressFamily == AddressFamily.InterNetwork)
                {
                    req.Add(0x01); req.AddRange(ip.GetAddressBytes());
                }
                else
                {
                    req.Add(0x04); req.AddRange(ip.GetAddressBytes());
                }
            }
            else
            {
                var hb = Encoding.ASCII.GetBytes(destHost);
                req.Add(0x03); req.Add((byte)hb.Length); req.AddRange(hb);
            }
            req.Add((byte)(destPort >> 8)); req.Add((byte)(destPort & 0xFF));
            await s.WriteAsync(req.ToArray(), cts.Token);
            await s.FlushAsync(cts.Token);

            var rep = new byte[4];
            await ReadExactAsync(s, rep, cts.Token);
            if (rep[1] != 0x00) throw new IOException("SOCKS5: خطای اتصال (کد " + rep[1] + ")");
            int addrLen = rep[3] switch { 0x01 => 4, 0x04 => 16, 0x03 => -1, _ => 0 };
            var skip = new byte[2];
            if (addrLen == -1) { var l = new byte[1]; await ReadExactAsync(s, l, cts.Token); addrLen = l[0]; }
            if (addrLen > 0) { await ReadExactAsync(s, new byte[addrLen], cts.Token); }
            await ReadExactAsync(s, skip, cts.Token); // پورت
        }

        return s;
    }

    private static async Task ReadExactAsync(Stream s, byte[] buf, CancellationToken ct)
    {
        int off = 0;
        while (off < buf.Length)
        {
            int n = await s.ReadAsync(buf.AsMemory(off, buf.Length - off), ct);
            if (n <= 0) throw new IOException("اتصال بسته شد");
            off += n;
        }
    }

    private static int HeaderEndIndex(byte[] buf, int len)
    {
        for (int i = 3; i < len; i++)
            if (buf[i] == (byte)'\n' && buf[i-1] == (byte)'\r' && buf[i-2] == (byte)'\n' && buf[i-3] == (byte)'\r')
                return i - 3;
        return -1;
    }

    /// <summary>پینگ HTTP عبر‌پروکسی به یک مقصد (TLS تا مقصد)</summary>
    public static async Task<(bool ok, double ms, string err)> HttpsPingAsync(
        string type, string host, int port, string destHost, string path, int timeoutMs, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs + 2000);
            var raw = await OpenTunnelAsync(type, host, port, destHost, 443, timeoutMs, cts.Token);
            var ssl = new SslStream(raw, true);
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = destHost }, cts.Token);

            string req = $"HEAD {path} HTTP/1.1\r\nHost: {destHost}\r\nUser-Agent: NetSanj/1.0\r\nConnection: close\r\n\r\n";
            await ssl.WriteAsync(Encoding.ASCII.GetBytes(req), cts.Token);
            await ssl.FlushAsync(cts.Token);

            var buf = new byte[16384];
            int total = 0;
            while (true)
            {
                int n = await ssl.ReadAsync(buf.AsMemory(total), cts.Token);
                if (n <= 0) return (false, -1, "اتصال بسته شد");
                total += n;
                if (HeaderEndIndex(buf, total) >= 0)
                {
                    sw.Stop();
                    bool ok = buf[0] == 'H' && buf[1] == 'T';
                    return (ok, sw.Elapsed.TotalMilliseconds, ok ? "" : "پاسخ نامعتبر");
                }
                if (total == buf.Length) return (false, -1, "پاسخ نامعتبر");
            }
        }
        catch (OperationCanceledException) { return (false, -1, "تایم‌اوت پروکسی"); }
        catch (SocketException) { return (false, -1, "پروکسی در دسترس نیست"); }
        catch (Exception ex) { return (false, -1, ex.Message); }
    }

    /// <summary>IP خروجی از مسیر پروکسی (از طریق http://ip-api.com — بدون TLS، ~۴۰۰ بایت)</summary>
    public static async Task<GeoInfo?> ExitIpAsync(string type, string host, int port, int timeoutMs, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs + 3000);
            var raw = await OpenTunnelAsync(type, host, port, "ip-api.com", 80, timeoutMs, cts.Token);

            string req = "GET /json/?fields=status,country,countryCode,city,isp,org,as,proxy,hosting,query HTTP/1.1\r\nHost: ip-api.com\r\nUser-Agent: NetSanj/1.0\r\nConnection: close\r\n\r\n";
            await raw.WriteAsync(Encoding.ASCII.GetBytes(req), cts.Token);
            await raw.FlushAsync(cts.Token);

            var ms = new MemoryStream();
            var buf = new byte[8192];
            while (ms.Length < 160 * 1024)
            {
                int n = await raw.ReadAsync(buf, cts.Token);
                if (n <= 0) break;
                ms.Write(buf, 0, n);
                if (ms.Length > 8 && ms.GetBuffer()[ms.Length - 1] == '}') break;
            }
            string text = Encoding.UTF8.GetString(ms.ToArray());
            int hb = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (hb < 0) return null;
            return GeoInfo.ParseIpApi(text[(hb + 4)..]);
        }
        catch { return null; }
    }
}
