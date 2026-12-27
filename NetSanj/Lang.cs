namespace NetSanj;

/// <summary>
/// دوزبانه فارسی/انگلیسی — همه متن‌های نمایشی از اینجا می‌آید.
/// تغییر زبان فقط نیاز به Lang.IsFa + فراخوانی ApplyLang دارد.
/// </summary>
public static class Lang
{
    public static bool IsFa { get; set; } = true;

    public static void Set(string lang) => IsFa = lang != "en";

    private static string T(string fa, string en) => IsFa ? fa : en;

    // ───────────── عمومی ─────────────
    public static string AppName => T("نت‌سنج", "NetSanj");
    public static string AppTagline => T("پایش کیفیت اتصال", "Connection quality monitor");

    public static string CheckNow => T("بررسی فوری", "Check now");
    public static string StopMonitor => T("توقف پایش", "Stop monitoring");
    public static string StartMonitor => T("شروع پایش", "Start monitoring");

    // ───────────── تب‌ها ─────────────
    public static string TabIntl => T("بین‌الملل", "International");
    public static string TabDomestic => T("داخلی", "Domestic");
    public static string TabLocal => T("مودم و خانه", "Modem & Home");
    public static string TabVpn => T("فیلترشکن", "VPN / Proxy");
    public static string TabAlarm => T("آلارم و تاریخچه", "Alarm & History");
    public static string TabSettings => T("تنظیمات", "Settings");

    // ───────────── وضعیت کلی ─────────────
    public static string StChecking => T("در حال بررسی…", "Checking…");
    public static string StHealthy => T("اتصال سالم است", "Connection is healthy");
    public static string StIntlOnly => T("اینترنت داخلی وصل است، بین‌الملل قطع", "Domestic online, international down");
    public static string StDomOnly => T("بین‌الملل وصل است، سایت‌های داخلی مشکل دارند", "International online, domestic sites failing");
    public static string StUnstable => T("اتصال ناپایدار است", "Connection is unstable");
    public static string StDown => T("اتصال قطع است", "Connection is down");

    public static string Quality(int score) => score switch
    {
        >= 85 => T("عالی", "Excellent"),
        >= 75 => T("خوب", "Good"),
        >= 55 => T("متوسط", "Fair"),
        >= 35 => T("ضعیف", "Poor"),
        _ => T("بحرانی", "Critical")
    };

    public static string Of100 => T("از ۱۰۰", "of 100");
    public static string QualityLabel => T("کیفیت", "Quality");
    public static string MeteredBadge => T("اتصال حجم‌دار — بازه پایش طولانی‌تر شد", "Metered connection — interval extended");

    // ───────────── بین‌الملل ─────────────
    public static string AvgPing => T("پینگ میانگین", "Average ping");
    public static string Jitter => T("جیتر (ناپایداری)", "Jitter");
    public static string PacketLoss => T("افت بسته", "Packet loss");
    public static string CloudflareIntl => T("Cloudflare (بین‌الملل)", "Cloudflare (international)");
    public static string GoogleIntl => T("Google (بین‌الملل)", "Google (international)");
    public static string FirefoxIntl => T("Firefox (بین‌الملل — غیرمعمول)", "Firefox (international — uncommon)");
    public static string NoAnswer => T("بدون پاسخ", "No answer");

    public static string SpeedTest => T("تست سرعت", "Speed test");
    public static string Download => T("دانلود", "Download");
    public static string Upload => T("آپلود", "Upload");
    public static string StartSpeed => T("شروع تست سرعت", "Start speed test");
    public static string SpeedLight => T("سبک — ۱ مگ", "Light — 1 MB");
    public static string SpeedStandard => T("استاندارد — ۵ مگ", "Standard — 5 MB");
    public static string SpeedFull => T("کامل — ۲۵ مگ", "Full — 25 MB");
    public static string SpeedHint => T("تست سرعت دیتا مصرف می‌کند و فقط با کلیک شما شروع می‌شود.", "Speed test uses data and only runs when you click.");
    public static string SpeedRunning(int mb) => T($"در حال تست با {mb} مگابایت…", $"Testing with {mb} MB…");
    public static string SpeedStop => T("توقف تست", "Stop test");
    public static string SpeedCancelled => T("تست سرعت متوقف شد — مصرف قطع شد.", "Speed test stopped — usage cut off.");

    // ───────────── داخلی ─────────────
    public static string StatusLbl => T("وضعیت", "Status");
    public static string Healthy => T("سالم", "Healthy");
    public static string Partial => T("ناکامل", "Partial");
    public static string Down => T("قطع", "Down");
    public static string SitesAnswered => T("سایت‌های پاسخ‌ده", "Sites answering");
    public static string DomesticHintOk => T("سایت‌های داخلی پاسخ می‌دهند.", "Domestic sites are responding.");
    public static string DomesticHintFail => T("هیچ سایت داخلی پاسخ نداد — یا اینترنت قطع است یا شبکه داخلی مشکل دارد.",
        "No domestic site responded — either internet is down or the domestic network has a problem.");
    public static string DomesticIntro => T("دسترسی به سایت‌های ایرانی — همیشه از شبکه خود شما تست می‌شود.",
        "Access to Iranian sites — always tested from your own network.");
    public static string FastestSite(string host, int ms) => T($"سریع‌ترین: {host} — {ms} ms", $"Fastest: {host} — {ms} ms");
    public static string LatFast => T("سریع", "fast");
    public static string LatMid => T("متوسط", "ok");
    public static string LatSlow => T("کند", "slow");
    public static string SlowSites(int n) => T($"{n} سایت کند (بیش از ۱٫۵ ثانیه)", $"{n} slow site(s) over 1.5 s");

