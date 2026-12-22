using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;

namespace NetSanj;

/// <summary>اتصال از مسیر پروکسی — هم SOCKS5 هم HTTP CONNECT، با پشتیبانی از احراز هویت کاربر/رمز</summary>
public static class Proxy
{
    /// <summary>
    /// یک تونل به مقصد برمی‌گرداند.
    /// type: "SOCKS5" (بدون احراز هویت، RFC 1928) یا "HTTP" (CONNECT با Basic).
    /// user/pass خالی = بدون احراز هویت.
    /// </summary>
    private static async Task<Stream> OpenTunnelAsync(
        string type, string host, int port, string destHost, int destPort, int timeoutMs,
        string user, string pass, CancellationToken ct)
    {
        var tcp = new TcpClient { NoDelay = true };
        try
        {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeoutMs);
        await tcp.ConnectAsync(host, port, cts.Token);
        Stream s = tcp.GetStream();
        bool hasUser = !string.IsNullOrEmpty(user);

        if (string.Equals(type, "HTTP", StringComparison.OrdinalIgnoreCase))
        {
            string auth = hasUser
                ? "Proxy-Authorization: Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + pass)) + "\r\n"
                : "";
            string req = $"CONNECT {destHost}:{destPort} HTTP/1.1\r\nHost: {destHost}:{destPort}\r\n" +
                          auth + "Proxy-Connection: keep-alive\r\n\r\n";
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
                if (line.Contains(" 407", StringComparison.Ordinal))
                    throw new IOException("پروکسی HTTP: احراز هویت لازم است (407)");
                throw new IOException("پروکسی رد کرد: " + line);
            }
        }
        else // SOCKS5
        {
            // greeting: نسخه ۵، روش‌ها: بدون احراز هویت / نام کاربری-رمز (RFC 1929)
            byte[] methods = hasUser ? new byte[] { 0x05, 0x02, 0x00, 0x02 } : new byte[] { 0x05, 0x01, 0x00 };
            await s.WriteAsync(methods, cts.Token);
            await s.FlushAsync(cts.Token);
            var g = new byte[2];
            await ReadExactAsync(s, g, cts.Token);
            if (g[0] != 0x05) throw new IOException("SOCKS5: پاسخ نامعتبر");
            if (g[1] == 0xFF) throw new IOException("SOCKS5: پروکسی هیچ روشی را قبول نکرد (کد 0xFF)");

            if (g[1] == 0x02)
            {
                if (!hasUser) throw new IOException("SOCKS5: پروکسی احراز هویت می‌خواهد ولی کاربر/رمز خالی است");

                // RFC 1929: VER | ULEN | UNAME | PLEN | PASSWD  (ترتیب مهم است!)
                var ub = Encoding.UTF8.GetBytes(user);
                var pb = Encoding.UTF8.GetBytes(pass);
                int ulen = Math.Min(ub.Length, 255), plen = Math.Min(pb.Length, 255);
                var auth = new byte[3 + ulen + plen];
                auth[0] = 0x01;
                auth[1] = (byte)ulen;
                Array.Copy(ub, 0, auth, 2, ulen);
                auth[2 + ulen] = (byte)plen;
                Array.Copy(pb, 0, auth, 3 + ulen, plen);
                await s.WriteAsync(auth, cts.Token);
                await s.FlushAsync(cts.Token);

                var ar = new byte[2];
                await ReadExactAsync(s, ar, cts.Token);
                if (ar[1] != 0x00) throw new IOException("SOCKS5: نام کاربری یا رمز اشتباه است (کد " + ar[1] + ")");
            }
            else if (g[1] != 0x00) throw new IOException("SOCKS5: روش احراز هویت پشتیبانی نمی‌شود (" + g[1] + ")");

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
        catch
        {
            tcp.Dispose();
            throw;
        }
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
        string type, string host, int port, string destHost, string path, int timeoutMs,
        string user, string pass, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs + 2000);
            using var raw = await OpenTunnelAsync(type, host, port, destHost, 443, timeoutMs, user, pass, cts.Token);
            using var ssl = new SslStream(raw, true);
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
    public static async Task<GeoInfo?> ExitIpAsync(string type, string host, int port, int timeoutMs,
        string user, string pass, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs + 3000);
            using var raw = await OpenTunnelAsync(type, host, port, "ip-api.com", 80, timeoutMs, user, pass, cts.Token);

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
