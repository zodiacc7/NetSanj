using System.Collections.Concurrent;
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
        public DateTime LastUsedUtc = DateTime.UtcNow;
        public readonly SemaphoreSlim Lock = new(1, 1);   // یک درخواست در هر لحظه روی هر اتصال
        public void Dispose()
        {
            try { Stream?.Dispose(); } catch { }
            try { Tcp?.Dispose(); } catch { }
        }
    }

    /// <summary>اتصال‌های بی‌استفاده بیش از این مدت نگه داشته نمی‌شوند (برخی سرورها نگه‌داری طولانی را می‌بندند)</summary>
    private static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(2);

    private static readonly Dictionary<string, Conn> Pool = new();
    private static readonly object Gate = new();
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> CreationLocks = new();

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
        string key = ConnKey(tls, host, port);
        // فقط یک سازنده برای هر مقصد؛ درخواست‌های هم‌زمان همان اتصال ثبت‌شده را می‌گیرند.
        var creationLock = CreationLocks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await creationLock.WaitAsync(ct);
        try
        {
            Conn? current = null;
            lock (Gate) Pool.TryGetValue(key, out current);

            if (current != null && current.Bad.Length == 0)
            {
                bool alive;
                try { alive = !(current.Tcp.Client.Poll(0, SelectMode.SelectRead) && current.Tcp.Client.Available == 0); }
                catch { alive = false; }
                if (alive) return current;
                Retire(key, current);
            }
            else if (current != null)
            {
                Retire(key, current);
                Interlocked.Increment(ref _badCount);
            }

            var tcp = new TcpClient { NoDelay = true };
            var conn = new Conn { Tcp = tcp };
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeoutMs);
                await tcp.ConnectAsync(host, port, cts.Token);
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
                conn.Stream = stream;
                lock (Gate) Pool[key] = conn;
                return conn;
            }
            catch
            {
                conn.Dispose();
                return null;
            }
        }
        finally
        {
            creationLock.Release();
        }
    }

    private static string ConnKey(bool tls, string host, int port) =>
        (tls ? "https://" : "http://") + host + ":" + port;

    /// <summary>اتصال را از استخر برمی‌دارد و می‌بندد (بقیه اتصال‌ها دست‌نخورده می‌مانند)</summary>
    private static void Retire(string key, Conn conn)
    {
        bool ours = false;
        lock (Gate)
        {
            if (Pool.TryGetValue(key, out var cur) && ReferenceEquals(cur, conn))
            {
                Pool.Remove(key);
                ours = true;
            }
        }
        if (ours) conn.Dispose();
    }

    /// <summary>اتصالِ بیمار را کنار می‌گذارد؛ اتصال تازه‌ی هم‌زمان (در صورت وجود) دست‌نخورده می‌ماند</summary>
    private static void DropConn(string key, Conn conn, string reason)
    {
        conn.Bad = reason;
        Retire(key, conn);
    }

    public static async Task<(bool ok, double ms, string err)> HttpPingAsync(
        string host, int port, bool tls, string path, CancellationToken ct)
    {
        string key = ConnKey(tls, host, port);
        try
        {
            var conn = await GetConnAsync(host, port, tls, ct);
            if (conn == null) return (false, -1, "اتصال برقرار نشد");

            if (!await conn.Lock.WaitAsync(TimeoutMs, ct))
            {
                // درخواست منتظر مالک اتصال نیست؛ نباید اتصالِ در حال استفاده را بازنشسته کند.
                return (false, -1, "اتصال مشغول");
            }

            var sw = Stopwatch.StartNew();
            string req = $"HEAD {path} HTTP/1.1\r\nHost: {host}\r\nUser-Agent: NetSanj/1.6\r\nAccept: */*\r\nConnection: keep-alive\r\n\r\n";

            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeoutMs);
                var data = Encoding.ASCII.GetBytes(req);
                await conn.Stream.WriteAsync(data, cts.Token);
                await conn.Stream.FlushAsync(cts.Token);

                var status = await ReadStatusAsync(conn, cts.Token);
                sw.Stop();
                if (status.Ok)
                {
                    // اگر سرور برخلاف HEAD بدنه فرستاده باشد، باید کامل تخلیه شود؛ وگرنه پاسخ بعدی روی همین اتصال خراب می‌شود
                    if (!await DrainBodyAsync(conn, status, cts.Token))
                        Retire(key, conn);   // اندازه‌گیری معتبر است؛ فقط اتصال دیگر قابل استفاده مجدد نیست
                    conn.Rtt = sw.Elapsed.TotalMilliseconds;
                    conn.LastUsedUtc = DateTime.UtcNow;
                    return (true, sw.Elapsed.TotalMilliseconds, "");
                }

                DropConn(key, conn, status.Err);
                return (false, -1, status.Err);
            }
            catch
            {
                DropConn(key, conn, "قطع");
                return (false, -1, "قطعی/تایم‌اوت");
            }
            finally
            {
                try { conn.Lock.Release(); } catch { }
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

    private readonly record struct HttpStatus(bool Ok, string Err, string Head, int BodyInBuf);

    /// <summary>خواندن هدر پاسخ (حداکثر ۱۶ کیلوبایت) تا انتهای \r\n\r\n + بایت‌های اضافی بدنه که همراه هدر آمده‌اند</summary>
    private static async Task<HttpStatus> ReadStatusAsync(Conn conn, CancellationToken ct)
    {
        var buf = new byte[16384];
        int total = 0;
        while (true)
        {
            int n = await conn.Stream.ReadAsync(buf.AsMemory(total), ct);
            if (n <= 0) return new HttpStatus(false, "اتصال بسته شد", "", 0);
            total += n;
            int idx = HeaderEndIndex(buf, total);
            if (idx >= 0)
            {
                string head = Encoding.ASCII.GetString(buf, 0, idx);
                int sp = head.IndexOf(' ');
                if (sp < 0) return new HttpStatus(false, "پاسخ نامعتبر", head, 0);
                if (!int.TryParse(head.AsSpan(sp + 1, 3), out int code)) return new HttpStatus(false, "پاسخ نامعتبر", head, 0);
                bool ok = code is >= 200 and < 400;
                return new HttpStatus(ok, ok ? "" : "HTTP " + code, head, total - (idx + 4));
            }
            if (total == buf.Length) return new HttpStatus(false, "پاسخ بیش از حد بزرگ", "", 0);
        }
    }

    /// <summary>
    /// پاسخ را کامل مصرف می‌کند تا اتصال keep-alive برای درخواست بعدی سالم بماند.
    /// false = اتصال قابل استفاده مجدد نیست.
    /// </summary>
    private static async Task<bool> DrainBodyAsync(Conn conn, HttpStatus st, CancellationToken ct)
    {
        // پاسخ به HEAD نباید بدنه داشته باشد؛ هر بایت اضافی فقط آلودگیِ درخواست بعدی است
        if (st.BodyInBuf > 0) return false;

        // اگر سرور بدنه اعلام کرده باشد، اتصال را دور می‌ریزیم
        if (ContentLength(st.Head) > 0) return false;
        if (IsChunked(st.Head)) return false;

        // اگر سرور Connection: close داده، برای درخواست بعدی مرده است
        if (st.Head.Contains("connection: close", StringComparison.OrdinalIgnoreCase)) return false;

        // اطمینان از اینکه هیچ بایت اضافیِ بدنه در بافر سوکت باقی نمانده
        try
        {
            if (conn.Tcp.Client.Poll(120_000, SelectMode.SelectRead) && conn.Tcp.Client.Available > 0)
                return false;
        }
        catch { return false; }

        await Task.CompletedTask;
        return true;
    }

    private static int ContentLength(string head)
    {
        var m = Regex.Match(head, @"\r\nContent-Length:\s*(\d+)", RegexOptions.IgnoreCase);
        return m.Success && int.TryParse(m.Groups[1].Value, out int v) ? v : -1;
    }

    private static bool IsChunked(string head) =>
        head.Contains("Transfer-Encoding: chunked", StringComparison.OrdinalIgnoreCase);

    // ───────────── تفکیک خرابی DNS از قطعی کامل اینترنت (گزارش بازبینی ۳.۴) ─────────────

    /// <summary>
    /// آیا دست‌کم یک مسیر IP مستقیم باز است؟ (TCP خام، بدون DNS و بدون پروکسی — سه مقصد مستقل)
    /// توجه (گزارش ۳.۴): باز بودن TCP به‌تنهایی ثابت نمی‌کند مشکل «DNS» است — این فقط می‌گوید
    /// مسیر IP برقرار است؛ تشخیص DNS فقط با <see cref="DnsResolvesAsync"/> مستقل تأیید می‌شود.
    /// </summary>
    public static async Task<bool> IpPathOpenAsync(CancellationToken ct)
    {
        var targets = new (string ip, int port)[] { ("1.1.1.1", 443), ("8.8.8.8", 53), ("9.9.9.9", 443) };
        var tasks = targets.Select(t => TcpProbeAsync(t.ip, t.port, 2500, ct)).ToArray();
        var results = await Task.WhenAll(tasks);
        return results.Any(ok => ok);
    }

    /// <summary>نام قدیمی — همان <see cref="IpPathOpenAsync"/> (سازگاری)</summary>
    public static Task<bool> IpReachableAsync(CancellationToken ct) => IpPathOpenAsync(ct);

    /// <summary>
    /// تست «مستقل DNS» (گزارش بازبینی ۳.۴): آیا واقعاً نامی resolve می‌شود؟ دو نام مستقل
    /// (بدون پروکسی، مستقیم از DNS سیستم)؛ فقط وقتی «هیچ‌کدام» resolve نشود false برمی‌گردد —
    /// تا خرابی یک نام/مقصد به‌تنهایی «خرابی DNS» اعلام نشود.
    /// </summary>
    public static async Task<bool> DnsResolvesAsync(CancellationToken ct)
    {
        string[] names = { "www.cloudflare.com", "dns.google" };
        var tasks = names.Select(n => DnsResolvesOneAsync(n, ct)).ToArray();
        var results = await Task.WhenAll(tasks);
        return results.Any(ok => ok);
    }

    private static async Task<bool> DnsResolvesOneAsync(string host, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(2500);
            var addresses = await Dns.GetHostAddressesAsync(host, cts.Token);
            return addresses is { Length: > 0 };
        }
        catch { return false; }
    }

    /// <summary>فقط باز شدن اتصال TCP؛ برای تشخیص «مسیر IP باز است»</summary>
    public static async Task<bool> TcpProbeAsync(string ip, int port, int timeoutMs, CancellationToken ct)
    {
        try
        {
            using var tcp = new TcpClient { NoDelay = true };
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(Math.Max(500, timeoutMs));
            await tcp.ConnectAsync(ip, port, cts.Token);
            return tcp.Connected;
        }
        catch { return false; }
    }

    // ───────────── تست HTTP با راستی‌آزمایی پاسخ (مقاوم در برابر جعل فایروال) ─────────────

    /// <summary>
    /// درخواست GET که فقط با کد وضعیت و محتوای مورد انتظار «موفق» حساب می‌شود.
    /// فایروال ممکن است به‌جای پاسخ واقعی سایت‌های معتبر، پاسخ جعلی (مثلاً 200 به‌جای 204) بدهد؛
    /// این متد چنین پاسخی را ناموفق می‌داند تا قطعی واقعی پنهان نماند.
    /// </summary>
    public static async Task<(bool ok, double ms, string err)> HttpProbeAsync(
        string host, int port, bool tls, string path, int expectCode, string expectBodyContains, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var tcp = new TcpClient { NoDelay = true };
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(Math.Max(800, TimeoutMs));
            await tcp.ConnectAsync(host, port, cts.Token);
            Stream s = tcp.GetStream();
            if (tls)
            {
                var ssl = new SslStream(s, false);
                await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host }, cts.Token);
                s = ssl;
            }

            string req = $"GET {path} HTTP/1.1\r\nHost: {host}\r\nUser-Agent: NetSanj/1.7\r\nAccept: */*\r\nConnection: close\r\n\r\n";
            var data = Encoding.ASCII.GetBytes(req);
            await s.WriteAsync(data, cts.Token);
            await s.FlushAsync(cts.Token);

            // ۱) خواندن تا انتهای هدر (حداکثر ۱۶ کیلوبایت)
            var buf = new byte[16384];
            int total = 0;
            int headerEnd = -1;
            while (headerEnd < 0 && total < buf.Length)
            {
                int n = await s.ReadAsync(buf.AsMemory(total), cts.Token);
                if (n <= 0) break;
                total += n;
                headerEnd = HeaderEndIndex(buf, total);
            }
            if (headerEnd < 0) return (false, -1, "پاسخ نامعتبر");
            sw.Stop();

            string head = Encoding.ASCII.GetString(buf, 0, headerEnd);
            var statusParts = head.Split("\r\n")[0].Split(' ');
            int code = statusParts.Length >= 2 && int.TryParse(statusParts[1], out int c) ? c : -1;
            if (expectCode > 0 && code != expectCode)
                return (false, -1, "HTTP " + code + " (انتظار " + expectCode + ")");

            // ۲) بدنه: یا بر اساس Content-Length یا تا بسته شدن اتصال (Connection: close)
            int contentLen = ContentLength(head);
            int bodyStart = headerEnd + 4;
            if (contentLen >= 0)
            {
                int need = Math.Min(contentLen, buf.Length - bodyStart);
                while (total - bodyStart < need)
                {
                    int n = await s.ReadAsync(buf.AsMemory(total), cts.Token);
                    if (n <= 0) break;
                    total += n;
                }
            }
            else
            {
                while (total < buf.Length)
                {
                    int n = await s.ReadAsync(buf.AsMemory(total), cts.Token);
                    if (n <= 0) break;
                    total += n;
                }
            }

            if (expectBodyContains.Length > 0)
            {
                string body = Encoding.UTF8.GetString(buf, bodyStart, Math.Max(0, total - bodyStart));
                if (!body.Contains(expectBodyContains, StringComparison.OrdinalIgnoreCase))
                    return (false, -1, "محتوای پاسخ مورد انتظار نبود (احتمال پاسخ جعلی فایروال)");
            }
            return (true, sw.Elapsed.TotalMilliseconds, "");
        }
        catch (OperationCanceledException) { return (false, -1, "تایم‌اوت"); }
        catch (AuthenticationException) { return (false, -1, "خطای TLS"); }
        catch (SocketException se) { return (false, -1, "خطای شبکه (" + se.SocketErrorCode + ")"); }
        catch (Exception ex) { return (false, -1, ex.GetType().Name); }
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

    // ip-api رایگان بعد از چند درخواست پیاپی 429 می‌دهد؛ یک مکث کوتاه کمک می‌کند
    private static int _geoBackoffMs;

    private static string[] GeoFields =>
    [
        "status,country,countryCode,city,isp,org,as,proxy,hosting,query"
    ];

    /// <summary>اطلاعات IP از ip-api.com (HTTP بدون TLS، پاسخ ~۴۰۰ بایت). حالت fallback: ipinfo.io / cloudflare+ipwho.is</summary>
    public static async Task<GeoInfo?> GetGeoAsync(CancellationToken ct)
    {
        if (_geoBackoffMs > 0) await Task.Delay(_geoBackoffMs, ct);

        var viaHttp = await GetGeoHttpAsync("ip-api.com", "/json/?fields=" + GeoFields[0], ct);
        if (viaHttp != null) { _geoBackoffMs = 0; return viaHttp; }

        // فالبک ۱: ipwho.is روی TLS (برای وقتی که ip-api فیلتر/شلوغ است)
        var viaIpwho = await GetGeoJsonTlsAsync("ipwho.is", "/?fields=ip,country,country_code,city,connection", GeoSource.IpWhoIs, ct);
        if (viaIpwho != null) return viaIpwho;

        // فالبک ۲: ipinfo.io روی TLS
        var viaHttps = await GetGeoJsonTlsAsync("ipinfo.io", "/json", GeoSource.IpInfo, ct);
        if (viaHttps != null) return viaHttps;

        _geoBackoffMs = Math.Min(15000, Math.Max(2000, _geoBackoffMs * 2));
        return null;
    }

    private static async Task<GeoInfo?> GetGeoHttpAsync(string host, string path, CancellationToken ct)
    {
        try
        {
            using var tcp = new TcpClient { NoDelay = true };
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(Math.Max(TimeoutMs, 6000));
            await tcp.ConnectAsync(host, 80, cts.Token);
            var s = tcp.GetStream();
            string req = $"GET {path} HTTP/1.1\r\nHost: {host}\r\nUser-Agent: NetSanj/1.6\r\nAccept: application/json\r\nConnection: close\r\n\r\n";
            await s.WriteAsync(Encoding.ASCII.GetBytes(req), cts.Token);
            await s.FlushAsync(cts.Token);

            string? body = await ReadHttpBodyAsync(s, 64 * 1024, cts.Token);
            return body == null ? null : GeoInfo.ParseIpApi(body);
        }
        catch { return null; }
    }

    private enum GeoSource { IpApi, IpInfo, IpWhoIs }

    private static async Task<GeoInfo?> GetGeoJsonTlsAsync(string host, string path, GeoSource src, CancellationToken ct)
    {
        try
        {
            using var tcp = new TcpClient { NoDelay = true };
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(Math.Max(TimeoutMs, 8000));
            await tcp.ConnectAsync(host, 443, cts.Token);
            var ssl = new SslStream(tcp.GetStream(), false);
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host }, cts.Token);
            string req = $"GET {path} HTTP/1.1\r\nHost: {host}\r\nUser-Agent: NetSanj/1.6\r\nAccept: application/json\r\nConnection: close\r\n\r\n";
            await ssl.WriteAsync(Encoding.ASCII.GetBytes(req), cts.Token);
            await ssl.FlushAsync(cts.Token);

            string? body = await ReadHttpBodyAsync(ssl, 64 * 1024, cts.Token);
            if (body == null) return null;
            return src switch
            {
                GeoSource.IpWhoIs => GeoInfo.ParseIpWhoIs(body),
                _ => GeoInfo.ParseIpInfo(body)
            };
        }
        catch { return null; }
    }

    /// <summary>بدنه یک پاسخ HTTP را تا «پایانِ قابل تشخیص» می‌خواند. اگر سرور keep-alive بماند، از read-timeout کوتاه استفاده می‌شود.</summary>
    private static async Task<string?> ReadHttpBodyAsync(Stream s, int maxBytes, CancellationToken ct)
    {
        var ms = new MemoryStream();
        var buf = new byte[8192];
        int headEnd = -1;
        long contentLength = -1;
        bool chunked = false;
        while (ms.Length < maxBytes)
        {
            int n;
            if (headEnd >= 0)
            {
                // خواندن بدنه با مهلت کوتاه: اگر Content-Length مشخص است همان را می‌خوانیم،
                // وگرنه تا بسته شدن اتصال یا ۱ ثانیه سکوت
                using var shortCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                shortCts.CancelAfter(contentLength < 0 ? 1200 : 4000);
                try { n = await s.ReadAsync(buf, shortCts.Token); }
                catch (OperationCanceledException) when (contentLength < 0) { break; }
            }
            else
            {
                n = await s.ReadAsync(buf, ct);
            }

            if (n <= 0) break;
            ms.Write(buf, 0, n);

            if (headEnd < 0)
            {
                var arr = ms.GetBuffer();
                int idx = HeaderEndIndex(arr, (int)ms.Length);
                if (idx < 0) continue;
                headEnd = idx + 4;
                string head = Encoding.ASCII.GetString(arr, 0, idx);
                var m = Regex.Match(head, @"\r\nContent-Length:\s*(\d+)", RegexOptions.IgnoreCase);
                if (m.Success && long.TryParse(m.Groups[1].Value, out long cl)) contentLength = cl;
                chunked = head.Contains("Transfer-Encoding: chunked", StringComparison.OrdinalIgnoreCase);
            }

            if (headEnd >= 0 && contentLength >= 0 && ms.Length - headEnd >= contentLength) break;
        }

        if (headEnd < 0) return null;
        var bufArr = ms.GetBuffer();
        int blen = (int)ms.Length - headEnd;
        if (blen <= 0) return null;
        string body = Encoding.UTF8.GetString(bufArr, headEnd, blen);
        if (contentLength >= 0 && blen > contentLength)
            body = body[..(int)contentLength];
        return body.TrimEnd('\r', '\n', '\0', ' ');
    }

    // ───────────── تست سرعت (فقط با کلیک کاربر) ─────────────

    public static async Task<double> SpeedDownAsync(int mb, CancellationToken ct, IProgress<double>? progress = null)
    {
        long want = Math.Max(1, mb) * 1024L * 1024L;
        using var tcp = new TcpClient { NoDelay = true };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(60000);
        await tcp.ConnectAsync("speed.cloudflare.com", 443, cts.Token);
        var ssl = new SslStream(tcp.GetStream(), false);
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "speed.cloudflare.com" }, cts.Token);

        // سرور ممکن است بیشتر از درخواست بفرستد؛ به همین دلیل با Content-Length سقف می‌گذاریم
        long bodyRoom = 0;
        string req = $"GET /__down?bytes={want} HTTP/1.1\r\nHost: speed.cloudflare.com\r\nUser-Agent: NetSanj/1.6\r\nAccept: */*\r\nConnection: close\r\n\r\n";
        var sw = Stopwatch.StartNew();
        double firstByteMs = -1;
        await ssl.WriteAsync(Encoding.ASCII.GetBytes(req), cts.Token);
        await ssl.FlushAsync(cts.Token);

        var buf = new byte[65536];
        long received = 0;
        var headAcc = new MemoryStream();
        bool headDone = false;
        long lastReportTicks = 0;

        while (received < want)
        {
            int n = await ssl.ReadAsync(buf.AsMemory(0, buf.Length), cts.Token);
            if (n <= 0) break;

            if (!headDone)
            {
                headAcc.Write(buf, 0, n);
                var acc = headAcc.GetBuffer();
                int accLen = (int)headAcc.Length;
                int hb = HeaderEndIndex(acc, accLen);
                if (hb < 0)
                {
                    if (accLen < 32768) continue;
                    break; // هدر بیش از حد بزرگ
                }
                headDone = true;
                firstByteMs = sw.Elapsed.TotalMilliseconds;
                int headerBytes = hb + 4;
                string head = Encoding.ASCII.GetString(acc, 0, hb);
                long cl = -1;
                var m = Regex.Match(head, @"\r\nContent-Length:\s*(\d+)", RegexOptions.IgnoreCase);
                if (m.Success && long.TryParse(m.Groups[1].Value, out long cv)) cl = cv;
                bodyRoom = cl > 0 ? cl : want;
                received += Math.Max(0, accLen - headerBytes);
            }
            else received += n;

            long cap = Math.Min(want, bodyRoom);
            if (received > cap) received = cap;

            if (progress != null)
            {
                long now = sw.ElapsedTicks;
                if (now - lastReportTicks > Stopwatch.Frequency / 4)   // حداکثر ۴ بار در ثانیه
                {
                    lastReportTicks = now;
                    progress.Report(received / Math.Max(0.001, sw.Elapsed.TotalSeconds));
                }
            }
        }
        sw.Stop();

        if (received <= 0) return 0;
        // حذف زمان انتظار اولین بایت (تقریب RTT) از مخرج
        double ms = sw.Elapsed.TotalMilliseconds - Math.Max(0, Math.Min(firstByteMs, 500));
        double secs = Math.Max(0.05, ms / 1000.0);
        return received / secs; // بایت بر ثانیه
    }

    public static async Task<double> SpeedUpAsync(int mb, CancellationToken ct, IProgress<double>? progress = null)
    {
        long bytes = Math.Max(1, mb) * 1024L * 1024L;
        using var tcp = new TcpClient { NoDelay = true };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(60000);
        await tcp.ConnectAsync("speed.cloudflare.com", 443, cts.Token);
        var ssl = new SslStream(tcp.GetStream(), false);
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "speed.cloudflare.com" }, cts.Token);

        string head = "POST /__up HTTP/1.1\r\nHost: speed.cloudflare.com\r\nUser-Agent: NetSanj/1.6\r\nContent-Type: application/octet-stream\r\n" +
                      $"Content-Length: {bytes}\r\nConnection: close\r\n\r\n";
        await ssl.WriteAsync(Encoding.ASCII.GetBytes(head), cts.Token);
        await ssl.FlushAsync(cts.Token);

        var chunk = new byte[65536];
        new Random(42).NextBytes(chunk);
        long sent = 0;
        var sw = Stopwatch.StartNew();
        long lastReportTicks = 0;
        while (sent < bytes)
        {
            int len = (int)Math.Min(chunk.Length, bytes - sent);
            await ssl.WriteAsync(chunk.AsMemory(0, len), cts.Token);
            sent += len;
            if (progress != null)
            {
                long now = sw.ElapsedTicks;
                if (now - lastReportTicks > Stopwatch.Frequency / 4)
                {
                    lastReportTicks = now;
                    progress.Report(sent / Math.Max(0.001, sw.Elapsed.TotalSeconds));
                }
            }
        }
        await ssl.FlushAsync(cts.Token);
        // خواندن پاسخ سرور (اختیاری)
        try
        {
            var buf = new byte[4096];
            using var cts2 = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts2.CancelAfter(5000);
            await ssl.ReadAsync(buf, cts2.Token);
        }
        catch { }
        sw.Stop();
        return sent / Math.Max(0.05, sw.Elapsed.TotalSeconds);
    }

    // ───────────── اتصال حجم‌دار (Metered) ─────────────

    /// <summary>
    /// تشخیص اتصال حجم‌دار: اول از API رسمی ویندوز (NetworkInformation.GetInternetConnectionProfile)،
    /// و اگر در دسترس نبود، heuristic قبلی (Cost نوع Variable/Fixed).
    /// </summary>
    public static bool IsMetered()
    {
#if WINDOWS10_0_19041_OR_GREATER
        if (OperatingSystem.IsWindows() && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
        {
            try
            {
                var profile = Windows.Networking.Connectivity.NetworkInformation.GetInternetConnectionProfile();
                if (profile != null)
                {
                    var cost = profile.GetConnectionCost();
                    if (cost != null && (cost.NetworkCostType == Windows.Networking.Connectivity.NetworkCostType.Fixed ||
                                         cost.NetworkCostType == Windows.Networking.Connectivity.NetworkCostType.Variable))
                        return true;
                    return false;   // پروفایل موجود است و حجم‌دار نیست → قطعی
                }
            }
            catch { /* به heuristic پایین می‌افتیم */ }
        }
#endif

        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                bool hasV4 = ni.GetIPProperties().UnicastAddresses.Any(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
                if (!hasV4) continue;

                try
                {
                    var props = ni.GetIPProperties();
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

    /// <summary>ipwho.is: { success, ip, country, country_code, city, connection { isp, org, asn } }</summary>
    public static GeoInfo? ParseIpWhoIs(string json)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.TryGetProperty("success", out var ok) && ok.ValueKind == System.Text.Json.JsonValueKind.False) return null;
            string ip = Str(r, "ip");
            if (string.IsNullOrEmpty(ip)) return null;
            string isp = "", org = "", asn = "";
            if (r.TryGetProperty("connection", out var c) && c.ValueKind == System.Text.Json.JsonValueKind.Object)
            {
                isp = Str(c, "isp");
                org = Str(c, "org");
                asn = Str(c, "asn");
                if (asn.Length > 0 && !asn.StartsWith("AS", StringComparison.OrdinalIgnoreCase)) asn = "AS" + asn;
            }
            return new GeoInfo
            {
                Source = "ipwho.is",
                Ip = ip,
                Country = Str(r, "country"),
                CountryCode = Str(r, "country_code"),
                City = Str(r, "city"),
                Isp = isp,
                Org = org.Length > 0 ? org : isp,
                Asn = asn,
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