    // ───────────── مودم / شبکه محلی ─────────────
    public static string LocalIntro => T(
        "این بخش می‌گوید مشکل داخل خانه است یا بیرون. اول به مودم می‌رسیم؟ بعد مودم به اینترنت بیرون وصل است؟",
        "This tab tells you whether the problem is inside your home or outside. First: can we reach the modem? Then: is the modem reaching the internet?");
    public static string LblGateway => T("گیت‌وی (مودم)", "Gateway (modem)");
    public static string LblModem => T("صفحه‌ی مودم", "Modem page");
    public static string LblGatewayPing => T("پینگ به مودم", "Ping to modem");
    public static string LblSignal => T("سیگنال", "Signal");
    public static string LblLink => T("لینک", "Link");
    public static string LblIsp => T("اتصال بیرون (اپراتور)", "Uplink (operator)");
    public static string LocalReachable => T("در دسترس", "reachable");
    public static string LocalUnreachable => T("در دسترس نیست", "unreachable");
    public static string LocalUnknown => T("نامشخص", "unknown");
    public static string LocalNone => T("—", "—");
    public static string LocalModemNoPage => T("مودم پینگ می‌دهد ولی صفحه‌ی وب ندارد", "modem answers ping but has no web page");
    public static string LocalModemAuth => T("صفحه‌ی مودم رمز دارد (پاسخ داد)", "modem page is password-protected (it answered)");
    public static string LocalNoAdapter => T("آداپتور فعال با گیت‌وی پیدا نشد — اگر IP مودم را می‌دانید در تنظیمات وارد کنید.",
        "No active adapter with a gateway was found — enter your modem IP in Settings.");
    public static string LocalWifiSignal(int pct) => T($"سیگنال وای‌فای {pct}٪", $"Wi-Fi signal {pct}%");
    public static string LocalCable => T("کابلی", "Cable");
    public static string LocalLte => T("LTE", "LTE");
    public static string LocalSignalExcellent => T("عالی", "excellent");
    public static string LocalSignalGood => T("خوب", "good");
    public static string LocalSignalFair => T("ضعیف", "fair");
    public static string LocalSignalBad => T("خیلی ضعیف", "bad");

    public static string SigLoginNeeded => T(
        "مودم پاسخ می‌دهد ولی صفحه‌اش رمز دارد — برای دیدن RSRP/RSRQ/SINR، در تنظیمات نام کاربری و رمز مودم را وارد کنید.",
        "The modem answers but its page is password-protected — enter the modem user/password in Settings to read RSRP/RSRQ/SINR.");
    public static string SigNoData => T(
        "داده‌ی سیگنال رادیویی پیدا نشد. اگر مودم صفحه‌ی وضعیت دارد، مسیر آن را در تنظیمات وارد کنید.",
        "No radio-signal data found. If your modem has a status page, enter its path in Settings.");
    public static string SigTrendCollecting => T(
        "در حال جمع‌آوری داده… نمودار بعد از چند بررسی پر می‌شود.",
        "Collecting data… the chart fills in after a few checks.");
    public static string SigWifiOnly(int pct, string q) => T(
        $"فقط سیگنال وای‌فای ({pct}٪، {q}) خوانده شد؛ داده‌ی LTE مودم در دسترس نیست.",
        $"Only Wi-Fi signal is available ({pct}%, {q}); the modem's LTE data is not accessible.");
    public static string SigVerdict(string quality, int pct, double? dbm, double sinr)
    {
        string level = T($"کیفیت سیگنال: {quality}", $"Signal quality: {quality}");
        string extra = T($"{pct}٪", $"{pct}%");
        if (dbm is double d && !double.IsNaN(d)) extra += $" · {d:0} dBm";
        if (!double.IsNaN(sinr) && sinr > -100) extra += $" · SINR {sinr:0.#} dB";
        return level + "  ·  " + extra;
    }
    public static string Quality(LocalNet.RadioQuality q) => q switch
    {
        LocalNet.RadioQuality.Excellent => T("عالی", "excellent"),
        LocalNet.RadioQuality.Good => T("خوب", "good"),
        LocalNet.RadioQuality.Fair => T("متوسط", "fair"),
        LocalNet.RadioQuality.Poor => T("ضعیف", "poor"),
        LocalNet.RadioQuality.Bad => T("بسیار ضعیف", "very poor"),
        _ => T("نامشخص", "unknown")
    };
    public static string LblSignalDetail => T("کیفیت سیگنال مودم", "Modem signal quality");
    public static string LblSignalTrend => T("روند ۳۰ دقیقه‌ی اخیر", "Last 30 minutes");
    public static string LblModemUser => T("نام کاربری صفحه‌ی مودم (اختیاری)", "Modem login user (optional)");
    public static string LblModemPass => T("رمز صفحه‌ی مودم", "Modem login password");
    public static string LblSignalPath => T("مسیر API وضعیت سیگنال (اختیاری)", "Signal status API path (optional)");
    public static string SigHistory => T("ثبت روند سیگنال", "Record signal trend");
    public static string SigHttps => T("اول HTTPS (امن‌تر)", "Try HTTPS first (safer)");
    public static string LblModemTest => T("تست اتصال مودم", "Test modem connection");
    public static string BtnRunTest => T("تست کن", "Test");
    public static string BtnProbe => T("کاوش مودم", "Probe modem");

