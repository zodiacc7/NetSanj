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

    public NetMonitor(AppSettings settings) { Settings = settings; }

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
        try
        {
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
    };

    private async Task<Snapshot> CheckOnceCoreAsync(CancellationToken ct, bool fetchGeo)
    {
        Net.TimeoutMs = Settings.TimeoutMs;
        var snap = new Snapshot { Time = DateTime.Now };
        snap.Metered = Net.IsMetered();

        // ── بین‌الملل (موازی) ──
        var cfTask = Net.HttpPingAsync("cp.cloudflare.com", 443, true, "/generate_204", ct);
        var ggTask = Net.HttpPingAsync("connectivitycheck.gstatic.com", 443, true, "/generate_204", ct);
        await Task.WhenAll(cfTask, ggTask);
        var cf = cfTask.Result; var gg = ggTask.Result;

        snap.Intl = new IntlResult
        {
            CfOk = cf.ok, CfMs = (int)Math.Max(0, cf.ms),
            GoogleOk = gg.ok, GoogleMs = (int)Math.Max(0, gg.ms),
        };
        var okTimes = new List<double>();
        if (cf.ok) okTimes.Add(cf.ms);
        if (gg.ok) okTimes.Add(gg.ms);
        snap.Intl.Ok = okTimes.Count > 0;
        snap.Intl.AvgMs = okTimes.Count > 0 ? okTimes.Average() : -1;
        snap.Intl.JitterMs = okTimes.Count > 1 ? Math.Abs(cf.ms - gg.ms) : 0;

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

        Evaluate(snap);
        Last = snap;
        lock (_events)
        {
            _events.Enqueue((snap.Time, snap.Level, snap.Vpn));
            while (_events.Count > 3000) _events.Dequeue();
        }
        return snap;
    }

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

    private Transition? ProxyTransition(Snapshot snap, Snapshot prev)
    {
        if (snap.Proxy == null && prev.Proxy == null) return null;
        var cur = snap.Vpn;
        var old = prev.Vpn;
        if (cur == old) { _proxyFailStreak = 0; return null; }

        // قطع پروکسی: فقط بعد از ۲ شکست پیاپی (کلاینت فیلترشکن ممکن است لحظه‌ای ری‌استارت شود)
        if (cur == VpnStatus.NotWorking && snap.VpnCase == VpnCase.ProxyUnreachable)
        {
            _proxyFailStreak++;
            if (_proxyFailStreak < 2) return null;
        }
        else _proxyFailStreak = 0;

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
