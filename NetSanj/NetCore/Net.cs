using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Text.RegularExpressions;

namespace NetSanj;

/// <summary>
/// لایه شبکه — کم‌مصرف:
///  • از هر مقصد فقط یک اتصال باز نگه می‌دارد و دوباره استفاده می‌کند (بدون TLS handshake تکراری)
///  • درخواست‌های HEAD/generate_204 فقط چند صد بایت
///  • تست‌های موازی تا زمان کل کوتاه بماند
/// </summary>
public static class Net
{
    public static int TimeoutMs { get; set; } = 4500;

    // ───────────── مدل اتصال دائمی ─────────────

    private sealed class Conn : IDisposable
    {
        public TcpClient Tcp = null!;
        public Stream Stream = null!;
        public string Bad = "";          // اگر اتصال کهنه باشد، این پر می‌شود
        public double Rtt = -1;          // آخرین زمان پاسخ کامل
        public void Dispose() { try { Stream?.Dispose(); } catch { } try { Tcp?.Dispose(); } catch { } }
    }

    private static readonly Dictionary<string, Conn> Pool = new();
    private static readonly object Gate = new();

    public static void ResetPool()
    {
        lock (Gate)
        {
            foreach (var c in Pool.Values) c.Dispose();
            Pool.Clear();
        }
    }

    private static int _badCount;
    public static int ReconectCount => Volatile.Read(ref _badCount);