    public static string CauseTitle => T("تشخیص: مشکل کجاست؟", "Diagnosis: where is the problem?");
    public static string Cause(FaultCause c) => c switch
    {
        FaultCause.AllGood => T("اتصال سالم است — همه‌ی لایه‌ها (خانه و بیرون) پاسخ می‌دهند.",
            "Connection is healthy — home and outside all answer."),
        FaultCause.Wifi => T("مشکل وای‌فای: سیگنال بسیار ضعیف است. نزدیک‌تر به مودم بروید یا آنتن/کانال را بررسی کنید.",
            "Wi-Fi problem: the signal is very weak. Move closer to the modem or check the antenna/channel."),
        FaultCause.Modem => T("مشکل داخل خانه: به مودم نمی‌رسیم. مودم خاموش/ری‌استارت‌شده، وای‌فای قطع، یا آدرس گیت‌وی عوض شده. مودم را ری‌استارت کنید و اتصال وای‌فای را بررسی کنید.",
            "Problem inside the home: the modem is unreachable. The modem may be off/rebooting, Wi-Fi disconnected, or the gateway address changed. Restart the modem and check the Wi-Fi link."),
        FaultCause.Operator => T("مودم سالم است ولی اینترنت بیرون قطع است → مشکل اپراتور (TD-LTE/ISP): آنتن، ترافیک، یا قطعی منطقه. مودم را ری‌استارت کنید و اگر ادامه داشت با اپراتور تماس بگیرید.",
            "The modem is fine but the outside internet is down → operator side (TD-LTE/ISP): antenna, quota, or area outage. Restart the modem, and contact the operator if it persists."),
        FaultCause.Internet => T("مودم و سایت‌های داخلی وصل‌اند ولی بین‌الملل قطع است → فیلترینگ/اختلال مسیر خارج، نه مودم و نه اپراتور.",
            "The modem and domestic sites work, but international is down → filtering/routing issue abroad, not your modem or operator."),
        _ => T("برای تشخیص، به نتایج لایه‌ی محلی نیاز است (چند بررسی صبر کنید).",
            "Diagnosis needs local-layer results (wait for a few checks).")
    };
    public static string CauseShort(FaultCause c) => c switch
    {
        FaultCause.Wifi => T("وای‌فای", "Wi-Fi"),
        FaultCause.Modem => T("مودم / خانه", "Modem / home"),
        FaultCause.Operator => T("اپراتور", "Operator"),
        FaultCause.Internet => T("فیلترینگ / مسیر خارج", "Filtering / route"),
        FaultCause.AllGood => T("سالم", "healthy"),
        _ => T("نامشخص", "unknown")
    };

    // تنظیمات لایه‌ی محلی
    public static string LocalSettingsTitle => T("شبکه محلی و مودم", "Local network & modem");
    public static string LocalEnabledLbl => T("تست مودم و سیگنال وای‌فای (بدون مصرف اینترنت)", "Test the modem and Wi-Fi signal (no internet usage)");
    public static string GatewayOverrideLbl => T("آدرس مودم (اختیاری)", "Modem address (optional)");
    public static string GatewayOverrideHint => T("خالی = تشخیص خودکار. برای مودم TD-LTE معمولاً همان گیت‌وی است (مثلاً 192.168.8.1).",
        "Empty = auto-detect. For a TD-LTE modem it is usually the gateway (e.g. 192.168.8.1).");
    public static string GatewayPingLbl => T("پینگ ICMP به مودم", "ICMP ping to the modem");
    public static string GatewayHttpLbl => T("درخواست صفحه‌ی مودم", "Request the modem web page");
    public static string GatewayHttpPortLbl => T("پورت صفحه‌ی مودم", "Modem page port");

    // ───────────── فیلترشکن ─────────────
    public static string ProxyEnableLbl => T("تست و پایش از مسیر فیلترشکن (پروکسی)", "Test and monitor through the VPN (proxy)");
    public static string ProxyTypeLbl => T("نوع پروکسی", "Proxy type");
    public static string ProxyHostLbl => T("آی‌پی / میزبان", "IP / Host");
    public static string ProxyPortLbl => T("پورت", "Port");
    public static string ProxyHelp => T(
        "اگر کلاینت فیلترشکن روی همین ویندوز است معمولاً 127.0.0.1 است؛ پورت SOCKS5 معمولاً 10808 (v2rayN / Hiddify) و پورت HTTP معمولاً 10809.",
        "If the VPN client runs on this PC, the host is usually 127.0.0.1; SOCKS5 is typically 10808 (v2rayN / Hiddify) and HTTP 10809.");
    public static string ProxyTestBtn => T("تست اتصال از مسیر فیلترشکن", "Test through the VPN");
    public static string ProxyUserLbl => T("نام کاربری (اختیاری)", "Username (optional)");
    public static string ProxyPassLbl => T("رمز عبور", "Password");
    public static string ProxyAuthHint => T(
        "اگر پروکسی احراز هویت دارد، نام کاربری و رمز را همین‌جا وارد کنید (SOCKS5: RFC 1929، HTTP: Basic).",
        "If the proxy requires authentication, enter username and password (SOCKS5: RFC 1929, HTTP: Basic).");
    public static string ProxyOnlyTesting => T("در حال تست فقط پروکسی…", "Testing the proxy only…");
    public static string ProxyOk(string type, string host, int port, double ms) => T(
        $"پروکسی {type} روی {host}:{port} پاسخ می‌دهد — {ms:0} ms",
        $"{type} proxy at {host}:{port} answers — {ms:0} ms");
    public static string DirectExitIp => T("IP خروجی مستقیم", "Direct exit IP");
    public static string ProxyExitIp => T("IP خروجی از مسیر پروکسی", "Proxy exit IP");
    public static string VpnStatusLbl => T("وضعیت فیلترشکن", "VPN status");
    public static string VpnChecking => T("در حال تست پروکسی…", "Testing proxy…");
    public static string VpnGeoStale(int sec) => sec < 0
        ? T("IP شما خوانده نشد", "your IP could not be read")
        : T($"IP شما {sec} ثانیه پیش خوانده شد", $"your IP was read {sec} s ago");

