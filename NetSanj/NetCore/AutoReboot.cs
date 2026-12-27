using System.Globalization;
using System.Text.RegularExpressions;

namespace NetSanj;

// ───────────────────────────── ریبوت خودکار مودم — منطق تصمیم و تأیید ─────────────────────────────
// جدا از I/O تا با تست‌های خالص قابل بررسی باشد (الگوی DebounceLevel/ProxyTransition در Monitor).
//
// قاعده‌ی بحرانی (گزارش ۵.۱): نتیجه‌ی فرمان ریبوت فقط «موفق/ناموفق» نیست.
//   • اگر مودم فرمان را بگیرد و پیش از پاسخ ارتباط را قطع کند، نتیجه «نامشخص» (Indeterminate) است.
//   • تا وقتی نتیجه‌ی فرمان قبلی معلوم نشده (وضعیت Pending)، هرگز فرمان تکراری ارسال نمی‌شود.
//   • تأیید ریبوت غیرمستقیم و «چندنشانه‌ای» است (گزارش بازبینی §4): کاهش Uptime مودم به‌تنهایی
//     نشانه‌ی مستقیم است؛ قطع‌وبازگشت Gateway به‌تنهایی «تأیید قطعی» نیست (ممکن است کابل/وای‌فای
//     لحظه‌ای قطع شده باشد) و فقط وقتی با بازگشت اینترنت خارجی همراه شود ریبوت را تأیید می‌کند؛
//     در نبود شواهد کافی، نتیجه تا پایان پنجره Pending و سپس Unknown می‌ماند.
//   • هر فرمان «ارسال‌شده» (موفق یا نامشخص) در تاریخچه‌ی محدودیت (۲ بار در ۶ ساعت، فاصله‌ی ۳ ساعته) ثبت می‌شود.

/// <summary>نتیجه‌ی ارسال فرمان ریبوت مودم</summary>
public enum RebootOutcome
{
    NotSent,        // فرمان ارسال نشد (نشست/توکن آماده نشد) — مودم قطعاً ریبوت نشده
    Rejected,       // پاسخ قطعی «رد» رسید (HTTP خطا یا صفحه‌ی ورود) — ریبوت انجام نشده
    Succeeded,      // پاسخ موفق HTTP رسید — فرمان اجرا شده است
    Indeterminate   // پس از ارسال پاسخی نرسید — مودم ممکن است ریبوت کرده باشد
}

/// <summary>وضعیت میانی تأیید ریبوت — به‌جای موفق/ناموفق ساده</summary>
public enum RebootVerify
{
    None,       // تلاشی ثبت نشده
    Pending,    // فرمان ارسال شده؛ نتیجه هنوز معلوم نیست — ارسال مجدد ممنوع
    Confirmed,  // ریبوت تأیید شد — کاهش Uptime مودم، یا قطع‌وبازگشت Gateway «همراه با» بازگشت اینترنت (دو نشانه‌ی مستقل)
    Recovered,  // اینترنت برگشت ولی امضای ریبوت دیده نشد
    Unknown     // پنجره‌ی تأیید تمام شد؛ نتیجه معلوم نشد
}

/// <summary>دلیل جلوگیری از ریبوت (یا Allow) — برای نمایش در رابط و تست</summary>
public enum RebootBlockReason
{
    Allow,
    Disabled,            // قابلیت خاموش است
    LocalOff,            // پایش شبکه‌ی محلی خاموش است
    PendingVerification, // نتیجه‌ی فرمان قبلی هنوز معلوم نیست — مهم‌ترین محافظ در برابر ریبوت تکراری
    DnsOnlyFailure,      // خرابی DNS «تأیید شده» و مسیر IP باز است — ریبوت نمی‌کنیم
    IpPathAvailable,     // نمونه‌ها شکستند ولی DNS کار می‌کند و مسیر IP باز است — قطعی کامل نیست (گزارش ۳.۴)
    GatewayDown,         // Gateway پاسخ نمی‌دهد — مشکل داخلی است
    ExternalUp,          // اینترنت خارجی قطع نیست
    BelowThreshold,      // قطعی هنوز به مدت تعیین‌شده نرسیده
    RateLimited,         // سقف ریبوت در بازه‌ی ۶ ساعته پر است
    CooldownActive,      // فاصله‌ی حداقل بین دو ریبوت رعایت نشده
    DailyLimitReached,   // سقف روزانه‌ی ریبوت پر است
    DryRun,              // حالت آزمایشی: شرایط برقرار است ولی فرمان ارسال نمی‌شود
    ModemNotReady,       // مودم MCI شناسایی/خوانده نشده
    MissingCredentials,  // اطلاعات ورود مودم تنظیم نشده
    NoGatewayIp          // آدرس گیت‌وی معلوم نیست
}