    private static async Task<Conn?> GetConnAsync(string host, int port, bool tls, CancellationToken ct)
    {
        string key = (tls ? "https://" : "http://") + host + ":" + port;
        Conn? c = null;
        lock (Gate) Pool.TryGetValue(key, out c);

        if (c != null && c.Bad == "")
        {
            bool alive;
            try { alive = !(c.Tcp.Client.Poll(0, SelectMode.SelectRead) && c.Tcp.Client.Available == 0); }
            catch { alive = false; }
            if (alive) return c;
            lock (Gate) Pool.Remove(key);
            c.Dispose();
        }
        else if (c != null && c.Bad != "")
        {
            lock (Gate) Pool.Remove(key);
            c.Dispose();
            Interlocked.Increment(ref _badCount);
        }

        var tcp = new TcpClient { NoDelay = true };
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeoutMs);
            await tcp.ConnectAsync(host, port, cts.Token);
            // تشخیص اتصال حجم‌دار برای پورت 443 (اگر سیستم پشتیبانی کند)
            try { tcp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true); } catch { }

            Stream stream = tcp.GetStream();
            if (tls)
            {
                var ssl = new SslStream(stream, false);
                using var cts2 = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts2.CancelAfter(TimeoutMs);
                await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host }, cts2.Token);
                stream = ssl;
            }

            var conn = new Conn { Tcp = tcp, Stream = stream };
            lock (Gate) Pool[key] = conn;
            return conn;
        }
        catch
        {
            tcp.Dispose();
            return null;
        }
    }

    /// <summary>درخواست HTTP روی اتصال دائمی؛ خروجی: موفق/خطا + زمان کل</summary>
    public static async Task<(bool ok, double ms, string err)> HttpPingAsync(
        string host, int port, bool tls, string path, CancellationToken ct)
    {
        try
        {
            var conn = await GetConnAsync(host, port, tls, ct);
            if (conn == null) return (false, -1, "اتصال برقرار نشد");

            var sw = Stopwatch.StartNew();
            string req = $"HEAD {path} HTTP/1.1\r\nHost: {host}\r\nUser-Agent: NetSanj/1.0\r\nAccept: */*\r\nConnection: keep-alive\r\n\r\n";

            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeoutMs);
                var data = Encoding.ASCII.GetBytes(req);
                await conn.Stream.WriteAsync(data, cts.Token);
                await conn.Stream.FlushAsync(cts.Token);

                var status = await ReadStatusAsync(conn, cts.Token);
                sw.Stop();
                if (status.Ok) { conn.Rtt = sw.Elapsed.TotalMilliseconds; return (true, sw.Elapsed.TotalMilliseconds, ""); }

                conn.Bad = status.Err;
                ResetPool();
                return (false, -1, status.Err);
            }
            catch
            {
                conn.Bad = "قطع";
                ResetPool();
                return (false, -1, "قطعی/تایم‌اوت");
            }
        }
        catch (Exception ex)
        {
            return (false, -1, ex.GetType().Name);
        }
    }

    /// <summary>جایگاه \r\n\r\n در بافر (یا -۱)</summary>
    private static int HeaderEndIndex(byte[] buf, int len)
    {
        for (int i = 3; i < len; i++)
            if (buf[i] == (byte)'\n' && buf[i-1] == (byte)'\r' && buf[i-2] == (byte)'\n' && buf[i-3] == (byte)'\r')
                return i - 3;
        return -1;
    }

    private static async Task<(bool Ok, string Err)> ReadStatusAsync(Conn conn, CancellationToken ct)
    {
        // خواندن هدر پاسخ (حداکثر ۱۶ کیلوبایت) تا انتهای \r\n\r\n
        var buf = new byte[16384];
        int total = 0;
        while (true)
        {
            int n = await conn.Stream.ReadAsync(buf.AsMemory(total), ct);
            if (n <= 0) return (false, "اتصال بسته شد");
            total += n;
            int idx = HeaderEndIndex(buf, total);
            if (idx >= 0)
            {
                string head = Encoding.ASCII.GetString(buf, 0, idx);
                int sp = head.IndexOf(' ');
                if (sp < 0) return (false, "پاسخ نامعتبر");
                if (!int.TryParse(head.AsSpan(sp + 1, 3), out int code)) return (false, "پاسخ نامعتبر");
                return (code is >= 200 and < 400, code is >= 200 and < 400 ? "" : "HTTP " + code);
            }
            if (total == buf.Length) return (false, "پاسخ بیش از حد بزرگ");
        }
    }

    // ───────────── مدل بدون اتصال (برای مقاصد گوناگون) ─────────────

    /// <summary>زمان TCP+TLS+پاسخ برای یک درخواست کامل؛ اتصال بسته می‌شود.</summary>
    public static async Task<(bool ok, double ms, string err)> OneShotAsync(
        string host, int port, bool tls, string path, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var tcp = new TcpClient { NoDelay = true };
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeoutMs);
            await tcp.ConnectAsync(host, port, cts.Token);
            Stream s = tcp.GetStream();
            if (tls)
            {
                var ssl = new SslStream(s, false);
                await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host }, cts.Token);
                s = ssl;
            }
            string req = $"HEAD {path} HTTP/1.1\r\nHost: {host}\r\nUser-Agent: NetSanj/1.0\r\nConnection: close\r\n\r\n";
            var data = Encoding.ASCII.GetBytes(req);
            await s.WriteAsync(data, cts.Token);
            await s.FlushAsync(cts.Token);
            var buf = new byte[16384];
            int total = 0;
            while (true)
            {
                int n = await s.ReadAsync(buf.AsMemory(total), cts.Token);
                if (n <= 0) return (false, -1, "اتصال بسته شد");
                total += n;
                int idx = HeaderEndIndex(buf, total);
                if (idx >= 0)
                {
                    string head = Encoding.ASCII.GetString(buf, 0, idx);
                    sw.Stop();
                    return (head.StartsWith("HTTP/"), sw.Elapsed.TotalMilliseconds, "");
                }
                if (total == buf.Length) return (false, -1, "پاسخ نامعتبر");
            }
        }
        catch (OperationCanceledException) { return (false, -1, "تایم‌اوت"); }
        catch (AuthenticationException) { return (false, -1, "خطای TLS"); }
        catch (SocketException se) { return (false, -1, "خطای شبکه (" + se.SocketErrorCode + ")"); }
        catch (Exception ex) { return (false, -1, ex.GetType().Name); }
    }

    // ───────────── IP و کشور (بدون TLS → سبک‌ترین حالت) ─────────────

    /// <summary>اطلاعات IP از ip-api.com (HTTP بدون TLS، پاسخ ~۴۰۰ بایت). حالت fallback: ipinfo.io</summary>
    public static async Task<GeoInfo?> GetGeoAsync(CancellationToken ct)
    {
        var viaHttp = await GetGeoHttpAsync("ip-api.com", "/json/?fields=status,country,countryCode,city,isp,org,as,proxy,hosting,query", ct);
        if (viaHttp != null) return viaHttp;

        var viaHttps = await GetGeoHttpsAsync("ipinfo.io", "/json", ct);
        return viaHttps;
    }

    private static async Task<GeoInfo?> GetGeoHttpAsync(string host, string path, CancellationToken ct)
    {
        try
        {
            using var tcp = new TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(Math.Max(TimeoutMs, 6000));
            await tcp.ConnectAsync(host, 80, cts.Token);
            var s = tcp.GetStream();
            string req = $"GET {path} HTTP/1.1\r\nHost: {host}\r\nUser-Agent: NetSanj/1.0\r\nAccept: application/json\r\nConnection: close\r\n\r\n";
            var data = Encoding.ASCII.GetBytes(req);
            await s.WriteAsync(data, cts.Token);
            await s.FlushAsync(cts.Token);

            var ms = new MemoryStream();
            var buf = new byte[8192];
            while (ms.Length < 256 * 1024)
            {
                int n = await s.ReadAsync(buf, cts.Token);
                if (n <= 0) break;
                ms.Write(buf, 0, n);
                if (ContainsBodyEnd(ms)) break;
            }
            string text = Encoding.UTF8.GetString(ms.ToArray());
            int bodyStart = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (bodyStart < 0) return null;
            string body = text[(bodyStart + 4)..];

            var g = GeoInfo.ParseIpApi(body);
            return g;
        }
        catch { return null; }
    }

    private static async Task<GeoInfo?> GetGeoHttpsAsync(string host, string path, CancellationToken ct)
    {
        try
        {
            using var tcp = new TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(Math.Max(TimeoutMs, 8000));
            await tcp.ConnectAsync(host, 443, cts.Token);
            var ssl = new SslStream(tcp.GetStream(), false);
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host }, cts.Token);
            string req = $"GET {path} HTTP/1.1\r\nHost: {host}\r\nUser-Agent: NetSanj/1.0\r\nAccept: application/json\r\nConnection: close\r\n\r\n";
            var data = Encoding.ASCII.GetBytes(req);
            await ssl.WriteAsync(data, cts.Token);
            await ssl.FlushAsync(cts.Token);

            var ms = new MemoryStream();
            var buf = new byte[8192];
            while (ms.Length < 256 * 1024)
            {
                int n = await ssl.ReadAsync(buf, cts.Token);
                if (n <= 0) break;
                ms.Write(buf, 0, n);
                if (ContainsBodyEnd(ms)) break;
            }
            string text = Encoding.UTF8.GetString(ms.ToArray());
            int bodyStart = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (bodyStart < 0) return null;
            return GeoInfo.ParseIpInfo(text[(bodyStart + 4)..]);
        }
        catch { return null; }
    }

    private static bool ContainsBodyEnd(MemoryStream ms)
    {
        if (ms.Length < 8) return false;
        var arr = ms.GetBuffer();
        int len = (int)ms.Length;
        // اگر هدر تمام شده باشد و بدنه JSON پایانیِ } داشته باشد یا Content-Length پر شده باشد
        if (!(arr[0] == 'H' && arr[1] == 'T')) return false;
        string head = Encoding.ASCII.GetString(arr, 0, Math.Min(len, 2048));
        int hb = head.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        if (hb < 0) return false;
        int match = Regex.Match(head[..hb], @"Content-Length:\s*(\d+)", RegexOptions.IgnoreCase).Success
            ? int.Parse(Regex.Match(head[..hb], @"Content-Length:\s*(\d+)", RegexOptions.IgnoreCase).Groups[1].Value) : -1;
        int bodyLen = len - (hb + 4);
        if (match >= 0) return bodyLen >= match;
        return bodyLen > 2 && arr[len - 1] == '}';
    }

    // ───────────── تست سرعت (فقط با کلیک کاربر) ─────────────

    public static async Task<double> SpeedDownAsync(int mb, CancellationToken ct, IProgress<double>? progress = null)
    {
        long bytes = Math.Max(1, mb) * 1024L * 1024L;
        using var tcp = new TcpClient();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(45000);
        await tcp.ConnectAsync("speed.cloudflare.com", 443, cts.Token);
        var ssl = new SslStream(tcp.GetStream(), false);
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "speed.cloudflare.com" }, cts.Token);

        string req = $"GET /__down?bytes={bytes} HTTP/1.1\r\nHost: speed.cloudflare.com\r\nUser-Agent: NetSanj/1.0\r\nAccept: */*\r\nConnection: close\r\n\r\n";
        var sw = Stopwatch.StartNew();
        await ssl.WriteAsync(Encoding.ASCII.GetBytes(req), cts.Token);
        await ssl.FlushAsync(cts.Token);

        var buf = new byte[65536];
        long received = 0;
        int headSkip = 0;
        bool headDone = false;
        var headAcc = new MemoryStream();
        double firstByteMs = -1;

        while (received < bytes)
        {
            int n = await ssl.ReadAsync(buf.AsMemory(0, buf.Length), cts.Token);
            if (n <= 0) break;
            if (!headDone)
            {
                headAcc.Write(buf, 0, n);
                string h = Encoding.ASCII.GetString(headAcc.ToArray());
                int hb = h.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (hb < 0 && headAcc.Length < 4096) continue;
                if (hb < 0) break;
                headDone = true;
                firstByteMs = sw.Elapsed.TotalMilliseconds;
                int headerBytes = hb + 4;
                int bodyInFirst = (int)headAcc.Length - headerBytes;
                received += Math.Max(0, Math.Min(bodyInFirst, n));
                headSkip = headerBytes;
            }
            else received += n;

            if (firstByteMs < 0) firstByteMs = sw.Elapsed.TotalMilliseconds;
            if (progress != null && sw.ElapsedMilliseconds > 150)
                progress.Report(received / Math.Max(0.001, sw.Elapsed.TotalSeconds));
        }
        sw.Stop();
        if (received <= 0) return 0;
        if (firstByteMs > 120) sw = Stopwatch.StartNew(); // حذف زمان انتظار اول
        double secs = Math.Max(0.05, sw.Elapsed.TotalSeconds);
        return received / secs; // بایت بر ثانیه
    }

    public static async Task<double> SpeedUpAsync(int mb, CancellationToken ct, IProgress<double>? progress = null)
    {
        long bytes = Math.Max(1, mb) * 1024L * 1024L;
        using var tcp = new TcpClient();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(45000);
        await tcp.ConnectAsync("speed.cloudflare.com", 443, cts.Token);
        var ssl = new SslStream(tcp.GetStream(), false);
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "speed.cloudflare.com" }, cts.Token);

        string head = "POST /__up HTTP/1.1\r\nHost: speed.cloudflare.com\r\nUser-Agent: NetSanj/1.0\r\nContent-Type: application/octet-stream\r\n" +
                      $"Content-Length: {bytes}\r\nConnection: close\r\n\r\n";
        await ssl.WriteAsync(Encoding.ASCII.GetBytes(head), cts.Token);
        await ssl.FlushAsync(cts.Token);

        var chunk = new byte[65536];
        var rnd = new Random(42);
        rnd.NextBytes(chunk);
        long sent = 0;
        var sw = Stopwatch.StartNew();
        while (sent < bytes)
        {
            int len = (int)Math.Min(chunk.Length, bytes - sent);
            await ssl.WriteAsync(chunk.AsMemory(0, len), cts.Token);
            sent += len;
            if (progress != null && sw.ElapsedMilliseconds > 150)
                progress.Report(sent / Math.Max(0.001, sw.Elapsed.TotalSeconds));
        }
        await ssl.FlushAsync(cts.Token);
        // خواندن پاسخ
        try
        {
            var buf = new byte[4096];
            using var cts2 = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts2.CancelAfter(4000);
            await ssl.ReadAsync(buf, cts2.Token);
        }
        catch { }
        sw.Stop();
        return sent / Math.Max(0.05, sw.Elapsed.TotalSeconds);
    }

    // ───────────── اتصال حجم‌دار (Metered) ─────────────

    public static bool IsMetered()
    {
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                bool hasV4 = ni.GetIPProperties().UnicastAddresses.Any(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
                if (!hasV4) continue;

                if (OperatingSystem.IsWindows())
                {
                    try
                    {
                        var props = ni.GetIPProperties();
                        // Windows 8+ : CostType (Unrestricted=0, Fixed=1, Variable=2)
                        dynamic? cost = props.GetType().GetProperty("Cost")?.GetValue(props);
                        if (cost != null)
                        {
                            string cs = cost.ToString() ?? "";
                            if (cs.Contains("Variable", StringComparison.OrdinalIgnoreCase) ||
                                cs.Contains("Fixed", StringComparison.OrdinalIgnoreCase)) return true;
                        }
                    }
                    catch { }
                }
            }
        }
        catch { }
        return false;
    }
}