    // وضعیت دودویی + دلیل
    public static string VpnOn => T("فیلترشکن فعال است", "VPN is ON");
    public static string VpnOff => T("فیلترشکن خاموش است", "VPN is OFF");
    public static string VpnDead => T("فیلترشکن وصل نیست", "VPN is not working");
    public static string VpnUnknown => T("نامشخص", "Unknown");

    public static string VpnBadgeOn => T("فیلترشکن: فعال", "VPN: ON");
    public static string VpnBadgeOff => T("فیلترشکن: خاموش", "VPN: OFF");
    public static string VpnBadgeDead => T("فیلترشکن: وصل نیست", "VPN: not working");
    public static string VpnBadgeUnknown => T("فیلترشکن: نامشخص", "VPN: unknown");

    public static string VpnDetail(Snapshot s)
    {
        switch (s.VpnCase)
        {
            case VpnCase.IranIp:
                return T($"IP شما در ایران است — {s.VpnIsp} — {s.VpnIp}",
                    $"Your IP is in Iran — {s.VpnIsp} — {s.VpnIp}");
            case VpnCase.ForeignIp:
                return T($"IP شما در خارج است ({s.VpnCountry}) — {s.VpnIsp} — {s.VpnIp}",
                    $"Your IP is abroad ({s.VpnCountry}) — {s.VpnIsp} — {s.VpnIp}");
            case VpnCase.ProxyExitChanged:
                {
                    string extra = s.VpnPingMs > 0
                        ? T($" — پینگ از مسیر پروکسی: {s.VpnPingMs:0} ms", $" — ping via proxy: {s.VpnPingMs:0} ms")
                        : "";
                    return T($"IP خروجی از مسیر پروکسی: {s.VpnIp} ({s.VpnCountry})", $"Exit IP via proxy: {s.VpnIp} ({s.VpnCountry})") + extra;
                }
            case VpnCase.ProxySameExit:
                return T(
                    "پروکسی پاسخ می‌دهد ولی IP خروجی همان IP مستقیم است؛ ترافیک از فیلترشکن رد نمی‌شود. «اتصال مستقیم» یا «سیستم‌پروکسی» کلاینت را بررسی کنید.",
                    "The proxy answers but the exit IP equals your direct IP; traffic is not going through the VPN. Check the client's routing/system-proxy mode.");
            case VpnCase.ProxyUnreachable:
                return T(
                    $"پروکسی {s.VpnProxyType} روی {s.VpnProxyHost}:{s.VpnProxyPort} در دسترس نیست. آیا کلاینت فیلترشکن باز است و پورت درست است؟",
                    $"{s.VpnProxyType} proxy at {s.VpnProxyHost}:{s.VpnProxyPort} is unreachable. Is the VPN client running and the port correct?");
            case VpnCase.GeoMissing:
                return T("اطلاعات IP در دسترس نیست تا وضعیت تعیین شود.",
                    "IP information is unavailable, so the status cannot be determined.");
            default:
                return "";
        }
    }

    /// <summary>ترجمه پیام‌های خطای لایه پروکسی (که در Proxy.cs فارسی تولید می‌شوند)</summary>
    public static string ProxyError(string code)
    {
        if (string.IsNullOrEmpty(code)) return "";
        if (!IsFa)
        {
            if (code.Contains("407")) return "the HTTP proxy requires authentication (407)";
            if (code.Contains("نام کاربری یا رمز")) return "wrong username or password for the SOCKS5 proxy";
            if (code.Contains("احراز هویت می‌خواهد")) return "the SOCKS5 proxy requires authentication but no username is set";
            if (code.Contains("هیچ روشی")) return "the proxy rejected all authentication methods";
            if (code.Contains("پروکسی در دسترس نیست")) return "the proxy is unreachable";
            if (code.Contains("تایم‌اوت")) return "the proxy timed out";
            if (code.Contains("خطای اتصال")) return "the proxy could not reach the destination";
            if (code.Contains("اتصال بسته")) return "the connection was closed";
        }
        return code;
    }

    // ───────────── آلارم ─────────────
    public static string IntervalHealthy => T("بازه بررسی (سالم)", "Check interval (healthy)");
    public static string IntervalFast => T("بازه هنگام قطعی", "Interval when down");
    public static string SoundAlarm => T("صدای آلارم", "Alarm sound");
    public static string WinNotif => T("نوتیفیکیشن ویندوز", "Windows notification");
    public static string Sec15 => T("۱۵ ثانیه", "15 sec");
    public static string Sec30 => T("۳۰ ثانیه", "30 sec");
    public static string Sec60 => T("۶۰ ثانیه", "60 sec");
    public static string Sec120 => T("۲ دقیقه", "2 min");
    public static string Sec5 => T("۵ ثانیه", "5 sec");
    public static string Sec10 => T("۱۰ ثانیه", "10 sec");
    public static string ColTime => T("زمان", "Time");
    public static string ColEvent => T("رویداد", "Event");
    public static string ColDuration => T("مدت", "Duration");
    public static string ClearHistory => T("پاک کردن تاریخچه", "Clear history");
    public static string OpenDataFolder => T("پوشه داده", "Data folder");
    public static string HistoryCleared => T("تاریخچه پاک شد", "History cleared");
    public static string NoHistory => T("هنوز رویدادی ثبت نشده — هنگام قطع یا وصل شدن اتصال اینجا نمایش داده می‌شود.",
        "No events yet — disconnections and reconnections will appear here.");