/// <summary>محدودیت‌های قابل تنظیم ریبوت خودکار (پیش‌فرض‌ها همان مقادیر مستند گزارش‌اند)</summary>
public sealed class RebootLimits
{
    public int MaxPerWindow { get; set; } = AutoRebootController.DefaultMaxPerWindow;
    public TimeSpan Window { get; set; } = AutoRebootController.DefaultWindow;
    public TimeSpan MinGap { get; set; } = AutoRebootController.DefaultMinGap;
    public int MaxPerDay { get; set; } = 0;   // 0 = بدون سقف روزانه
}

/// <summary>وضعیت زنده‌ی ریبوت خودکار برای نمایش در رابط کاربری</summary>
public sealed class RebootStatusInfo
{
    public bool Pending { get; set; }
    public RebootVerify Verify { get; set; } = RebootVerify.None;
    public DateTime? LastTryAt { get; set; }
    public RebootOutcome? LastOutcome { get; set; }
    public string LastNote { get; set; } = "";
    public int AttemptsInWindow { get; set; }
    public DateTime? OutageSince { get; set; }
    public double OutageMinutes { get; set; } = -1;
    public int ThresholdMinutes { get; set; }
    public RebootBlockReason LastBlock { get; set; } = RebootBlockReason.Disabled;
    public DateTime? NextAllowedAt { get; set; }
}

/// <summary>ورودی‌های لحظه‌ای برای تصمیم ریبوت</summary>
public sealed class RebootFacts
{
    public bool Enabled { get; set; }
    public bool LocalOn { get; set; }
    public bool GatewayAlive { get; set; }
    public bool ModemReady { get; set; }
    public bool CredsPresent { get; set; }
    public bool DryRun { get; set; }           // حالت آزمایشی: فقط گزارش تصمیم، بدون ارسال فرمان
    public string GatewayIp { get; set; } = "";
    public int ThresholdMinutes { get; set; } = 5;
}

/// <summary>
/// ماشین وضعیت ریبوت خودکار — بدون I/O؛ زمان‌ها صریح پاس می‌شوند تا تست‌ها قطعی باشند.
/// </summary>
public sealed class AutoRebootController
{
    /// <summary>حداقل فاصله پیش‌فرض بین دو ریبوت</summary>
    public static readonly TimeSpan DefaultMinGap = TimeSpan.FromHours(3);
    /// <summary>بازه‌ی پیش‌فرض شمارش سقف ریبوت</summary>
    public static readonly TimeSpan DefaultWindow = TimeSpan.FromHours(6);
    /// <summary>حداکثر پیش‌فرض ریبوت در بازه</summary>
    public const int DefaultMaxPerWindow = 2;
    /// <summary>پنجره‌ی تأیید غیرمستقیم نتیجه‌ی ریبوت؛ در این مدت ارسال مجدد ممنوع است</summary>
    public static readonly TimeSpan PendingTimeout = TimeSpan.FromMinutes(15);

    /// <summary>محدودیت‌های قابل تنظیم — از تنظیمات کاربر پر می‌شوند</summary>
    public RebootLimits Limits { get; set; } = new();

    private readonly List<DateTime> _attempts = new();
    private DateTime? _pendingSince;
    private bool _gatewayDroppedWhilePending;   // نشانه‌ی ضعیف: قطع‌وبازگشت Gateway در پنجره‌ی Pending
    private double? _lastUptimeSec;
    private DateTime? _outageSince;
    private DateTime? _unstableSince;
    private DateTime? _signalPoorSince;
    private readonly Queue<(DateTime At, double LossPct)> _unstableSamples = new();
    private bool _dnsSuspected;
    private bool _ipPathAvailable;

    public RebootVerify Verify { get; private set; } = RebootVerify.None;
    public DateTime? LastTryAt { get; private set; }
    public RebootOutcome? LastOutcome { get; private set; }
    public string LastNote { get; private set; } = "";
    public RebootBlockReason LastBlock { get; private set; } = RebootBlockReason.Disabled;

    /// <summary>آیا وضعیت از آخرین ذخیره تغییر کرده و باید پایدار شود؟</summary>
    public bool Dirty { get; private set; }

    public void ClearDirty() => Dirty = false;

    public IReadOnlyList<DateTime> History => _attempts;

