using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Xml.Linq;

namespace NetSanj;

/// <summary>
/// درایور اختصاصی مودم <b>MCI LT643</b> (کد محصول EG3013TW، چیپست GCT GDM7243QT، فریم‌ور B7243QT 3.1.4).
///
/// این دستگاه REST/JSON ندارد؛ همه‌ی APIها به شکل
///   <c>GET /cgi-bin/&lt;name&gt;.cgi?Command=&lt;Command&gt;</c>  → XML
///   <c>POST /cgi-bin/&lt;name&gt;.cgi</c> با بدنه‌ی <c>Command=…</c> + هدر <c>X-Stok</c>
/// هستند و پیش‌نیازشان یک نشست لاگین است:
///   ۱) <c>login.cgi?Command=getLoginStok</c> → login_stok
///   ۲) <c>login.cgi</c> با <c>setUserCheck</c>
///   ۳) <c>login.cgi</c> با <c>setLOGINvalue</c>
///   ۴) <c>maintenance.cgi?Command=getSessinStok</c> → sess_stok (برای POSTها: هدر X-Stok)
///
/// نکته‌ی امنیتیِ فریم‌ور: در این بیلد <c>RSA.encryptByDefaultKey</c> هویت است، پس رمز <b>متن ساده</b> می‌رود؛
/// اگر پورت ۸۰ باشد در یادداشت هشدار می‌دهیم که ۴۴۳ بهتر است.
///
/// قفل حساب: بعد از ۳ تلاش ناموفق، مودم ۳ دقیقه قفل می‌کند. پس تلاش ورود را کش و محدود می‌کنیم
/// (<see cref="LockoutCooldown"/> ثانیه صبر بعد از هر شکست).
/// </summary>
public static partial class LocalNet
{
    public static readonly TimeSpan MciSessionTtl = TimeSpan.FromMinutes(8);
    public static readonly TimeSpan LockoutCooldown = TimeSpan.FromMinutes(5);

    private sealed class MciContext : IDisposable
    {
        public string Key = "";
        public string Base = "";
        public HttpClient Http = null!;
        public CookieContainer Jar = null!;
        public string Stok = "";
        public DateTime Born = DateTime.Now;
        public bool LoggedIn;
        public void Dispose() => Http.Dispose();
    }

    private static readonly object MciLock = new();
    private static MciContext? _mci;
    private static DateTime _mciLockedUntil = DateTime.MinValue;
    private static string _mciLockedKey = "";
    private static string _mciLastNote = "";

    /// <summary>آخرین پیام وضعیت درایور MCI (برای نمایش در رابط کاربری)</summary>
    public static string MciNote { get { lock (MciLock) return _mciLastNote; } }

    /// <summary>نشست کش‌شده را دور می‌ریزد (مثلاً وقتی کاربر رمز را عوض می‌کند)</summary>
    public static void ResetMci()
    {
        lock (MciLock)
        {
            _mci?.Dispose();
            _mci = null;
            _mciLockedUntil = DateTime.MinValue;
            _mciLockedKey = "";
            _mciLastNote = "";
        }
    }

    // ─────────────────────────── HTTP ───────────────────────────