    public static string EvText(TransitionKind k) => k switch
    {
        TransitionKind.Down => T("اتصال قطع شد", "Connection lost"),
        TransitionKind.Up => T("اتصال وصل شد", "Connection restored"),
        TransitionKind.Unstable => T("اتصال ناپایدار شد", "Connection became unstable"),
        TransitionKind.Recover => T("اتصال به حالت سالم برگشت", "Connection recovered"),
        TransitionKind.PartialUp => T("بخشی از اتصال برگشت", "Connection partially restored"),
        TransitionKind.VpnUp => T("فیلترشکن فعال شد", "VPN came on"),
        TransitionKind.VpnDown => T("فیلترشکن قطع شد", "VPN went off"),
        _ => T("اتصال کامل قطع شد", "Connection fully lost")
    };
    public static string EvBalloonDownTitle => T("اتصال قطع شد", "Connection lost");
    public static string EvBalloonCause(FaultCause c) => T("علت: ", "Cause: ") + CauseShort(c);
    public static string EvBalloonUpTitle => T("اتصال وصل شد", "Connection restored");
    public static string EvBalloonUnstableTitle => T("اتصال ناپایدار", "Connection unstable");
    public static string EvBalloonVpnUpTitle => T("فیلترشکن فعال شد", "VPN is on");
    public static string EvBalloonVpnDownTitle => T("فیلترشکن وصل نیست", "VPN is not working");
    public static string NextCheckSoon => T("بررسی بعدی در چند ثانیه دیگر…", "Next check in a few seconds…");
    public static string TestAlarm => T("آزمایش آلارم", "Test alarm");
    public static string TestAlarmBody => T("اگر این نوتیفیکیشن و صدا را می‌بینید، آلارم درست کار می‌کند.", "If you see this notification and hear the sound, alarms work.");
    public static string TestAlarmTitle => T("آزمایش آلارم نت‌سنج", "NetSanj alarm test");
    public static string SummaryTitle => T("خلاصه ۲۴ ساعت اخیر", "Last 24 hours");
    public static string SummaryLine(int samples, int healthyPct, int downCount, string downFor) =>
        samples == 0
            ? T("هنوز نمونه‌ای برای خلاصه‌سازی نیست.", "No samples yet.")
            : T($"{samples} بررسی — {healthyPct}٪ سالم — {downCount} بار قطعی — جمعاً {downFor}",
                $"{samples} checks — {healthyPct}% healthy — {downCount} outages — {downFor} total");

    // سرستون تاریخچه
    public static string ColDate => T("تاریخ", "Date");
    public static string HistoryHint => T("رویدادها در فایل history.csv هم ذخیره می‌شوند.", "Events are also stored in history.csv.");

    public static string Duration(TimeSpan t)
    {
        if (t.TotalSeconds < 60) return T($"{t.TotalSeconds:0} ثانیه", $"{t.TotalSeconds:0} sec");
        if (t.TotalMinutes < 60) return T($"{t.TotalMinutes:0.#} دقیقه", $"{t.TotalMinutes:0.#} min");
        return T($"{t.TotalHours:0.#} ساعت", $"{t.TotalHours:0.#} h");
    }

    // ───────────── تنظیمات ─────────────
    public static string StartWithWin => T("شروع با ویندوز و سینی", "Windows startup & tray");
    public static string StartupLbl => T("اجرای خودکار هنگام روشن شدن ویندوز", "Run automatically at Windows startup");
    public static string TrayLbl => T("بستن پنجره = رفتن به کنار ساعت (بدون خروج)", "Closing the window = minimize to tray (no exit)");
    public static string DomesticSitesLbl => T("آدرس سایت‌های داخلی", "Domestic site addresses");
    public static string DomesticSitesHint => T("هر خط یک آدرس — برای تست اتصال داخلی", "One address per line — used for the domestic test");
    public static string SaveSettings => T("ذخیره تنظیمات", "Save settings");
    public static string SettingsSaved => T("تنظیمات ذخیره شد", "Settings saved");
    public static string AboutData => T("درباره مصرف داده", "About data usage");
    public static string DataNote => T(
        "این برنامه از اتصال‌های باز دوباره استفاده می‌کند و در هر بررسی فقط چند کیلوبایت داده جابه‌جا می‌کند. در حالت اقتصادی ۶۰ ثانیه‌ای، مصرف روزانه حدود ۵ تا ۸ مگابایت است. تست سرعت فقط با کلیک شما اجرا می‌شود.",
        "NetSanj reuses open connections and moves only a few kilobytes per check. In the 60-second economy mode, daily usage is about 5–8 MB. The speed test only runs when you click it.");
    public static string LanguageLbl => T("زبان", "Language");
    public static string ResetSettings => T("بازگردانی تنظیمات پیش‌فرض", "Reset to defaults");
    public static string ResetSettingsTitle => T("بازگردانی تنظیمات؟", "Reset settings?");
    public static string ResetSettingsBody => T("همه تنظیمات به مقادیر پیش‌فرض برمی‌گردد. تاریخچه پاک نمی‌شود.", "All settings return to defaults. History is kept.");
    public static string ResetDone => T("تنظیمات به پیش‌فرض برگشت", "Settings were reset");
    public static string DataPathLbl => T("محل ذخیره تنظیمات و تاریخچه", "Settings and history are stored in");
    public static string AppVersion => "2.0.0.pre.3";

