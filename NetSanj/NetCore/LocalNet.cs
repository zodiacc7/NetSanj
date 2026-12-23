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
public static partial class LocalNet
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
        string host, int port, int timeoutMs = 1500, CancellationToken ct = default, string? customUrl = null,
        string user = "", string pass = "")
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        string target = customUrl ?? $"http://{host}:{port}/";

        // ── بند ۴.۱، ۴.۲ و ۴.۶ گزارش چهارم: اعتبارسنجی مقصد «پیش از ساخت درخواست» ──
        // فقط http/https + میزبان خصوصی/لینک‌لوکال + بررسی DNS (ضد rebinding). اگر مقصد تأیید نشود،
        // هیچ درخواستی ساخته نمی‌شود و هدر Basic Authorization هم هرگز به مقصد تأییدنشده نمی‌رود.
        if (!Uri.TryCreate(target, UriKind.Absolute, out var targetUri))
            return (false, -1, 0, "", "آدرس صفحه‌ی مودم نامعتبر است");
        var allowed = await ModemHttpTransport.ValidateTargetAsync(targetUri, ModemHttpTransport.LegacyAllowLoopback, ct);
        if (!allowed.ok)
            return (false, -1, 0, "", "مقصد مجاز نیست — " + allowed.reason);
        try
        {
            // لایه‌ی یکپارچه‌ی HTTP مودم (گزارش جدید — ایراد ۲): بدون پروکسی، بدون Redirect خودکار
            // (ریدایرکت به لاگین هم نشانه‌ی زنده بودن است و دنبال نمی‌شود — هدرها/کوکی به مبدأ دیگر نمی‌روند)،
            // و TLS خودامضای مودم‌های خصوصی فقط در همین لایه پذیرفته می‌شود.
            using var handler = ModemHttpTransport.NewHandler(null, timeoutMs);
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds(timeoutMs) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("NetSanj/2.0");
            if (!string.IsNullOrEmpty(user))
            // احراز هویت فقط پس از تأیید مقصد (همین بالا) ساخته می‌شود
                http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
                    "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + pass)));

            using var req = new HttpRequestMessage(HttpMethod.Get, targetUri);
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
        catch (HttpRequestException ex) when (ex.InnerException is ModemTargetPolicyException policyEx)
        {
            // نگهبان مقصد در لحظه‌ی اتصال رد کرد (لایه‌ی دوم دفاعی) — پیام دقیق سیاست، بدون هیچ رمز/توکنی
            return (false, -1, 0, "", "مقصد مجاز نیست — " + policyEx.Message);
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
                    string? radio = Match(netsh, @"^\s*Radio type\s*:\s*(.+)$");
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
                    if (radio != null) sig.Source = "netsh (" + radio.Trim() + ")";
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
    /// خواندن وضعیت رادیویی مودم از صفحه‌ی مدیریتش.
    ///
    /// مودم‌های TD-LTE چند دسته‌اند:
    ///   • صفحه‌ی HTML با متن «Signal Strength: 72%» یا «RSRP: -92 dBm» (TP-Link/MIFI)
    ///   • APIهای JSON روی همان صفحه (Huawei: /api/device/signal، ZTE: goform/goform_get_cmd_process)
    ///   • صفحه‌ی لاگین (401) → نمی‌شود خواند
    /// اگر پارامتر یا مسیر API توسط کاربر در تنظیمات داده شود، همان اول امتحان می‌شود.
    /// </summary>
    public static async Task<(LinkSignal signal, ModemStats stats)> ReadModemAsync(
        string modemIp, int port, string user, string pass, string? customPath,
        int timeoutMs, bool httpsFirst = true, CancellationToken ct = default)
    {
        var sig = new LinkSignal { Enabled = true, Kind = "Lte", Source = "modem" };
        var stats = new ModemStats();

        // ۰) درایور اختصاصی MCI LT643 (EG3013TW / GDM7243QT) — CGI+XML با نشست لاگین
        //    اگر مودم از این خانواده باشد، پاسخِ دارای دلیل برمی‌گردد (حتی وقتی چیزی خوانده نشد).
        if (string.IsNullOrWhiteSpace(customPath))
        {
            var mci = await ReadMciAsync(modemIp, port, user, pass, timeoutMs, ct, httpsFirst);
            if (mci is { } m && (m.stats.MciDetected || m.signal.SignalPct >= 0 || m.stats.Readable))
                return m;      // MCI است → نتیجه را (با دلیل موفقیت/شکست) برگردان
        }
        var mciDiag = Diag;

        // ۰.۵) مسیر API اختصاصی (اگر کاربر داده باشد) — دقیق‌ترین حالت
        if (!string.IsNullOrWhiteSpace(customPath))
        {
            var apiRes = await GetJsonAsync(modemIp, port, customPath, user, pass, timeoutMs, ct);
            if (apiRes.ok)
            {
                stats.Readable = true;
                stats.Uplink = "API";
                ParseRadioText(apiRes.body, sig);
                if (sig.SignalPct < 0 && !double.IsNaN(sig.Rsrp)) sig.SignalPct = RsrpToPercent(sig.Rsrp);
                return (sig, stats);
            }
        }

        // ۱) APIهای شناخته‌شده (Huawei و ZTE) — بدون نیاز به HTML صفحه
        var knownProbes = new (string Path, string Vendor)[]
        {
            ("/api/device/signal", "Huawei"),                                   // Huawei
            ("/goform/goform_get_cmd_process?cmd=Z5g_SINR,Z5g_RSRP,Z5g_RSRQ,network_type,network_provider&multi_data=1", "ZTE"), // ZTE
            ("/cgi-bin/luci/api/modem/status", ""),                             // OpenWrt/LuCI (ماژول مودم)
        };
        foreach (var (probe, probeVendor) in knownProbes)
        {
            var r = await GetJsonAsync(modemIp, port, probe, user, pass, timeoutMs, ct);
            if (!r.ok || r.body.Length < 8) continue;
            if (!HasRadioData(r.body)) continue;

            stats.Readable = true;
            stats.Uplink = "LTE";
            if (probeVendor.Length > 0 && stats.Vendor.Length == 0) stats.Vendor = probeVendor;   // برای تشخیص خودکار پروفایل
            stats.Note = "خوانده‌شده از API مودم";
            ParseRadioText(r.body, sig);
            if (sig.SignalPct < 0 && !double.IsNaN(sig.Rsrp)) sig.SignalPct = RsrpToPercent(sig.Rsrp);
            if (sig.SignalPct < 0 && sig.Bars >= 0) sig.SignalPct = sig.Bars * 20;
            return (sig, stats);
        }

        // ۲) صفحه‌ی پشتیبانی/وضعیت (HTML) — رایج‌ترین حالت مودم‌های TD-LTE ایران
        foreach (var path in new[]
                 {
                     "/", "/status.html", "/index.html", "/html/status.html", "/cgi-bin/luci", "/cgi-bin/home",
                 })
        {
            var page = await ProbePageAsync(modemIp, port, timeoutMs, ct, $"http://{modemIp}:{port}{path}", user, pass);
            if (!page.ok) continue;

            bool isLogin = page.code is 401 or 403 ||
                           Regex.IsMatch(page.text, @"(?i)type\s*=\s*[""']?password|<input[^>]+password", RegexOptions.None, TimeSpan.FromMilliseconds(300));
            if (isLogin && !HasRadioData(page.text))
            {
                stats.LoginRequired = true;
                stats.Note = "صفحه‌ی مودم رمز می‌خواهد؛ سیگنال از خود مودم خوانده نشد";
                sig.Note = stats.Note;
                return (sig, stats);
            }

            stats.Readable = true;
            ParseRadioText(page.text, sig);
            ParseModemInfoText(page.text, stats);
            stats.Uplink = sig.NetworkType.Length > 0 ? sig.NetworkType : (stats.Uplink.Length > 0 ? stats.Uplink : "LTE");
            sig.Source = "modem page";
            if (sig.SignalPct < 0 && !double.IsNaN(sig.Rsrp)) sig.SignalPct = RsrpToPercent(sig.Rsrp);
            if (sig.SignalPct < 0 && sig.Bars >= 0) sig.SignalPct = sig.Bars * 20;
            if (sig.SignalPct < 0 && sig.Note.Length == 0) sig.Note = "سیگنال در صفحه پیدا نشد";
            return (sig, stats);
        }

        stats.Note = "صفحه‌ی مدیریت مودم در دسترس نبود";
        // دلیل واقعیِ تلاش‌ها را از دست نده: کاربر باید بداند چرا «هیچ اتفاقی» نیفتاد
        if (mciDiag != null && mciDiag.Summary.Length > 0)
            stats.Note = mciDiag.Summary;
        else
            stats.Note = "به مودم نرسیدیم — آدرس و پورت را در تنظیمات بررسی کنید";
        stats.Diagnostic = mciDiag;
        sig.Note = stats.Note;
        return (sig, stats);
    }

    /// <summary>برچسب فارسی/انگلیسیِ کیفیت (برای لاگ و تست)</summary>
    public static string QualityLabel(LinkSignal s) => QualityOf(s) switch
    {
        RadioQuality.Excellent => "عالی",
        RadioQuality.Good => "خوب",
        RadioQuality.Fair => "متوسط",
        RadioQuality.Poor => "ضعیف",
        RadioQuality.Bad => "بسیار ضعیف",
        _ => ""
    };

    /// <summary>نام خوانا برای باند LTE/NR — برای نمایش کنار عدد باند</summary>
    public static string BandLabel(int band) => band switch
    {
        1 => "B1 · 2100 MHz",
        3 => "B3 · 1800 MHz",
        5 => "B5 · 850 MHz",
        7 => "B7 · 2600 MHz",
        8 => "B8 · 900 MHz",
        20 => "B20 · 800 MHz",
        28 => "B28 · 700 MHz",
        38 => "B38 · 2600 TDD",
        40 => "B40 · 2300 TDD",
        41 => "B41 · 2500 TDD",
        42 => "B42 · 3500 TDD",
        43 => "B43 · 3700 TDD",
        78 => "n78 · 3500 MHz",
        _ => band > 0 ? "B" + band : ""
    };

    /// <summary>آیا متن/JSON حداقل یک نشانه‌ی داده‌ی رادیویی دارد؟ (تا صفحه‌های بی‌ربط را رد کنیم)</summary>
    public static bool HasRadioData(string body) =>
        Regex.IsMatch(body, @"(?i)(rsrp|rsrq|sinr|rssi|signal_strength|signalstrength|csq|ssi|cqi|lte_|nr5g)");

    /// <summary>RSRP (dBm) → درصد تقریبی؛ −۶۵ عالی، −۱۰۵ بد (عمومی‌تر از DbmToPercentLte برای LTE)</summary>
    public static int RsrpToPercent(double rsrp) =>
        (int)Math.Round(Math.Clamp((rsrp + 120) / 50.0 * 100.0, 0, 100));   // −۱۲۰..−۷۰ → ۰..۱۰۰

    /// <summary>کیفیت سیگنال LTE به زبان آدمیزاد: عالی/خوب/متوسط/ضعیف/بسیار ضعیف</summary>
    public enum RadioQuality { Unknown, Excellent, Good, Fair, Poor, Bad }

    public static RadioQuality QualityOf(LinkSignal s)
    {
        // ابتدا RSRP (معیار اصلی LTE)، بعد درصد، بعد نوارهای مودم
        double rsrp = !double.IsNaN(s.Rsrp) ? s.Rsrp : s.RssiDbm;
        if (!double.IsNaN(rsrp) && rsrp < 0)
            return rsrp >= -80 ? RadioQuality.Excellent
                 : rsrp >= -90 ? RadioQuality.Good
                 : rsrp >= -100 ? RadioQuality.Fair
                 : rsrp >= -110 ? RadioQuality.Poor
                 : RadioQuality.Bad;

        if (s.SignalPct >= 0)
            return s.SignalPct >= 80 ? RadioQuality.Excellent
                 : s.SignalPct >= 60 ? RadioQuality.Good
                 : s.SignalPct >= 40 ? RadioQuality.Fair
                 : s.SignalPct >= 20 ? RadioQuality.Poor
                 : RadioQuality.Bad;

        return RadioQuality.Unknown;
    }

    /// <summary>
    /// پارس تمام معیارهای رادیویی از یک متن (HTML یا JSON). به حروف بزرگ/کوچک و جداکننده‌ها insensitive است.
    /// نمونه‌های پوشش‌داده‌شده: Huawei (`rsrp=-92dBm`)، ZTE (`Z5g_RSRP`)، MIFI (`Signal Strength: 72%`)،
    /// صفحه‌های HTML فارسی/انگلیسی مودم‌های TD-LTE، و JSONهای تخت.
    /// </summary>
    public static void ParseRadioText(string body, LinkSignal sig)
    {
        if (string.IsNullOrEmpty(body)) return;

        double Num(string pattern, int group = 1)
        {
            var m = Regex.Match(body, pattern, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(400));
            if (!m.Success) return double.NaN;
            return double.TryParse(m.Groups[group].Value, System.Globalization.NumberStyles.Float | System.Globalization.NumberStyles.AllowLeadingSign,
                System.Globalization.CultureInfo.InvariantCulture, out double v) ? v : double.NaN;
        }

        // ── درصد / نوار ──
        double pct = Num(@"(?:signal(?:[ _]?strength)?|csq|bars|signal_pct)[^0-9%]{0,20}(\d{1,3})\s*%");
        if (pct >= 0 && pct <= 100) sig.SignalPct = (int)pct;

        // ── RSRP ──
        double rsrp = Num(@"(?:rsrp|rsrp_dbm|lte_rsrp)[^\-0-9]{0,24}(-?\d{2,3})");
        if (double.IsNaN(rsrp)) rsrp = Num(@"""(?:rsrp|Z5g_RSRP)""\s*:\s*""?(-?\d{2,3})");
        if (!double.IsNaN(rsrp) && rsrp > -160 && rsrp < 0) sig.Rsrp = rsrp;

        // ── RSRQ ──
        double rsrq = Num(@"(?:rsrq|rsrq_db|lte_rsrq)[^\-0-9]{0,24}(-?\d{1,2}(?:\.\d)?)");
        if (!double.IsNaN(rsrq) && rsrq > -30 && rsrq < 0) sig.Rsrq = rsrq;

        // ── SINR ──
        double sinr = Num(@"(?:sinr|sinr_db|lte_sinr)[^\-0-9]{0,24}(-?\d{1,2}(?:\.\d)?)");
        if (!double.IsNaN(sinr) && sinr > -20 && sinr < 40) sig.Sinr = sinr;

        // ── RSSI / dBm عمومی (فقط اگر RSRP نبود) ──
        if (double.IsNaN(sig.Rsrp))
        {
            double rssi = Num(@"(?:rssi|rssi_dbm|signal_dbm)[^\-0-9]{0,24}(-?\d{2,3})");
            if (!double.IsNaN(rssi) && rssi > -140 && rssi < -20) sig.RssiDbm = rssi;
        }
        else sig.RssiDbm = sig.Rsrp;

        // ── نوار سیگنال (bars) ──
        double bars = Num(@"(?:bars|signal_bars|rssi_level)[^0-9""]{0,16}""?(\d)""?");
        if (!double.IsNaN(bars) && bars >= 0 && bars <= 5) sig.Bars = (int)bars;

        // ── باند ──
        double band = Num(@"(?:band|freq_band|nr_band|lte_band)[^0-9]{0,12}(\d{1,3})");
        if (!double.IsNaN(band) && band is > 0 and < 300) sig.Band = (int)band;

        // ── نوع شبکه ──
        var mNet = Regex.Match(body, @"(?:network(?:[ _]?type)?|mode|net_type)""?\s*[:=]\s*""?([A-Za-z0-9\-]{2,12})",
            RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(300));
        string net = mNet.Success ? mNet.Groups[1].Value.ToUpperInvariant() : "";
        foreach (var cand in new[] { "NR5G", "5G", "LTE", "4G", "TD-LTE", "TDD", "WCDMA", "3G" })
            if (net.Contains(cand)) { sig.NetworkType = cand == "NR5G" ? "5G" : cand; break; }
        if (sig.NetworkType.Length == 0)
        {
            var mLte = Regex.Match(body, @"(?i)\b(td-?lte|lte|4g|5g|nr5g)\b");
            if (mLte.Success) sig.NetworkType = mLte.Groups[1].Value.ToUpperInvariant();
        }

        // ── اپراتور ──
        var mIsp = Regex.Match(body, @"(?:operator|provider|isp|carrier|spn|plmn_name)""?\s*[:=]\s*""?([A-Za-z\u0600-\u06FF][\w\s\-\.]{1,30})",
            RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(300));
        if (mIsp.Success)
        {
            string isp = CleanValue(mIsp.Groups[1].Value);
            if (isp.Length >= 2)
            {
                sig.Operator = isp;
                if (sig.Ssid.Length == 0) sig.Ssid = isp;
            }
        }

        // درصد نهایی از RSRP اگر درصد نداشتیم
        if (sig.SignalPct < 0 && !double.IsNaN(sig.Rsrp)) sig.SignalPct = RsrpToPercent(sig.Rsrp);
        if (sig.SignalPct < 0 && sig.Bars >= 0) sig.SignalPct = sig.Bars * 20;
    }

    /// <summary>مدل/فریمور/آپ‌تایم/تعداد دستگاه‌ها/آی‌پی WAN را از صفحه‌ی مودم می‌خواند (اگر موجود باشد)</summary>
    public static void ParseModemInfoText(string body, ModemStats stats)
    {
        if (string.IsNullOrEmpty(body)) return;

        // دو قالب رایج: «Label: value» و جدول HTML «<td>Label</td><td>value</td>»
        string Grab(string labelPattern, string valuePattern)
        {
            var direct = Regex.Match(body, $@"(?:{labelPattern})\s*[:=]\s*""?({valuePattern})",
                RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(300));
            if (direct.Success) return CleanValue(direct.Groups[1].Value);

            var table = Regex.Match(body, $@"(?:{labelPattern})\s*<\s*/\s*(?:td|th|div|span|b|strong)\s*>\s*(?:<[^>]*>\s*){{0,3}}({valuePattern})",
                RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(300));
            return table.Success ? CleanValue(table.Groups[1].Value) : "";
        }

        stats.Model = Grab(@"device[ _]?name|model[ _]?name|product[ _]?name|model", @"[A-Za-z0-9 _.\-]{2,40}");
        stats.Firmware = Grab(@"firmware(?:[ _]?version)?|software[ _]?version|fw[ _]?version", @"[A-Za-z0-9 _.\-]{2,40}");
        stats.Uptime = Grab(@"uptime|system[ _]?uptime|running[ _]?time", @"[0-9A-Za-z:. ]{2,30}");
        stats.WanIp = Grab(@"wan[ _]?ip(?:addr(?:ess)?)?|ip_address", @"(?:\d{1,3}\.){3}\d{1,3}");
        stats.Dns = Grab(@"dns[ _]?server(?:[ _]?1)?", @"(?:\d{1,3}\.){3}\d{1,3}");
        string dev = Grab(@"connected[ _]?devices|clients[ _]?count|num[ _]?of[ _]?clients|wlan[ _]?num|device[ _]?count", @"\d{1,3}");
        if (int.TryParse(dev, out int n) && n >= 0) stats.ConnectedDevices = n;
    }

    /// <summary>حذف کاراکترهای اضافه از ابتدا/انتهای مقدارِ استخراج‌شده از HTML/JSON</summary>
    internal static string CleanValue(string v)
    {
        char[] junk = { '"', '\'', ' ', '\t', '\r', '\n', ',', ';', '}', ']', '>', '<' };
        return v.Trim().Trim(junk);
    }

    private static async Task<(bool ok, string body, int code)> GetJsonAsync(
        string host, int port, string path, string user, string pass, int timeoutMs, CancellationToken ct)
    {
        var page = await ProbePageAsync(host, port, timeoutMs * 2, ct, $"http://{host}:{port}{path}", user, pass);
        return (page.ok, page.text, page.code);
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
