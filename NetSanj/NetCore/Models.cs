using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NetSanj;

// ───────────────────────────── تنظیمات ─────────────────────────────

public sealed class AppSettings
{
    public string Language { get; set; } = "fa";          // fa | en
    public int CheckIntervalSec { get; set; } = 60;        // بازه بررسی در حالت سالم
    public int FastIntervalSec { get; set; } = 5;          // بازه بررسی هنگام قطعی
    public int TimeoutMs { get; set; } = 4500;             // تایم‌اوت هر تست
    public bool SoundEnabled { get; set; } = true;
    public bool NotifyEnabled { get; set; } = true;
    public bool StartWithWindows { get; set; }
    public bool MinimizeToTray { get; set; } = true;

    // بخش فیلترشکن
    public bool ProxyEnabled { get; set; }
    public string ProxyType { get; set; } = "SOCKS5";      // SOCKS5 | HTTP
    public string ProxyHost { get; set; } = "127.0.0.1";
    public int ProxyPort { get; set; } = 10808;
    public string ProxyUser { get; set; } = "";            // خالی = بدون احراز هویت
    public string ProxyPass { get; set; } = "";

    public int SpeedMb { get; set; } = 1;                  // حجم تست سرعت (مگابایت)

    // ── شبکه محلی (مودم / وایفای) ──
    public bool LocalEnabled { get; set; } = true;         // کلید اصلی «پایش مودم»
    public string ModemType { get; set; } = "";            // "" = انتخاب نشده (بدون مودم) | auto | mci-lt643 | mci-ha6400 | huawei | zte | generic
    public string GatewayOverride { get; set; } = "";      // خالی = تشخیص خودکار (مثلاً 192.168.1.1)
    public string ModemProbeUrl { get; set; } = "";        // خالی = ساخت خودکار از IP مودم
    public bool GatewayPingEnabled { get; set; } = true;   // ICMP به مودم (اگر ویندوز اجازه دهد)
    public bool GatewayHttpEnabled { get; set; } = true;   // درخواست HTTP به صفحه‌ی مودم
    public int GatewayHttpPort { get; set; } = 80;
    public string ModemLoginUser { get; set; } = "";     // اختیاری: برای خواندن صفحه‌ی مدیریت مودم
    public string ModemLoginPass { get; set; } = "";
    public string ModemSignalPath { get; set; } = "";    // اختیاری: مسیر JSON وضعیت (اگر مودم API دارد)
    public bool SignalHistoryEnabled { get; set; } = true;
    public bool ModemHttpsFirst { get; set; } = true;     // MCI: اول ۴۴۳ (رمز متن ساده می‌رود)
    public bool AutoRebootEnabled { get; set; } = false;
    public int AutoRebootOutageMinutes { get; set; } = 5;
    public int AutoRebootMaxPerWindow { get; set; } = 2;   // حداکثر ریبوت در بازه‌ی ۶ ساعت (۱..۵)
    public int AutoRebootMinGapHours { get; set; } = 3;    // حداقل فاصله بین دو ریبوت (ساعت، ۱..۲۴)
    public int AutoRebootDailyMax { get; set; } = 0;       // حداکثر ریبوت در ۲۴ ساعت؛ 0 = بدون سقف روزانه
    public bool AutoRebootDryRun { get; set; }             // حالت آزمایشی: تصمیم گزارش می‌شود ولی فرمان ارسال نمی‌شود

    /// <summary>
    /// پایش مودم واقعاً فعال است؟ کلید «پایش مودم» روشن و نوع مودم انتخاب شده باشد.
    /// (تب «مودم و خانه» هم فقط در همین حالت نمایش داده می‌شود)
    /// </summary>
    [JsonIgnore]   // محاسبه‌شدنی است؛ در settings.json نوشته نمی‌شود
    public bool ModemMonitoringActive => LocalEnabled && !string.IsNullOrWhiteSpace(ModemType);