    /// <summary>
    /// بازیابی وضعیت پس از راه‌اندازی مجدد برنامه — محدودیت‌ها و وضعیت Pending نباید با Restart دور زده شوند.
    /// </summary>
    public AutoRebootController(IEnumerable<DateTime>? history = null, DateTime? lastTryAt = null,
        RebootOutcome? lastOutcome = null, RebootVerify verify = RebootVerify.None, string lastNote = "")
    {
        if (history != null)
            foreach (var t in history) _attempts.Add(t);
        LastTryAt = lastTryAt;
        LastOutcome = lastOutcome;
        LastNote = lastNote ?? "";
        Verify = verify;
        if (verify == RebootVerify.Pending && lastTryAt != null)
            _pendingSince = lastTryAt;   // ادامه‌ی همان پنجره‌ی تأیید پس از Restart
    }

    // ───────────── مشاهدات (هر بررسی) ─────────────

    /// <summary>
    /// وضعیت اینترنت خارجی از دید نمونه‌ها — گزارش بازبینی ۳.۴: موفقیت TCP به‌تنهایی ثابت نمی‌کند
    /// مشکل «DNS» است. فقط وقتی <paramref name="dnsResolves"/> صریحاً false شده (تست DNS مستقل شکست خورده)
    /// و مسیر IP باز است، تشخیص DnsOnlyFailure مجاز است. اگر DNS کار می‌کند و مسیر IP باز است ولی
    /// نمونه‌های HTTP شکست می‌خورند، وضعیت «IpPathAvailable» ثبت می‌شود (قطعی کامل نیست؛ ریبوت نکن).
    /// </summary>
    public void ObserveExternal(bool allSamplesLost, bool? ipReachable, DateTime now) =>
        ObserveExternal(allSamplesLost, null, ipReachable, now);

    /// <summary>امضای کامل‌تر با نتیجه‌ی تست مستقل DNS (null = تست DNS انجام نشده)</summary>
    public void ObserveExternal(bool allSamplesLost, bool? dnsResolves, bool? ipPathOpen, DateTime now)
    {
        if (!allSamplesLost)
        {
            _outageSince = null;
            _dnsSuspected = false;
            _ipPathAvailable = false;
            return;
        }
        if (ipPathOpen == true)
        {
            // مسیر IP باز است → «قطعی کامل اینترنت» تأیید نشده؛ ریبوت اشتباه ممنوع
            _dnsSuspected = dnsResolves == false;   // فقط با خرابی «تأییدشده‌ی DNS»
            _ipPathAvailable = dnsResolves != false;
            _outageSince = null;
            return;
        }
        _dnsSuspected = false;
        _ipPathAvailable = false;
        if (_outageSince == null) _outageSince = now;
    }

    /// <summary>ثبت ناپایداری اینترنت با میانگین متحرک Loss برای تحمل وصل‌و‌قطع‌های کوتاه</summary>
    public void ObserveExternalQuality(double packetLossPct, DateTime now)
    {
        _unstableSamples.Enqueue((now, Math.Clamp(packetLossPct, 0, 100)));
        while (_unstableSamples.Count > 0 && now - _unstableSamples.Peek().At > TimeSpan.FromMinutes(5))
            _unstableSamples.Dequeue();

        double averageLoss = _unstableSamples.Count == 0 ? 0 : _unstableSamples.Average(x => x.LossPct);
        if (_unstableSamples.Count >= 3 && averageLoss >= 60)
            _unstableSince ??= now;
        else if (_unstableSamples.Count < 3 || averageLoss < 40)
            _unstableSince = null;
    }

    /// <summary>افت شدید سیگنال باید مستقل از وضعیت تست اینترنت پایدار بماند</summary>
    public void ObserveSignalQuality(bool poor, DateTime now)
    {
        if (poor) _signalPoorSince ??= now;
        else _signalPoorSince = null;
    }

    private DateTime? ActiveTriggerSince()
    {
        DateTime? result = _outageSince;
        if (_unstableSince is DateTime unstable && (result == null || unstable < result)) result = unstable;
        if (_signalPoorSince is DateTime signal && (result == null || signal < result)) result = signal;
        return result;
    }

    /// <summary>
    /// در دسترس بودن Gateway — قطع‌وبازگشت آن در وضعیت Pending «نشانه‌ی ضعیف» ثبت می‌شود ولی
    /// به‌تنهایی ریبوت را تأیید نمی‌کند (گزارش بازبینی §4: ممکن است وای‌فای/کابل لحظه‌ای قطع شده باشد).
    /// تأیید فقط با کاهش Uptime، یا همراه شدن همین نشانه با بازگشت اینترنت خارجی.
    /// </summary>
    public void ObserveGateway(bool alive, DateTime now)
    {
        if (_pendingSince != null && now - _pendingSince <= PendingTimeout && !alive)
            _gatewayDroppedWhilePending = true;
    }