// ───────────────────────────── Geo ─────────────────────────────

public sealed class GeoInfo
{
    public string Ip { get; set; } = "";
    public string Country { get; set; } = "";
    public string CountryCode { get; set; } = "";
    public string City { get; set; } = "";
    public string Isp { get; set; } = "";
    public string Org { get; set; } = "";
    public string Asn { get; set; } = "";
    public bool IsProxy { get; set; }
    public bool IsHosting { get; set; }
    public string Source { get; set; } = "";

    public bool IsIran => string.Equals(CountryCode, "IR", StringComparison.OrdinalIgnoreCase);

    public static GeoInfo? ParseIpApi(string json)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.TryGetProperty("status", out var st) && st.GetString() != "success") return null;
            return new GeoInfo
            {
                Source = "ip-api",
                Ip = Str(r, "query"),
                Country = Str(r, "country"),
                CountryCode = Str(r, "countryCode"),
                City = Str(r, "city"),
                Isp = Str(r, "isp"),
                Org = Str(r, "org"),
                Asn = Str(r, "as"),
                IsProxy = Bool(r, "proxy"),
                IsHosting = Bool(r, "hosting"),
            };
        }
        catch { return null; }
    }

    public static GeoInfo? ParseIpInfo(string json)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var r = doc.RootElement;
            string ip = Str(r, "ip");
            if (string.IsNullOrEmpty(ip)) return null;
            string org = Str(r, "org");           // مثل: AS12345 Foo LLC
            string asn = "", isp = org;
            int sp = org.IndexOf(' ');
            if (sp > 2) { asn = org[..sp]; isp = org[(sp + 1)..]; }
            return new GeoInfo
            {
                Source = "ipinfo",
                Ip = ip,
                Country = Str(r, "country"),
                CountryCode = Str(r, "country"),
                City = Str(r, "city"),
                Isp = isp,
                Org = org,
                Asn = asn,
            };
        }
        catch { return null; }
    }

    private static string Str(System.Text.Json.JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() ?? "" : "";

    private static bool Bool(System.Text.Json.JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.True;
}