    private static HttpClient NewClient(CookieContainer jar, int timeoutMs)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,                      // هرگز از فیلترشکن رد نشود
            AllowAutoRedirect = true,
            CookieContainer = jar,
            ConnectTimeout = TimeSpan.FromMilliseconds(Math.Max(400, timeoutMs)),
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        };
        // گواهی مودم self-signed است — فقط برای همین اتصال محلی می‌پذیریم
        handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;

        var http = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = TimeSpan.FromMilliseconds(Math.Max(800, timeoutMs))
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("NetSanj/1.5");
        http.DefaultRequestHeaders.Accept.ParseAdd("text/xml, text/html, */*");
        return http;
    }

    private static async Task<(bool ok, string body, int code, string err)> SendAsync(
        HttpClient http, HttpMethod method, string url, string? form, string stok, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(method, url);
            if (form != null)
                req.Content = new StringContent(form, Encoding.UTF8, "application/x-www-form-urlencoded");
            if (!string.IsNullOrEmpty(stok))
                req.Headers.TryAddWithoutValidation("X-Stok", stok);

            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct);
            string body = await resp.Content.ReadAsStringAsync(ct);
            return (true, body, (int)resp.StatusCode, "");
        }
        catch (OperationCanceledException) { return (false, "", 0, "تایم‌اوت"); }
        catch (HttpRequestException ex) { return (false, "", 0, ex.GetType().Name); }
        catch (Exception ex) { return (false, "", 0, ex.GetType().Name); }
    }

    /// <summary>آیا پاسخ، XML مودم است؟ (ریشه‌ی <c>&lt;xml&gt;</c> یا تگ موردانتظار)</summary>
    public static bool LooksLikeMciXml(string body, string rootTag) =>
        !string.IsNullOrEmpty(body) && body.Length > 8 &&
        (body.Contains("<" + rootTag, StringComparison.OrdinalIgnoreCase) ||
         (body.Contains("<xml", StringComparison.OrdinalIgnoreCase) && body.Contains("</xml>", StringComparison.OrdinalIgnoreCase)));

    // ─────────────────────────── خواندن مقدارها ───────────────────────────

    private static readonly string[] NoneTokens = { "", "none", "null", "n/a", "na", "-", "--", "0x0" };

    /// <summary>مقدار یک تگ را از XML می‌خواند (بی‌توجه به تودرتویی/حروف بزرگ و کوچک).</summary>
    public static string MciValue(string xml, params string[] names)
    {
        if (string.IsNullOrEmpty(xml)) return "";
        XDocument doc;
        try { doc = XDocument.Parse(xml, LoadOptions.None); }
        catch { return MciValueByRegex(xml, names); }

        foreach (var name in names)
        {
            var el = doc.Descendants().FirstOrDefault(e =>
                string.Equals(e.Name.LocalName, name, StringComparison.OrdinalIgnoreCase));
            if (el != null)
            {
                string v = el.Value.Trim();
                if (!NoneTokens.Contains(v.ToLowerInvariant())) return v;
            }
            // حالت صفت: <x interrsrp="-92"/> یا <item name="interrsrp" value="-92"/>
            var attr = doc.Descendants().Attributes().FirstOrDefault(a =>
                string.Equals(a.Name.LocalName, name, StringComparison.OrdinalIgnoreCase));
            if (attr != null && !NoneTokens.Contains(attr.Value.Trim().ToLowerInvariant())) return attr.Value.Trim();

            var named = doc.Descendants().FirstOrDefault(e =>
            {
                var n = e.Attribute("name")?.Value;
                return n != null && string.Equals(n, name, StringComparison.OrdinalIgnoreCase);
            });
            if (named != null)
            {
                string v = named.Attribute("value")?.Value ?? named.Value.Trim();
                if (!NoneTokens.Contains(v.Trim().ToLowerInvariant())) return v.Trim();
            }
        }
        return "";
    }

    private static string MciValueByRegex(string xml, string[] names)
    {
        foreach (var n in names)
        {
            var m = System.Text.RegularExpressions.Regex.Match(xml,
                $@"<{n}(?:\s[^>]*)?>\s*([^<]*?)\s*</{n}>",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase,
                TimeSpan.FromMilliseconds(300));
            if (m.Success)
            {
                string v = m.Groups[1].Value.Trim();
                if (!NoneTokens.Contains(v.ToLowerInvariant())) return v;
            }
        }
        return "";
    }

    /// <summary>عدد از مقدار XML؛ «NONE»/«-»/خالی → NaN (نه صفر!).</summary>
    public static double MciNum(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return double.NaN;
        // منفیِ یونیکد (U+2212) که در HTML مودم‌های چینی/فارسی دیده می‌شود
        var s = raw.Trim().Replace((char)0x2212, '-').Replace((char)0x2013, '-').Replace((char)0x2014, '-');
        int i = 0;
        while (i < s.Length && !(char.IsDigit(s[i]) || s[i] == '-' || s[i] == '+' || s[i] == '.')) i++;
        int j = i;
        while (j < s.Length && (char.IsDigit(s[j]) || s[j] is '-' or '+' or '.')) j++;
        if (j <= i) return double.NaN;
        return double.TryParse(s[i..j], NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : double.NaN;
    }

    /// <summary>PLMN (مثل 432-11 یا 43211) → نام اپراتور</summary>
    public static string MciOperator(string plmn)
    {
        if (string.IsNullOrWhiteSpace(plmn)) return "";
        var digits = new string(plmn.Where(char.IsDigit).ToArray());
        if (digits.Length < 5) return plmn.Trim();
        string mcc = digits[..3];
        string mnc = digits[3..];
        if (mnc.Length > 2) mnc = mnc[..2];      // بعضی مودم‌ها ۶ رقم می‌دهند
        return (mcc + "-" + mnc) switch
        {
            "432-11" => "MCI (همراه اول)",
            "432-19" => "MTCE (ایرانسل TDD)",
            "432-20" => "RighTel (رایتل)",
            "432-35" => "Irancell (ایرانسل)",
            "432-32" => "TKC (تالیا)",
            "432-14" => "KIF (کیش)",
            "432-70" => "TCI (مخابرات)",
            "310-260" => "T-Mobile",
            "262-01" => "Telekom",
            _ => plmn.Trim()
        };
    }

    /// <summary>فرکانس دان‌لینک (MHz) → شماره‌ی باند LTE (وقتی مودم باند را عددی نمی‌دهد)</summary>
    public static int MciBandFromFrequency(double mhz) => mhz switch
    {
        >= 3400 and <= 3800 => 42,
        >= 2500 and <= 2700 => 41,
        >= 2300 and <= 2400 => 40,
        >= 2100 and <= 2170 => 1,
        >= 1800 and <= 1880 => 3,
        >= 850 and <= 900 => 8,
        >= 790 and <= 862 => 20,
        >= 700 and <= 800 => 28,
        _ => -1
    };

    private static int MciBarsFromLevel(int level) =>
        level < 0 ? -1 : Math.Clamp((int)Math.Round(level * 5.0 / 7.0), 0, 5);

    // ─────────────────────────── پارس‌ها ───────────────────────────

    /// <summary><c>wirelessstatus.cgi?Command=GetWireless</c> — منبع اصلی RSRP/RSRQ/SINR/باند/PLMN</summary>
    public static void ParseMciWireless(string xml, LinkSignal sig, ModemStats stats)
    {
        if (string.IsNullOrEmpty(xml)) return;

        double rsrp = MciNum(MciValue(xml, "interrsrp", "rsrp"));
        double rsrq = MciNum(MciValue(xml, "interrsrq", "rsrq"));
        double rssi = MciNum(MciValue(xml, "interrssi", "rssi"));
        double sinr = MciNum(MciValue(xml, "intersinr", "sinr"));
        double cinr = MciNum(MciValue(xml, "intercinr", "cinr"));
        double cqi = MciNum(MciValue(xml, "intercqi", "cqi"));
        double freq = MciNum(MciValue(xml, "interFrequency", "dlfreq"));
        double ulFreq = MciNum(MciValue(xml, "interULFrequency"));
        double bw = MciNum(MciValue(xml, "interBandwidth", "bandwidth"));
        double level = MciNum(MciValue(xml, "SigalData", "SignalData", "signal_level"));
        string bandRaw = MciValue(xml, "interBand", "band");

        if (!double.IsNaN(rsrp) && rsrp < 0 && rsrp > -160) sig.Rsrp = rsrp;
        if (!double.IsNaN(rsrq) && rsrq < 0 && rsrq > -30) sig.Rsrq = rsrq;
        if (!double.IsNaN(sinr) && sinr > -20 && sinr < 40) sig.Sinr = sinr;
        if (!double.IsNaN(rssi) && rssi < 0 && rssi > -140) sig.RssiDbm = rssi;
        else if (!double.IsNaN(sig.Rsrp)) sig.RssiDbm = sig.Rsrp;

        // باند: عدد مستقیم، وگرنه از فرکانس
        int band = -1;
        var bandDigits = MciNum(bandRaw);
        if (!double.IsNaN(bandDigits) && bandDigits is > 0 and < 300) band = (int)bandDigits;
        else if (!double.IsNaN(freq) && freq > 100) band = MciBandFromFrequency(freq);
        if (band > 0) sig.Band = band;

        if (!double.IsNaN(level) && level >= 0 && level <= 7)
        {
            sig.Bars = MciBarsFromLevel((int)level);
            stats.SignalLevel = (int)level;
        }

        string plmn = MciValue(xml, "interPLMN", "plmn");
        if (plmn.Length > 0)
        {
            sig.Operator = MciOperator(plmn);
            stats.Plmn = plmn.Trim();
            if (sig.Ssid.Length == 0) sig.Ssid = sig.Operator;
        }

        string tdd = MciValue(xml, "interTDDFDD", "duplex");
        sig.NetworkType = tdd.Length > 0
            ? (tdd.Contains("FDD", StringComparison.OrdinalIgnoreCase) ? "LTE-FDD" : "TD-LTE")
            : "LTE";

        // جزئیات تکمیلی برای کارت اطلاعات مودم
        stats.Scc = "";
        string sccRsrp = MciValue(xml, "SCC_RSRP");
        string sccPci = MciValue(xml, "SCC_PCI");
        if (sccRsrp.Length > 0)
            stats.Scc = "CA: PCI " + (sccPci.Length > 0 ? sccPci : "?") + " · RSRP " + sccRsrp;

        var extra = new List<string>();
        if (!double.IsNaN(freq) && freq > 0) extra.Add($"DL {freq:0.#} MHz");
        if (!double.IsNaN(bw) && bw > 0) extra.Add($"{bw:0.#} MHz BW");
        if (!double.IsNaN(cqi) && cqi > 0) extra.Add($"CQI {cqi:0}");
        if (!double.IsNaN(cinr) && cinr != 0) extra.Add($"CINR {cinr:0.#}");
        stats.RadioExtra = string.Join(" · ", extra);

        string ue = MciValue(xml, "ue_state");
        if (ue.Length > 0) stats.UeState = ue;

        sig.Source = "MCI LT643 API";
        if (!double.IsNaN(sig.Rsrp) && sig.SignalPct < 0) sig.SignalPct = RsrpToPercent(sig.Rsrp);
        if (sig.Bars >= 0 && sig.SignalPct < 0) sig.SignalPct = sig.Bars * 20;
    }

    /// <summary><c>topicons.cgi?Command=getTopIcons</c> — سطح سیگنال ۰..۷ بدون لاگین</summary>
    public static void ParseMciTopIcons(string xml, LinkSignal sig, ModemStats stats)
    {
        if (string.IsNullOrEmpty(xml)) return;

        double level = MciNum(MciValue(xml, "SigalData", "SignalData"));
        if (!double.IsNaN(level) && level >= 0 && level <= 7)
        {
            stats.SignalLevel = (int)level;
            if (sig.Bars < 0) sig.Bars = MciBarsFromLevel((int)level);
            if (sig.SignalPct < 0) sig.SignalPct = (int)Math.Round(level / 7.0 * 100);
        }

        string lanIp = MciValue(xml, "lan_ip");
        if (lanIp.Length > 0) stats.WanIp = stats.WanIp.Length > 0 ? stats.WanIp : lanIp;

        string lte = MciValue(xml, "lte_status");
        if (lte.Length > 0) stats.Uplink = lte;

        if (MciValue(xml, "NoSimState") is string noSim && noSim is "1" or "true")
            stats.Note = "سیم‌کارت شناسایی نشد";
        else if (MciValue(xml, "PinData") is string pin && pin is "1" or "2")
            stats.Note = "سیم‌کارت قفل است (PIN)";

        sig.Source = sig.Source == "modem" || sig.Source.Length == 0 ? "MCI (topicons)" : sig.Source;
    }

    /// <summary><c>systeminfo.cgi?Command=GetSetting</c> — مدل/فرم‌ور/آپ‌تایم/سریال</summary>
    public static void ParseMciSysInfo(string xml, ModemStats stats)
    {
        if (string.IsNullOrEmpty(xml)) return;

        string model = MciValue(xml, "product_model", "ModelName");
        if (model.Length > 0) stats.Model = model;
        string fw = MciValue(xml, "fw_ver");
        if (fw.Length > 0) stats.Firmware = fw;
        string lteFw = MciValue(xml, "lte_fw");
        if (lteFw.Length > 0) stats.LteFirmware = lteFw;
        string up = MciValue(xml, "uptime");
        if (up.Length > 0) stats.Uptime = up;
        string lteUp = MciValue(xml, "lte_up_time");
        if (lteUp.Length > 0) stats.LteUptime = lteUp;
        string sn = MciValue(xml, "mb_sn");
        if (sn.Length > 0) stats.Serial = sn;
        string imei = MciValue(xml, "imestr");
        if (imei.Length > 0) stats.Imei = imei;
        string bands = MciValue(xml, "NVM_BAND_SUPPORT");
        if (bands.Length > 0) stats.SupportedBands = bands;
        string status = MciValue(xml, "lte_status");
        if (status.Length > 0) stats.UeState = stats.UeState.Length > 0 ? stats.UeState : status;
    }

    /// <summary><c>throughput.cgi?Command=getThroughput</c> — سرعت لحظه‌ای و مجموع از بوت (بایت)</summary>
    public static void ParseMciThroughput(string xml, ModemStats stats)
    {
        if (string.IsNullOrEmpty(xml)) return;
        double dl = MciNum(MciValue(xml, "dl_rate"));
        double ul = MciNum(MciValue(xml, "ul_rate"));
        double rx = MciNum(MciValue(xml, "rxb"));
        double tx = MciNum(MciValue(xml, "txb"));
        if (!double.IsNaN(dl) && dl >= 0) stats.DlRate = dl;
        if (!double.IsNaN(ul) && ul >= 0) stats.UlRate = ul;
        if (!double.IsNaN(rx) && rx >= 0) stats.RxTotal = rx;
        if (!double.IsNaN(tx) && tx >= 0) stats.TxTotal = tx;
    }

    /// <summary><c>net_statistics.cgi?Command=getNetStat</c> — مصرف ۱۲ ماه (GB)؛ آخرین ماه = ماه جاری</summary>
    public static void ParseMciNetStat(string xml, ModemStats stats)
    {
        if (string.IsNullOrEmpty(xml)) return;
        double sum = 0;
        double current = double.NaN;
        bool any = false;
        for (int i = 1; i <= 12; i++)
        {
            double v = MciNum(MciValue(xml, $"total_month_{i}", $"rx_month_{i}"));
            if (double.IsNaN(v)) continue;
            any = true;
            sum += v;
            if (i == 12) current = v;
        }
        if (!any) return;
        stats.MonthGb = double.IsNaN(current) ? sum : current;
        stats.YearGb = sum;
    }

    /// <summary><c>pdn_info.cgi?Command=getPDNInfo</c> — آدرس WAN و DNS</summary>
    public static void ParseMciPdn(string xml, ModemStats stats)
    {
        if (string.IsNullOrEmpty(xml)) return;
        string ip = MciValue(xml, "ipaddr", "getWanIp");
        if (ip.Length > 0 && stats.WanIp.Length == 0) stats.WanIp = ip;
        string d1 = MciValue(xml, "prim_dns", "getDns1");
        string d2 = MciValue(xml, "sec_dns", "getDns2");
        var dns = string.Join(", ", new[] { d1, d2 }.Where(x => x.Length > 0));
        if (dns.Length > 0) stats.Dns = dns;
    }

    // ─────────────────────────── نشست و لاگین ───────────────────────────

    private static async Task<MciContext?> AcquireAsync(
        string host, int port, string user, string pass, int timeoutMs, CancellationToken ct,
        string? preferredBase = null)
    {
        string key = $"{host}:{port}|{user}";
        MciContext? ctx = null;
        lock (MciLock)
        {
            if (_mci is { LoggedIn: true } c && c.Key == key && DateTime.Now - c.Born < MciSessionTtl)
                return c;
            if (_mciLockedKey == key && DateTime.Now < _mciLockedUntil)
                return null;    // در دوره‌ی خنک‌شدن؛ مودم را قفل نمی‌کنیم
        }

        var jar = new CookieContainer();
        var http = NewClient(jar, timeoutMs);
        string scheme = port == 443 ? "https" : "http";
        string baseUrl = preferredBase ?? $"{scheme}://{host}:{port}";
        var altBase = baseUrl.StartsWith("https", StringComparison.Ordinal)
            ? $"http://{host}:{port}"
            : $"https://{host}:443";

        // ۱) توکن لاگین
        var stokRes = await SendAsync(http, HttpMethod.Get,
            $"{baseUrl}/cgi-bin/login.cgi?Command=getLoginStok", null, "", ct);
        string loginStok = MciValue(stokRes.body, "login_stok");
        if (!stokRes.ok || loginStok.Length == 0)
        {
            // شاید پورت/پروتکل دیگری باز است
            baseUrl = altBase;
            stokRes = await SendAsync(http, HttpMethod.Get,
                $"{baseUrl}/cgi-bin/login.cgi?Command=getLoginStok", null, "", ct);
            loginStok = MciValue(stokRes.body, "login_stok");
        }
        if (!stokRes.ok || !stokRes.body.Contains("login_stok", StringComparison.OrdinalIgnoreCase))
        {
            http.Dispose();
            lock (MciLock) { _mciLastNote = "مودم به درخواست ورود جواب نداد: " + (stokRes.err.Length > 0 ? stokRes.err : "پاسخ نامعتبر"); }
            return null;
        }

        string form = "Command=setUserCheck&input_URN=" + Uri.EscapeDataString(user) +
                      "&rand_PWD=" + Uri.EscapeDataString(pass);
        var check = await SendAsync(http, HttpMethod.Post, $"{baseUrl}/cgi-bin/login.cgi", form, loginStok, ct);
        string state = MciValue(check.body, "state");

        // state: 1=OK، 2=کاربر دیگری وارد شده، 3=ادمین وارد است، 4=رمز اشتباه
        if (state is not ("1" or "2" or "3"))
        {
            string why = state switch
            {
                "2" => "کاربر دیگری از صفحه‌ی مودم استفاده می‌کند",
                "3" => "یک ادمین از قبل وارد شده است",
                "4" => "رمز مودم اشتباه است",
                _ => "ورود ناموفق بود"
            };
            http.Dispose();
            lock (MciLock)
            {
                _mciLockedKey = key;
                _mciLockedUntil = DateTime.Now + LockoutCooldown;   // مودم ۳ دقیقه قفل می‌کند؛ ما بیشتر صبر می‌کنیم
                _mciLastNote = why + " — تا ۵ دقیقه دوباره تلاش نمی‌شود";
            }
            return null;
        }

        var login = await SendAsync(http, HttpMethod.Post, $"{baseUrl}/cgi-bin/login.cgi",
            "Command=setLOGINvalue&input_URN=" + Uri.EscapeDataString(user) +
            "&rand_PWD=" + Uri.EscapeDataString(pass), loginStok, ct);
        string finalState = MciValue(login.body, "state");
        if (finalState.Length > 0 && finalState != "1")
        {
            http.Dispose();
            lock (MciLock)
            {
                _mciLockedKey = key;
                _mciLockedUntil = DateTime.Now + LockoutCooldown;
                _mciLastNote = "ورود رد شد (state=" + finalState + ") — تا ۵ دقیقه دوباره تلاش نمی‌شود";
            }
            return null;
        }

        // ۴) توکن نشست برای POSTها
        var sess = await SendAsync(http, HttpMethod.Get,
            $"{baseUrl}/cgi-bin/maintenance.cgi?Command=getSessinStok", null, "", ct);
        string sessStok = MciValue(sess.body, "sess_stok");

        ctx = new MciContext
        {
            Key = key,
            Base = baseUrl,
            Http = http,
            Jar = jar,
            Stok = sessStok,
            LoggedIn = true
        };
        lock (MciLock)
        {
            _mci?.Dispose();
            _mci = ctx;
            _mciLastNote = "";
        }
        return ctx;
    }

    /// <summary>
    /// تشخیص + خواندن از مودم MCI. اگر دستگاه MCI نباشد <c>null</c> برمی‌گرداند تا مسیرهای عمومی امتحان شوند.
    /// بدون رمز، فقط سطح سیگنال (۰..۷) از topicons خوانده می‌شود — برای همین توکن نیاز نیست.
    /// </summary>
    public static async Task<(LinkSignal signal, ModemStats stats)?> ReadMciAsync(
        string host, int port, string user, string pass, int timeoutMs, CancellationToken ct = default,
        bool httpsFirst = true)
    {
        var stats = new ModemStats { MciDetected = true };
        var sig = new LinkSignal { Enabled = true, Kind = "Lte", Source = "MCI" };

        // ── تشخیص با topicons (بدون احراز هویت) ──
        // اگر رمز داریم، HTTPS را اول امتحان می‌کنیم: در این فریم‌ور رمز متن ساده می‌رود.
        bool wantHttps = httpsFirst && !string.IsNullOrEmpty(pass);
        string scheme = port == 443 || wantHttps ? "https" : "http";
        int usePort = port;
        if (wantHttps) usePort = 443;
        string baseUrl = $"{scheme}://{host}:{usePort}";
        using (var probeHttp = NewClient(new CookieContainer(), timeoutMs))
        {
            var top = await SendAsync(probeHttp, HttpMethod.Get,
                $"{baseUrl}/cgi-bin/topicons.cgi?Command=getTopIcons", null, "", ct);

            // اگر HTTPS جواب نداد، HTTP را امتحان کن (و برعکس)
            if (!(top.ok && LooksLikeMciXml(top.body, "topIcons")))
            {
                string altBase = wantHttps ? $"http://{host}:{port}" : $"https://{host}:443";
                var t2 = await SendAsync(probeHttp, HttpMethod.Get,
                    $"{altBase}/cgi-bin/topicons.cgi?Command=getTopIcons", null, "", ct);
                if (t2.ok && LooksLikeMciXml(t2.body, "topIcons")) { top = t2; baseUrl = altBase; }
            }

            if (!top.ok || !LooksLikeMciXml(top.body, "topIcons"))
                return null;     // MCI نیست

            stats.Scheme = baseUrl.StartsWith("https", StringComparison.Ordinal) ? "https" : "http";
            ParseMciTopIcons(top.body, sig, stats);
            stats.Readable = true;
            stats.Note = "مودم MCI LT643 شناسایی شد";
        }

        // ── بدون رمز: همان سطح سیگنال کافی است ──
        if (string.IsNullOrEmpty(user) || string.IsNullOrEmpty(pass))
        {
            stats.LoginRequired = true;
            stats.Note = "برای RSRP/RSRQ/SINR/باند، نام کاربری و رمز صفحه‌ی مودم را در تنظیمات وارد کنید";
            sig.Note = stats.Note;
            sig.Source = "MCI (topicons)";
            return (sig, stats);
        }

        // ── با رمز: نشست + خواندن کامل ──
        var ctx = await AcquireAsync(host, port, user, pass, timeoutMs, ct, baseUrl);
        if (ctx == null)
        {
            stats.LoginRequired = true;
            stats.Note = MciNote.Length > 0 ? MciNote : "ورود به مودم ناموفق بود";
            sig.Note = stats.Note;
            sig.Source = "MCI (topicons)";
            return (sig, stats);
        }

        string b = ctx.Base;
        var wireless = SendAsync(ctx.Http, HttpMethod.Get, $"{b}/cgi-bin/wirelessstatus.cgi?Command=GetWireless", null, "", ct);
        var sysinfo = SendAsync(ctx.Http, HttpMethod.Get, $"{b}/cgi-bin/systeminfo.cgi?Command=GetSetting", null, "", ct);
        var throughput = SendAsync(ctx.Http, HttpMethod.Get, $"{b}/cgi-bin/throughput.cgi?Command=getThroughput", null, "", ct);
        var netstat = SendAsync(ctx.Http, HttpMethod.Get, $"{b}/cgi-bin/net_statistics.cgi?Command=getNetStat", null, "", ct);
        await Task.WhenAll(wireless, sysinfo, throughput, netstat);

        var w = await wireless;
        if (w.ok && LooksLikeMciXml(w.body, "wireless"))
        {
            ParseMciWireless(w.body, sig, stats);
            stats.Readable = true;
            stats.LoginRequired = false;
        }
        else if (!w.ok)
        {
            // نشست مرده است → دفعه‌ی بعد از نو لاگین می‌کنیم
            ResetMci();
            stats.Note = "پاسخ وضعیت سیگنال از مودم نیامد (" + w.err + ")";
        }

        var si = await sysinfo;
        if (si.ok) ParseMciSysInfo(si.body, stats);
        var th = await throughput;
        if (th.ok) ParseMciThroughput(th.body, stats);
        var ns = await netstat;
        if (ns.ok) ParseMciNetStat(ns.body, stats);

        if (stats.Scheme == "http" && !string.IsNullOrEmpty(pass))
            stats.SecurityNote = "رمز روی HTTP (پورت ۸۰) فرستاده شد؛ اگر مودم HTTPS دارد پورت ۴۴۳ را تنظیم کنید";

        if (sig.SignalPct < 0 && sig.Bars >= 0) sig.SignalPct = sig.Bars * 20;
        if (sig.SignalPct < 0 && double.IsNaN(sig.Rsrp)) sig.Note = "مودم پاسخ داد ولی مقدار سیگنال NONE بود (شاید آنتن/سیم‌کارت وصل نیست)";
        return (sig, stats);
    }
}
