using System.Diagnostics;

namespace NetSanj;

public sealed class MonitorEventArgs : EventArgs
{
    public Snapshot Snapshot { get; }
    public Snapshot? Previous { get; }
    public MonitorEventArgs(Snapshot s, Snapshot? prev) { Snapshot = s; Previous = prev; }
}

/// <summary>
/// حلقه پایش با بازه تطبیقی:
///   سالم → هر CheckIntervalSec (پیش‌فرض ۶۰ ثانیه)
///   قطع/هشدار → هر FastIntervalSec (پیش‌فرض ۵ ثانیه) تا لحظه دقیق وصل شدن ثبت شود
/// وضعیت‌های گذرا پیش از اعلام، debounce می‌شوند تا پرش‌های تک‌نمونه‌ای آلارم الکی نسازند.
/// </summary>
public sealed class NetMonitor
{
    public AppSettings Settings { get; }
    public event Action<Snapshot>? SnapshotReady;
    public event Action<Transition>? TransitionOccurred;
    public event Action<string>? Log;

    private readonly SemaphoreSlim _checkGate = new(1, 1);
    private CancellationTokenSource? _cts;
    private Task? _loop;
    public Snapshot? Last { get; private set; }
    private GeoInfo? _cachedDirectGeo;
    private DateTime _lastGeoFetch = DateTime.MinValue;

    // ── ضدلرزش (debounce): سطح جدید باید N بار پیوسته تأیید شود ──
    private int _pendingLevel = -1;
    private int _pendingCount;
    private int _committedLevel = -1;

    // ── پروکسی ──
    private int _proxyFailStreak;
    private VpnStatus _reportedVpn = VpnStatus.Unknown;

    // ── تاریخچه رویدادها (تعداد بررسی‌های هر وضعیت؛ برای خلاصه ۲۴ ساعت) ──
    private readonly Queue<(DateTime t, int level, VpnStatus vpn)> _events = new();

    // ── ریبوت خودکار: منطق تصمیم و تأیید در AutoRebootController (جدا و بدون I/O تا تست‌پذیر بماند) ──
    private readonly AutoRebootController _reboot;
    private RebootBlockReason _lastLoggedRebootBlock = RebootBlockReason.Allow;

    public NetMonitor(AppSettings settings)
    {
        Settings = settings;
        // محدودیت‌ها و وضعیت Pending از تنظیمات بازیابی می‌شوند تا با Restart برنامه دور زده نشوند (گزارش ۵.۲)
        RebootOutcome? restoredOutcome =
            Enum.TryParse<RebootOutcome>(settings.LastAutoRebootOutcome, out var o) ? o : (RebootOutcome?)null;
        RebootVerify restoredVerify =
            Enum.TryParse<RebootVerify>(settings.LastAutoRebootVerify, out var v) ? v : RebootVerify.None;
        _reboot = new AutoRebootController(
            settings.AutoRebootHistory,
            settings.LastAutoRebootAt,
            restoredOutcome,
            restoredVerify,
            settings.LastAutoRebootNote);
    }

    /// <summary>وضعیت زنده‌ی ریبوت خودکار برای نمایش در رابط کاربری</summary>
    public RebootStatusInfo RebootStatus =>
        _reboot.Status(DateTime.Now, Settings.AutoRebootOutageMinutes, Settings.AutoRebootEnabled);

    public bool Running => _loop != null && !_loop.IsCompleted;

    /// <summary>تعداد نمونه‌های اخیر با سطح/وضعیت مشخص (برای خلاصه ۲۴ ساعته)</summary>
    public (int healthy, int warn, int down, int total) RecentStats(TimeSpan window)
    {
        lock (_events)
        {
            var cut = DateTime.Now - window;
            var arr = _events.Where(e => e.t >= cut).ToArray();
            return (arr.Count(e => e.level == 1), arr.Count(e => e.level == 2), arr.Count(e => e.level == 3), arr.Length);
        }
    }