    // ───────────── پایش مودم (تنظیمات) ─────────────
    public static string ModemMonitorSection => T("پایش مودم", "Modem monitoring");
    public static string ModemMonitorEnableLbl => T("فعال‌سازی پایش مودم", "Enable modem monitoring");
    public static string ModemTypeLbl => T("نوع مودم", "Modem type");
    public static string ModemTypeHint => T(
        "با فعال بودن پایش مودم و انتخاب نوع مودم، تب «مودم و خانه» نمایش داده می‌شود و سایر تنظیمات مودم زیرمجموعه‌ی همین بخش‌اند. هیچ پروفایلی داخل برنامه نیست — فهرست مودم‌ها از گیتهاب گرفته می‌شود و در هر لحظه فقط پروفایلِ مودمِ شناسایی/انتخاب‌شده دانلود می‌شود.",
        "When modem monitoring is enabled and a modem type is selected, the “Modem & Home” tab is shown and the other modem settings live under this section. No profile is bundled inside the app — the modem list is fetched from GitHub and only the detected/selected modem's profile is downloaded.");
    public static string ProfilesListFetching => T("در حال دریافت فهرست مودم‌ها از گیتهاب…", "Fetching the modem list from GitHub…");
    public static string ProfilesListFailed => T("فهرست مودم‌ها از گیتهاب دریافت نشد — فهرست داخلی نمایش داده می‌شود (پروفایلی دانلود نمی‌شود).",
        "Could not fetch the modem list from GitHub — showing the built-in list (nothing is downloaded).");
    public static string ProfileAutoDownloaded(string label) => T($"پروفایل مودم شناسایی‌شده «{label}» دانلود شد (فقط همین یک).",
        $"The detected modem profile '{label}' was downloaded (only this one).");
    public static string ProfileAutoDownloadFailed => T("دانلود پروفایل مودم شناسایی‌شده ممکن نشد — بعداً دوباره تلاش می‌شود.",
        "Could not download the detected modem profile — it will be retried later.");
    public static string ProfileManualDownloaded(string label) => T($"پروفایل «{label}» دانلود شد (فقط همین یک).",
        $"Profile '{label}' was downloaded (only this one).");
    public static string ModemTypeNone => T("انتخاب نشده (بدون مودم)", "Not selected (no modem)");
    public static string ModemTypeAuto => T("تشخیص خودکار", "Auto-detect");
    public static string ModemTypeLt643 => "MCI LT643 (EG3013TW)";
    public static string ModemTypeHa6400 => "MCI HA6400";
    public static string ModemTypeHuawei => "Huawei";
    public static string ModemTypeZte => "ZTE";
    public static string ModemTypeGeneric => T("سایر (عمومی)", "Other (generic)");

    // ───────────── پروفایل‌های مودم (استاندارد NMP-1) ─────────────
    public static string ProfilesOpenBtn => T("پوشه‌ی پروفایل‌ها", "Profiles folder");
    public static string ProfilesStatusText(int count, int errors) => errors > 0
        ? T($"{count} پروفایل دانلودشده موجود است — {errors} فایل نامعتبر رد شد",
            $"{count} downloaded profile(s) present — {errors} invalid file(s) rejected")
        : T($"{count} پروفایل دانلودشده موجود است — بقیه‌ی پروفایل‌ها هنگام نیاز از گیتهاب دانلود می‌شوند",
            $"{count} downloaded profile(s) present — the rest download on demand from GitHub");

