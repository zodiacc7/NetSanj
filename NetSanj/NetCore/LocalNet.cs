using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace NetSanj;

/// <summary>
/// لایه‌ی «بین من و مودم» و «خود مودم».
///
/// هدف: تشخیص این‌که مشکل اینترنت داخل خانه است یا بیرون.
///   • گیت‌وی پیش‌فرض و آداپتور فعال را پیدا می‌کند (وای‌فای یا کابل)
///   • با ICMP به گیت‌وی و با HTTP به صفحه‌ی مودم تست می‌کند (اگر ICMP مسدود باشد HTTP جبران می‌کند)
///   • سیگنال وای‌فای را از ویندوز می‌خواند (netsh؛ و در نبود آن با heuristic)
///   • اگر مودم LTE باشد و صفحه‌ی مدیریتش در شبکه باز باشد، سیگنال/اپراتور را از آن می‌خواند
///
/// هیچ‌کدام از این تست‌ها ترافیک اینترنت مصرف نمی‌کنند؛ همه در شبکه‌ی محلی می‌مانند.
/// </summary>
public static class LocalNet
{
    // ────────────────────────── کشف گیت‌وی/آداپتور ──────────────────────────

    public sealed record LocalAdapter(
        string InterfaceName, string Type, string GatewayIp, string LocalIp,
        bool IsWireless, long LinkSpeedBps);

    /// <summary>آداپتور فعالی که گیت‌وی پیش‌فرض دارد (با اولویت وای‌فای/اترنت روی WWAN)</summary>
    public static LocalAdapter? DetectAdapter(string gatewayOverride = "")
    {
        try
        {
            var candidates = new List<LocalAdapter>();
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

                var props = ni.GetIPProperties();
                var gw = props.GatewayAddresses
                    .FirstOrDefault(g => g.Address.AddressFamily == AddressFamily.InterNetwork &&
                                         !g.Address.Equals(IPAddress.Any) &&
                                         g.Address.ToString() != "0.0.0.0");
                var local = props.UnicastAddresses
                    .FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork &&
                                         !IPAddress.IsLoopback(a.Address));
                if (local == null) continue;

                string gwIp = gw?.Address.ToString() ?? "";
                if (gwIp.Length == 0 && gatewayOverride.Length == 0) continue;

                candidates.Add(new LocalAdapter(
                    ni.Name,
                    TypeName(ni.NetworkInterfaceType),
                    gwIp,
                    local.Address.ToString(),
                    ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211,
                    ni.Speed));
            }

            if (gatewayOverride.Length > 0)
            {
                var exact = candidates.FirstOrDefault(c =>
                    c.GatewayIp == gatewayOverride || c.LocalIp.StartsWith(Subnet24(gatewayOverride), StringComparison.Ordinal));
                if (exact != null)
                    return exact with { GatewayIp = gatewayOverride };
                // اگر آداپتوری پیدا نشد ولی کاربر IP داده، خودش را به‌عنوان گیت‌وی تست می‌کنیم
                return new LocalAdapter("", "", gatewayOverride, "", false, 0);
            }