    public void Start()
    {
        if (Running) return;
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => LoopAsync(_cts.Token));
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        _cts = null; _loop = null;
    }

    public async Task<Snapshot> CheckOnceAsync(CancellationToken ct, bool fetchGeo = true)
    {
        bool entered = false;
        try
        {
            // بررسی دستی و حلقه‌ی خودکار هرگز هم‌زمان به مودم/شبکه دست نمی‌زنند.
            await _checkGate.WaitAsync(ct);
            entered = true;
            return await CheckOnceCoreAsync(ct, fetchGeo);
        }
        catch (OperationCanceledException)
        {
            // کاربر بررسی را متوقف کرد → این نمونه نباید در ارزیابی/آلارم شمرده شود
            var prev = Last;
            var s = prev == null ? new Snapshot() : CloneSnapshot(prev);
            s.Cancelled = true;
            s.Level = prev?.Level ?? 0;
            return s;
        }
        finally
        {
            if (entered) _checkGate.Release();
        }
    }

    private static Snapshot CloneSnapshot(Snapshot p) => new()
    {
        Time = DateTime.Now, Intl = p.Intl, Domestic = p.Domestic, Proxy = p.Proxy,
        DirectGeo = p.DirectGeo, Score = p.Score, Level = p.Level, Metered = p.Metered,
        GeoAgeSec = p.GeoAgeSec, DomesticOk = p.DomesticOk, DomesticTotal = p.DomesticTotal,
        DomesticWarn = p.DomesticWarn, BestDomestic = p.BestDomestic, BestDomesticMs = p.BestDomesticMs,
        Vpn = p.Vpn, VpnCase = p.VpnCase, VpnCountry = p.VpnCountry, VpnIsp = p.VpnIsp, VpnIp = p.VpnIp,
        VpnProxyType = p.VpnProxyType, VpnProxyHost = p.VpnProxyHost, VpnProxyPort = p.VpnProxyPort,
        VpnPingMs = p.VpnPingMs, VpnProxyAuth = p.VpnProxyAuth,
        Local = p.Local, Signal = p.Signal, WifiSignal = p.WifiSignal, LteSignal = p.LteSignal,
        Modem = p.Modem, SignalHistory = p.SignalHistory, Cause = p.Cause,
    };

    private async Task<Snapshot> CheckOnceCoreAsync(CancellationToken ct, bool fetchGeo)
    {
        Net.TimeoutMs = Settings.TimeoutMs;
        var snap = new Snapshot { Time = DateTime.Now };
        snap.Metered = Net.IsMetered();

        // ── لایه‌ی محلی (مودم/وای‌فای) — قبل از تست‌های بیرونی، چون این‌ها اینترنت مصرف نمی‌کنند ──
        var localTask = Settings.ModemMonitoringActive ? CheckLocalAsync(ct) : null;

        // ── بین‌الملل: سه مقصد، چند نمونه از هر کدام؛ Jitter بین نمونه‌های همان مقصد است ──
        // پاسخ‌ها با کد وضعیت/محتوای مورد انتظار راستی‌آزمایی می‌شوند تا نتایج جعلی فایروال «وصل» حساب نشوند
        // (مقصد سوم — Firefox — روی شبکه‌ای غیرمعمول‌تر از Cloudflare/Google است)
        var cfTask = SampleIntlHostAsync("cp.cloudflare.com", "/generate_204", 204, "", ct);
        var ggTask = SampleIntlHostAsync("connectivitycheck.gstatic.com", "/generate_204", 204, "", ct);
        var altTask = SampleIntlHostAsync(AltProbeHost, "/success.txt", 200, "success", ct);
        await Task.WhenAll(cfTask, ggTask, altTask);
        var cfSamples = cfTask.Result;
        var ggSamples = ggTask.Result;
        var altSamples = altTask.Result;
        var allSamples = cfSamples.Concat(ggSamples).Concat(altSamples).ToArray();
        var okTimes = allSamples.Where(x => x.HasValue).Select(x => x!.Value).ToList();

        snap.Intl = new IntlResult
        {
            CfOk = cfSamples.Any(x => x.HasValue),
            CfMs = (int)Math.Max(0, cfSamples.Where(x => x.HasValue).Select(x => x!.Value).DefaultIfEmpty(0).Average()),
            GoogleOk = ggSamples.Any(x => x.HasValue),
            GoogleMs = (int)Math.Max(0, ggSamples.Where(x => x.HasValue).Select(x => x!.Value).DefaultIfEmpty(0).Average()),
            AltHost = AltProbeHost,
            AltOk = altSamples.Any(x => x.HasValue),
            AltMs = (int)Math.Max(0, altSamples.Where(x => x.HasValue).Select(x => x!.Value).DefaultIfEmpty(0).Average()),
            SampleCount = allSamples.Length,
            LostCount = allSamples.Count(x => !x.HasValue),
            PacketLossPct = CalculatePacketLossPct(allSamples.Length, okTimes.Count),
            JitterMs = MeanAvailableJitter(CalculateJitter(cfSamples), CalculateJitter(ggSamples), CalculateJitter(altSamples)),
            Ok = okTimes.Count > 0,
            AvgMs = okTimes.Count > 0 ? okTimes.Average() : -1
        };

        // ── داخلی (موازی، فقط HEAD) ──
        Net.TimeoutMs = Math.Min(Settings.TimeoutMs, 6000);   // سایت‌های داخلی بعضاً کندند؛ ولی نباید کل بررسی را معطل کنند
        try
        {
            var tasks = Settings.DomesticSites.Select(async h =>
            {
                var r = await Net.OneShotAsync(h, 443, true, "/", ct);
                return new SiteResult { Host = h, Ok = r.ok, Ms = (int)Math.Max(0, r.ms), Error = r.ok ? "" : (r.err.Length > 0 ? r.err : "timeout") };
            }).ToArray();
            snap.Domestic = new DomesticResult
            {
                Sites = (await Task.WhenAll(tasks)).ToList(),
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { snap.Domestic = new DomesticResult { Sites = new List<SiteResult>() }; }
        finally { Net.TimeoutMs = Settings.TimeoutMs; }

        snap.Domestic.Ok = snap.Domestic.Sites.Any(s => s.Ok);
        snap.Domestic.AvgMs = snap.Domestic.Sites.Where(s => s.Ok).Select(s => (double)s.Ms).DefaultIfEmpty(-1).Average();
        snap.DomesticOk = snap.Domestic.Sites.Count(x => x.Ok);
        snap.DomesticTotal = snap.Domestic.Sites.Count;
        snap.DomesticWarn = snap.Domestic.Sites.Count(x => x.Ok && x.Ms > 1500);
        var best = snap.Domestic.Sites.Where(x => x.Ok).OrderBy(x => x.Ms).FirstOrDefault();
        if (best != null) { snap.BestDomestic = best.Host; snap.BestDomesticMs = best.Ms; }

        // ── Geo مستقیم (کش‌شده) ──
        bool needGeo = fetchGeo && (snap.Intl.Ok || snap.Domestic.Ok) &&
                       (_cachedDirectGeo == null || (DateTime.Now - _lastGeoFetch).TotalSeconds > 45);
        if (needGeo)
        {
            var g = await Net.GetGeoAsync(ct);
            if (g != null)
            {
                _cachedDirectGeo = g;
                _lastGeoFetch = DateTime.Now;
            }
        }
        snap.DirectGeo = _cachedDirectGeo;
        snap.GeoAgeSec = _cachedDirectGeo == null ? -1 : (int)(DateTime.Now - _lastGeoFetch).TotalSeconds;

        // ── پروکسی / فیلترشکن ──
        if (Settings.ProxyEnabled && !string.IsNullOrWhiteSpace(Settings.ProxyHost) && Settings.ProxyPort > 0)
        {
            snap.Proxy = await CheckProxyAsync(ct);
        }

        // ── نتیجه‌ی لایه‌ی محلی (اگر زمانش رسیده باشد) ──
        if (localTask != null)
        {
            try
            {
                var (local, signal) = await localTask;
                snap.Local = local;
                if (signal != null) snap.Signal = signal;
                snap.WifiSignal = _lastWifi;
                snap.LteSignal = _lastLte;
                snap.Modem = _lastModemStats;
                snap.SignalHistory = _signalHistory.ToList();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                // حتی اگر لایه‌ی محلی بترکد، کاربر باید دلیل را ببیند
                snap.Local = new LocalNetResult { Enabled = true, Error = ex.GetType().Name };
            }
        }
        else
        {
            // لایه‌ی محلی خاموش است → کارت سیگنال نباید بی‌صدا خالی بماند
            snap.Local = new LocalNetResult
            {
                Enabled = false,
                Error = "تست مودم و سیگنال خاموش است — در تنظیمات، «تست مودم و سیگنال وای‌فای» را روشن کنید"
            };
        }

        await CheckAutoRebootAsync(snap, ct);
        Evaluate(snap);
        Last = snap;
        lock (_events)
        {
            _events.Enqueue((snap.Time, snap.Level, snap.Vpn));
            while (_events.Count > 3000) _events.Dequeue();
        }
        return snap;
    }

    private async Task CheckAutoRebootAsync(Snapshot snap, CancellationToken ct)
    {
        // ── تأیید غیرمستقیم نتیجه‌ی فرمان قبلی — حتی وقتی ارسال جدید مجاز نیست (گزارش ۵.۱) ──
        _reboot.ObserveGateway(snap.Local?.GatewayReachable == true, snap.Time);
        _reboot.ObserveUptime(AutoRebootController.ParseUptimeSeconds(snap.Modem?.Uptime), snap.Time);
        _reboot.ObserveInternet(snap.Intl.Ok, snap.Time);

        // ── تفکیک DNS / مسیر IP / HTTP (گزارش بازبینی ۳.۴) — تست DNS و تست IP «مستقل» از هم ──
        // نکته: موفقیت TCP به‌تنهایی خرابی DNS را ثابت نمی‌کند؛ DnsFailure فقط وقتی ثبت می‌شود که
        // تست DNS مستقل واقعاً شکست خورده باشد و مسیر IP باز باشد.
        bool allLost = snap.Intl.SampleCount > 0 && snap.Intl.LostCount >= snap.Intl.SampleCount;
        bool? ipPathOpen = null;
        bool? dnsResolves = null;
        if (allLost && Settings.AutoRebootEnabled && Settings.ModemMonitoringActive)
        {
            var ipTask = Net.IpPathOpenAsync(ct);
            var dnsTask = Net.DnsResolvesAsync(ct);
            ipPathOpen = await ipTask;
            dnsResolves = await dnsTask;
            snap.Intl.DnsFailure = ipPathOpen == true && dnsResolves == false;
        }
        _reboot.ObserveExternal(allLost, dnsResolves, ipPathOpen, snap.Time);
        _reboot.ObserveExternalQuality(snap.Intl.PacketLossPct, snap.Time);
        _reboot.ObserveSignalQuality(IsSeverelyPoorLteSignal(snap.LteSignal, snap.Modem), snap.Time);

        // محدودیت‌های قابل تنظیم کاربر — پیش از هر تصمیم از تنظیمات خوانده می‌شوند
        // محدودیت‌ها از سه فیلد کاربر: «حداکثر 1 ریبوت در هر N ساعت» یعنی هم فاصله‌ی N ساعته و هم
        // سقف سازگار در بازه‌ی ۶ ساعته (ceil(6/N)) — تا برچسب رابط گمراه‌کننده نباشد.
        // با مقدار پیش‌فرض N=3 همان «۲ ریبوت در ۶ ساعت» قبلی به‌دست می‌آید (رفتار پیش‌فرض تغییر نمی‌کند).
        int gapHours = Math.Clamp(Settings.AutoRebootMinGapHours, 1, 24);
        _reboot.Limits = new RebootLimits
        {
            MaxPerWindow = Math.Clamp((int)Math.Ceiling(6.0 / gapHours), 1, 6),
            MinGap = TimeSpan.FromHours(gapHours),
            MaxPerDay = Math.Clamp(Settings.AutoRebootDailyMax, 0, 10)
        };

        int threshold = Math.Clamp(Settings.AutoRebootOutageMinutes, 1, 60);
        var reason = _reboot.Evaluate(new RebootFacts
        {
            Enabled = Settings.AutoRebootEnabled,
            LocalOn = Settings.ModemMonitoringActive,
            GatewayAlive = snap.Local?.GatewayReachable == true,
            ModemReady = snap.Modem is { MciDetected: true, Readable: true },
            CredsPresent = !string.IsNullOrWhiteSpace(Settings.ModemLoginUser) && !string.IsNullOrEmpty(Settings.ModemLoginPass),
            DryRun = Settings.AutoRebootDryRun,
            GatewayIp = snap.Local?.GatewayIp ?? "",
            ThresholdMinutes = threshold
        }, snap.Time);

        if (reason != RebootBlockReason.Allow)
        {
            // فقط دلایل مهم، یک بار گفته می‌شوند (نه در هر بررسی) — بقیه در وضعیت ریبوت رابط می‌آیند
            if (reason != _lastLoggedRebootBlock)
            {
                if (reason == RebootBlockReason.PendingVerification)
                    Log?.Invoke("ریبوت خودکار: نتیجه‌ی فرمان قبلی هنوز معلوم نیست؛ فرمان تکراری ارسال نمی‌شود");
                else if (reason == RebootBlockReason.DnsOnlyFailure)
                    Log?.Invoke("ریبوت خودکار انجام نشد: خرابی DNS تأیید شد (نام‌ها resolve نمی‌شوند ولی مسیر IP باز است)");
                else if (reason == RebootBlockReason.IpPathAvailable)
                    Log?.Invoke("ریبوت خودکار انجام نشد: DNS کار می‌کند و مسیر IP باز است — قطعی کامل اینترنت تأیید نشد");
                else if (reason == RebootBlockReason.DryRun)
                    Log?.Invoke("ریبوت خودکار (حالت آزمایشی): شرایط ریبوت برقرار است ولی فرمانی ارسال نمی‌شود");
                _lastLoggedRebootBlock = reason;
            }
            if (_reboot.Dirty) PersistRebootState();
            return;
        }
        _lastLoggedRebootBlock = RebootBlockReason.Allow;

        string host = snap.Local!.GatewayIp;
        Log?.Invoke($"اختلال پایدار اینترنت یا افت شدید سیگنال به مدت {threshold} دقیقه؛ ارسال فرمان ریبوت نرم مودم");
        var (outcome, note) = await LocalNet.RebootMciAsync(host, Settings.GatewayHttpPort,
            Settings.ModemLoginUser, Settings.ModemLoginPass, Math.Clamp(Settings.TimeoutMs, 2500, 10000),
            Settings.ModemHttpsFirst, ct);

        // هر فرمان «ارسال‌شده» (موفق یا نامشخص) ثبت می‌شود تا در محدودیت‌ها شمرده شود
        _reboot.RecordAttempt(outcome, note, snap.Time);
        PersistRebootState();
        Log?.Invoke(outcome switch
        {
            RebootOutcome.Succeeded => "ریبوت خودکار: " + note,
            RebootOutcome.Indeterminate => "ریبوت خودکار — نتیجه نامشخص: " + note + "؛ تا مشخص شدن وضعیت مودم فرمان تکراری نمی‌رود",
            _ => "ریبوت خودکار انجام نشد: " + note
        });
    }

    private static bool IsSeverelyPoorLteSignal(LinkSignal? signal, ModemStats? modem)
    {
        if (signal == null || modem is not { MciDetected: true, Readable: true }) return false;
        if (modem.SignalLevel is >= 0 and <= 1) return true;
        if (signal.SignalPct is >= 0 and <= 20) return true;

        bool weakRsrp = !double.IsNaN(signal.Rsrp) && signal.Rsrp <= -115;
        bool poorRsrq = !double.IsNaN(signal.Rsrq) && signal.Rsrq <= -17;
        bool poorSinr = !double.IsNaN(signal.Sinr) && signal.Sinr <= -3;
        return weakRsrp && (poorRsrq || poorSinr);
    }

    /// <summary>پایدارسازی تاریخچه و وضعیت ریبوت در settings.json تا با Restart برنامه دور زده نشود</summary>
    private void PersistRebootState()
    {
        Settings.AutoRebootHistory = _reboot.History.ToList();
        Settings.LastAutoRebootAt = _reboot.LastTryAt;
        Settings.LastAutoRebootOutcome = _reboot.LastOutcome?.ToString() ?? "";
        Settings.LastAutoRebootVerify = _reboot.Verify.ToString();
        Settings.LastAutoRebootNote = _reboot.LastNote;
        SettingsStore.Save(Settings);
        _reboot.ClearDirty();
    }

    /// <summary>مقصد سوم و غیرمعمول — شبکه‌ای متفاوت از Cloudflare/Google (مقاوم در برابر جعل پاسخ فایروال)</summary>
    private const string AltProbeHost = "detectportal.firefox.com";

    private static async Task<List<double?>> SampleIntlHostAsync(string host, string path, int expectCode, string expectBody, CancellationToken ct)
    {
        const int samples = 3;
        var results = new List<double?>(samples);
        for (int i = 0; i < samples; i++)
        {
            var r = await Net.HttpProbeAsync(host, 443, true, path, expectCode, expectBody, ct);
            results.Add(r.ok ? r.ms : null);
            if (i + 1 < samples) await Task.Delay(150, ct);
        }
        return results;
    }

    internal static double CalculateJitter(IReadOnlyList<double?> samples)
    {
        double sum = 0;
        int pairs = 0;
        double? previous = null;
        foreach (var sample in samples)
        {
            if (!sample.HasValue) { previous = null; continue; }
            if (previous.HasValue)
            {
                sum += Math.Abs(sample.Value - previous.Value);
                pairs++;
            }
            previous = sample;
        }
        return pairs == 0 ? double.NaN : sum / pairs;
    }

    private static double MeanAvailableJitter(params double[] values)
    {
        var valid = values.Where(double.IsFinite).ToArray();
        return valid.Length == 0 ? 0 : valid.Average();
    }

    internal static double CalculatePacketLossPct(int total, int succeeded) =>
        total <= 0 ? 0 : Math.Clamp((total - succeeded) * 100.0 / total, 0, 100);

    private async Task<ProxyCheck> CheckProxyAsync(CancellationToken ct)
    {
        var p = new ProxyCheck
        {
            Enabled = true,
            Type = Settings.ProxyType,
            Host = Settings.ProxyHost,
            Port = Settings.ProxyPort,
            Auth = !string.IsNullOrEmpty(Settings.ProxyUser),
        };
        string user = Settings.ProxyUser, pass = Settings.ProxyPass;
        var t = new List<double>();
        string lastErr = "";
        for (int i = 0; i < 3; i++)
        {
            var r = await Proxy.HttpsPingAsync(Settings.ProxyType, Settings.ProxyHost, Settings.ProxyPort,
                "cp.cloudflare.com", "/generate_204", Settings.TimeoutMs, user, pass, ct);
            if (r.ok) t.Add(r.ms); else lastErr = r.err;
        }
        p.Reachable = t.Count > 0;
        p.AvgMs = t.Count > 0 ? t.Average() : -1;
        p.JitterMs = t.Count > 1 ? t.Max() - t.Min() : 0;
        p.Error = lastErr;
        if (p.Reachable)
            p.ExitGeo = await Proxy.ExitIpAsync(Settings.ProxyType, Settings.ProxyHost, Settings.ProxyPort,
                Settings.TimeoutMs, user, pass, ct);
        return p;
    }

    // ───────────── لایه‌ی محلی: مودم و لینک رادیویی ─────────────

    private DateTime _lastLocalProbe = DateTime.MinValue;
    private LinkSignal? _lastWifi;
    private LocalNetResult? _lastLocal;
    private LinkSignal? _lastSignal;

    /// <summary>
    /// تست محلی: گیت‌وی/مودم با ICMP و HTTP، و سیگنال وای‌فای/مودم LTE.
    /// برای کم‌مصرفی، سیگنال و صفحه‌ی مودم فقط هر ۳۰ ثانیه خوانده می‌شوند؛
    /// اما وقتی اینترنت بیرون قطع است، هر بررسی (هر ۵ ثانیه) دوباره تست می‌شود
    /// تا لحظه‌ی برگشتن مودم دقیق مشخص شود.
    /// </summary>
    private ModemStats? _lastModemStats;
    private readonly List<SignalSample> _signalHistory = new();

    private async Task<(LocalNetResult?, LinkSignal?)> CheckLocalAsync(CancellationToken ct)
    {
        bool down = Last?.Level >= 2;
        var age = DateTime.Now - _lastLocalProbe;
        // در وضعیت قطعی هر بررسی (۵ ثانیه) و در سلامت هر ۱۵ ثانیه — تا روند سیگنال زنده بماند
        bool due = down ? age.TotalSeconds > 2 : age.TotalSeconds > 15;

        if (!due && _lastLocal != null)
            return (_lastLocal, _lastSignal);

        var r = new LocalNetResult { Enabled = true };
        try
        {
            var ad = LocalNet.DetectAdapter(Settings.GatewayOverride);
            if (ad == null)
            {
                r.Error = "گیت‌وی/آداپتور فعال پیدا نشد";
                _lastLocal = r; _lastLocalProbe = DateTime.Now;
                return (r, _lastSignal);
            }

            r.InterfaceName = ad.InterfaceName;
            r.InterfaceType = ad.Type;
            r.GatewayIp = ad.GatewayIp;
            r.ModemIp = LocalNet.GuessModemIp(ad.GatewayIp, ad.LocalIp);

            // ۱) ICMP به گیت‌وی (سبک‌ترین راه تشخیص «مودم زنده است»)
            if (Settings.GatewayPingEnabled && ad.GatewayIp.Length > 0)
            {
                var ping = await LocalNet.PingAsync(ad.GatewayIp, 3, Math.Min(700, Settings.TimeoutMs), ct);
                r.GatewayReachable = ping.ok;
                r.GatewayMs = ping.avgMs;
                r.GatewayJitterMs = ping.jitterMs;
                r.GatewayLossPct = ping.lossPct;
                r.Error = ping.err;
            }

            // ۲) صفحه‌ی مودم: زنده بودن + خواندن وضعیت رادیویی (LTE)
            if (Settings.GatewayHttpEnabled && (ad.GatewayIp.Length > 0 || ad.LocalIp.Length > 0))
            {
                foreach (var cand in LocalNet.ModemCandidates(ad.GatewayIp, ad.LocalIp).Take(2))
                {
                    var info = await LocalNet.ReadModemAsync(cand, Settings.GatewayHttpPort,
                        Settings.ModemLoginUser, Settings.ModemLoginPass,
                        string.IsNullOrWhiteSpace(Settings.ModemSignalPath) ? null : Settings.ModemSignalPath,
                        Math.Min(2200, Settings.TimeoutMs), Settings.ModemHttpsFirst, ct);

                    bool answered = info.signal.SignalPct >= 0 || info.stats.Readable || info.stats.LoginRequired ||
                                    LocalNet.HasRadioData(info.signal.Note);
                    // اگر هیچ پاسخی نبود، این کاندید را رد کن
                    if (!answered && !info.stats.Readable)
                    {
                        // یک درخواست سبک برای «زنده بودن» (ممکن است فقط صفحه لاگین بدهد)
                        var probe = await LocalNet.ProbePageAsync(cand, Settings.GatewayHttpPort,
                            Math.Min(1800, Settings.TimeoutMs), ct);
                        if (!probe.ok) continue;
                        r.ModemPageReachable = true;
                        r.ModemIp = cand;
                        r.ModemMs = probe.ms;
                        if (probe.code is 401 or 403)
                        {
                            _lastModemStats = new ModemStats { LoginRequired = true, Note = "مودم پاسخ می‌دهد؛ صفحه رمز دارد" };
                            _lastSignal = new LinkSignal { Enabled = true, Kind = "Lte", Note = "مودم زنده است ولی صفحه‌اش رمز دارد — برای دیدن سیگنال، در تنظیمات نام کاربری/رمز مودم را وارد کنید" };
                        }
                        break;
                    }

                    r.ModemPageReachable = true;
                    r.ModemIp = cand;
                    if (r.GatewayIp.Length == 0) r.GatewayIp = cand;
                    r.ModemMs = r.ModemMs > 0 ? r.ModemMs : 1;
                    _lastModemStats = info.stats;
                    if (info.stats.Diagnostic is { Lines.Count: > 0 } md)
                        r.ModemPageNote = md.Summary.Length > 0 ? md.Summary : r.ModemPageNote;
                    if (info.signal.SignalPct >= 0 || !double.IsNaN(info.signal.Rsrp) || info.signal.Note.Length > 0)
                        _lastLte = info.signal;
                    break;
                }
                if (!r.ModemPageReachable && r.GatewayReachable)
                    r.ModemPageNote = "مودم به پینگ جواب می‌دهد ولی صفحه‌ی وب ندارد";
            }

            r.ModemReachable = r.GatewayReachable || r.ModemPageReachable;

            // ۳) سیگنال وای‌فای (بین لپ‌تاپ و مودم) — مستقل از LTE
            if (ad.IsWireless)
            {
                var wifi = await LocalNet.GetWifiSignalAsync(ct);
                wifi.LinkMbps = wifi.LinkMbps > 0 ? wifi.LinkMbps : (int)Math.Min(int.MaxValue, ad.LinkSpeedBps / 1_000_000);
                _lastWifi = wifi;
                _lastSignal = wifi;
            }
            else
            {
                _lastWifi = new LinkSignal { Enabled = true, Kind = ad.Type, Note = "اتصال کابلی — سیگنال رادیویی لازم نیست" };
                _lastSignal = _lastWifi;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { r.Error = ex.GetType().Name; }

        _lastLocal = r;
        _lastLocalProbe = DateTime.Now;

        // ثبت در تاریخچه‌ی سیگنال (برای نمودار) — فقط وقتی داده داریم
        if (Settings.SignalHistoryEnabled && _lastSignal != null && _lastSignal.SignalPct >= 0)
        {
            _signalHistory.Add(new SignalSample
            {
                Time = DateTime.Now,
                Pct = _lastSignal.SignalPct,
                Dbm = !double.IsNaN(_lastSignal.Rsrp) ? _lastSignal.Rsrp : _lastSignal.RssiDbm,
            });
            while (_signalHistory.Count > 240) _signalHistory.RemoveAt(0);   // ~۱ ساعت با بازه‌ی ۱۵ ثانیه
        }

        return (r, _lastSignal);
    }

    private LinkSignal? _lastLte;

    /// <summary>تاریخچه‌ی اخیر سیگنال برای نمودار رابط</summary>
    public IReadOnlyList<SignalSample> SignalHistory
    {
        get { lock (_signalHistory) return _signalHistory.ToArray(); }
    }

    // ───────────── ارزیابی وضعیت ─────────────

    public static void Evaluate(Snapshot s)
    {
        // ── امتیاز و سطح کلی ──
        int intlPts, domPts;
        if (s.Intl.Ok)
        {
            double ms = s.Intl.AvgMs;
            intlPts = ms < 120 ? 50 : ms < 250 ? 42 : ms < 450 ? 34 : ms < 800 ? 24 : 12;
        }
        else intlPts = 0;

        if (s.Domestic.Ok)
        {
            int okCount = s.Domestic.Sites.Count(x => x.Ok);
            int totalN = Math.Max(1, s.Domestic.Sites.Count);
            double ratio = (double)okCount / totalN;
            double ms = s.Domestic.AvgMs;
            domPts = (int)Math.Round(50 * ratio * (ms < 200 ? 1 : ms < 500 ? 0.85 : ms < 1200 ? 0.6 : 0.35));
        }
        else domPts = 0;

        s.Score = intlPts + domPts;

        if (s.Intl.Ok && s.Domestic.Ok)
            s.Level = s.Score >= 75 ? 1 : 2;
        else if (!s.Intl.Ok && !s.Domestic.Ok)
            s.Level = 3;
        else
            s.Level = 2;

        // ── تشخیص «خانه یا بیرون» بر اساس سه لایه ──
        s.Cause = ClassifyFault(s);

        // ── تشخیص فیلترشکن (دودویی) ──
        var p = s.Proxy;
        if (p != null && p.Enabled)
        {
            s.VpnProxyType = p.Type;
            s.VpnProxyHost = p.Host;
            s.VpnProxyPort = p.Port;
            s.VpnPingMs = p.AvgMs;
            s.VpnProxyAuth = p.Auth;

            if (!p.Reachable)
            {
                s.Vpn = VpnStatus.NotWorking;
                s.VpnCase = VpnCase.ProxyUnreachable;
            }
            else if (p.ExitGeo != null && s.DirectGeo != null)
            {
                if (!string.Equals(p.ExitGeo.Ip, s.DirectGeo.Ip, StringComparison.Ordinal))
                {
                    s.Vpn = VpnStatus.Active;
                    s.VpnCase = VpnCase.ProxyExitChanged;
                    SetGeo(s, p.ExitGeo);
                }
                else
                {
                    s.Vpn = VpnStatus.NotWorking;
                    s.VpnCase = VpnCase.ProxySameExit;
                    SetGeo(s, p.ExitGeo);
                }
            }
            else if (p.ExitGeo != null)
            {
                // IP مستقیم را نمی‌دانیم؛ ولی خروجی پروکسی که خوانده شد مسیر پروکسی است
                s.Vpn = VpnStatus.Active;
                s.VpnCase = VpnCase.ProxyExitChanged;
                SetGeo(s, p.ExitGeo);
            }
            else
            {
                // پروکسی وصل است ولی IP خروجی خوانده نشد؛ بر اساس IP مستقیم قضاوت می‌کنیم
                VerdictFromDirectGeo(s);
            }
        }
        else
        {
            VerdictFromDirectGeo(s);
        }
    }

    /// <summary>
    /// «مشکل داخل خانه است یا بیرون؟»
    ///
    /// ابتدا لایه‌ی محلی (تا مودم) را می‌سنجیم:
    ///   • به مودم نمی‌رسیم            → مشکل مودم/وای‌فای/بستر محلی (Modem)
    ///   • سیگنال وای‌فای خیلی ضعیف    → مشکل وای‌فای (Wifi) — حتی اگر اینترنت وصل باشد
    ///   • مودم سالم ولی هیچ مقصد بیرونی جواب نمی‌دهد → مشکل اپراتور/TD-LTE (Operator)
    ///   • مودم سالم و سایت داخلی جواب می‌دهد ولی بین‌الملل نه → فیلترینگ/مسیر خارج (Internet)
    ///   • همه سالم                   → AllGood
    /// </summary>
    public static FaultCause ClassifyFault(Snapshot s)
    {
        var local = s.Local;
        bool localOn = local != null && local.Enabled;
        bool modemDown = localOn && local!.GatewayIp.Length > 0 && !local.ModemReachable;
        bool modemOk = localOn && local!.ModemReachable;

        // ۱) به مودم نمی‌رسیم → مشکل داخل خانه
        if (modemDown) return FaultCause.Modem;

        // ۲) سیگنال وای‌فای شدیداً ضعیف، مستقل از وضعیت اینترنت علت محتمل است
        var sig = s.Signal;
        bool weakWifi = sig != null && sig.Kind == "WiFi" && sig.SignalPct >= 0 && sig.SignalPct < 30;

        bool intlOk = s.Intl.Ok;
        bool domOk = s.Domestic.Ok;

        if (intlOk && domOk)
            return weakWifi ? FaultCause.Wifi : FaultCause.AllGood;

        // ۳) مودم سالم است ولی بیرون وصل نیست → تقصیر بیرون
        if (modemOk)
        {
            if (!intlOk && domOk) return FaultCause.Internet;   // داخلی هست، بین‌الملل نه → فیلترینگ/مسیر
            if (!intlOk && !domOk) return FaultCause.Operator;  // هیچ چیز بیرون نیست → اپراتور
            return FaultCause.Operator;
        }

        if (!intlOk && domOk) return FaultCause.Internet;
        return FaultCause.Unknown;
    }

    private static void SetGeo(Snapshot s, GeoInfo g)
    {
        s.VpnCountry = g.Country;
        s.VpnIsp = g.Isp;
        s.VpnIp = g.Ip;
    }

    private static void VerdictFromDirectGeo(Snapshot s)
    {
        var g = s.DirectGeo;
        if (g == null)
        {
            s.Vpn = VpnStatus.Unknown;
            s.VpnCase = VpnCase.GeoMissing;
            return;
        }
        SetGeo(s, g);
        if (g.IsIran)
        {
            s.Vpn = VpnStatus.Inactive;
            s.VpnCase = VpnCase.IranIp;
        }
        else
        {
            s.Vpn = VpnStatus.Active;
            s.VpnCase = VpnCase.ForeignIp;
        }
    }

    // ───────────── حلقه ─────────────

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            Snapshot snap;
            Snapshot? prev = Last;
            try
            {
                snap = await CheckOnceAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                Log?.Invoke("خطا در بررسی: " + ex.Message);
                await SafeDelay(8000, ct); continue;
            }

            SnapshotReady?.Invoke(snap);

            // ── سطح: debounce (قطعی/بهبودی باید دو نمونه پیوسته تأیید شود) ──
            if (prev != null && !snap.Cancelled)
            {
                var levelEvent = DebounceLevel(snap, prev);
                if (levelEvent != null) TransitionOccurred?.Invoke(levelEvent);

                // ── فیلترشکن: تغییر وضعیت هم رویداد است (فعال ↔ وصل نیست) ──
                var vpnEvent = ProxyTransition(snap, prev);
                if (vpnEvent != null) TransitionOccurred?.Invoke(vpnEvent);
            }

            int delay = snap.Level == 1 ? Settings.CheckIntervalSec : Settings.FastIntervalSec;
            if (snap.Metered) delay = Math.Max(delay, Settings.CheckIntervalSec * 2);
            await SafeDelay(delay * 1000, ct);
        }
    }

    /// <summary>
    /// سطح خام هر بررسی، در صورت تداوم، به سطح «گزارش‌شده» تبدیل می‌شود.
    /// خروجی null = تغییر قابل -گزارشی نیست.
    /// </summary>
    internal Transition? DebounceLevel(Snapshot snap, Snapshot prev)
    {
        int raw = snap.Level;
        if (_committedLevel < 0) _committedLevel = prev.Level;

        if (raw == _committedLevel) { _pendingLevel = -1; _pendingCount = 0; return null; }

        if (raw != _pendingLevel) { _pendingLevel = raw; _pendingCount = 1; }
        else _pendingCount++;

        // قطع/هشدار: باید «۲ نمونه پیوسته» تأیید شود تا نویز شبکه و تایم‌اوتِ گذرا آلارم نسازد.
        // برگشت به سالم: فوری اعلام می‌شود (کاربر نباید برای خبر خوب صبر کند).
        int need = raw == 1 ? 1 : 2;
        if (_pendingCount < need) return null;

        // «از» همان سطحِ گزارش‌شده‌ی قبلی است، نه سطح خامِ نمونه‌ی قبل
        // (وگرنه ۱→۳ بعد از دو نمونه، به‌اشتباه ۳→۳ و PartialDown ثبت می‌شد)
        int from = _committedLevel;
        _committedLevel = raw;
        _pendingLevel = -1; _pendingCount = 0;
        return new Transition
        {
            Time = snap.Time,
            FromLevel = from,
            ToLevel = raw,
            Kind = Transition.KindOf(from, raw),
            Snapshot = snap
        };
    }

    internal Transition? ProxyTransition(Snapshot snap, Snapshot prev)
    {
        if (snap.Proxy == null || snap.Vpn == VpnStatus.Unknown) return null;
        var cur = snap.Vpn;

        // شکست‌های متوالی باید حتی وقتی وضعیت دو Snapshot یکسان است شمرده شوند.
        // قبلاً مقایسه cur با prev.Vpn قبل از افزایش شمارنده، آن را هر بار صفر می‌کرد.
        if (cur == VpnStatus.NotWorking && snap.VpnCase == VpnCase.ProxyUnreachable)
        {
            _proxyFailStreak++;
            if (_proxyFailStreak < 2) return null;
        }
        else
        {
            _proxyFailStreak = 0;
        }

        if (cur == _reportedVpn) return null;
        _reportedVpn = cur;
        return new Transition
        {
            Time = snap.Time,
            FromLevel = prev.Level,
            ToLevel = snap.Level,
            Kind = cur == VpnStatus.Active ? TransitionKind.VpnUp : TransitionKind.VpnDown,
            Snapshot = snap
        };
    }

    private static async Task SafeDelay(int ms, CancellationToken ct)
    {
        try { await Task.Delay(ms, ct); } catch { }
    }
}