    // ───────────── ریبوت خودکار مودم MCI ─────────────
    public static string AutoRebootSection => T("ریبوت خودکار مودم MCI", "MCI modem auto-reboot");
    public static string AutoRebootEnableLbl => T("فعال‌سازی ریبوت خودکار هنگام قطعی اینترنت خارجی", "Enable auto-reboot when external internet is down");
    // سه فیلد تنظیمات ریبوت خودکار — دقیقاً به شکل درخواستی کاربر
    public static string AutoRebootMinutesLbl => T("مدت قطعی پیوسته قبل ریبوت(دقیقه):", "Continuous outage before reboot (minutes):");
    public static string AutoRebootGapLbl => T("حداکثر 1 ریبوت در هر (ساعت):", "At most 1 reboot every (hours):");
    public static string AutoRebootDailyLbl => T("حداکثر ریبوت در هر 24 ساعت(0 = بدون سقف):", "Max reboots per 24 hours (0 = no cap):");
    public static string AutoRebootDryRunLbl => T("حالت آزمایشی (Dry Run) — فقط گزارش تصمیم، بدون ارسال فرمان", "Dry-run mode — report decisions only, never send the command");
    public static string AutoRebootDryRunActive => T("حالت آزمایشی فعال است — فرمانی ارسال نمی‌شود.", "Dry-run is active — no command will be sent.");
    public static string AutoRebootNote => T(
        "فقط با قطع کامل تست‌های خارجی و پاسخ‌گویی Gateway. سقف‌ها و فاصله‌ها قابل تنظیم‌اند؛ فقط ریبوت نرم، بدون بازنشانی کارخانه.",
        "Only on a full external outage while the gateway answers. Limits and gaps are configurable; soft reboot only — never factory reset.");
    public static string AutoRebootStatusTitle => T("وضعیت ریبوت خودکار", "Auto-reboot status");
    public static string AutoRebootNever => T("هنوز فرمان ریبوتی ارسال نشده است.", "No reboot command has been sent yet.");
    public static string AutoRebootLastTry(DateTime t) => T($"آخرین تلاش: {t:yyyy-MM-dd HH:mm}", $"Last attempt: {t:yyyy-MM-dd HH:mm}");
    public static string AutoRebootAttempts(int n) => T($"ریبوت‌های ثبت‌شده در ۶ ساعت اخیر: {n}", $"Recorded reboots in the last 6 h: {n}");
    public static string AutoRebootOutage(double minutes, int threshold) =>
        T($"مدت اختلال یا افت کیفیت: {minutes:0} دقیقه (آستانه: {threshold} دقیقه)", $"Current disruption or quality drop: {minutes:0} min (threshold: {threshold} min)");
    public static string AutoRebootNext(TimeSpan inTime) =>
        T($"زودترین زمان ریبوت بعدی: پس از {Duration(inTime)}", $"Earliest next reboot: in {Duration(inTime)}");
    public static string RebootOutcomeText(RebootOutcome o) => o switch
    {
        RebootOutcome.Succeeded => T("پاسخ موفق دریافت شد", "acknowledged by modem"),
        RebootOutcome.Indeterminate => T("نتیجه نامشخص (پاسخی نرسید)", "unknown (no reply)"),
        RebootOutcome.Rejected => T("رد شد", "rejected"),
        _ => T("ارسال نشد", "not sent")
    };
    public static string RebootVerifyText(RebootVerify v) => v switch
    {
        RebootVerify.Pending => T("در انتظار تأیید — ارسال مجدد ممنوع", "awaiting verification — resend blocked"),
        RebootVerify.Confirmed => T("ریبوت تأیید شد", "reboot confirmed"),
        RebootVerify.Recovered => T("اینترنت برگشت", "internet recovered"),
        RebootVerify.Unknown => T("تأیید نشد (نامعلوم)", "unverified"),
        _ => ""
    };
    public static string RebootBlockText(RebootBlockReason r) => r switch
    {
        RebootBlockReason.PendingVerification => T("در انتظار نتیجه‌ی فرمان قبلی", "waiting for the previous command's result"),
        RebootBlockReason.DnsOnlyFailure => T("خرابی DNS تأیید شد — ریبوت انجام نمی‌شود", "DNS failure confirmed — no reboot"),
        RebootBlockReason.IpPathAvailable => T("مسیر IP باز است و DNS کار می‌کند — قطعی کامل نیست؛ ریبوت نمی‌کنیم", "IP path is open and DNS works — not a full outage; no reboot"),
        RebootBlockReason.RateLimited => T("سقف ریبوت در ۶ ساعت پر است", "6-hour reboot limit reached"),
        RebootBlockReason.CooldownActive => T("فاصله‌ی حداقل بین ریبوت‌ها رعایت نشده", "minimum gap between reboots not reached"),
        RebootBlockReason.DailyLimitReached => T("سقف روزانه‌ی ریبوت پر است", "daily reboot limit reached"),
        RebootBlockReason.DryRun => T("حالت آزمایشی — فرمان ارسال نمی‌شود", "dry-run — command not sent"),
        RebootBlockReason.BelowThreshold => T("قطعی هنوز به آستانه نرسیده", "outage below threshold"),
        RebootBlockReason.GatewayDown => T("Gateway در دسترس نیست", "gateway unreachable"),
        RebootBlockReason.ModemNotReady => T("مودم MCI آماده نیست", "MCI modem not ready"),
        RebootBlockReason.MissingCredentials => T("اطلاعات ورود مودم تنظیم نشده", "modem credentials missing"),
        _ => ""
    };

    // ───────────── ریبوت دستی مودم ─────────────
    public static string ManualRebootBtn => T("ریبوت دستی مودم", "Reboot modem");
    public static string ManualRebootConfirmTitle => T("ریبوت دستی مودم؟", "Reboot the modem?");
    public static string ManualRebootConfirmBody => T(
        "فرمان ریبوت نرم (بدون بازنشانی کارخانه) به مودم ارسال می‌شود و اینترنت ممکن است ۱ تا ۲ دقیقه قطع شود. ادامه می‌دهید؟",
        "A soft reboot command (never a factory reset) will be sent to the modem and the internet may drop for 1–2 minutes. Continue?");
    public static string ManualRebootRunning => T("در حال ارسال فرمان ریبوت به مودم…", "Sending the reboot command to the modem…");
    public static string ManualRebootHint => T(
        "فقط ریبوت نرم؛ با تأیید شما انجام و در گزارش/تاریخچه ثبت می‌شود.",
        "Soft reboot only; runs after your confirmation and is recorded in the report/history.");
    public static string ManualRebootUnavailable => T(
        "ریبوت دستی برای این مودم در دسترس نیست — در حال حاضر فقط مودم‌های MCI (LT643 / HA6400) با نام کاربری و رمز تنظیم‌شده.",
        "Manual reboot is not available for this modem — currently only MCI modems (LT643 / HA6400) with credentials set.");
    public static string ManualRebootNoHost => T("آدرس مودم شناخته نیست — در تنظیمات وارد کنید.", "The modem address is unknown — enter it in Settings.");
    public static string ManualRebootEvent(string outcome) => T($"ریبوت دستی مودم — {outcome}", $"Manual modem reboot — {outcome}");

