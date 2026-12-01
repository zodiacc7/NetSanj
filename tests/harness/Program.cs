using NetSanj;

Console.OutputEncoding = System.Text.Encoding.UTF8;

var s = new AppSettings { TimeoutMs = 5000 };
var mon = new NetMonitor(s);

void Print(Snapshot x)
{
    Console.WriteLine($"--- time={x.Time:HH:mm:ss} level={x.Level} score={x.Score} metered={x.Metered}");
    Console.WriteLine($"INTL ok={x.Intl.Ok} cf={x.Intl.CfOk}/{x.Intl.CfMs}ms google={x.Intl.GoogleOk}/{x.Intl.GoogleMs}ms avg={x.Intl.AvgMs:0} jitter={x.Intl.JitterMs:0}");
    foreach (var site in x.Domestic.Sites)
        Console.WriteLine($"DOM  {site.Host,-24} ok={site.Ok,-5} {site.Ms,5}ms {site.Error}");
    var g = x.DirectGeo;
    Console.WriteLine("GEO  " + (g == null ? "null" : $"{g.Ip} {g.CountryCode} {g.Country} isp={g.Isp} hosting={g.IsHosting} proxy={g.IsProxy} src={g.Source}"));
    if (x.Proxy != null)
    {
        Console.WriteLine($"PROXY type={x.Proxy.Type} {x.Proxy.Host}:{x.Proxy.Port} reachable={x.Proxy.Reachable} avg={x.Proxy.AvgMs:0}ms jitter={x.Proxy.JitterMs:0} err={x.Proxy.Error}");
        var e = x.Proxy.ExitGeo;
        Console.WriteLine("EXIT " + (e == null ? "null" : $"{e.Ip} {e.CountryCode} {e.Country} isp={e.Isp}"));
    }
    Console.WriteLine($"VPN  {x.Vpn} case={x.VpnCase} ip={x.VpnIp} country={x.VpnCountry} isp={x.VpnIsp}");
    Console.WriteLine($"STATUS [{x.Level}] score={x.Score}");
}

// ۱) بدون پروکسی
Console.WriteLine("=== [1] direct ===");
var a = await mon.CheckOnceAsync(CancellationToken.None);
Print(a);

// ۲) SOCKS5 محلی
Console.WriteLine("\n=== [2] SOCKS5 127.0.0.1:10808 ===");
s.ProxyEnabled = true; s.ProxyType = "SOCKS5"; s.ProxyHost = "127.0.0.1"; s.ProxyPort = 10808;
var b = await mon.CheckOnceAsync(CancellationToken.None);
Print(b);

// ۳) HTTP CONNECT محلی
Console.WriteLine("\n=== [3] HTTP 127.0.0.1:10809 ===");
s.ProxyType = "HTTP"; s.ProxyPort = 10809;
var c = await mon.CheckOnceAsync(CancellationToken.None);
Print(c);

// ۴) پروکسی بسته (خطا)
Console.WriteLine("\n=== [4] dead proxy 127.0.0.1:65000 ===");
s.ProxyType = "SOCKS5"; s.ProxyPort = 65000;
var d = await mon.CheckOnceAsync(CancellationToken.None);
Print(d);
s.ProxyEnabled = false;

// ۵) تست سرعت ۱ مگ
Console.WriteLine("\n=== [5] speed 1MB down ===");
try
{
    var sw = System.Diagnostics.Stopwatch.StartNew();
    double bps = await Net.SpeedDownAsync(1, CancellationToken.None);
    sw.Stop();
    Console.WriteLine($"DOWN {bps / 1024.0:0.0} KB/s ({bps * 8 / 1e6:0.00} Mbps) in {sw.ElapsedMilliseconds}ms");
}
catch (Exception ex) { Console.WriteLine("speed down failed: " + ex.Message); }

Console.WriteLine("\n=== [6] evaluate scenarios ===");
// سناریوی «خارج وصل، داخل قطع» → سطح ۲
var sc = new Snapshot
{
    Intl = new IntlResult { Ok = true, AvgMs = 90 },
    Domestic = new DomesticResult { Ok = false, Sites = new List<SiteResult> { new() { Host = "digikala.com", Ok = false }, new() { Host = "aparat.com", Ok = false } } },
    DirectGeo = new GeoInfo { Ip = "1.2.3.4", CountryCode = "DE", Country = "Germany", Isp = "Hetzner Online GmbH" },
};
NetMonitor.Evaluate(sc);
Console.WriteLine($"filtered-intl scenario: level={sc.Level} score={sc.Score} vpn={sc.Vpn}  | ");

var sc2 = new Snapshot
{
    Intl = new IntlResult { Ok = false },
    Domestic = new DomesticResult { Ok = false, Sites = new List<SiteResult> { new() { Host = "a", Ok = false } } },
};
NetMonitor.Evaluate(sc2);
Console.WriteLine($"total outage: level={sc2.Level} score={sc2.Score}");

var sc3 = new Snapshot
{
    Intl = new IntlResult { Ok = true, AvgMs = 60 },
    Domestic = new DomesticResult { Ok = true, AvgMs = 300, Sites = new List<SiteResult> { new() { Host = "a", Ok = true } } },
    DirectGeo = new GeoInfo { Ip = "5.238.1.1", CountryCode = "IR", Country = "Iran", Isp = "TCI" },
};
NetMonitor.Evaluate(sc3);
Console.WriteLine($"healthy IR: level={sc3.Level} score={sc3.Score} vpn={sc3.Vpn}/{sc3.VpnCase}");
Console.WriteLine("\nDONE");