    /// <summary>Uptime مودم (ثانیه) — کاهش آن در وضعیت Pending نشانه‌ی «مستقیم» و قطعی ریبوت است</summary>
    public void ObserveUptime(double? uptimeSec, DateTime now)
    {
        if (_pendingSince != null && now - _pendingSince <= PendingTimeout &&
            uptimeSec.HasValue && _lastUptimeSec.HasValue && uptimeSec.Value < _lastUptimeSec.Value)
            ConfirmReboot(now);
        if (uptimeSec.HasValue) _lastUptimeSec = uptimeSec;
    }

    /// <summary>
    /// بازگشت اینترنت در وضعیت Pending — اگر پیش‌تر قطع‌وبازگشت Gateway هم دیده شده باشد، این دو
    /// نشانه‌ی مستقل با هم ریبوت را «تأیید» می‌کنند؛ در غیر این صورت نتیجه «Recovered» است
    /// (اینترنت برگشت؛ نیازی به تأیید ریبوت نیست).
    /// </summary>
    public void ObserveInternet(bool ok, DateTime now)
    {
        if (ok && _pendingSince != null && now - _pendingSince <= PendingTimeout)
        {
            if (_gatewayDroppedWhilePending)
            {
                // دو نشانه‌ی مستقل: Gateway چرخید و اینترنت هم برگشت → ریبوت تأیید شد
                ConfirmReboot(now);
            }
            else
            {
                _pendingSince = null;
                Verify = RebootVerify.Recovered;
                Dirty = true;
            }
        }
    }

    private void ConfirmReboot(DateTime now)
    {
        _pendingSince = null;
        _gatewayDroppedWhilePending = false;
        Verify = RebootVerify.Confirmed;
        Dirty = true;
    }

    // ───────────── تصمیم ─────────────

    /// <summary>آیا الان می‌توان فرمان ریبوت فرستاد؟ خروجی = دلیل جلوگیری یا Allow</summary>
    public RebootBlockReason Evaluate(RebootFacts f, DateTime now)
    {
        var r = EvaluateCore(f, now);
        LastBlock = r;
        return r;
    }

    private RebootBlockReason EvaluateCore(RebootFacts f, DateTime now)
    {
        if (!f.Enabled) { ResetOutage(); return RebootBlockReason.Disabled; }

        // انقضای پنجره‌ی تأیید — نتیجه معلوم نشد ولی باز هم ارسال تا سقف/فاصله آزاد نیست
        if (_pendingSince != null && now - _pendingSince > PendingTimeout)
        {
            _pendingSince = null;
            _gatewayDroppedWhilePending = false;
            Verify = RebootVerify.Unknown;
            Dirty = true;
        }

        if (!f.LocalOn) { ResetOutage(); return RebootBlockReason.LocalOff; }
        if (_pendingSince != null) return RebootBlockReason.PendingVerification;

        if (!f.GatewayAlive)
        {
            ResetOutage();
            return RebootBlockReason.GatewayDown;
        }

        DateTime? triggerSince = ActiveTriggerSince();
        if (triggerSince == null)
        {
            if (_dnsSuspected) return RebootBlockReason.DnsOnlyFailure;
            if (_ipPathAvailable) return RebootBlockReason.IpPathAvailable;
            return RebootBlockReason.ExternalUp;
        }

        int threshold = Math.Clamp(f.ThresholdMinutes, 1, 60);
        if ((now - triggerSince.Value).TotalMinutes < threshold)
            return RebootBlockReason.BelowThreshold;

        int windowCount = CountInWindow(now);
        if (windowCount >= Math.Clamp(Limits.MaxPerWindow, 1, 10)) return RebootBlockReason.RateLimited;

        if (LastCountedAttempt() is DateTime last && now - last < Limits.MinGap)
            return RebootBlockReason.CooldownActive;

        if (Limits.MaxPerDay > 0 && CountInDay(now) >= Limits.MaxPerDay)
            return RebootBlockReason.DailyLimitReached;

        if (!f.ModemReady) { _outageSince = now; return RebootBlockReason.ModemNotReady; }
        if (!f.CredsPresent) { _outageSince = now; return RebootBlockReason.MissingCredentials; }
        if (string.IsNullOrWhiteSpace(f.GatewayIp)) return RebootBlockReason.NoGatewayIp;

        if (f.DryRun) return RebootBlockReason.DryRun;   // همه شرایط آماده است؛ ولی در حالت آزمایشی فرمان نمی‌رود

        return RebootBlockReason.Allow;
    }

