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

    public NetMonitor(AppSettings settings) { Settings = settings; }

    public bool Running => _loop != null && !_loop.IsCompleted;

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
        var sites = new List<SiteResult>();
        var tasks = Settings.DomesticSites.Select(async h =>
        {
            var r = await Net.OneShotAsync(h, 443, true, "/", ct);
            return new SiteResult { Host = h, Ok = r.ok, Ms = (int)Math.Max(0, r.ms), Error = r.ok ? "" : (r.err.Length > 0 ? r.err : "timeout") };
        }).ToArray();
        var results = await Task.WhenAll(tasks);
        sites.AddRange(results);
        snap.Domestic = new DomesticResult
        {
            Sites = sites,
            Ok = sites.Any(s => s.Ok),
            AvgMs = sites.Where(s => s.Ok).Select(s => (double)s.Ms).DefaultIfEmpty(-1).Average()
        };

        // ── Geo مستقیم (کش‌شده) ──
        bool needGeo = fetchGeo && (snap.Intl.Ok || snap.Domestic.Ok) &&
                       (_cachedDirectGeo == null || (DateTime.Now - _lastGeoFetch).TotalSeconds > 45);
        if (needGeo)
        {
            _cachedDirectGeo = await Net.GetGeoAsync(ct);
            _lastGeoFetch = DateTime.Now;
        }
        snap.DirectGeo = _cachedDirectGeo;

        // ── پروکسی / فیلترشکن ──
        if (Settings.ProxyEnabled && !string.IsNullOrWhiteSpace(Settings.ProxyHost) && Settings.ProxyPort > 0)
        {
            snap.Proxy = await CheckProxyAsync(ct);
        }

        Evaluate(snap);
        Last = snap;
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
        };
        var t = new List<double>();
        string lastErr = "";
        for (int i = 0; i < 3; i++)
        {
            var r = await Proxy.HttpsPingAsync(Settings.ProxyType, Settings.ProxyHost, Settings.ProxyPort,
                "cp.cloudflare.com", "/generate_204", Settings.TimeoutMs, ct);
            if (r.ok) t.Add(r.ms); else lastErr = r.err;
        }
        p.Reachable = t.Count > 0;
        p.AvgMs = t.Count > 0 ? t.Average() : -1;
        p.JitterMs = t.Count > 1 ? t.Max() - t.Min() : 0;
        p.Error = lastErr;
        if (p.Reachable)
            p.ExitGeo = await Proxy.ExitIpAsync(Settings.ProxyType, Settings.ProxyHost, Settings.ProxyPort, Settings.TimeoutMs, ct);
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
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                Log?.Invoke("خطا در بررسی: " + ex.Message);
                await SafeDelay(8000, ct); continue;
            }

            SnapshotReady?.Invoke(snap);

            if (prev != null && prev.Level != snap.Level)
            {
                TransitionOccurred?.Invoke(new Transition
                {
                    Time = snap.Time,
                    FromLevel = prev.Level,
                    ToLevel = snap.Level,
                    Kind = Transition.KindOf(prev.Level, snap.Level),
                    Snapshot = snap
                });
            }

            int delay = snap.Level == 1 ? Settings.CheckIntervalSec : Settings.FastIntervalSec;
            if (snap.Metered) delay = Math.Max(delay, Settings.CheckIntervalSec * 2);
            await SafeDelay(delay * 1000, ct);
        }
    }

    private static async Task SafeDelay(int ms, CancellationToken ct)
    {
        try { await Task.Delay(ms, ct); } catch { }
    }
}