    // ── تاریخچه‌ی پایدار ریبوت خودکار (گزارش ۵.۲) — محدودیت‌ها نباید با Restart برنامه دور زده شوند ──
    public List<DateTime> AutoRebootHistory { get; set; } = new();   // فرمان‌های «ارسال‌شده» (موفق/نامشخص)
    public DateTime? LastAutoRebootAt { get; set; }                  // آخرین تلاش ارسال (هر نتیجه‌ای)
    public string LastAutoRebootOutcome { get; set; } = "";          // نام RebootOutcome
    public string LastAutoRebootVerify { get; set; } = "";           // نام RebootVerify
    public string LastAutoRebootNote { get; set; } = "";

    public string[] DomesticSites { get; set; } =
    {
        "www.digikala.com",
        "www.aparat.com",
        "www.varzesh3.com",
        "snapp.ir",
        "www.shad.ir"
    };
}

public static class SettingsStore
{
    /// <summary>
    /// محل داده‌ها — با متغیر محیطی NETSANJ_DATA_DIR قابل تغییر است (برای تست‌ها).
    /// </summary>
    public static string Dir
    {
        get
        {
            string custom = Environment.GetEnvironmentVariable("NETSANJ_DATA_DIR") ?? "";
            return custom.Trim().Length > 0
                ? custom
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NetSanj");
        }
    }

