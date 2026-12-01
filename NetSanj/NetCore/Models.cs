using System.IO;
using System.Text.Json;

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
    public static string Dir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NetSanj");

    public static string SettingsPath => Path.Combine(Dir, "settings.json");
    public static string HistoryPath => Path.Combine(Dir, "history.csv");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath));
                if (s != null)
                {
                    if (s.DomesticSites == null || s.DomesticSites.Length == 0)
                        s.DomesticSites = new AppSettings().DomesticSites;
                    if (s.Language != "en") s.Language = "fa";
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
    public bool CfOk { get; set; }
    public int CfMs { get; set; }
    public bool GoogleOk { get; set; }
    public int GoogleMs { get; set; }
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

    // ── قطع‌شدن بررسی (کاربر Stop کرد) — برای اینکه آلارم الکی ساخته نشود ──
    public bool Cancelled { get; set; }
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