    // ───────────── سایر اطلاعات مودم (جدول صفحه‌ی مودم) ─────────────
    public static string LblModemInfo => T("سایر اطلاعات مودم", "More modem information");
    public static string InfoModel => T("مدل", "Model");
    public static string InfoFirmware => T("فرم‌ور", "Firmware");
    public static string InfoLteFirmware => T("فرم‌ور LTE", "LTE firmware");
    public static string InfoUptime => T("زمان روشن بودن", "Uptime");
    public static string InfoLteUptime => T("زمان روشن بودن LTE", "LTE uptime");
    public static string InfoWanIp => T("IP شبکه‌ی WAN", "WAN IP");
    public static string InfoDns => T("DNS", "DNS");
    public static string InfoDevices => T("دستگاه‌های متصل", "Connected devices");
    public static string InfoSignalPower => T("قدرت سیگنال", "Signal power");
    public static string InfoCa => T("حامل ثانویه (CA)", "Carrier aggregation (CA)");
    public static string InfoRadio => T("جزئیات رادیو", "Radio details");
    public static string InfoMonthUse => T("مصرف ماه (مودم)", "Monthly usage (modem)");
    public static string InfoNowRate => T("نرخ لحظه‌ای", "Current rate");
    public static string InfoBands => T("باندهای پشتیبانی‌شده", "Supported bands");
    public static string InfoPlmn => T("اپراتور (PLMN)", "Operator (PLMN)");
    public static string InfoUeState => T("وضعیت شبکه", "Network state");
    public static string ModemTestOff => T("تست مودم خاموش است", "The modem test is turned off");
    public static string LblBandNet => T("باند / شبکه", "Band / network");

    /// <summary>ترجمه‌ی یادداشت‌های لایه‌ی مودم (که در NetCore فارسی تولید می‌شوند) — مثل ProxyError</summary>
    public static string ModemNote(string note)
    {
        if (string.IsNullOrEmpty(note) || IsFa) return note;
        if (note.Contains("گیت‌وی/آداپتور فعال پیدا نشد")) return "no active adapter/gateway was found";
        if (note.Contains("مودم پاسخ می‌دهد؛ صفحه رمز دارد")) return "the modem answers; its page requires a password";
        if (note.Contains("سیم‌کارت قفل است")) return "the SIM is locked (PIN required)";
        if (note.Contains("رمز می‌خواهد")) return "the modem page requires a password";
        if (note.Contains("تایم‌اوت")) return "timed out";
        if (note.Contains("بدون پاسخ HTTP")) return "no HTTP answer";
        if (note.Contains("پاسخی نداد")) return "no answer";
        if (note.Contains("اتصال برقرار نشد")) return "no connection";
        if (note.Contains("خطای شبکه")) return "network error";
        if (note.Contains("در دسترس نیست")) return "unreachable";
        if (note.Contains("پاسخ موفق دریافت شد")) return "acknowledged by the modem";
        return note;
    }

    /// <summary>برچسب منبع دادهٔ سیگنال — جدا از عنوان کارت، تا روی هم نیفتند</summary>
    public static string SigSourceNote(string source) => T($"منبع داده: {source}", $"data source: {source}");

    // ───────────── فوتر/عمومی ─────────────
    public static string LastCheck(DateTime t, int normal, int fast) => T(
        $"آخرین بررسی: {t:HH:mm:ss} — بازه: {normal}/{fast} ثانیه",
        $"Last check: {t:HH:mm:ss} — interval: {normal}/{fast} sec");
    public static string MonitorStopped => T("پایش متوقف شد — مصرف داده صفر.", "Monitoring stopped — zero data usage.");
    public static string MonitorResumed => T("پایش ادامه یافت.", "Monitoring resumed.");
    public static string MonitorStoppedShort => T("پایش متوقف", "paused");
    public static string MonitoringStarting => T("پایش آغاز شد — اولین بررسی در حال اجرا…", "Monitoring started — first check running…");
    public static string Checking => T("در حال بررسی…", "Checking…");
    public static string TrayShow => T("نمایش پنجره", "Show window");
    public static string TrayCheckNow => T("بررسی فوری", "Check now");
    public static string TrayExit => T("خروج", "Exit");
    public static string TrayInTray => T("در کنار ساعت ماند و پایش ادامه دارد.", "Minimized to tray; monitoring continues.");
    public static string AlreadyRunning => T("نت‌سنج از قبل در حال اجراست. آیکون آن کنار ساعت ویندوز است.",
        "NetSanj is already running. Its icon is next to the Windows clock.");
    public static string AlreadyRunningTitle => T("نت‌سنج", "NetSanj");

    // خطاهای سایت داخلی
    public static string ErrorTitle => T("خطای غیرمنتظره", "Unexpected error");
    public static string ErrorBody(string detail) => T(
        "نت‌سنج با یک خطای غیرمنتظره روبه‌رو شد و ادامه می‌دهد. جزئیات در فایل error.log ذخیره شد.\n\n" + detail,
        "NetSanj hit an unexpected error and keeps running. Details were written to error.log.\n\n" + detail);

    public static string SiteError(string code) => code switch
    {
        "" => "",
        "timeout" or "تایم‌اوت" => T("تایم‌اوت", "timeout"),
        "اتصال برقرار نشد" => T("بدون اتصال", "no connection"),
        _ when code.StartsWith("خطای شبکه") => T(code, "network error"),
        _ when code.StartsWith("خطای") => T(code, "error"),
        _ => code
    };
}