    public static string SettingsPath => Path.Combine(Dir, "settings.json");
    public static string HistoryPath => Path.Combine(Dir, "history.csv");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                string json = File.ReadAllText(SettingsPath);
                var s = JsonSerializer.Deserialize<AppSettings>(json);
                if (s != null)
                {
                    if (s.DomesticSites == null || s.DomesticSites.Length == 0)
                        s.DomesticSites = new AppSettings().DomesticSites;
                    if (s.Language != "en") s.Language = "fa";
                    // مهاجرت: فایل‌های قدیمی کلید «نوع مودم» ندارند — «تشخیص خودکار» فرض می‌شود
                    // تا کاربران قبلی تب مودم را از دست ندهند. (انتخاب صریح «بدون مودم» می‌ماند)
                    if (!json.Contains("\"ModemType\"", StringComparison.OrdinalIgnoreCase))
                        s.ModemType = "auto";
                    return s;
                }
            }
        }
        catch { }
        return new AppSettings();
    }

    public static void Save(AppSettings s)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(SettingsPath,
                JsonSerializer.Serialize(s, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}

// ───────────────────────────── نتایج تست‌ها ─────────────────────────────

public sealed class SiteResult
{
    public string Host { get; set; } = "";
    public bool Ok { get; set; }
    public int Ms { get; set; }
    public string Error { get; set; } = "";   // کد خطا (ترجمه در Lang)
}

public sealed class IntlResult
{
    public bool Ok { get; set; }
    public double AvgMs { get; set; }
    public double JitterMs { get; set; }
    public double PacketLossPct { get; set; }
    public int SampleCount { get; set; }
    public int LostCount { get; set; }
    public bool CfOk { get; set; }
    public int CfMs { get; set; }
    public bool GoogleOk { get; set; }
    public int GoogleMs { get; set; }

    /// <summary>
    /// همه‌ی نمونه‌های HTTP شکست خوردند ولی اتصال IP برقرار است → خرابی DNS، نه قطعی کامل اینترنت.
    /// (گزارش ۵.۳ — برای جلوگیری از ریبوت اشتباه)
    /// </summary>
    public bool DnsFailure { get; set; }

    // ── مقصد سوم و غیرمعمول — فایروال ایران نتیجه‌ی سایت‌های معتبر را جعل می‌کند؛
    //    این مقصد روی شبکه‌ای متفاوت (Mozilla) است و پاسخش از نظر محتوا هم راستی‌آزمایی می‌شود ──
    public string AltHost { get; set; } = "";
    public bool AltOk { get; set; }
    public int AltMs { get; set; }
}

public sealed class DomesticResult
{
    public bool Ok { get; set; }
    public double AvgMs { get; set; }
    public List<SiteResult> Sites { get; set; } = new();
}

public sealed class ProxyCheck
{
    public bool Enabled { get; set; }
    public bool Reachable { get; set; }
    public double AvgMs { get; set; }
    public double JitterMs { get; set; }
    public string Type { get; set; } = "SOCKS5";
    public string Host { get; set; } = "";
    public int Port { get; set; }
    public bool Auth { get; set; }              // از احراز هویت کاربر/رمز استفاده شد
    public GeoInfo? ExitGeo { get; set; }
    public string Error { get; set; } = "";
}

/// <summary>وضعیت فیلترشکن — دودویی: فعال / خاموش / وصل نیست</summary>
public enum VpnStatus
{
    Unknown,     // نامشخص
    Inactive,    // خاموش — IP ایران
    Active,      // فعال — IP خارجی یا خروجی پروکسی تغییر کرده
    NotWorking   // وصل نیست (پروکسی پاسخ نمی‌دهد یا خروجی تغییر نکرده)
}

/// <summary>دلیل/شاهد وضعیت فیلترشکن — برای ساخت متن دوزبانه</summary>
public enum VpnCase
{
    None,
    IranIp,            // IP در ایران است
    ForeignIp,         // IP در خارج است (بدون پروکسی)
    ProxyExitChanged,  // از مسیر پروکسی، IP تغییر کرد
    ProxySameExit,     // پروکسی وصل، ولی IP تغییر نکرد
    ProxyUnreachable,  // پروکسی پاسخ نمی‌دهد
    GeoMissing         // اطلاعات IP در دسترس نیست
}

public enum TransitionKind
{
    Down, Up, Unstable, Recover, PartialUp, PartialDown,
    VpnUp,        // فیلترشکن فعال شد
    VpnDown       // فیلترشکن قطع/خاموش شد
}

public sealed class Snapshot
{
    public DateTime Time { get; set; } = DateTime.Now;
    public IntlResult Intl { get; set; } = new();
    public DomesticResult Domestic { get; set; } = new();
    public ProxyCheck? Proxy { get; set; }
    public GeoInfo? DirectGeo { get; set; }

    public int Score { get; set; }
    public int Level { get; set; }               // 0 نامشخص، 1 سالم، 2 هشدار، 3 قطع
    public bool Metered { get; set; }
    public int GeoAgeSec { get; set; } = -1;     // سن اطلاعات IP (ثانیه)؛ -1 = نداریم

    // ── ریزجزئیات (برای رابط) ──
    public int DomesticOk { get; set; }
    public int DomesticTotal { get; set; }
    public int DomesticWarn { get; set; }        // تعداد سایت داخلیِ کند (> ۱۵۰۰ms)
    public string BestDomestic { get; set; } = ""; // سریع‌ترین سایت داخلی
    public int BestDomesticMs { get; set; } = -1;

    // ── فیلترشکن ──
    public VpnStatus Vpn { get; set; } = VpnStatus.Unknown;
    public VpnCase VpnCase { get; set; } = VpnCase.None;
    public string VpnCountry { get; set; } = "";
    public string VpnIsp { get; set; } = "";
    public string VpnIp { get; set; } = "";
    public string VpnProxyType { get; set; } = "";
    public string VpnProxyHost { get; set; } = "";
    public int VpnProxyPort { get; set; }
    public double VpnPingMs { get; set; }
    public bool VpnProxyAuth { get; set; }

    // ── شبکه محلی و لینک ──
    public LocalNetResult? Local { get; set; }
    public LinkSignal? Signal { get; set; }
    public LinkSignal? WifiSignal { get; set; }     // سیگنال وای‌فای (مستقل از LTE)
    public LinkSignal? LteSignal { get; set; }      // سیگنال LTE (از مودم، اگر خوانده شود)
    public ModemStats? Modem { get; set; }
    public List<SignalSample> SignalHistory { get; set; } = new();
    public FaultCause Cause { get; set; } = FaultCause.Unknown;

    // ── قطع‌شدن بررسی (کاربر Stop کرد) — برای اینکه آلارم الکی ساخته نشود ──
    public bool Cancelled { get; set; }
}

// ───────────────────────────── شبکه محلی (مودم و لینک) ─────────────────────────────

/// <summary>نتیجه‌ی یک تست به مودم (پینگ ICMP یا صفحه‌ی HTTP)</summary>
public sealed class HopResult
{
    public bool Ok { get; set; }
    public double Ms { get; set; } = -1;
    public string Error { get; set; } = "";
}

/// <summary>
/// لایه‌ی محلی: آیا تا مودم (گیت‌وی/آی‌پی مودم) راه هست؟
/// این لایه «مشکل داخل خانه» را از «مشکل بیرون» جدا می‌کند.
/// </summary>
public sealed class LocalNetResult
{
    public bool Enabled { get; set; }
    public string GatewayIp { get; set; } = "";        // گیت‌وی پیش‌فرض سیستم
    public string ModemIp { get; set; } = "";          // آدرس صفحه‌ی مودم (اگر معلوم باشد)
    public string InterfaceName { get; set; } = "";    // نام آداپتور، مثل Wi-Fi
    public string InterfaceType { get; set; } = "";    // WiFi | Ethernet | WWAN | ...
    public bool GatewayReachable { get; set; }
    public double GatewayMs { get; set; } = -1;
    public double GatewayJitterMs { get; set; }
    public int GatewayLossPct { get; set; }
    public bool ModemPageReachable { get; set; }
    public string ModemPageNote { get; set; } = "";    // توضیح اگر فقط ICMP کار کرد
    public bool ModemReachable { get; set; }
    public double ModemMs { get; set; } = -1;
    public string Error { get; set; } = "";
}

/// <summary>سیگنال لینک رادیویی (وای‌فای یا مودم LTE)</summary>
public sealed class LinkSignal
{
    public bool Enabled { get; set; }
    public string Kind { get; set; } = "";             // WiFi | Lte | Ethernet | None
    public string Ssid { get; set; } = "";             // نام وای‌فای یا نام اپراتور
    public int SignalPct { get; set; } = -1;           // 0..100
    public double RssiDbm { get; set; } = double.NaN;  // −۳۰..−۹۰ (وای‌فای) یا RSRP (LTE)
    public int LinkMbps { get; set; } = -1;            // سرعت لینک رادیویی
    public string Note { get; set; } = "";             // منبع یا دلیل نبودِ داده

    // ── جزئیات LTE (اگر از مودم خوانده شود) ──
    public double Rsrp { get; set; } = double.NaN;     // −۸۰ خوب، −۱۱۰ بد
    public double Rsrq { get; set; } = double.NaN;     // −۵ خوب، −۲۰ بد (کیفیت)
    public double Sinr { get; set; } = double.NaN;     // >۱۰ خوب، <۰ بد (نویز)
    public int Band { get; set; } = -1;                // مثلاً ۴۲ برای TD-LTE 3.5GHz
    public string NetworkType { get; set; } = "";      // LTE / 4G / 5G
    public string Operator { get; set; } = "";
    public int Bars { get; set; } = -1;                // ۰..۵ نوار سیگنال مودم
    public string Source { get; set; } = "";           // منبع خوانده‌شده
}

/// <summary>وضعیت لحظه‌ای خودِ مودم (اگر صفحه‌اش خوانده شود)</summary>
public sealed class ModemStats
{
    public bool Readable { get; set; }              // صفحه پاسخ داد و قابل خواندن بود
    public bool LoginRequired { get; set; }         // پاسخ داد ولی رمز می‌خواهد
    public string Model { get; set; } = "";
    public string Firmware { get; set; } = "";
    public string Uptime { get; set; } = "";
    public int ConnectedDevices { get; set; } = -1;
    public string Uplink { get; set; } = "";        // LTE / 4G / 5G / Cable
    public string Vendor { get; set; } = "";        // برند شناسایی‌شده (Huawei/ZTE/…) — برای انتخاب پروفایل در حالت تشخیص خودکار
    public string WanIp { get; set; } = "";
    public string Dns { get; set; } = "";
    public string Note { get; set; } = "";

    // ── درایور اختصاصی MCI LT643 (EG3013TW / GDM7243QT) ──
    public bool MciDetected { get; set; }           // دستگاه از خانواده‌ی MCI شناسایی شد
    public string Scheme { get; set; } = "";        // http | https
    public string SecurityNote { get; set; } = "";   // هشدار فرستادن رمز روی HTTP
    public int SignalLevel { get; set; } = -1;      // ۰..۷ (topicons)
    public string Plmn { get; set; } = "";          // مثلاً 432-11
    public string UeState { get; set; } = "";       // Connected / Disconnected
    public string Scc { get; set; } = "";           // حامل ثانویه (Carrier Aggregation)
    public string RadioExtra { get; set; } = "";    // DL MHz · BW · CQI · CINR
    public string LteFirmware { get; set; } = "";
    public string LteUptime { get; set; } = "";
    public string Serial { get; set; } = "";
    public string Imei { get; set; } = "";
    public string SupportedBands { get; set; } = "";
    public double DlRate { get; set; } = double.NaN;   // بایت/ثانیه
    public double UlRate { get; set; } = double.NaN;
    public double RxTotal { get; set; } = double.NaN;  // بایت از زمان بوت
    public double TxTotal { get; set; } = double.NaN;
    public double MonthGb { get; set; } = double.NaN;  // مصرف ماه جاری مودم
    public double YearGb { get; set; } = double.NaN;   // مجموع ۱۲ ماه ثبت‌شده در مودم
    public ModemDiagnostic? Diagnostic { get; set; }   // گزارش گام‌به‌گام آخرین تلاش
}

/// <summary>
/// نتیجه‌ی «تست اتصال مودم» — گزارش گام‌به‌گام تا هیچ شکستی بی‌صدا نماند.
/// هر خط یک تلاش با آدرس، کد پاسخ و توضیح است.
/// </summary>
public sealed class ModemDiagnostic
{
    public List<string> Lines { get; } = new();
    public bool Ok { get; set; }
    public bool MciDetected { get; set; }
    public string Summary { get; set; } = "";

    public void Add(string line) => Lines.Add(line);
    public void Add(bool ok, string what, string detail = "") =>
        Lines.Add((ok ? "✓ " : "✗ ") + what + (detail.Length > 0 ? " — " + detail : ""));

    public string Text => string.Join(Environment.NewLine, Lines);
}

/// <summary>یک نمونه در تاریخچه‌ی سیگنال — برای دیدن روند و افت‌وخیز</summary>
public sealed class SignalSample
{
    public DateTime Time { get; set; }
    public int Pct { get; set; } = -1;
    public double Dbm { get; set; } = double.NaN;
}

/// <summary>تشخیص علت با مقایسه‌ی سه لایه: وای‌فای/مودم → اپراتور/اینترنت</summary>
public enum FaultCause
{
    Unknown,
    AllGood,        // همه سالم
    Wifi,           // سیگنال شدیداً ضعیف → مشکل وای‌فای
    Modem,          // به مودم نمی‌رسیم → مشکل مودم/وای‌فای/بستر محلی
    Operator,       // مودم سالم، اینترنت بیرون قطع → مشکل اپراتور (TD-LTE/ISP)
    Internet,       // مودم سالم و سایت داخلی هم پاسخ می‌دهد ولی بین‌الملل قطع (فیلترینگ/مسیر)
    External        // مودم سالم، همه‌ی مقاصد بیرونی قطع
}

public sealed class Transition
{
    public DateTime Time { get; set; }
    public int FromLevel { get; set; }
    public int ToLevel { get; set; }
    public TransitionKind Kind { get; set; }
    public Snapshot Snapshot { get; set; } = new();

    public static TransitionKind KindOf(int from, int to)
    {
        if (from <= 1 && to == 3) return TransitionKind.Down;
        if (from == 3 && to <= 1) return TransitionKind.Up;
        if (from <= 1 && to == 2) return TransitionKind.Unstable;
        if (from == 2 && to <= 1) return TransitionKind.Recover;
        if (from == 3 && to == 2) return TransitionKind.PartialUp;
        return TransitionKind.PartialDown;
    }

    /// <summary>رنگ‌بندی/متن بر اساس نوع — برای آیکون سینی و آلارم</summary>
    public bool IsGood => Kind is TransitionKind.Up or TransitionKind.Recover or TransitionKind.PartialUp or TransitionKind.VpnUp;
}