            // ترتیب اولویت: وای‌فای → اترنت → بقیه (WWAN معمولاً مستقیم است و گیت‌وی ندارد)
            return candidates
                .OrderBy(c => c.IsWireless ? 0 : c.Type == "Ethernet" ? 1 : 2)
                .FirstOrDefault();
        }
        catch { return null; }
    }

    private static string TypeName(NetworkInterfaceType t) => t switch
    {
        NetworkInterfaceType.Wireless80211 => "WiFi",
        NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT
            or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.Ethernet3Megabit => "Ethernet",
        NetworkInterfaceType.Wwanpp or NetworkInterfaceType.Wwanpp2 => "WWAN",
        NetworkInterfaceType.Ppp => "PPP",
        NetworkInterfaceType.Tunnel => "Tunnel",
        _ => t.ToString()
    };

    private static string Subnet24(string ip)
    {
        var parts = ip.Split('.');
        return parts.Length == 4 ? $"{parts[0]}.{parts[1]}.{parts[2]}." : ip;
    }

    /// <summary>
    /// حدس آدرس صفحه‌ی مدیریت مودم.
    /// روی حالت «مودم فقط TD-LTE» معمولاً آدرس مودم = گیت‌وی است؛ در حالت روتر+مودم گاهی گیت‌وی اصلی روتر است.
    /// </summary>
    public static string GuessModemIp(string gatewayIp, string localIp)
    {
        if (gatewayIp.Length == 0) return "";
        // اگر گیت‌وی در رنج رایج مودم است، همان؛ وگرنه میزبان ۱ همان /24 را هم امتحان کنیم
        return gatewayIp;
    }

    /// <summary>آدرس‌های امیدبخش برای صفحه‌ی مودم (اول گیت‌وی، بعد .1 و .254 در همان /24)</summary>
    public static IEnumerable<string> ModemCandidates(string gatewayIp, string localIp)
    {
        var set = new List<string>();
        if (gatewayIp.Length > 0) set.Add(gatewayIp);
        if (localIp.Length > 0)
        {
            string sub = Subnet24(localIp);
            foreach (var h in new[] { "1", "254" })
            {
                string ip = sub + h;
                if (!set.Contains(ip) && ip != localIp) set.Add(ip);
            }
        }
        return set;
    }

    // ────────────────────────── پینگ ICMP ──────────────────────────

    /// <summary>چند پینگ پیاپی به یک میزبان محلی (بدون دیتای اینترنت)</summary>
    public static async Task<(bool ok, double avgMs, double jitterMs, int lossPct, string err)> PingAsync(
        string host, int count = 3, int timeoutMs = 700, CancellationToken ct = default)
    {
        if (host.Length == 0) return (false, -1, 0, 100, "بدون آدرس");
        var times = new List<double>();
        int lost = 0;
        for (int i = 0; i < count; i++)
        {
            try
            {
                using var ping = new Ping();
                var reply = await ping.SendPingAsync(host, timeoutMs);
                if (reply.Status == IPStatus.Success) times.Add(reply.RoundtripTime);
                else lost++;
            }
            catch (Exception ex) when (ex is PingException or SocketException or PlatformNotSupportedException)
            {
                return (false, -1, 0, 100, "ICMP در دسترس نیست");
            }
            catch { lost++; }
            if (i < count - 1) await Task.Delay(60, ct);
        }

        if (times.Count == 0) return (false, -1, 0, 100, "پاسخی نداد");
        double avg = times.Average();
        double jitter = times.Count > 1 ? times.Max() - times.Min() : 0;
        int loss = (int)Math.Round(100.0 * lost / count);
        return (true, avg, jitter, loss, "");
    }

    // ────────────────────────── صفحه‌ی مودم (HTTP) ──────────────────────────

    /// <summary>
    /// صفحه‌ی مودم را می‌خواند. خروجی «موفق» فقط یعنی دستگاه در شبکه پاسخ داد —
    /// لازم نیست صفحه، صفحه‌ی استاندارد یا بدون رمز باشد: هر پاسخ HTTP (حتی 401/302) نشانه‌ی زنده بودن مودم است.
    /// </summary>
    public static async Task<(bool ok, double ms, int code, string text, string err)> ProbePageAsync(
        string host, int port, int timeoutMs = 1500, CancellationToken ct = default, string? customUrl = null)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        string target = customUrl ?? $"http://{host}:{port}/";
        try
        {
            using var handler = new SocketsHttpHandler
            {
                UseProxy = false,               // مهم: صفحه‌ی مودم نباید از پروکسی/فیلترشکن رد شود
                ConnectTimeout = TimeSpan.FromMilliseconds(timeoutMs),
                AllowAutoRedirect = false,     // ریدایرکت به لاگین هم نشانه‌ی زنده بودن است
                AutomaticDecompression = System.Net.DecompressionMethods.None,
            };
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds(timeoutMs) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("NetSanj/1.3");

            using var req = new HttpRequestMessage(HttpMethod.Get, target);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            sw.Stop();

            string body = "";
            // صفحه‌ی لاگین مودم کوچک است؛ فقط ۶۴ کیلوبایت اول را می‌خوانیم
            try
            {
                await using var stream = await resp.Content.ReadAsStreamAsync(cts.Token);
                var buf = new byte[65536];
                int n = await stream.ReadAsync(buf, cts.Token);
                if (n > 0) body = Encoding.UTF8.GetString(buf, 0, n);
            }
            catch { }

            return (true, sw.Elapsed.TotalMilliseconds, (int)resp.StatusCode, body, "");
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or SocketException)
        {
            return (false, -1, 0, "", ex is OperationCanceledException ? "تایم‌اوت" : "بدون پاسخ HTTP");
        }
        catch (Exception ex) { return (false, -1, 0, "", ex.GetType().Name); }
    }

    // ────────────────────────── سیگنال وای‌فای ──────────────────────────

    /// <summary>
    /// سیگنال وای‌فای اتصال فعلی.
    /// منبع اصلی: خروجی netsh (ویندوز؛ دقیق: SSID + %). اگر netsh نبود، heuristic از سرعت لینک.
    /// </summary>
    public static async Task<LinkSignal> GetWifiSignalAsync(CancellationToken ct = default)
    {
        var sig = new LinkSignal { Enabled = true, Kind = "WiFi" };
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var netsh = await RunProcessAsync("netsh", "wlan show interfaces", 3000, ct);
                if (netsh.Length > 0)
                {
                    string? ssid = Match(netsh, @"^\s*SSID\s*:\s*(.+)$");
                    int pct = ParseInt(Match(netsh, @"^\s*Signal\s*:\s*(\d+)%")) ?? -1;
                    string? state = Match(netsh, @"^\s*State\s*:\s*(.+)$");
                    string? bssid = Match(netsh, @"^\s*BSSID\s*:\s*(.+)$");
                    int rateMbps = -1;
                    var mMbps = Regex.Match(netsh, @"Receive rate \(Mbps\)\s*:\s*([\d.]+)", RegexOptions.Multiline);
                    if (mMbps.Success && double.TryParse(mMbps.Groups[1].Value, System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out double mbps))
                        rateMbps = (int)Math.Round(mbps);

                    if (ssid != null) sig.Ssid = ssid.Trim();
                    if (pct >= 0) sig.SignalPct = Math.Clamp(pct, 0, 100);
                    if (pct >= 0) sig.RssiDbm = PercentToDbm(pct);
                    sig.LinkMbps = rateMbps;
                    if (!string.IsNullOrEmpty(state) && state.Contains("disconnected", StringComparison.OrdinalIgnoreCase))
                    {
                        sig.SignalPct = 0;
                        sig.Note = "وای‌فای قطع است";
                    }
                    if (bssid != null) sig.Note = sig.Note.Length > 0 ? sig.Note : "منبع: netsh";
                    return sig;
                }
            }
        }
        catch { }

        // heuristic: بدون netsh فقط می‌گوییم لینک هست
        sig.Note = "شدت سیگنال در دسترس نیست (netsh)";
        return sig;
    }

    /// <summary>درصد سیگنال وای‌فای ویندوز → dBm تقریبی. ویندوز درصد را از بازه‌ی حدوداً −۱۰۰..−۵۰ می‌سازد.</summary>
    public static double PercentToDbm(int pct, int quality = 100)
    {
        if (quality <= 0) quality = 100;
        pct = Math.Clamp(pct, 0, 100);
        return (pct / 2.0) - 100.0;
    }

    // ────────────────────────── مودم LTE (TD-LTE) ──────────────────────────

    /// <summary>
    /// اگر مودم TD-LTE صفحه‌ی مدیریتش در دسترس باشد، اطلاعات سیگنال/اپراتور را از آن می‌خوانیم.
    /// مدل‌های رایج (TP-Link، D-Link، ZTE، Huawei، MIFI) هر کدام فرمت متفاوتی دارند؛ این‌جا چند الگوی رایج را امتحان می‌کنیم.
    /// اگر صفحه پاسخی بدهد ولی داده‌ی سیگنال داخلش نباشد، «مودم زنده است» را نگه می‌داریم و سیگنال را نامعلوم می‌گذاریم.
    /// </summary>
    public static async Task<LinkSignal> TryReadLteModemAsync(
        string modemIp, int port, string body, bool authPage, CancellationToken ct = default)
    {
        var sig = new LinkSignal { Enabled = true, Kind = "Lte" };
        if (body.Length == 0)
        {
            sig.Note = authPage ? "صفحه‌ی مودم به رمز نیاز دارد" : "صفحه‌ی مودم خوانده نشد";
            return sig;
        }

        // الگوهای رایج: "Signal Strength: 72%", "rssi":-58, csq, rsrp, bars
        int pct = -1;
        double dbm = double.NaN;

        var mPct = Regex.Match(body, @"(?i)(signal(?:\s*strength)?|csq|bars)[^0-9%]{0,24}(\d{1,3})\s*%");
        if (mPct.Success) pct = int.Parse(mPct.Groups[2].Value);

        var mRssi = Regex.Match(body, @"(?i)(rssi|rsrp|signal)[^\-0-9]{0,24}(-\d{2,3})");
        if (mRssi.Success) dbm = double.Parse(mRssi.Groups[2].Value);

        var mNet = Regex.Match(body, @"(?i)(network(?:\s*type)?|mode)[^A-Za-z0-9]{0,12}(LTE|4G|5G|3G|WCDMA|TD-?LTE)");
        if (mNet.Success) sig.Note = "شبکه: " + mNet.Groups[2].Value.ToUpperInvariant();

        var mIsp = Regex.Match(body, @"(?i)(operator|provider|isp|carrier)[^A-Za-z0-9\u0600-\u06FF]{0,16}([A-Za-z\u0600-\u06FF][\w\s\-\.]{2,30})");
        if (mIsp.Success)
        {
            string isp = mIsp.Groups[2].Value.Trim();
            sig.Ssid = isp;
            sig.Note = (sig.Note.Length > 0 ? sig.Note + " · " : "") + "اپراتور: " + isp;
        }

        if (dbm is not double.NaN && !double.IsNaN(dbm) && (dbm > -140 && dbm < -20))
        {
            sig.RssiDbm = dbm;
            if (pct < 0) pct = DbmToPercentLte(dbm);
        }
        if (pct >= 0) sig.SignalPct = Math.Clamp(pct, 0, 100);
        if (sig.SignalPct < 0 && sig.Note.Length == 0) sig.Note = "سیگنال در صفحه‌ی مودم پیدا نشد";

        await Task.CompletedTask;
        return sig;
    }

    /// <summary>RSRP (dBm) → درصد تقریبی؛ −۶۵ عالی، −۱۰۵ بد</summary>
    public static int DbmToPercentLte(double rsrp)
    {
        double pct = (rsrp + 115) / 50.0 * 100.0;   // −115..−65 → 0..100
        return (int)Math.Round(Math.Clamp(pct, 0, 100));
    }

    // ────────────────────────── اجرای فرمان ──────────────────────────

    private static async Task<string> RunProcessAsync(string file, string args, int timeoutMs, CancellationToken ct)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo(file, args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = System.Diagnostics.Process.Start(psi);
            if (p == null) return "";
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            string output = await p.StandardOutput.ReadToEndAsync(cts.Token);
            try { await p.WaitForExitAsync(cts.Token); } catch { try { p.Kill(true); } catch { } }
            return output;
        }
        catch { return ""; }
    }

    private static string? Match(string text, string pattern)
    {
        var m = Regex.Match(text, pattern, RegexOptions.Multiline);
        return m.Success ? m.Groups[1].Value : null;
    }

    private static int? ParseInt(string? s) => int.TryParse(s?.Trim(), out int v) ? v : null;
}