    private void ResetOutage()
    {
        _outageSince = null;
        _unstableSince = null;
        _signalPoorSince = null;
        _unstableSamples.Clear();
    }

    // ───────────── ثبت تلاش ─────────────

    /// <summary>
    /// ثبت نتیجه‌ی ارسال فرمان. فقط Succeeded/Indeterminate «ارسال‌شده» حساب می‌شوند:
    /// در تاریخچه‌ی محدودیت می‌روند، فاصله‌ی ۳ ساعته می‌بندند و وضعیت Pending می‌سازند.
    /// </summary>
    public void RecordAttempt(RebootOutcome outcome, string note, DateTime now)
    {
        LastTryAt = now;
        LastOutcome = outcome;
        LastNote = note ?? "";
        switch (outcome)
        {
            case RebootOutcome.Succeeded:
            case RebootOutcome.Indeterminate:
                _attempts.Add(now);
                _pendingSince = now;
                _gatewayDroppedWhilePending = false;
                Verify = RebootVerify.Pending;
                break;
            // NotSent/Rejected: فرمان اجرا نشده؛ با رسیدن دوباره به آستانه، تلاش بعدی آزاد است
        }
        Dirty = true;
    }

    // ───────────── وضعیت برای رابط ─────────────

    private int CountInWindow(DateTime now) => _attempts.Count(t => now - t <= Limits.Window && now - t >= TimeSpan.Zero);

    private int CountInDay(DateTime now) => _attempts.Count(t => now - t <= TimeSpan.FromHours(24) && now - t >= TimeSpan.Zero);

    private DateTime? LastCountedAttempt()
    {
        DateTime? best = null;
        foreach (var t in _attempts)
            if (best == null || t > best) best = t;
        return best;
    }

    private DateTime? OldestInWindow(DateTime now)
    {
        DateTime? oldest = null;
        foreach (var t in _attempts)
            if (now - t <= Limits.Window && now - t >= TimeSpan.Zero && (oldest == null || t < oldest)) oldest = t;
        return oldest;
    }

    public RebootStatusInfo Status(DateTime now, int thresholdMinutes, bool enabled)
    {
        bool pending = _pendingSince != null && now - _pendingSince <= PendingTimeout;
        var next = NextAllowedAt(now, pending);

        return new RebootStatusInfo
        {
            Pending = pending,
            Verify = pending ? RebootVerify.Pending : Verify,
            LastTryAt = LastTryAt,
            LastOutcome = LastOutcome,
            LastNote = LastNote,
            AttemptsInWindow = CountInWindow(now),
            OutageSince = ActiveTriggerSince(),
            OutageMinutes = ActiveTriggerSince() is DateTime trigger ? Math.Max(0, (now - trigger).TotalMinutes) : -1,
            ThresholdMinutes = Math.Clamp(thresholdMinutes, 1, 60),
            LastBlock = enabled ? LastBlock : RebootBlockReason.Disabled,
            NextAllowedAt = next
        };
    }

    private DateTime? NextAllowedAt(DateTime now, bool pending)
    {
        DateTime? next = null;
        void Later(DateTime t) { if (next == null || t > next) next = t; }

        if (pending && _pendingSince != null) Later(_pendingSince.Value + PendingTimeout);
        if (LastCountedAttempt() is DateTime last) Later(last + Limits.MinGap);
        if (CountInWindow(now) >= Math.Clamp(Limits.MaxPerWindow, 1, 10) && OldestInWindow(now) is DateTime oldest) Later(oldest + Limits.Window);
        return next;
    }

    // ───────────── کمکی ─────────────

    /// <summary>
    /// تبدیل متن Uptime مودم (مثل «5 hours, 35 mins, 44 secs») به ثانیه؛ نامشخص = NaN.
    /// کاهش این مقدار امضای ریبوت است.
    /// </summary>
    public static double ParseUptimeSeconds(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return double.NaN;
        double total = 0;
        bool any = false;
        foreach (Match m in Regex.Matches(text, @"(\d+)\s*(day|hour|min|sec)",
                     RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200)))
        {
            any = true;
            double v = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            total += m.Groups[2].Value.ToLowerInvariant() switch
            {
                "day" => v * 86400,
                "hour" => v * 3600,
                "min" => v * 60,
                _ => v
            };
        }
        return any ? total : double.NaN;
    }
}
