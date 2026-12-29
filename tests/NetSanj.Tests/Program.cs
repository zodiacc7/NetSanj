using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using NetSanj;

namespace NetSanj.Tests;

// ───────────────────────────── تست‌های خودکار منطق پایش و شبکه ─────────────────────────────
// این برنامه بدون وابستگی خارجی (بدون xUnit/NuGet) اجرا می‌شود تا در CI ویندوز هم سبک باشد.
// خروجی: هر تست یک خط، در پایان کد خروج ۰ = همه پاس.

internal static class Program
{
    private static int _pass;
    private static readonly List<string> _fails = new();
    private static readonly TestKit.Report _report = new();

    private static async Task<int> Main()
    {
        // تنظیم OutputEncoding وقتی خروجی ریدایرکت شده باشد می‌تواند throw کند (نکته‌ی ویندوز CI)
        try { Console.OutputEncoding = Encoding.UTF8; } catch { }
        try
        {
            return await RunAll();
        }
        catch (Exception ex)
        {
            // اگر جایی بیرون از Test() ترکید، باز هم گزارش بنویس تا در CI دیده شود
            Console.WriteLine("FATAL: " + ex);
            _fails.Add("FATAL: " + ex.GetType().Name + ": " + ex.Message);
            _report.Results.Add(new TestKit.TestResult
            {
                Name = "runner", Status = "fail",
                Error = ex.GetType().Name + ": " + ex.Message,
                Detail = ex.StackTrace?.Split('\n').FirstOrDefault()
            });
            TestKit.WriteReport(_report);
            return 1;
        }
    }

    private static async Task<int> RunAll()
    {
        _report.Runtime = ".NET " + Environment.Version;
        _report.Os = Environment.OSVersion.ToString();
        Console.WriteLine("NetSanj tests — .NET " + Environment.Version);
        Console.WriteLine("──────────────────────────────────────────────");

        await Test("Evaluate: سالم با IP ایران → VPN خاموش", EvaluateHealthyIran);
        await Test("Evaluate: پینگ بالا → هشدار (سطح ۲)", EvaluateSlowWarn);
        await Test("Evaluate: هر دو مسیر قطع → سطح ۳", EvaluateTotalOutage);
        await Test("Evaluate: فقط داخلی قطع → داخلی/بین‌الملل متمایز", EvaluateDomesticOnly);
        await Test("Evaluate: پروکسی با IP متفاوت → فعال", EvaluateProxyActive);
        await Test("Evaluate: پروکسی با همان IP → وصل نیست", EvaluateProxySameExit);
        await Test("Evaluate: پروکسی پاسخ نمی‌دهد → وصل نیست", EvaluateProxyUnreachable);
        await Test("Evaluate: خارج از ایران بدون پروکسی → فعال", EvaluateForeignNoProxy);
        await Test("Evaluate: بدون IP → نامشخص", EvaluateGeoMissing);
        await Test("Transition.KindOf: نقشه کامل حالت‌ها", KindOfMapping);
        await Test("Keep-alive: درخواست تکراری روی یک اتصال سالم می‌ماند", HttpKeepAliveReuse);
        await Test("Keep-alive: پاسخ بدنه‌دار (خلاف قرارداد HEAD) اتصال را خراب نمی‌کند", HttpBodyOnHead);
        await Test("Keep-alive: Connection: close اتصال را بازنشسته می‌کند", HttpConnectionClose);
        await Test("Proxy: SOCKS5 بدون احراز هویت", SocksNoAuth);
        await Test("Proxy: SOCKS5 با نام کاربری/رمز درست", SocksAuthOk);
        await Test("Proxy: SOCKS5 با رمز غلط → خطای روشن", SocksAuthWrong);
        await Test("Proxy: HTTP CONNECT با Basic Auth", HttpConnectBasic);
        await Test("Proxy: HTTP CONNECT بدون نیاز به Auth", HttpConnectNoAuth);
        await Test("Proxy: پروکسیِ نیازمند احراز هویت، درخواست بی‌اعتبار را رد می‌کند", HttpAuthRequired);
        await Test("Monitor: debounce قطعی (۲ نمونه) و بهبودی فوری", DebounceLogic);
        await Test("Monitor: قطعی گذرای یک‌نمونه‌ای آلارم نمی‌سازد", DebounceTransient);
        await Test("Monitor: دو شکست متوالی VPN هشدار می‌سازد", ProxyDebounce);
        await Test("Intl: جیتر از نمونه‌های متوالی هر مقصد و Loss از کل نمونه‌ها", IntlMetrics);
        await Test("Geo: تجزیه JSON هر سه منبع", GeoParsing);
        await Test("Local: هر پنج سناریوی «خانه یا بیرون»", FaultClassification);
        await Test("Local: تشخیص سیگنال وای‌فای ضعیف به‌عنوان علت", WeakWifiDetection);
        await Test("Local: تبدیل درصد سیگنال ↔ dBm", SignalConversion);
        await Test("Local: خواندن سیگنال/اپراتور از مودم LTE (Huawei/ZTE/MIFI)", LteRadioParsing);
        await Test("Local: جدول کیفیت سیگنال و تبدیل RSRP→درصد", SignalQualityMatrix);
        await Test("Local: اطلاعات مودم (مدل/فرم‌ور/WAN/دستگاه‌ها)", ModemInfoParsing);
        await Test("Local: صفحه‌ی مودم با پاسخ 401 هم «زنده» حساب می‌شود", ModemPageHttp);
        await Test("Local: خواندن کامل سیگنال از سرور مودم (ReadModemAsync)", ModemReadFromPage);
        await Test("MCI: پارس RSRP/RSRQ/SINR/باند از wirelessstatus.cgi", MciRadioParsing);
        await Test("MCI: NONE→NaN، PLMN→اپراتور، فرکانس→باند", MciValueParsing);
        await Test("MCI: سطح سیگنال، اطلاعات سیستم، مصرف و سرعت", MciStatsParsing);
        await Test("MCI: تشخیص دستگاه و مقاومت در برابر XML خراب", MciDetection);
        await Test("MCI: شکست هرگز بی‌صدا نیست (گزارش گام‌به‌گام)", MciFailureIsNeverSilent);
        await Test("MCI: صفحه‌ی ورود/303 و حدس سازنده", MciLoginPageDetection);
        await Test("MCI: توصیف پاسخ و تشخیص داده‌ی سیگنال در کاوش", MciDescribeAndSignalDetection);
        await Test("MCI: تشخیص وب‌سرور catch-all (همه = صفحهٔ ورود)", MciCatchAllDetection);
        await Test("HA6400: پارس wirelessstatus واقعی (HAR) + پهنای‌باند کیلوهرتزی", Ha6400RadioParsing);
        await Test("HA6400: انگشت‌نگاری صفحهٔ ورود (خانوادهٔ MCI)", Ha6400FamilyDetection);
        await Test("HA6400: جریان کامل لاگین و خواندن (سرور شبیه‌ساز)", Ha6400EndToEnd);
        await Test("HA6400: state=2 → logoutAllusers و ادامه", Ha6400StateTwoLogout);
        await Test("HA6400: رمز غلط → state=4 با پیام روشن (قفل هرگز بی‌صدا نیست)", Ha6400WrongPassword);
        await Test("HA6400: کاوش با رمز → endpointهای سیگنال ★", Ha6400ProbeWithCreds);
        await Test("Reboot: فرمان Command=Reset با پاسخ موفق → Succeeded", RebootSendOk);
        await Test("Reboot: قطع ارتباط پس از ارسال → Indeterminate (نه ناموفق قطعی)", RebootSendDrop);
        await Test("Reboot: پاسخ HTTP ناموفق → Rejected", RebootSendError);
        await Test("Reboot: صفحه‌ی ورود به‌جای پاسخ → نشست منقضی، Rejected", RebootSendLoginPage);
        await Test("Reboot: هرگز RestoreDefault فرستاده نمی‌شود", RebootNeverFactoryReset);
        await Test("Reboot: HA6400 — توکن تازهٔ meta صفحه (سازوکار تأییدشده روی دستگاه واقعی)", RebootHa6400FreshPageStokOk);
        await Test("Reboot: HA6400 بدون meta توکن → مودم با صفحهٔ ورود رد می‌کند (هرگز Succeeded نیست)", RebootHa6400NoPageMetaRefused);
        await Test("Reboot: ورود موفق بدون X-Stok با مدل ناشناخته → HA6400 تفسیر نمی‌شود؛ ارسال نمی‌شود (ایراد ۱)", RebootUnknownModelNotSent);
        await Test("Reboot: LT640 با X-Stok → ارسال با X-Stok (ایراد ۱)", RebootLt643WithStokOk);
        await Test("Reboot: LT643 بدون X-Stok (خطای دریافت توکن) → ارسال نمی‌شود (ایراد ۱)", RebootStokMechanismUnknownNotSent);
        await Test("Reboot: خرابی systeminfo → مدل شناسایی نشد → ارسال نمی‌شود (ایراد ۱)", RebootModelDetectFailedNotSent);
        await Test("Reboot: قطع ارتباط «پیش از ارسال» → NotSent نه نامشخص (۳.۳)", RebootPreSendDropNotSent);
        await Test("Reboot: میزبان عمومی/نامعتبر → ارسال نمی‌شود (§5.8)", RebootPublicHostBlocked);
        await Test("Reboot: Redirect غیرهم‌مبدأ → موفق حساب نمی‌شود و دنبال هم نمی‌شود (ایراد ۲)", RebootCrossOriginRedirectNotSucceeded);
        await Test("Reboot: Redirect هم‌مبدأ دنبال می‌شود (ایراد ۲)", RebootSameOriginRedirectFollowed);
        await Test("Classify: طبقه‌بندی مدل و خطای ارسال — واحدهای خالص (ایراد ۱ و ۳)", ModelAndSendFailureClassification);
        await Test("Security: مقصد عمومی (URL/IP) پیش از هر درخواستی رد می‌شود (بند ۴.۷)", TransportRejectsPublicUrlAndIp);
        await Test("Security: DNS Rebinding — حل‌شدن به IP عمومی رد می‌شود (بند ۴.۷)", TransportDnsRebindingRejected);
        await Test("Security: نگهبان اتصالِ خودِ لایه، مقصد عمومی را پیش از شبکه می‌بندد (بند ۴.۴)", TransportConnectGuardBlocksPublicTarget);
        await Test("Security: Basic Authorization با Redirect به مبدأ دیگر نمی‌رود (بند ۴.۶)", ProbeBasicAuthNotForwardedOnRedirect);
        await Test("Security: گواهی خودامضا فقط برای IP خصوصی محلی (بند ۴.۵)", TlsSelfSignedOnlyForLocalIpTarget);
        await Test("Security: ریبوت با IP/دامنه‌ی عمومی → ارسال نمی‌شود + PolicyBlocked=NotSent (بند ۴.۷)", RebootPublicIpLiteralBlocked);
        await Test("Reboot: ورود ناموفق → NotSent و شمرده نمی‌شود", RebootLoginFailureNotSent);
        await Test("Policy: نتیجه‌ی نامشخص ارسال مجدد را مسدود می‌کند (بحرانی)", PolicyIndeterminateBlocksResend);
        await Test("Policy: چرخه‌ی Gateway به‌تنهایی تأیید قطعی نیست (§4)", PolicyGatewayCycleAloneNotEnough);
        await Test("Policy: چرخه‌ی Gateway + بازگشت اینترنت = دو نشانه‌ی مستقل → تأیید (§4)", PolicyGatewayCyclePlusRecoveryConfirms);
        await Test("Policy: کاهش Uptime مودم ریبوت را تأیید می‌کند", PolicyUptimeDropConfirms);
        await Test("Policy: بازگشت اینترنت در Pending → Recovered", PolicyRecoveryResolves);
        await Test("Policy: انقضای پنجره‌ی تأیید → Unknown و باز هم ارسال نمی‌شود", PolicyPendingExpiry);
        await Test("Policy: سقف ۲ ریبوت در ۶ ساعت و فاصله‌ی ۳ ساعته", PolicyRateLimits);
        await Test("Policy: تاریخچه و Pending از Restart برنامه حفظ می‌شوند", PolicyPersistAcrossRestart);
        await Test("Policy: خرابی تأییدشده‌ی DNS ریبوت نمی‌کند (۳.۴)", PolicyDnsFailureBlocks);
        await Test("Policy: مسیر IP باز + DNS سالم → IpPathAvailable، نه خرابی DNS (۳.۴)", PolicyIpPathAvailableNoReboot);
        await Test("Policy: قطعی کوتاه‌تر از آستانه → BelowThreshold و با بازگشت صفر می‌شود", PolicyThreshold);
        await Test("Policy: افت شدید سیگنال مستقل از قطعی اینترنت محرک ریبوت است", PolicySignalQualityTrigger);
        await Test("Policy: افت شدید سیگنال با مسیر IP باز هم محرک ریبوت است", PolicySignalOverridesIpPath);
        await Test("Policy: Packet Loss متناوب با میانگین متحرک تشخیص داده می‌شود", PolicyIntermittentLossTrigger);
        await Test("Policy: Gateway در دسترس نیست → ریبوت نمی‌شود", PolicyGatewayDownBlocks);
        await Test("Policy: مودم آماده/اطلاعات ورود نیست → ریبوت نمی‌شود", PolicyModemNotReadyBlocks);
        await Test("Policy: وقتی همه شرایط هست Allow می‌دهد", PolicyAllowWhenAllConditions);
        await Test("Uptime: پارس متن Uptime مودم", UptimeParsing);
        await Test("Pool: بیست درخواست هم‌زمان روی یک مقصد — همه موفق", PoolConcurrentRequests);
        await Test("ModemUI: پایش مودم فقط با فعال‌سازی + انتخاب نوع فعال می‌شود", ModemMonitoringActiveMatrix);
        await Test("Settings: فایل قدیمی بدون کلید ModemType → مهاجرت به auto", LegacySettingsMigration);
        await Test("Policy: سقف‌ها و فاصله‌ی سفارشی کاربر (Limits) اعمال می‌شوند", PolicyCustomLimits);
        await Test("Policy: سقف روزانه‌ی ریبوت (MaxPerDay) و ۰ = بدون سقف", PolicyDailyCap);
        await Test("Policy: حالت آزمایشی (Dry Run) هرگز Allow نمی‌شود", PolicyDryRun);
        await Test("Intl: راستی‌آزمایی سخت‌گیرانه — پاسخ جعلی فایروال رد می‌شود", HttpProbeStrictVerification);
        await Test("Profiles: همه‌ی پروفایل‌های رسمی مخزن معتبرند (NMP-1)", ShippedProfilesValid);
        await Test("Profiles: فهرست index.json و sha256 فایل‌ها درست است", ProfileIndexAndHashes);
        await Test("Validator: هر شش نمونه‌ی نامعتبر رد می‌شوند (بند ۸ گزارش)", InvalidFixturesRejected);
        await Test("Validator: نسخه‌ی قالب ناشناخته رد می‌شود", UnknownFormatVersionRejected);
        await Test("Validator: فرمان خطرناک بدون سیاست/تأیید رد می‌شود", DangerousCommandNeedsPolicy);
        await Test("Validator: متریک ناسازگار (جهت/بازه/نام ناشناخته) رد می‌شود", MetricValidationRules);
        await Test("Validator: متغیر تعریف‌نشده، retry بی‌سقف و چرخه‌ی then رد می‌شوند", LoginVariableAndCycleChecks);
        await Test("Resolver: رمزگذاری زمینه‌ای و جلوگیری از تزریق (بند ۳.۱)", VariableResolverSecurity);
        await Test("TargetPolicy: مقصد خصوصی/عمومی، IPv4/IPv6 و پورت‌ها (بند ۳.۲)", TargetPolicyRules);
        await Test("GuardedHttp: loopback پیش‌فرض مسدود و فقط با opt-in باز می‌شود (۳.۲)", GuardedHttpLoopbackPolicy);
        await Test("GuardedHttp: Redirect به مقصد عمومی و مقصد عمومیِ اولیه رد می‌شوند (۳.۲)", GuardedHttpRedirectAndPublicBlocked);
        await Test("Resolver: حذف راز کوتاه، فهرست صریح حساس و نویسه‌ی کنترلی هدر (۳.۶)", ResolverRedactionAndControlChars);
        await Test("Validator: پورت خارج از فهرست مجاز، بازتعریف استخراج و نام رزرو (۳.۷)", ValidatorPortAndExtractRules);
        await Test("Store: شناسه/فایل تکراری در فهرست رد و نسخه‌ی ناشناخته با پیام روشن (۳.۸)", StoreIndexDuplicatesAndVersionMessage);
        await Test("Store: فقط پوشه‌ی کاربر بارگذاری می‌شود — هیچ پروفایلی داخل برنامه نیست (بند ۱)", StoreReloadAndUserOverride);
        await Test("Store: پارس فهرست (با برچسب دوزبانه) و انتخاب پروفایل‌های نیازمند به‌روزرسانی", StoreIndexParseAndDiff);
        await Test("Store: نگاشت نوع‌های قدیمی به شناسه‌ی پروفایل", StoreLegacyTypeNormalization);
        await Test("Store: نگاشت مدل/برند شناسایی‌شده به شناسه‌ی پروفایل — تابع خالص (بند ۱)", StoreProfileIdForModelAndVendor);
        await Test("Store: دریافت «فقط فهرست» از سرور محلی — هیچ پروفایلی دانلود نمی‌شود (بند ۳)", StoreFetchIndexDownloadsNothing);
        await Test("Store: دانلود تکی — سالم ذخیره، bad-sha/bad-content رد (بند ۲)", StoreDownloadSingleProfileRules);
        await Test("Store: EnsureProfile فقط همان یک پروفایل را دانلود می‌کند (بند ۱ و ۲)", StoreEnsureDownloadsOnlyThatOne);
        await Test("Store: مقصد در دسترس نیست → پیام روشن، بدون استثنا", StoreUpdateUnreachableGraceful);

        Console.WriteLine("──────────────────────────────────────────────");
        TestKit.WriteReport(_report);
        Console.WriteLine($"PASS: {_pass}   FAIL: {_fails.Count}   (report: {TestKit.ReportPath})");
        bool ci = Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true";
        foreach (var f in _fails)
        {
            Console.WriteLine("   ✗ " + f);
            if (ci) Console.WriteLine("::error title=Test failed::" + f.Replace("\n", " "));
        }
        return _fails.Count == 0 ? 0 : 1;
    }

    private static async Task Test(string name, Func<Task> body)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            await body().WaitAsync(TimeSpan.FromSeconds(30));
            _pass++;
            Console.WriteLine($"  ✓ {name}  ({sw.ElapsedMilliseconds} ms)");
            _report.Results.Add(new TestKit.TestResult { Name = name, Ms = sw.ElapsedMilliseconds });
            TestKit.WriteReport(_report);
        }
        catch (Exception ex)
        {
            _fails.Add($"{name} → {ex.GetType().Name}: {ex.Message}");
            Console.WriteLine($"  ✗ {name}  ({sw.ElapsedMilliseconds} ms) — {ex.Message}");
            _report.Results.Add(new TestKit.TestResult
            {
                Name = name, Status = "fail", Ms = sw.ElapsedMilliseconds,
                Error = ex.GetType().Name + ": " + ex.Message,
                Detail = ex.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("Program.cs"))?.Trim(),
            });
            TestKit.WriteReport(_report);
        }
    }

    private sealed class AssertFailed(string message) : Exception(message);

    private static void Assert(bool cond, string msg)
    {
        // در فایل‌های تستی .NET 8 با <ImplicitUsings> نماد Assert داخلیِ xUnit وجود ندارد؛ کلاس خودمان کافی است
        if (!cond) throw new AssertFailed(msg);
    }

    private static Task IntlMetrics()
    {
        double?[] samples = { 10, 12, 15, null, 30 };
        Assert(Math.Abs(NetMonitor.CalculateJitter(samples) - 2.5) < 0.001,
            "jitter must be mean absolute delta of adjacent successful samples; got " + NetMonitor.CalculateJitter(samples));
        Assert(Math.Abs(NetMonitor.CalculatePacketLossPct(5, 4) - 20) < 0.001,
            "packet loss must be 1/5 = 20%");
        Assert(NetMonitor.CalculatePacketLossPct(0, 0) == 0, "empty sample set must not divide by zero");
        return Task.CompletedTask;
    }

    private static Task ProxyDebounce()
    {
        var monitor = new NetMonitor(new AppSettings());
        var previous = new Snapshot
        {
            Level = 1, Vpn = VpnStatus.Active,
            Proxy = new ProxyCheck { Enabled = true }
        };
        Snapshot Failed() => new()
        {
            Level = 1, Vpn = VpnStatus.NotWorking, VpnCase = VpnCase.ProxyUnreachable,
            Proxy = new ProxyCheck { Enabled = true }
        };
        var first = Failed();
        Assert(monitor.ProxyTransition(first, previous) == null, "one failed sample must not alert");
        var second = Failed();
        var down = monitor.ProxyTransition(second, first);
        Assert(down?.Kind == TransitionKind.VpnDown, "second consecutive failure must alert");
        var third = Failed();
        Assert(monitor.ProxyTransition(third, second) == null, "same continuing outage must not duplicate alert");

        var recovered = new Snapshot
        {
            Level = 1, Vpn = VpnStatus.Active, VpnCase = VpnCase.ProxyExitChanged,
            Proxy = new ProxyCheck { Enabled = true }
        };
        Assert(monitor.ProxyTransition(recovered, third)?.Kind == TransitionKind.VpnUp,
            "recovery must be reported immediately");
        return Task.CompletedTask;
    }

    // ───────────── Evaluate ─────────────

    private static Snapshot Snap(bool intlOk, double intlMs, bool domOk, double domMs = 200, GeoInfo? geo = null, int domCount = 5)
    {
        var sites = Enumerable.Range(0, domCount).Select(i => new SiteResult { Host = "s" + i, Ok = domOk, Ms = domOk ? (int)domMs : 0 }).ToList();
        return new Snapshot
        {
            Intl = new IntlResult { Ok = intlOk, AvgMs = intlMs, CfOk = intlOk, GoogleOk = intlOk, CfMs = (int)intlMs, GoogleMs = (int)intlMs },
            Domestic = new DomesticResult { Ok = domOk, AvgMs = domOk ? domMs : -1, Sites = sites },
            DirectGeo = geo,
        };
    }

    private static Task EvaluateHealthyIran()
    {
        var s = Snap(true, 80, true, 150, new GeoInfo { Ip = "5.1.1.1", CountryCode = "IR", Country = "Iran" });
        NetMonitor.Evaluate(s);
        Assert(s.Level == 1, "level=" + s.Level);
        Assert(s.Vpn == VpnStatus.Inactive, "vpn=" + s.Vpn);
        Assert(s.Score > 90, "score=" + s.Score);
        return Task.CompletedTask;
    }

    private static Task EvaluateSlowWarn()
    {
        var s = Snap(true, 900, true, 900, new GeoInfo { Ip = "5.1.1.1", CountryCode = "IR" });
        NetMonitor.Evaluate(s);
        Assert(s.Level == 2, "level=" + s.Level);
        return Task.CompletedTask;
    }

    private static Task EvaluateTotalOutage()
    {
        var s = Snap(false, -1, false);
        NetMonitor.Evaluate(s);
        Assert(s.Level == 3, "level=" + s.Level);
        Assert(s.Score == 0, "score=" + s.Score);
        return Task.CompletedTask;
    }

    private static Task EvaluateDomesticOnly()
    {
        var s = Snap(true, 70, false, geo: new GeoInfo { Ip = "1.1.1.1", CountryCode = "DE" });
        NetMonitor.Evaluate(s);
        Assert(s.Level == 2, "level=" + s.Level);
        return Task.CompletedTask;
    }

    private static Task EvaluateProxyActive()
    {
        var s = Snap(true, 100, true, 300, new GeoInfo { Ip = "5.1.1.1", CountryCode = "IR" });
        s.Proxy = new ProxyCheck { Enabled = true, Reachable = true, AvgMs = 200, Type = "SOCKS5", Host = "127.0.0.1", Port = 10808,
                                   ExitGeo = new GeoInfo { Ip = "45.1.1.1", CountryCode = "DE", Country = "Germany" } };
        NetMonitor.Evaluate(s);
        Assert(s.Vpn == VpnStatus.Active, "vpn=" + s.Vpn);
        Assert(s.VpnCase == VpnCase.ProxyExitChanged, "case=" + s.VpnCase);
        Assert(s.VpnIp == "45.1.1.1", "ip=" + s.VpnIp);
        return Task.CompletedTask;
    }

    private static Task EvaluateProxySameExit()
    {
        var s = Snap(true, 100, true, 300, new GeoInfo { Ip = "5.1.1.1", CountryCode = "IR" });
        s.Proxy = new ProxyCheck { Enabled = true, Reachable = true, Type = "HTTP", Host = "127.0.0.1", Port = 10809,
                                   ExitGeo = new GeoInfo { Ip = "5.1.1.1", CountryCode = "IR" } };
        NetMonitor.Evaluate(s);
        Assert(s.Vpn == VpnStatus.NotWorking, "vpn=" + s.Vpn);
        Assert(s.VpnCase == VpnCase.ProxySameExit, "case=" + s.VpnCase);
        return Task.CompletedTask;
    }

    private static Task EvaluateProxyUnreachable()
    {
        var s = Snap(true, 100, true, 300, new GeoInfo { Ip = "5.1.1.1", CountryCode = "IR" });
        s.Proxy = new ProxyCheck { Enabled = true, Reachable = false, Type = "SOCKS5", Host = "127.0.0.1", Port = 65000, Error = "پروکسی در دسترس نیست" };
        NetMonitor.Evaluate(s);
        Assert(s.Vpn == VpnStatus.NotWorking, "vpn=" + s.Vpn);
        Assert(s.VpnCase == VpnCase.ProxyUnreachable, "case=" + s.VpnCase);
        return Task.CompletedTask;
    }

    private static Task EvaluateForeignNoProxy()
    {
        var s = Snap(true, 100, true, 300, new GeoInfo { Ip = "45.1.1.1", CountryCode = "DE", Country = "Germany" });
        NetMonitor.Evaluate(s);
        Assert(s.Vpn == VpnStatus.Active, "vpn=" + s.Vpn);
        Assert(s.VpnCase == VpnCase.ForeignIp, "case=" + s.VpnCase);
        return Task.CompletedTask;
    }

    private static Task EvaluateGeoMissing()
    {
        var s = Snap(true, 100, true, 300, geo: null);
        NetMonitor.Evaluate(s);
        Assert(s.Vpn == VpnStatus.Unknown, "vpn=" + s.Vpn);
        Assert(s.VpnCase == VpnCase.GeoMissing, "case=" + s.VpnCase);
        return Task.CompletedTask;
    }

    private static Task KindOfMapping()
    {
        Assert(Transition.KindOf(1, 3) == TransitionKind.Down, "1→3");
        Assert(Transition.KindOf(3, 1) == TransitionKind.Up, "3→1");
        Assert(Transition.KindOf(1, 2) == TransitionKind.Unstable, "1→2");
        Assert(Transition.KindOf(2, 1) == TransitionKind.Recover, "2→1");
        Assert(Transition.KindOf(3, 2) == TransitionKind.PartialUp, "3→2");
        Assert(Transition.KindOf(2, 3) == TransitionKind.PartialDown, "2→3");
        return Task.CompletedTask;
    }

    // ───────────── Keep-alive (سرور محلی) ─────────────

    /// <summary>
    /// سرور HTTP محلی برای تست keep-alive. mode:
    ///   normal = 204 + keep-alive (می‌تواند چند درخواست روی یک اتصال سرو کند)
    ///   body   = Content-Length صفر ولی بدنه‌ی اضافی (نقض قرارداد HEAD)
    ///   close  = 204 + Connection: close و بستن اتصال بعد از هر پاسخ
    /// سرور تا لغو ادامه می‌دهد تا درخواست دومِ اتصالِ تازه هم سرو شود.
    /// </summary>
    private sealed class HttpServer : IAsyncDisposable
    {
        public int Port { get; }
        public int Requests { get; private set; }
        public int Connections { get; private set; }
        private readonly string _mode;
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();

        public HttpServer(string mode)
        {
            _mode = mode;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptLoop);
        }

        private async Task AcceptLoop()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient c;
                try { c = await _listener.AcceptTcpClientAsync(_cts.Token); }
                catch { break; }
                Interlocked.Increment(ref _connectionsLive);
                _ = Task.Run(() => Serve(c));
            }
        }

        private int _connectionsLive;

        private async Task Serve(TcpClient client)
        {
            using (client)
            {
                Connections = _connectionsLive;
                var s = client.GetStream();
                var acc = new StringBuilder();
                var one = new byte[1];
                try
                {
                    while (!_cts.IsCancellationRequested)
                    {
                        // خواندن یک درخواست تا انتهای هدر
                        while (!acc.ToString().Contains("\r\n\r\n"))
                        {
                            int n = await s.ReadAsync(one, _cts.Token);
                            if (n <= 0) return;
                            acc.Append((char)one[0]);
                        }
                        acc.Clear();
                        Requests++;

                        byte[] resp = _mode switch
                        {
                            "body" => Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: keep-alive\r\n\r\nEXTRA-BODY-BYTES"),
                            "close" => Encoding.ASCII.GetBytes("HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n"),
                            "json" => JsonResponse(),
                            "lte" => LtePageResponse(),
                            "401" => Encoding.ASCII.GetBytes("HTTP/1.1 401 Unauthorized\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"),
                            // پاسخ درست مقصد سوم (Firefox): ‏200 با بدنه‌ی «success» — برای تست راستی‌آزمایی سخت‌گیرانه
                            "success-text" => Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 8\r\nConnection: close\r\n\r\nsuccess\n"),
                            // پاسخ جعلی فایروال: ‏200 با بدنه‌ی اشتباه به‌جای محتوای مورد انتظار
                            "forged" => Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 7\r\nConnection: close\r\n\r\nFORGED!"),
                            _ => Encoding.ASCII.GetBytes("HTTP/1.1 204 No Content\r\nConnection: keep-alive\r\n\r\n"),
                        };
                        await s.WriteAsync(resp, _cts.Token);
                        await s.FlushAsync(_cts.Token);

                        if (_mode is "close" or "body" or "json" or "401" or "lte" or "success-text" or "forged") return;   // هر اتصال یک پاسخ، سپس بسته می‌شود
                    }
                }
                catch { /* لغو یا بستن اتصال */ }
            }
        }

        public const string GeoJson =
            "{\"status\":\"success\",\"country\":\"Germany\",\"countryCode\":\"DE\",\"city\":\"Berlin\"," +
            "\"isp\":\"Test ISP\",\"org\":\"Test Org\",\"as\":\"AS64500\",\"proxy\":false,\"hosting\":true,\"query\":\"203.0.113.9\"}";

        public const string LtePage =
            "<html><body><div>Network Type: LTE</div><div>Signal Strength: 58%</div>" +
            "<div>RSRP: -96 dBm</div><div>RSRQ: -11</div><div>SINR: 7</div>" +
            "<div>Band: 42</div><div>Operator: Irancell</div>" +
            "<div>Device Name: MF286R</div><div>Connected Devices: 4</div></body></html>";

        private static byte[] LtePageResponse()
        {
            var body = Encoding.UTF8.GetBytes(LtePage);
            var head = Encoding.ASCII.GetBytes(
                $"HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
            var all = new byte[head.Length + body.Length];
            head.CopyTo(all, 0);
            body.CopyTo(all, head.Length);
            return all;
        }

        private static byte[] JsonResponse()
        {
            var body = Encoding.UTF8.GetBytes(GeoJson);
            var head = Encoding.ASCII.GetBytes(
                $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
            var all = new byte[head.Length + body.Length];
            head.CopyTo(all, 0);
            body.CopyTo(all, head.Length);
            return all;
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            try { _listener.Stop(); } catch { }
            await Task.Delay(20);
            _cts.Dispose();
        }
    }

    private static async Task HttpKeepAliveReuse()
    {
        Net.ResetPool();
        await using var srv = new HttpServer("normal");
        for (int i = 0; i < 3; i++)
        {
            var r = await Net.HttpPingAsync("127.0.0.1", srv.Port, false, "/generate_204", CancellationToken.None);
            Assert(r.ok, $"request {i + 1} failed: {r.err}");
        }
        Assert(srv.Connections == 1, "باید هر ۳ درخواست روی یک اتصال اجرا می‌شد؛ تعداد اتصال‌ها=" + srv.Connections);
        Assert(Net.ReconectCount == 0, "بازنشانی غیرضروری اتصال رخ داد: " + Net.ReconectCount);
        Net.ResetPool();
    }

    private static async Task HttpBodyOnHead()
    {
        Net.ResetPool();
        await using var srv = new HttpServer("body");
        var r1 = await Net.HttpPingAsync("127.0.0.1", srv.Port, false, "/x", CancellationToken.None);
        Assert(r1.ok, "first request should still succeed: " + r1.err);
        // اتصال آلوده بازنشسته می‌شود؛ درخواست دوم باید روی اتصال تازه موفق باشد
        var r2 = await Net.HttpPingAsync("127.0.0.1", srv.Port, false, "/x", CancellationToken.None);
        Assert(r2.ok, "second request must succeed on a fresh connection: " + r2.err);
        Assert(srv.Connections >= 2, "expected a fresh connection, got " + srv.Connections);
        Net.ResetPool();
    }

    private static async Task HttpConnectionClose()
    {
        Net.ResetPool();
        await using var srv = new HttpServer("close");
        var r1 = await Net.HttpPingAsync("127.0.0.1", srv.Port, false, "/x", CancellationToken.None);
        Assert(r1.ok, "first: " + r1.err);
        var r2 = await Net.HttpPingAsync("127.0.0.1", srv.Port, false, "/x", CancellationToken.None);
        Assert(r2.ok, "second must reconnect, not reuse the closed socket: " + r2.err);
        Assert(srv.Connections >= 2, "expected a reconnect, got " + srv.Connections);
        Net.ResetPool();
    }

    // ───────────── پروکسی (SOCKS5 / HTTP با احراز هویت) ─────────────

    /// <summary>پروکسی آزمایشی SOCKS5/HTTP با پشتیبانی از احراز هویت؛ تونل را واقعاً به مقصد باز می‌کند.</summary>
    private sealed class TestProxyServer : IAsyncDisposable
    {
        public int Port { get; private set; }
        public string Type { get; }
        public bool RequireAuth { get; }
        public string User { get; }
        public string Pass { get; }

        // شواهد دست‌دادن (برای assert در تست‌ها)
        public volatile bool SawGreeting;
        public volatile bool SawAuth;
        public volatile bool AuthAccepted;
        public volatile bool SawConnect;
        public volatile string? AuthHeader;
        public List<byte> LastMethods { get; } = new();

        private TcpListener? _listener;
        private readonly CancellationTokenSource _cts = new();

        public TestProxyServer(string type, bool requireAuth = false, string user = "u", string pass = "p")
        {
            Type = type; RequireAuth = requireAuth; User = user; Pass = pass;
        }

        public void Start()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptLoop);
        }

        private async Task AcceptLoop()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient c;
                try { c = await _listener!.AcceptTcpClientAsync(_cts.Token); }
                catch { break; }
                _ = Task.Run(() => Handle(c));
            }
        }

        private async Task Handle(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var s = client.GetStream();
                    if (Type == "SOCKS5") await HandleSocks(s);
                    else await HandleHttp(s);
                }
                catch { /* تست‌ها خودشان assert می‌کنند */ }
            }
        }

        private async Task HandleSocks(NetworkStream s)
        {
            var h = new byte[2];
            await ReadExact(s, h);
            var methods = new byte[h[1]];
            await ReadExact(s, methods);
            SawGreeting = true;
            lock (LastMethods) { LastMethods.Clear(); LastMethods.AddRange(methods); }

            if (RequireAuth && !methods.Contains((byte)0x02))
            {
                await s.WriteAsync(new byte[] { 0x05, 0xFF });
                return;
            }
            await s.WriteAsync(new byte[] { 0x05, (byte)(RequireAuth ? 0x02 : 0x00) });
            if (RequireAuth)
            {
                var v = new byte[2];
                await ReadExact(s, v);
                var u = new byte[v[1]];
                await ReadExact(s, u);
                var plen = new byte[1];
                await ReadExact(s, plen);
                var pw = new byte[plen[0]];
                await ReadExact(s, pw);
                SawAuth = true;
                bool ok = Encoding.UTF8.GetString(u) == User && Encoding.UTF8.GetString(pw) == Pass;
                AuthAccepted = ok;
                await s.WriteAsync(new byte[] { 0x01, (byte)(ok ? 0x00 : 0x01) });
                if (!ok) return;
            }

            var head = new byte[4];
            await ReadExact(s, head);
            byte atyp = head[3];
            string dest;
            if (atyp == 0x03)
            {
                var l = new byte[1];
                await ReadExact(s, l);
                var hb = new byte[l[0]];
                await ReadExact(s, hb);
                dest = Encoding.ASCII.GetString(hb);
            }
            else if (atyp == 0x01)
            {
                var ip = new byte[4];
                await ReadExact(s, ip);
                dest = new IPAddress(ip).ToString();
            }
            else
            {
                var ip = new byte[16];
                await ReadExact(s, ip);
                dest = new IPAddress(ip).ToString();
            }
            var pb = new byte[2];
            await ReadExact(s, pb);
            int dport = (pb[0] << 8) | pb[1];
            SawConnect = true;

            // تونل واقعی به مقصد درخواستی
            TcpClient upstream;
            try { upstream = await ConnectUpstream(dest, dport, _cts.Token); }
            catch
            {
                await s.WriteAsync(new byte[] { 0x05, 0x05, 0x00, 0x01, 0, 0, 0, 0, 0, 0 });
                return;
            }
            using (upstream)
            {
                await s.WriteAsync(new byte[] { 0x05, 0x00, 0x00, 0x01, 0, 0, 0, 0, 0, 0 });
                await Pipe(s, upstream.GetStream());
            }
        }

        private async Task HandleHttp(NetworkStream s)
        {
            var sb = new StringBuilder();
            var one = new byte[1];
            while (!sb.ToString().Contains("\r\n\r\n"))
            {
                int n = await s.ReadAsync(one, _cts.Token);
                if (n <= 0) return;
                sb.Append((char)one[0]);
            }
            string req = sb.ToString();
            var authLine = req.Split("\r\n")
                .FirstOrDefault(l => l.StartsWith("Proxy-Authorization:", StringComparison.OrdinalIgnoreCase));
            AuthHeader = authLine == null ? null : authLine["Proxy-Authorization:".Length..];

            if (RequireAuth)
            {
                string expected = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(User + ":" + Pass));
                if (AuthHeader?.Trim() != expected)
                {
                    AuthAccepted = false;
                    await s.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 407 Proxy Authentication Required\r\nContent-Length: 0\r\n\r\n"));
                    return;
                }
                AuthAccepted = true;
            }

            string target = req.Split(" ")[1];
            int colon = target.LastIndexOf(':');
            string dest = target[..colon];
            int dport = int.Parse(target[(colon + 1)..]);

            TcpClient upstream;
            try { upstream = await ConnectUpstream(dest, dport, _cts.Token); }
            catch
            {
                await s.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\n\r\n"));
                return;
            }
            using (upstream)
            {
                await s.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection established\r\n\r\n"));
                await Pipe(s, upstream.GetStream());
            }
        }

        /// <summary>مقصدهای شناخته‌شده‌ی اینترنت در تست به سرور محلی هدایت می‌شوند تا تست به شبکه بیرونی نیاز نداشته باشد</summary>
        public static int LocalTargetPort;

        private static async Task<TcpClient> ConnectUpstream(string host, int port, CancellationToken ct)
        {
            var tcp = new TcpClient();
            if (LocalTargetPort > 0 && host is "ip-api.com" or "ipinfo.io" or "ipwho.is" or "speed.cloudflare.com"
                or "cp.cloudflare.com" or "connectivitycheck.gstatic.com" or "example.test" or "www.digikala.com")
            {
                host = "127.0.0.1";
                port = LocalTargetPort;
            }
            await tcp.ConnectAsync(host, port, ct);
            return tcp;
        }

        private async Task Pipe(NetworkStream a, NetworkStream b)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            Task Copy(NetworkStream from, NetworkStream to) => Task.Run(async () =>
            {
                var buf = new byte[16 * 1024];
                try
                {
                    while (!linked.IsCancellationRequested)
                    {
                        int n = await from.ReadAsync(buf, linked.Token);
                        if (n <= 0) break;
                        await to.WriteAsync(buf.AsMemory(0, n), linked.Token);
                        await to.FlushAsync(linked.Token);
                    }
                }
                catch { }
                finally { try { linked.Cancel(); } catch { } }
            });
            await Task.WhenAny(Copy(a, b), Copy(b, a));
        }

        private static async Task ReadExact(NetworkStream s, byte[] b)
        {
            int off = 0;
            while (off < b.Length)
            {
                int n = await s.ReadAsync(b.AsMemory(off));
                if (n <= 0) throw new IOException("closed");
                off += n;
            }
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            try { _listener?.Stop(); } catch { }
            await Task.Delay(20);
            _cts.Dispose();
        }
    }

    // ── احراز هویت فقط در مرحله‌ی «دست‌دادن» پروکسی بررسی می‌شود، پس CONNECT به یک مقصد دلخواه کافی است ──
    private static Task<(bool ok, double ms, string err)> ConnectVia(string type, TestProxyServer px, string user, string pass) =>
        Proxy.HttpsPingAsync(type, "127.0.0.1", px.Port, "127.0.0.1", "/x", 4000, user, pass, CancellationToken.None);

    /// <summary>مقصدِ داخل تونل پروکسی: پاسخ JSON شبیه ip-api تا مسیر ExitIpAsync کامل تست شود</summary>
    private static HttpServer StartTarget()
    {
        var target = new HttpServer("json");
        TestProxyServer.LocalTargetPort = target.Port;
        return target;
    }

    private static async Task SocksNoAuth()
    {
        await using var px = new TestProxyServer("SOCKS5");
        px.Start();
        var r = await ConnectVia("SOCKS5", px, "", "");
        Assert(!r.ok, "expected quick failure when nothing listens on the target");
        Assert(px.SawGreeting, "proxy never saw a SOCKS5 greeting");
        Assert(px.LastMethods.Count == 1 && px.LastMethods[0] == 0x00, "expected single no-auth method");

        // و مسیر موفقِ کامل تا مقصد HTTP داخل تونل (بدون TLS)
        await using var target = StartTarget();
        var exit = await Proxy.ExitIpAsync("SOCKS5", "127.0.0.1", px.Port, 4000, "", "", CancellationToken.None);
        Assert(px.LastMethods.Count > 0 && px.LastMethods.Contains((byte)0x00), "no-auth method must be offered");
        Assert(px.SawConnect, "SOCKS5 CONNECT request was not received");
        Assert(exit != null && exit.Ip == "203.0.113.9", "tunnel should carry the target body, got: " + (exit?.Ip ?? "null"));
    }

    private static async Task SocksAuthOk()
    {
        await using var px = new TestProxyServer("SOCKS5", requireAuth: true, "user1", "s3cret");
        px.Start();
        await using var target = StartTarget();
        var exit = await Proxy.ExitIpAsync("SOCKS5", "127.0.0.1", px.Port, 4000, "user1", "s3cret", CancellationToken.None);
        Assert(px.SawAuth, "proxy did not receive the username/password sub-negotiation");
        Assert(px.AuthAccepted, "correct credentials were rejected");
        Assert(exit != null, "authenticated tunnel should reach the target");
    }

    private static async Task SocksAuthWrong()
    {
        await using var px = new TestProxyServer("SOCKS5", requireAuth: true, "user1", "s3cret");
        px.Start();
        var r = await ConnectVia("SOCKS5", px, "user1", "wrong");
        Assert(px.SawAuth, "proxy did not receive the username/password sub-negotiation");
        Assert(!px.AuthAccepted, "server should have rejected the credentials");
        Assert(!r.ok, "must fail with wrong password");
        Assert(r.err.Contains("نام کاربری") || r.err.Contains("رمز"), "unclear error: " + r.err);
    }

    private static async Task HttpConnectBasic()
    {
        await using var px = new TestProxyServer("HTTP", requireAuth: true, "user2", "hunter2");
        px.Start();
        await using var target = StartTarget();
        var exit = await Proxy.ExitIpAsync("HTTP", "127.0.0.1", px.Port, 4000, "user2", "hunter2", CancellationToken.None);
        Assert(px.AuthHeader != null, "Proxy-Authorization header missing");
        var expected = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("user2:hunter2"));
        Assert(px.AuthHeader?.Trim() == expected, "wrong Basic header: " + (px.AuthHeader ?? "null"));
        Assert(exit != null, "authenticated HTTP CONNECT should reach the target");
    }

    private static async Task HttpAuthRequired()
    {
        await using var px = new TestProxyServer("HTTP", requireAuth: true, "user2", "hunter2");
        px.Start();
        var r = await ConnectVia("HTTP", px, "", "");
        Assert(!r.ok, "must fail without credentials");
        Assert(r.err.Contains("407") || r.err.Contains("احراز هویت"), "unclear error: " + r.err);
        Assert(!px.AuthAccepted, "server must not accept anonymous requests");
    }

    private static async Task HttpConnectNoAuth()
    {
        await using var px = new TestProxyServer("HTTP");
        px.Start();
        await using var target = StartTarget();
        var exit = await Proxy.ExitIpAsync("HTTP", "127.0.0.1", px.Port, 4000, "", "", CancellationToken.None);
        Assert(px.AuthHeader == null, "no credentials should be sent when user/pass are empty");
        Assert(exit != null, "HTTP CONNECT should reach the target");
    }

    // ───────────── debounce ─────────────

    private static (Snapshot snap, Snapshot prev) Pair(int prevLevel, int rawLevel)
    {
        var prev = new Snapshot { Level = prevLevel };
        var snap = new Snapshot { Level = rawLevel };
        return (snap, prev);
    }

    private static Task DebounceLogic()
    {
        var mon = new NetMonitor(new AppSettings());
        var (s1, p1) = Pair(1, 3);
        Assert(mon.DebounceLevel(s1, p1) == null, "first down sample must not fire");
        // prev سطح خامِ نمونه‌ی قبلی است (۳)؛ Transition باید از سطحِ گزارش‌شده (۱) بشمارد
        var (s2, p2) = Pair(3, 3);
        var t = mon.DebounceLevel(s2, p2);
        Assert(t != null, "second consecutive down sample must fire");
        Assert(t!.Kind == TransitionKind.Down, "kind=" + t.Kind);
        Assert(t.FromLevel == 1 && t.ToLevel == 3, $"from/to={t.FromLevel}/{t.ToLevel}");

        var (s3, p3) = Pair(3, 1);
        var up = mon.DebounceLevel(s3, p3);
        Assert(up != null && up.Kind == TransitionKind.Up, "recovery should fire immediately");
        return Task.CompletedTask;
    }

    private static Task DebounceTransient()
    {
        var mon = new NetMonitor(new AppSettings());
        var (a, pa) = Pair(1, 3);
        Assert(mon.DebounceLevel(a, pa) == null, "transient down (sample 1)");
        var (b, pb) = Pair(1, 1);
        Assert(mon.DebounceLevel(b, pb) == null, "back to healthy must not fire");
        var (c, pc) = Pair(1, 3);
        Assert(mon.DebounceLevel(c, pc) == null, "new transient must not fire");
        return Task.CompletedTask;
    }

    // ───────────── شبکه‌ی محلی (مودم/خانه) ─────────────

    private static Snapshot LocalSnap(bool intlOk, bool domOk, bool? modemReachable, int wifiPct = -1, string kind = "WiFi")
    {
        return new Snapshot
        {
            Intl = new IntlResult { Ok = intlOk, AvgMs = intlOk ? 80 : -1 },
            Domestic = new DomesticResult { Ok = domOk, AvgMs = domOk ? 300 : -1 },
            Local = modemReachable == null ? null : new LocalNetResult
            {
                Enabled = true, GatewayIp = "192.168.1.1", ModemIp = "192.168.1.1",
                ModemReachable = modemReachable.Value, GatewayReachable = modemReachable.Value,
            },
            Signal = wifiPct < 0 ? null : new LinkSignal { Enabled = true, Kind = kind, SignalPct = wifiPct },
        };
    }

    private static Task FaultClassification()
    {
        // ۱) همه سالم
        var a = LocalSnap(true, true, true, 85);
        NetMonitor.Evaluate(a);
        Assert(a.Cause == FaultCause.AllGood, "all-good → " + a.Cause);

        // ۲) به مودم نمی‌رسیم (اینترنت هم قطع) → مشکل خانه
        var b = LocalSnap(false, false, false);
        NetMonitor.Evaluate(b);
        Assert(b.Cause == FaultCause.Modem, "modem down → " + b.Cause);

        // ۳) مودم سالم، هیچ چیز بیرون نیست → اپراتور
        var c = LocalSnap(false, false, true);
        NetMonitor.Evaluate(c);
        Assert(c.Cause == FaultCause.Operator, "operator → " + c.Cause);

        // ۴) مودم سالم، داخلی هست ولی بین‌الملل نه → فیلترینگ/مسیر
        var d = LocalSnap(false, true, true);
        NetMonitor.Evaluate(d);
        Assert(d.Cause == FaultCause.Internet, "internet route → " + d.Cause);

        // ۵) مودم سالم، اینترنت هم سالم ولی سیگنال خیلی ضعیف → وای‌فای
        var e = LocalSnap(true, true, true, 15);
        NetMonitor.Evaluate(e);
        Assert(e.Cause == FaultCause.Wifi, "weak wifi → " + e.Cause);
        return Task.CompletedTask;
    }

    private static Task WeakWifiDetection()
    {
        // حتی وقتی اینترنت کاملاً قطع است ولی مودم سالم و سیگنال بد،
        // «خارج از خانه» است نه «وای‌فای» — چون اتصال تا مودم برقرار است
        var s = LocalSnap(false, false, true, 12);
        NetMonitor.Evaluate(s);
        Assert(s.Cause == FaultCause.Operator, "wifi weak but modem ok → operator, got " + s.Cause);

        // وای‌فای ضعیف + همه‌چیز سالم → هشدار وای‌فای
        var t = LocalSnap(true, true, true, 20);
        NetMonitor.Evaluate(t);
        Assert(t.Cause == FaultCause.Wifi, "expected Wifi");

        // سیگنال خوب + همه سالم → سالم
        var u = LocalSnap(true, true, true, 90);
        NetMonitor.Evaluate(u);
        Assert(u.Cause == FaultCause.AllGood, "expected AllGood");
        return Task.CompletedTask;
    }

    private static Task SignalConversion()
    {
        // درصد ویندوز: ۱۰۰٪ → −۵۰dBm، ۰٪ → −۱۰۰dBm، ۵۰٪ → −۷۵dBm
        Assert(Math.Abs(LocalNet.PercentToDbm(100) - (-50)) < 0.01, "100% → " + LocalNet.PercentToDbm(100));
        Assert(Math.Abs(LocalNet.PercentToDbm(0) - (-100)) < 0.01, "0% → " + LocalNet.PercentToDbm(0));
        Assert(Math.Abs(LocalNet.PercentToDbm(50) - (-75)) < 0.01, "50% → " + LocalNet.PercentToDbm(50));

        // RSRP LTE: −۶۵ عالی (۱۰۰٪) و −۱۱۵ بد (۰٪)
        Assert(LocalNet.DbmToPercentLte(-65) == 100, "rsrp -65 → " + LocalNet.DbmToPercentLte(-65));
        Assert(LocalNet.DbmToPercentLte(-115) == 0, "rsrp -115 → " + LocalNet.DbmToPercentLte(-115));
        int mid = LocalNet.DbmToPercentLte(-90);
        Assert(mid is > 40 and < 60, "rsrp -90 → " + mid);
        return Task.CompletedTask;
    }

    private static Task LteRadioParsing()
    {
        // ۱) صفحه‌ی ساده‌ی یک مودم TD-LTE (MIFI-like)
        const string html = @"<html><body>
            <div>Network Type: LTE</div>
            <div>Signal Strength: 64%</div>
            <div>RSRP: -92 dBm</div>
            <div>Operator: Irancell</div></body></html>";
        var sig = new LinkSignal { Enabled = true, Kind = "Lte" };
        LocalNet.ParseRadioText(html, sig);
        Assert(sig.SignalPct == 64, "pct=" + sig.SignalPct);
        Assert(Math.Abs(sig.Rsrp - (-92)) < 0.5, "rsrp=" + sig.Rsrp);
        Assert(sig.Operator.Contains("Irancell"), "operator missing: " + sig.Operator);
        Assert(sig.NetworkType is "LTE" or "TD-LTE", "net=" + sig.NetworkType);
        // −۹۲dBm در مرز «متوسط» است (RSRP معیار اصلی است، نه درصد)
        Assert(LocalNet.QualityOf(sig) == LocalNet.RadioQuality.Fair, "quality=" + LocalNet.QualityOf(sig));
        Assert(LocalNet.QualityLabel(sig) == "متوسط", "label=" + LocalNet.QualityLabel(sig));

        // ۲) API هواوی: کلید/مقدار تخت
        const string huawei = "<response><rsrp>-105dBm</rsrp><rsrq>-14.5dB</rsrq><sinr>-3dB</sinr>"
                            + "<band>42</band><NetworkType>TD-LTE</NetworkType><operator>MCI</operator></response>";
        var h = new LinkSignal { Enabled = true, Kind = "Lte" };
        LocalNet.ParseRadioText(huawei, h);
        Assert(Math.Abs(h.Rsrp - (-105)) < 0.5, "huawei rsrp=" + h.Rsrp);
        Assert(Math.Abs(h.Rsrq - (-14.5)) < 0.2, "huawei rsrq=" + h.Rsrq);
        Assert(Math.Abs(h.Sinr - (-3)) < 0.2, "huawei sinr=" + h.Sinr);
        Assert(h.Band == 42, "band=" + h.Band);
        Assert(LocalNet.BandLabel(42).Contains("3500"), "band label=" + LocalNet.BandLabel(42));
        Assert(LocalNet.QualityOf(h) == LocalNet.RadioQuality.Poor, "quality=" + LocalNet.QualityOf(h));

        // ۳) API زی‌تی‌ای: JSON با کلیدهای Z5g_
        const string zte = "{\"Z5g_SINR\":\"18\",\"Z5g_RSRP\":\"-78\",\"Z5g_RSRQ\":\"-6\","
                         + "\"network_type\":\"LTE\",\"network_provider\":\"Irancell\"}";
        var z = new LinkSignal { Enabled = true, Kind = "Lte" };
        LocalNet.ParseRadioText(zte, z);
        Assert(Math.Abs(z.Rsrp - (-78)) < 0.5, "zte rsrp=" + z.Rsrp);
        Assert(Math.Abs(z.Sinr - 18) < 0.5, "zte sinr=" + z.Sinr);
        Assert(LocalNet.QualityOf(z) == LocalNet.RadioQuality.Excellent, "quality=" + LocalNet.QualityOf(z));
        Assert(LocalNet.RsrpToPercent(-78) > 75, "pct=" + LocalNet.RsrpToPercent(-78));

        // ۴) صفحه‌ی بی‌ربط → هیچ داده‌ای نباید از هوا بساخته شود
        var junk = new LinkSignal { Enabled = true, Kind = "Lte" };
        LocalNet.ParseRadioText("<html><body>Welcome to your router</body></html>", junk);
        Assert(junk.SignalPct < 0 && double.IsNaN(junk.Rsrp), "must not invent signal");
        Assert(LocalNet.QualityOf(junk) == LocalNet.RadioQuality.Unknown, "unknown quality expected");
        Assert(!LocalNet.HasRadioData("<html>hello</html>"), "HasRadioData false positive");
        Assert(LocalNet.HasRadioData(huawei) && LocalNet.HasRadioData(zte), "HasRadioData must catch both APIs");
        return Task.CompletedTask;
    }

    private static Task SignalQualityMatrix()
    {
        LocalNet.RadioQuality Q(double rsrp) =>
            LocalNet.QualityOf(new LinkSignal { Enabled = true, Kind = "Lte", Rsrp = rsrp });

        Assert(Q(-70) == LocalNet.RadioQuality.Excellent, "−۷۰ باید عالی باشد");
        Assert(Q(-85) == LocalNet.RadioQuality.Good, "−۸۵ باید خوب باشد");
        Assert(Q(-95) == LocalNet.RadioQuality.Fair, "−۹۵ باید متوسط باشد");
        Assert(Q(-105) == LocalNet.RadioQuality.Poor, "−۱۰۵ باید ضعیف باشد");
        Assert(Q(-120) == LocalNet.RadioQuality.Bad, "−۱۲۰ باید بسیار ضعیف باشد");

        // در نبود RSRP، درصد تصمیم می‌گیرد
        Assert(LocalNet.QualityOf(new LinkSignal { SignalPct = 90 }) == LocalNet.RadioQuality.Excellent, "90% excellent");
        Assert(LocalNet.QualityOf(new LinkSignal { SignalPct = 10 }) == LocalNet.RadioQuality.Bad, "10% bad");

        // روند درصد: −۱۲۰ → ۰٪ و −۷۰ → ۱۰۰٪
        Assert(LocalNet.RsrpToPercent(-120) == 0, "−۱۲۰ → " + LocalNet.RsrpToPercent(-120));
        Assert(LocalNet.RsrpToPercent(-70) == 100, "−۷۰ → " + LocalNet.RsrpToPercent(-70));
        int mid = LocalNet.RsrpToPercent(-95);
        Assert(mid is > 45 and < 55, "−۹۵ → " + mid);
        return Task.CompletedTask;
    }

    private static Task ModemInfoParsing()
    {
        const string page = @"<html><body>
            <td>Device Name</td><td>MF286R</td>
            <td>Firmware Version</td><td>V1.0.0B05</td>
            <td>Uptime</td><td>2d 03:14</td>
            <td>WAN IP</td><td>10.44.12.7</td>
            <td>Connected Devices</td><td>6</td>
            <td>RSRP</td><td>-88</td></body></html>";
        var stats = new ModemStats();
        LocalNet.ParseModemInfoText(page, stats);
        Assert(stats.Model.Contains("MF286R"), "model=" + stats.Model);
        Assert(stats.Firmware.Contains("V1.0.0"), "fw=" + stats.Firmware);
        Assert(stats.WanIp == "10.44.12.7", "wan=" + stats.WanIp);
        Assert(stats.ConnectedDevices == 6, "devices=" + stats.ConnectedDevices);
        Assert(stats.Uptime.Length > 0, "uptime missing");
        return Task.CompletedTask;
    }

    private static async Task ModemReadFromPage()
    {
        // یک «مودم» واقعی روی loopback: ReadModemAsync باید کل زنجیره را رد کند و سیگنال بدهد
        await using var server = new HttpServer("lte");
        var (sig, stats) = await LocalNet.ReadModemAsync("127.0.0.1", server.Port, "", "", null, 4000);
        Assert(sig.Kind == "Lte", "kind=" + sig.Kind);
        Assert(sig.SignalPct == 58, "pct=" + sig.SignalPct);
        Assert(Math.Abs(sig.Rsrp - (-96)) < 0.5, "rsrp=" + sig.Rsrp);
        Assert(Math.Abs(sig.Sinr - 7) < 0.5, "sinr=" + sig.Sinr);
        Assert(sig.Band == 42, "band=" + sig.Band);
        Assert(sig.Operator.Contains("Irancell"), "op=" + sig.Operator);
        Assert(LocalNet.QualityOf(sig) == LocalNet.RadioQuality.Fair, "quality=" + LocalNet.QualityOf(sig));
        Assert(stats.Readable, "stats must be readable");

        // پورت بسته: نباید استثنا بدهد، فقط «داده نیست»
        var (dead, deadStats) = await LocalNet.ReadModemAsync("127.0.0.1", 1, "", "", null, 900);
        Assert(dead.SignalPct < 0, "closed port must not invent a signal");
        Assert(!deadStats.Readable, "closed port not readable");
    }

    // ───────────── درایور MCI LT643 (CGI + XML) ─────────────

    private const string MciWirelessXml = @"<?xml version=""1.0"" encoding=""UTF-8"" ?>
<xml>
  <sess_stok>abc123</sess_stok>
  <wireless>
    <interPLMN>432-11</interPLMN>
    <interFrequency>3500</interFrequency>
    <interULFrequency>3500</interULFrequency>
    <interBand>42</interBand>
    <interBandwidth>20</interBandwidth>
    <interEARFCN>40390</interEARFCN>
    <interCellid>1234567</interCellid>
    <interpci>301</interpci>
    <interrsrp>-97</interrsrp>
    <interrsrq>-12</interrsrq>
    <interrssi>-68</interrssi>
    <intersinr>4.5</intersinr>
    <intercinr>6</intercinr>
    <intercqi>7</intercqi>
    <interTDDFDD>TDD</interTDDFDD>
    <ue_state>Connected</ue_state>
    <SCC_RSRP>-102</SCC_RSRP>
    <SCC_PCI>77</SCC_PCI>
  </wireless>
</xml>";

    private const string MciTopIconsXml = @"<?xml version=""1.0""?>
<xml><topIcons><SigalData>5</SigalData><lte_status>Connected</lte_status>
<lan_ip>192.168.0.1</lan_ip><NoSimState>0</NoSimState><PinData>0</PinData></topIcons></xml>";

    private const string MciSysInfoXml = @"<?xml version=""1.0""?>
<xml><sysinfo><fw_ver>B7243QT 3.1.4</fw_ver><uptime>2d 03:14:09</uptime>
<lte_fw>GDM7243QT_R1.0</lte_fw><product_model>EG3013TW</product_model>
<mb_sn>SN0123456789</mb_sn><imestr>860000000000001</imestr>
<NVM_BAND_SUPPORT>1,3,8,40,42</NVM_BAND_SUPPORT><lte_status>Connected</lte_status></sysinfo></xml>";

    private const string MciThroughputXml = @"<?xml version=""1.0""?>
<xml><netratelist><dl_rate>786432</dl_rate><ul_rate>2048</ul_rate>
<rxb>1073741824</rxb><txb>52428800</txb></netratelist></xml>";

    private const string MciNetStatXml = @"<?xml version=""1.0""?>
<xml><total_month_1>0.5</total_month_1><total_month_2>1.25</total_month_2>
<total_month_11>3.0</total_month_11><total_month_12>12.75</total_month_12></xml>";

    private static Task MciRadioParsing()
    {
        var sig = new LinkSignal { Enabled = true, Kind = "Lte" };
        var stats = new ModemStats();
        LocalNet.ParseMciWireless(MciWirelessXml, sig, stats);

        Assert(Math.Abs(sig.Rsrp - (-97)) < 0.01, "rsrp=" + sig.Rsrp);
        Assert(Math.Abs(sig.Rsrq - (-12)) < 0.01, "rsrq=" + sig.Rsrq);
        Assert(Math.Abs(sig.Sinr - 4.5) < 0.01, "sinr=" + sig.Sinr);
        Assert(Math.Abs(sig.RssiDbm - (-68)) < 0.01, "rssi=" + sig.RssiDbm);
        Assert(sig.Band == 42, "band=" + sig.Band);
        Assert(sig.NetworkType == "TD-LTE", "net=" + sig.NetworkType);
        Assert(sig.Operator.Contains("MCI"), "op=" + sig.Operator);
        Assert(stats.Plmn == "432-11", "plmn=" + stats.Plmn);
        Assert(sig.SignalPct is > 40 and < 50, "pct=" + sig.SignalPct);
        Assert(LocalNet.QualityOf(sig) == LocalNet.RadioQuality.Fair, "quality=" + LocalNet.QualityOf(sig));
        Assert(stats.Scc.Contains("77"), "scc=" + stats.Scc);
        Assert(stats.RadioExtra.Contains("DL 3500"), "extra=" + stats.RadioExtra);
        Assert(stats.UeState == "Connected", "ue=" + stats.UeState);
        Assert(sig.Source == "MCI LT643 API", "source=" + sig.Source);
        return Task.CompletedTask;
    }

    private static Task MciValueParsing()
    {
        // NONE باید NaN شود، نه صفر (باگ رایج: RSRP=NONE به‌عنوان ۰٪ تفسیر شود)
        Assert(double.IsNaN(LocalNet.MciNum(LocalNet.MciValue(MciWirelessXml, "not_there"))), "missing tag must be NaN");
        const string noneXml = "<xml><wireless><interrsrp>NONE</interrsrp><intersinr>-</intersinr></wireless></xml>";
        Assert(double.IsNaN(LocalNet.MciNum(LocalNet.MciValue(noneXml, "interrsrp"))), "NONE → NaN");
        Assert(double.IsNaN(LocalNet.MciNum(LocalNet.MciValue(noneXml, "intersinr"))), "- → NaN");

        // مقدارهای دارای واحد
        Assert(Math.Abs(LocalNet.MciNum("-92 dBm") - (-92)) < 0.01, "unit suffix");
        Assert(Math.Abs(LocalNet.MciNum("−97") - (-97)) < 0.01, "unicode minus");
        Assert(Math.Abs(LocalNet.MciNum("12.75") - 12.75) < 0.001, "decimal");

        // PLMN → نام اپراتور
        Assert(LocalNet.MciOperator("432-11").Contains("MCI"), "432-11");
        Assert(LocalNet.MciOperator("43211").Contains("MCI"), "43211 بدون خط تیره");
        Assert(LocalNet.MciOperator("432-35").Contains("Irancell"), "432-35");
        Assert(LocalNet.MciOperator("999-99") == "999-99", "ناشناخته باید پارس بماند");

        // فرکانس → باند
        Assert(LocalNet.MciBandFromFrequency(3500) == 42, "3500 → B42");
        Assert(LocalNet.MciBandFromFrequency(2600) == 41, "2600 → B41");
        Assert(LocalNet.MciBandFromFrequency(1800) == 3, "1800 → B3");
        Assert(LocalNet.MciBandFromFrequency(1) == -1, "محدوده نامعلوم");
        return Task.CompletedTask;
    }

    private static Task MciStatsParsing()
    {
        var sig = new LinkSignal { Enabled = true, Kind = "Lte" };
        var stats = new ModemStats();

        LocalNet.ParseMciTopIcons(MciTopIconsXml, sig, stats);
        Assert(stats.SignalLevel == 5, "level=" + stats.SignalLevel);
        Assert(sig.Bars == 4, "bars=" + sig.Bars);          // ۵ از ۷ → ۴ از ۵
        Assert(sig.SignalPct is > 65 and < 75, "pct=" + sig.SignalPct);
        Assert(stats.WanIp == "192.168.0.1", "lan=" + stats.WanIp);

        LocalNet.ParseMciSysInfo(MciSysInfoXml, stats);
        Assert(stats.Model == "EG3013TW", "model=" + stats.Model);
        Assert(stats.Firmware.Contains("3.1.4"), "fw=" + stats.Firmware);
        Assert(stats.Imei == "860000000000001", "imei=" + stats.Imei);
        Assert(stats.SupportedBands.Contains("42"), "bands=" + stats.SupportedBands);
        Assert(stats.LteFirmware.Contains("GDM7243"), "ltefw=" + stats.LteFirmware);

        LocalNet.ParseMciThroughput(MciThroughputXml, stats);
        Assert(Math.Abs(stats.DlRate - 786432) < 1, "dl=" + stats.DlRate);
        Assert(Math.Abs(stats.RxTotal - 1073741824) < 1, "rx=" + stats.RxTotal);

        LocalNet.ParseMciNetStat(MciNetStatXml, stats);
        Assert(Math.Abs(stats.MonthGb - 12.75) < 0.01, "month=" + stats.MonthGb);
        Assert(Math.Abs(stats.YearGb - 17.5) < 0.01, "year=" + stats.YearGb);
        return Task.CompletedTask;
    }

    private static Task MciLoginPageDetection()
    {
        // ← همان چیزی که در لاگ کاربر دیده شد: HTTP 200 با HTML معمولی
        Assert(!LocalNet.LooksLikeMciXml(
            "<html><head><title>Router</title></head><body><form action=/login.cgi>" +
            "<input type=password name=rand_PWD></form></body></html>", "topIcons"),
            "a plain HTML login page must not look like MCI XML");

        // صفحه‌ی ورود را باید بشناسیم (هم با فرم رمز، هم با نام فیلدهای MCI)
        Assert(LocalNet.LooksLikeHtmlLogin("<input type=\"password\" name=pw>"), "type=password");
        Assert(LocalNet.LooksLikeHtmlLogin("<input name=\"rand_PWD\">"), "rand_PWD (فیلد خود مودم MCI)");
        Assert(!LocalNet.LooksLikeHtmlLogin("<html><body>Welcome</body></html>"), "no password → not login");

        // ۳۰۳ به صفحه‌ی ورود هم «زنده بودن» است
        Assert(LocalNet.IsLoginPath("/login.html"), "/login.html");
        Assert(LocalNet.IsLoginPath("/cgi-bin/login.cgi?x=1"), "login.cgi");
        Assert(!LocalNet.IsLoginPath("/index.html"), "/index.html is not a login path");

        // حدس سازنده — برای این‌که به کاربر بگوییم روی آن IP چه دستگاهی است
        Assert(LocalNet.VendorHint("<title>MCI LT643</title>").Contains("MCI"), "MCI از عنوان");
        Assert(LocalNet.VendorHint("<div>TP-LINK Archer</div>").Contains("TP-Link"), "TP-Link");
        Assert(LocalNet.VendorHint("<title>Nokia WiFi</title>").Contains("Nokia"), "عنوان ناشناخته هم برگردانده می‌شود");
        Assert(LocalNet.VendorHint("<html><body>hi</body></html>") == "", "بدون نشانه → خالی");
        return Task.CompletedTask;
    }

    private static Task MciCatchAllDetection()
    {
        // ← دقیقاً وضعیت کاربر: هر آدرس همان صفحهٔ ورود را برمی‌گرداند
        const string loginPage = "<html><head><title>4G LTE WiFi Router</title></head><body>" +
                                 "<form action=\"/cgi-bin/login.cgi\" method=\"post\">" +
                                 "<input type=text name=username><input type=password name=password></form></body></html>";
        Assert(LocalNet.LooksLikeHtmlLogin(loginPage), "catch-all page is a login page");
        Assert(!LocalNet.MciHasSignalData(loginPage), "login page has no signal data");
        Assert(LocalNet.Describe(loginPage).Contains("4G LTE WiFi Router"), "title must be reported");

        // فرم ورود باید قابل فهم باشد: action و نام فیلدها
        var action = System.Text.RegularExpressions.Regex.Match(loginPage, @"action\s*=\s*[""']([^""']*)[""']");
        Assert(action.Success && action.Groups[1].Value.Contains("login"), "form action must be parsed");
        Assert(loginPage.Contains("type=password"), "password field detectable");
        Assert(loginPage.Contains("type=text"), "username field detectable");
        return Task.CompletedTask;
    }

    private static Task MciDescribeAndSignalDetection()
    {
        // گزارش باید نوع پاسخ را درست بگوید (لاگ کاربر: HTML/11142 بایت)
        Assert(LocalNet.Describe("<html><head><title>4G LTE WiFi Router</title></head></html>")
                .Contains("HTML") && LocalNet.Describe("<html></html>").Contains("بایت"), "HTML description");
        Assert(LocalNet.Describe("<?xml version=\"1.0\"?><xml><a>1</a></xml>").Contains("XML"), "XML description");
        Assert(LocalNet.Describe("{\"a\":1}").Contains("JSON"), "JSON description");
        Assert(LocalNet.Describe("").Contains("خالی"), "empty body");
        Assert(LocalNet.Describe("<title>4G LTE WiFi Router</title>").Contains("4G LTE WiFi Router"), "title in description");

        // تشخیص «اینجا داده‌ی سیگنال هست؟» — مبنای علامت ★ در کاوش
        Assert(LocalNet.MciHasSignalData("<td>RSRP</td><td>-92</td>"), "RSRP is signal data");
        Assert(LocalNet.MciHasSignalData("<div>SINR: 12</div>"), "SINR");
        Assert(LocalNet.MciHasSignalData("<span>signal_strength=72</span>"), "signal_strength");
        Assert(!LocalNet.MciHasSignalData("<html><title>4G LTE WiFi Router</title><body>Login</body></html>"),
            "a plain login page is not signal data");
        return Task.CompletedTask;
    }

    private static async Task MciFailureIsNeverSilent()
    {
        // ← سناریوی واقعی کاربر: آدرس درست ولی آن‌جا چیزی نیست
        var diag = await LocalNet.TestModemAsync("127.0.0.1", 1, "admin", "admin", true, 600);
        Assert(!diag.Ok, "closed port must not report success");
        Assert(diag.Lines.Count >= 2, "هر تلاش باید یک خط گزارش بدهد؛ خطوط=" + diag.Lines.Count);
        Assert(diag.Summary.Length > 0, "خلاصه نباید خالی باشد (دقیقاً همان باگ «هیچ اتفاقی نیفتاد»)");
        Assert(diag.Text.Contains("127.0.0.1"), "آدرس تلاش‌شده باید در گزارش باشد");
        Assert(diag.Text.Contains("✗"), "شکست باید علامت ✗ بخورد");

        // آدرس خالی → پیام راهنما، نه استثنا
        var empty = await LocalNet.TestModemAsync("", 80, "", "", true, 500);
        Assert(!empty.Ok && empty.Summary.Contains("آدرس"), "empty host needs guidance: " + empty.Summary);

        // HTTP سروری که MCI نیست (صفحه‌ی HTML معمولی) → باید بگوید «پاسخ MCI نبود»، نه سکوت
        await using var server = new HttpServer("lte");
        var notMci = await LocalNet.TestModemAsync("127.0.0.1", server.Port, "", "", false, 800);
        Assert(!notMci.Ok, "a generic HTML page is not an MCI modem");
        Assert(notMci.Text.Contains("topicons") || notMci.Summary.Length > 0, "must explain what was tried");
    }

    private static Task MciDetection()
    {
        // صفحه‌ی لاگین HTML مودم MCI: نباید XML تشخیص داده شود
        Assert(!LocalNet.LooksLikeMciXml("<html><body><form>Password</form></body></html>", "topIcons"), "login page is not MCI XML");
        Assert(LocalNet.LooksLikeMciXml(MciTopIconsXml, "topIcons"), "topicons must be recognized");
        // XML خراب نباید استثنا بدهد
        Assert(double.IsNaN(LocalNet.MciNum(LocalNet.MciValue("<xml><a>5</a>", "b"))), "broken xml must not throw");
        var broken = new LinkSignal { Enabled = true, Kind = "Lte" };
        LocalNet.ParseMciWireless("<xml><wireless><interrsrp>", broken, new ModemStats());
        Assert(broken.SignalPct < 0, "broken xml must not invent signal");
        return Task.CompletedTask;
    }

    private static async Task ModemPageHttp()
    {
        // صفحه‌ای که ۴۰۱ می‌دهد هنوز یعنی «مودم زنده است»
        await using var server = new HttpServer("401");
        var page = await LocalNet.ProbePageAsync("127.0.0.1", server.Port, 3000);
        Assert(page.ok, "a 401 response still proves the modem is alive");
        Assert(page.code == 401, "code=" + page.code);

        // پورت بسته → ناموفق
        var dead = await LocalNet.ProbePageAsync("127.0.0.1", 1, 800);
        Assert(!dead.ok, "closed port must fail");
    }

    // ───────────── HA6400 («4G LTE WiFi Router» — MCI خانوادهٔ CGI با ورود وب) ─────────────
    // داده‌ی XMLها از HAR واقعیِ یک نشست لاگین‌شده آمده، نه حدس: entityهای HTML (&#45; &#47; &#32;)،
    // مقادیر اسلش‌دار چهارآنتنه، پهنای‌باند کیلوهرتزی و endpointهای pdn_info/dhcpcliinfo همان هستند که مودم می‌دهد.

    /// <summary>
    /// شبیه‌ساز وب‌سرور HA6400 بر اساس صفحهٔ ورود واقعی + HAR واقعی:
    ///   • catch-all: هر مسیرِ ناشناخته یا بدون کوکی نشست → همان صفحهٔ ورود (HTTP 200)
    ///   • جریان لاگین: getLoginStok → setUserCheck → (state=2؟ logoutAllusers) → setLOGINvalue (+Set-Cookie session_id)
    ///   • net_statistics ندارد (در HAR هم نبود) → باید بی‌خیالش شود و بقیه را بخواند.
    /// </summary>
    // ───────────── ریبوت خودکار: فرمان به مودم شبیه‌سازی‌شده ─────────────

    private enum SimRebootMode { Ok, Error500, Login, Drop, RedirectSame, RedirectCross }

    private static async Task RebootSendOk()
    {
        await using var sim = new MciSimServer { HasSessionStok = true, ModelName = "EG3013TW" };
        LocalNet.ResetMci();
        try
        {
            var (outcome, note) = await LocalNet.RebootMciAsync("127.0.0.1", sim.Port, "admin", "secretpass", 3000, false);
            Assert(outcome == RebootOutcome.Succeeded, "2xx response must be Succeeded; got " + outcome + " (" + note + ")");
            Assert(sim.RebootCommands == 1, "exactly one reboot command expected; got " + sim.RebootCommands);
            lock (sim.Log)
                Assert(sim.Log.Any(l => l.Contains("systemreboot.cgi") && l.Contains("Command=Reset")),
                    "reboot body must be Command=Reset");
        }
        finally { LocalNet.ResetMci(); }
    }

    private static async Task RebootSendDrop()
    {
        await using var sim = new MciSimServer { HasSessionStok = true, ModelName = "EG3013TW", RebootMode = SimRebootMode.Drop };
        LocalNet.ResetMci();
        try
        {
            var (outcome, note) = await LocalNet.RebootMciAsync("127.0.0.1", sim.Port, "admin", "secretpass", 3000, false);
            Assert(outcome == RebootOutcome.Indeterminate,
                "connection drop after send must be Indeterminate (modem may have rebooted); got " + outcome + " (" + note + ")");
            Assert(sim.RebootCommands == 1, "command must have reached the modem; got " + sim.RebootCommands);
        }
        finally { LocalNet.ResetMci(); }
    }

    private static async Task RebootSendError()
    {
        await using var sim = new MciSimServer { HasSessionStok = true, ModelName = "EG3013TW", RebootMode = SimRebootMode.Error500 };
        LocalNet.ResetMci();
        try
        {
            var (outcome, note) = await LocalNet.RebootMciAsync("127.0.0.1", sim.Port, "admin", "secretpass", 3000, false);
            Assert(outcome == RebootOutcome.Rejected, "HTTP error response must be Rejected; got " + outcome + " (" + note + ")");
            Assert(sim.RebootCommands == 1, "command must have reached the modem; got " + sim.RebootCommands);
        }
        finally { LocalNet.ResetMci(); }
    }

    private static async Task RebootSendLoginPage()
    {
        await using var sim = new MciSimServer { HasSessionStok = true, ModelName = "EG3013TW", RebootMode = SimRebootMode.Login };
        LocalNet.ResetMci();
        try
        {
            var (outcome, note) = await LocalNet.RebootMciAsync("127.0.0.1", sim.Port, "admin", "secretpass", 3000, false);
            Assert(outcome == RebootOutcome.Rejected,
                "login page instead of an answer = expired session, not success; got " + outcome + " (" + note + ")");
        }
        finally { LocalNet.ResetMci(); }
    }

    private static async Task RebootNeverFactoryReset()
    {
        await using var sim = new MciSimServer { HasSessionStok = true, ModelName = "EG3013TW" };
        LocalNet.ResetMci();
        try
        {
            await LocalNet.RebootMciAsync("127.0.0.1", sim.Port, "admin", "secretpass", 3000, false);
            lock (sim.Log)
            {
                var rebootLines = sim.Log.Where(l => l.Contains("systemreboot.cgi")).ToList();
                Assert(rebootLines.Count == 1, "one reboot line expected; got " + rebootLines.Count);
                Assert(rebootLines.All(l => l.Contains("Command=Reset")), "reboot body must be Command=Reset");
                Assert(sim.Log.All(l => !l.Contains("RestoreDefault")), "factory reset must NEVER be sent");
            }
        }
        finally { LocalNet.ResetMci(); }
    }

    private static async Task RebootLoginFailureNotSent()
    {
        await using var sim = new MciSimServer { HasSessionStok = true, ModelName = "EG3013TW", WrongPassword = true };
        LocalNet.ResetMci();
        try
        {
            var (outcome, note) = await LocalNet.RebootMciAsync("127.0.0.1", sim.Port, "admin", "secretpass", 3000, false);
            Assert(outcome == RebootOutcome.NotSent,
                "login failure means the reboot command was never sent; got " + outcome + " (" + note + ")");
            Assert(sim.RebootCommands == 0, "no reboot command must reach the modem; got " + sim.RebootCommands);
        }
        finally { LocalNet.ResetMci(); }
    }

    private static async Task RebootHa6400FreshPageStokOk()
    {
        // سازوکار تأییدشده روی دستگاه واقعی HA6400 (fw 3.1.4 — tools/reboot-test.ps1، آپ‌تایم ۳۲۲۷s → ۲۹s):
        // توکن CSRF در <meta name="stok"> صفحات است و می‌چرخد؛ POST ریبوت فقط با توکن تازه پذیرفته می‌شود.
        // شبیه‌ساز فقط با PageMetaStok (نه توکن لاگین STOK123456 و نه SESS789) قبول می‌کند،
        // پس موفقیتِ تست یعنی درایور دقیقاً توکن تازهٔ صفحه را فرستاده است.
        await using var sim = new MciSimServer { HasSessionStok = false, ModelName = "HA6400" };
        LocalNet.ResetMci();
        try
        {
            var (outcome, note) = await LocalNet.RebootMciAsync("127.0.0.1", sim.Port, "admin", "secretpass", 3000, false);
            Assert(outcome == RebootOutcome.Succeeded,
                "HA6400 reboot with the fresh page-meta token must succeed; got " + outcome + " (" + note + ")");
            Assert(note.Contains("HA6400"), "note must name the identified model: " + note);
            Assert(note.Contains("lan_ip=192.168.1.1"), "acceptance evidence (lan_ip) must be in the note: " + note);
            Assert(sim.RebootCommands == 1, "exactly one reboot command expected; got " + sim.RebootCommands);
            lock (sim.Log)
            {
                Assert(sim.Log.Any(l => l.Contains("systeminfo.cgi")), "model must be read from systeminfo.cgi");
                int pageIdx = sim.Log.FindIndex(l => l.Contains("GET /system_reboot.html"));
                int postIdx = sim.Log.FindIndex(l => l.Contains("systemreboot.cgi") && l.Contains("Command=Reset"));
                Assert(pageIdx >= 0, "driver must load system_reboot.html to pick a fresh token");
                Assert(postIdx > pageIdx, "token fetch must happen immediately before the reboot POST");
                Assert(sim.Log.Skip(pageIdx + 1).Take(postIdx - pageIdx - 1).All(l => !l.Contains("systemreboot.cgi")),
                    "no reboot request may happen between token fetch and POST");
                Assert(sim.Log.Any(l => l.Contains("xstok=True val=" + MciSimServer.PageMetaStok)),
                    "reboot POST must carry the CURRENT page-meta token as X-Stok");
                Assert(sim.Log.All(l => !l.Contains("RestoreDefault")), "factory reset must NEVER be sent");
            }
        }
        finally { LocalNet.ResetMci(); }
    }

    private static async Task RebootHa6400NoPageMetaRefused()
    {
        // اگر صفحهٔ ریبوت بدون meta stok بود، درایور بدون X-Stok می‌فرستد و مودم (مثل دستگاه واقعی)
        // با صفحهٔ ورود رد می‌کند → Rejected؛ هرگز Succeeded حساب نمی‌شود
        await using var sim = new MciSimServer { HasSessionStok = false, ModelName = "HA6400", ServePageMeta = false };
        LocalNet.ResetMci();
        try
        {
            var (outcome, note) = await LocalNet.RebootMciAsync("127.0.0.1", sim.Port, "admin", "secretpass", 3000, false);
            Assert(outcome == RebootOutcome.Rejected,
                "reboot without any usable token must be refused by the modem; got " + outcome + " (" + note + ")");
            Assert(sim.RebootCommands == 1, "the refused attempt still reached the modem once; got " + sim.RebootCommands);
        }
        finally { LocalNet.ResetMci(); }
    }

    private static async Task RebootUnknownModelNotSent()
    {
        // ایراد ۱ گزارش جدید — سناریوی اصلی گزارش: ورود موفق بدون X-Stok نباید HA6400 تفسیر شود؛
        // مدل ناشناخته ⇒ هیچ فرمان خطرناکی ارسال نمی‌شود
        await using var sim = new MciSimServer { HasSessionStok = false, ModelName = "XYZ999" };
        LocalNet.ResetMci();
        try
        {
            var (outcome, note) = await LocalNet.RebootMciAsync("127.0.0.1", sim.Port, "admin", "secretpass", 3000, false);
            Assert(outcome == RebootOutcome.NotSent,
                "unknown model must NEVER get a reboot command; got " + outcome + " (" + note + ")");
            Assert(note.Contains("شناخته‌شده نیست"), "note must say the model is unknown: " + note);
            Assert(sim.RebootCommands == 0, "no reboot command must reach an unknown model; got " + sim.RebootCommands);
        }
        finally { LocalNet.ResetMci(); }
    }

    private static async Task RebootLt643WithStokOk()
    {
        // ایراد ۱: LT643 (مدل EG3013TW) شناسایی شد و X-Stok دارد → ریبوت با X-Stok ارسال می‌شود
        await using var sim = new MciSimServer { HasSessionStok = true, ModelName = "EG3013TW" };
        LocalNet.ResetMci();
        try
        {
            var (outcome, note) = await LocalNet.RebootMciAsync("127.0.0.1", sim.Port, "admin", "secretpass", 3000, false);
            Assert(outcome == RebootOutcome.Succeeded,
                "LT643 with X-Stok must succeed; got " + outcome + " (" + note + ")");
            Assert(note.Contains("EG3013TW"), "note must name the identified model: " + note);
            lock (sim.Log)
                Assert(sim.Log.Any(l => l.Contains("xstok=True")), "LT643 reboot must carry X-Stok");
        }
        finally { LocalNet.ResetMci(); }
    }

    private static async Task RebootStokMechanismUnknownNotSent()
    {
        // ایراد ۱: مدل LT640 (EG3013TW) شناسایی شد اما X-Stok دریافت نشد (خطای ارتباطی) →
        // طبق سازوکار مستند LT643، بدون X-Stok هیچ فرمانی ارسال نمی‌شود
        await using var sim = new MciSimServer { HasSessionStok = true, FailSessinStok = true, ModelName = "EG3013TW" };
        LocalNet.ResetMci();
        try
        {
            var (outcome, note) = await LocalNet.RebootMciAsync("127.0.0.1", sim.Port, "admin", "secretpass", 3000, false);
            Assert(outcome == RebootOutcome.NotSent,
                "LT643 without X-Stok must never send; got " + outcome + " (" + note + ")");
            Assert(note.Contains("X-Stok"), "note must explain the missing X-Stok: " + note);
            Assert(sim.RebootCommands == 0, "no reboot command must reach the modem; got " + sim.RebootCommands);
        }
        finally { LocalNet.ResetMci(); }
    }

    private static async Task RebootModelDetectFailedNotSent()
    {
        // ایراد ۱: systeminfo.cgi صفحه‌ی ورود داد → مدل شناسایی نشد → هیچ فرمانی ارسال نمی‌شود
        await using var sim = new MciSimServer { HasSessionStok = true, FailSysInfo = true };
        LocalNet.ResetMci();
        try
        {
            var (outcome, note) = await LocalNet.RebootMciAsync("127.0.0.1", sim.Port, "admin", "secretpass", 3000, false);
            Assert(outcome == RebootOutcome.NotSent,
                "failed model detection must never send; got " + outcome + " (" + note + ")");
            Assert(note.Contains("شناسایی نشد"), "note must say detection failed: " + note);
            Assert(sim.RebootCommands == 0, "no reboot command may be sent when the model is unknown");
        }
        finally { LocalNet.ResetMci(); }
    }

    private static async Task RebootPreSendDropNotSent()
    {
        // گزارش ۳.۳: اگر اتصال TCP «پیش از ارسال فرمان» برقرار نشود، نتیجه NotSent است نه Indeterminate
        await using var sim = new MciSimServer { HasSessionStok = true, ModelName = "EG3013TW", StopListenerAfterSysInfo = true };
        LocalNet.ResetMci();
        try
        {
            var (outcome, note) = await LocalNet.RebootMciAsync("127.0.0.1", sim.Port, "admin", "secretpass", 3000, false);
            Assert(outcome == RebootOutcome.NotSent,
                "connection refused before send must be NotSent, not Indeterminate; got " + outcome + " (" + note + ")");
            Assert(note.Contains("پیش از ارسال"), "note must say the command was not sent: " + note);
            Assert(sim.RebootCommands == 0, "no reboot command must reach the modem; got " + sim.RebootCommands);
        }
        finally { LocalNet.ResetMci(); }
    }

    private static async Task RebootPublicHostBlocked()
    {
        // §5.8: هیچ درخواست شبکه‌ای نباید سیاست مقصد را دور بزند — میزبان عمومی بدون هیچ اتصالی رد می‌شود
        var (o1, n1) = await LocalNet.RebootMciAsync("example.com", 80, "admin", "pass", 2000, false);
        Assert(o1 == RebootOutcome.NotSent && n1.Contains("مجاز نیست"), "public host must be NotSent: " + o1 + " / " + n1);
        var (o2, n2) = await LocalNet.RebootMciAsync("8.8.8.8", 80, "admin", "pass", 2000, false);
        Assert(o2 == RebootOutcome.NotSent, "public IP must be NotSent: " + o2);
        var (o3, n3) = await LocalNet.RebootMciAsync("evil\r\nhost", 80, "admin", "pass", 2000, false);
        Assert(o3 == RebootOutcome.NotSent, "CR/LF host must be NotSent: " + o3);
    }

    private static async Task RebootCrossOriginRedirectNotSucceeded()
    {
        // ایراد ۲: Redirect به مبدأ دیگر هرگز دنبال نمی‌شود (حفاظت X-Stok/کوکی) و «موفق» هم حساب نمی‌شود
        await using var sim = new MciSimServer { HasSessionStok = true, ModelName = "EG3013TW", RebootMode = SimRebootMode.RedirectCross };
        LocalNet.ResetMci();
        try
        {
            var (outcome, note) = await LocalNet.RebootMciAsync("127.0.0.1", sim.Port, "admin", "secretpass", 3000, false);
            Assert(outcome == RebootOutcome.Rejected,
                "cross-origin redirect must be Rejected, not Succeeded; got " + outcome + " (" + note + ")");
            Assert(note.Contains("Redirect"), "note must mention the redirect: " + note);
            Assert(sim.RebootCommands == 1, "the command itself was received once — but never followed elsewhere");
        }
        finally { LocalNet.ResetMci(); }
    }

    private static async Task RebootSameOriginRedirectFollowed()
    {
        // ایراد ۲: Redirect هم‌مبدأ مثل مرورگر دنبال می‌شود و به پاسخ نهایی می‌رسد
        await using var sim = new MciSimServer { HasSessionStok = true, ModelName = "EG3013TW", RebootMode = SimRebootMode.RedirectSame };
        LocalNet.ResetMci();
        try
        {
            var (outcome, note) = await LocalNet.RebootMciAsync("127.0.0.1", sim.Port, "admin", "secretpass", 3000, false);
            Assert(outcome == RebootOutcome.Succeeded,
                "same-origin redirect must be followed to the final 200; got " + outcome + " (" + note + ")");
        }
        finally { LocalNet.ResetMci(); }
    }

    private static Task ModelAndSendFailureClassification()
    {
        // ایراد ۱: طبقه‌بندی مدل — فقط مدل‌های مستند؛ ناشناخته = هیچ فرمانی
        Assert(LocalNet.ClassifyMciModel("EG3013TW") == LocalNet.MciModelFamily.Lt643, "EG3013TW → LT643 family");
        Assert(LocalNet.ClassifyMciModel("ha6400") == LocalNet.MciModelFamily.Ha6400, "HA6400 (case-insensitive) → HA6400 family");
        Assert(LocalNet.ClassifyMciModel("XYZ999") == LocalNet.MciModelFamily.Unknown, "unknown model → Unknown");
        Assert(LocalNet.ClassifyMciModel("") == LocalNet.MciModelFamily.Unknown, "empty model → Unknown");
        Assert(LocalNet.ClassifyMciModel(null) == LocalNet.MciModelFamily.Unknown, "null model → Unknown");

        // ایراد ۳: طبقه‌بندی خطای ارسال — اتصال/نام/TLS = ارسال‌نشده؛ بقیه = نامشخص
        Assert(LocalNet.ClassifySendFailure("ConnectionError") == RebootOutcome.NotSent, "connection error → NotSent");
        Assert(LocalNet.ClassifySendFailure("NameResolutionError") == RebootOutcome.NotSent, "DNS error → NotSent");
        Assert(LocalNet.ClassifySendFailure("SecureConnectionError") == RebootOutcome.NotSent, "TLS handshake error → NotSent");
        Assert(LocalNet.ClassifySendFailure("ResponseEnded") == RebootOutcome.Indeterminate, "response cut after send → Indeterminate");
        Assert(LocalNet.ClassifySendFailure("تایم‌اوت") == RebootOutcome.Indeterminate, "timeout → Indeterminate");
        Assert(LocalNet.ClassifySendFailure("HttpRequestException") == RebootOutcome.Indeterminate, "unknown error → safe side: Indeterminate");
        Assert(LocalNet.ClassifySendFailure("") == RebootOutcome.Indeterminate, "empty error → Indeterminate");
        return Task.CompletedTask;
    }

    private static async Task TransportRejectsPublicUrlAndIp()
    {
        // بند ۴.۷: URL عمومی و IP عمومی باید «پیش از ساخت درخواست» رد شوند — هیچ اتصالی برقرار نمی‌شود
        var r1 = await LocalNet.ProbePageAsync("", 0, 1200, default, "http://example.com/");
        Assert(!r1.ok, "public URL must be rejected; got ok");
        Assert(r1.err.Contains("مجاز نیست"), "policy reason expected: " + r1.err);
        var r2 = await LocalNet.ProbePageAsync("", 0, 1200, default, "http://8.8.8.8/");
        Assert(!r2.ok, "public IP literal must be rejected; got ok");
        Assert(r2.err.Contains("مجاز نیست"), "policy reason expected: " + r2.err);
        // طرح غیر HTTP (ftp) حتی برای میزبان خصوصی رد می‌شود
        var v = await ModemHttpTransport.ValidateTargetAsync(new Uri("ftp://192.168.1.1/"), true);
        Assert(!v.ok && v.reason.Contains("پروتکل"), "non-http scheme must be rejected: " + v.reason);
        // میزبان خصوصیِ معتبر هنوز پذیرفته می‌شود — سیاست بیش از حد سخت نشده
        var okv = await ModemHttpTransport.ValidateTargetAsync(new Uri("http://192.168.1.1/"), true);
        Assert(okv.ok, "private host must still be allowed: " + okv.reason);
    }

    private static async Task TransportDnsRebindingRejected()
    {
        // بند ۴.۷: اگر DNS برای نام محلیِ مجاز، IP عمومی برگرداند (rebinding) → رد
        var saved = ModemHttpTransport.DnsResolver;
        try
        {
            ModemHttpTransport.DnsResolver = (_, _) => Task.FromResult(new[] { System.Net.IPAddress.Parse("8.8.8.8") });
            var bad = await ModemHttpTransport.ValidateTargetAsync(new Uri("http://evilmodem/"), true);
            Assert(!bad.ok && bad.reason.Contains("rebinding"), "DNS resolving to a public IP must be rejected: " + bad.reason);
            // پاسخ ترکیبی (یک خصوصی + یک عمومی) هم باید رد شود
            ModemHttpTransport.DnsResolver = (_, _) => Task.FromResult(new[]
                { System.Net.IPAddress.Parse("192.168.1.50"), System.Net.IPAddress.Parse("8.8.8.8") });
            var mixed = await ModemHttpTransport.ValidateTargetAsync(new Uri("http://evilmodem/"), true);
            Assert(!mixed.ok, "mixed public+private DNS answers must be rejected");
            // حل‌شدن به IP خصوصی → مجاز
            ModemHttpTransport.DnsResolver = (_, _) => Task.FromResult(new[] { System.Net.IPAddress.Parse("192.168.1.50") });
            var good = await ModemHttpTransport.ValidateTargetAsync(new Uri("http://modem/"), true);
            Assert(good.ok, "private DNS answer must be allowed: " + good.reason);
            // Loopback: فقط با opt-in صریح (مسیر قدیمی true)
            var lo = await ModemHttpTransport.ValidateTargetAsync(new Uri("http://127.0.0.1:8080/"), false);
            Assert(!lo.ok, "loopback without opt-in must be rejected");
            var loOk = await ModemHttpTransport.ValidateTargetAsync(new Uri("http://127.0.0.1:8080/"), true);
            Assert(loOk.ok, "loopback with opt-in must be allowed");
        }
        finally { ModemHttpTransport.DnsResolver = saved; }
    }

    private static async Task TransportConnectGuardBlocksPublicTarget()
    {
        // بند ۴.۴: سیاست مقصد در «خود لایه» و در لحظه‌ی اتصال — حتی بدون اعتبارسنجی فراخوان، مقصد عمومی بسته است؛
        // هیچ بسته‌ای به شبکه نمی‌رود (پیش از DNS/اتصال پرتاب می‌شود)
        using var http = ModemHttpTransport.NewClient(null, 1200);
        foreach (var url in new[] { "http://8.8.8.1/", "http://example.com/" })
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                using var resp = await http.SendAsync(req);
                Assert(false, "send to " + url + " must be blocked by the transport guard");
            }
            catch (HttpRequestException ex)
            {
                Assert(ex.InnerException is ModemTargetPolicyException,
                    "guard must throw ModemTargetPolicyException before connecting for " + url +
                    "; got " + (ex.InnerException?.GetType().Name ?? ex.GetType().Name));
            }
        }
    }

    private static async Task ProbeBasicAuthNotForwardedOnRedirect()
    {
        // بند ۴.۶: احراز هویت فقط برای مقصد تأییدشده‌ی اول می‌رود؛ Redirect (حتی به میزبان محلی دیگر) دنبال نمی‌شود
        await using var serverB = new HeaderCaptureServer();                 // مقصد دوم — نباید هیچ درخواستی ببیند
        await using var serverA = new HeaderCaptureServer(
            redirectTo: "http://127.0.0.1:" + serverB.Port + "/");          // مبدأ اول — 302 می‌دهد
        var page = await LocalNet.ProbePageAsync("127.0.0.1", serverA.Port, 3000, default, null, "admin", "secretpass");
        Assert(page.ok && page.code == 302, "302 answer from the confirmed local target counts as alive; got ok=" + page.ok + " code=" + page.code);
        Assert(serverA.Heads.Any(h => h.Contains("Authorization: Basic", StringComparison.OrdinalIgnoreCase)),
            "Basic auth must reach the confirmed local target (رفتار موجود حفظ شود)");
        Assert(serverB.Heads.Count == 0,
            "redirect must NOT be followed — credentials must never reach another origin; B saw " + serverB.Heads.Count);
    }

    private static Task TlsSelfSignedOnlyForLocalIpTarget()
    {
        Assert(ModemHttpTransport.IsSelfSignedAcceptableFor("192.168.1.1"), "private IPv4 target recognized");
        Assert(ModemHttpTransport.IsSelfSignedAcceptableFor("10.0.0.5"), "10/8 target recognized");
        Assert(ModemHttpTransport.IsSelfSignedAcceptableFor("169.254.1.1"), "link-local target recognized");
        Assert(ModemHttpTransport.IsSelfSignedAcceptableFor("127.0.0.1"), "loopback target recognized");
        Assert(ModemHttpTransport.IsSelfSignedAcceptableFor("[::1]"), "IPv6 loopback target recognized");
        Assert(!ModemHttpTransport.IsSelfSignedAcceptableFor("8.8.8.8"), "public IP rejected");
        Assert(!ModemHttpTransport.IsSelfSignedAcceptableFor("modem.local"), "hostname rejected for self-signed exception");

        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=router", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var valid = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        using var validChain = new X509Chain();
        validChain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        var validChainBuilt = validChain.Build(valid);
        Assert(!validChainBuilt && validChain.ChainStatus.Any(x => x.Status == X509ChainStatusFlags.UntrustedRoot),
            "self-signed certificate must produce an untrusted-root chain result");

        var localErrors = SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch;
        Assert(ModemHttpTransport.IsLocalSelfSignedCertificateAcceptable("192.168.1.1", valid, validChain, localErrors),
            "valid self-signed certificate accepted only for local IP target");
        Assert(!ModemHttpTransport.IsLocalSelfSignedCertificateAcceptable("8.8.8.8", valid, validChain, localErrors),
            "same certificate rejected for public IP");
        Assert(!ModemHttpTransport.IsLocalSelfSignedCertificateAcceptable("modem.local", valid, validChain, localErrors),
            "same certificate rejected for hostname target");
        Assert(!ModemHttpTransport.IsLocalSelfSignedCertificateAcceptable("192.168.1.1", valid, validChain,
            localErrors | SslPolicyErrors.RemoteCertificateNotAvailable), "additional TLS errors are rejected");

        using var expired = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-30), DateTimeOffset.UtcNow.AddDays(-1));
        using var expiredChain = new X509Chain();
        expiredChain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        expiredChain.Build(expired);
        Assert(!ModemHttpTransport.IsLocalSelfSignedCertificateAcceptable("192.168.1.1", expired, expiredChain,
            SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch),
            "expired self-signed certificate rejected");

        return Task.CompletedTask;
    }

    private static async Task RebootPublicIpLiteralBlocked()
    {
        // بند ۴.۷: فرمان ریبوت با IP یا دامنه‌ی عمومی — پیش از هر اتصالی NotSent
        LocalNet.ResetMci();
        try
        {
            var r1 = await LocalNet.RebootMciAsync("8.8.8.8", 80, "admin", "secretpass", 1500, false);
            Assert(r1.outcome == RebootOutcome.NotSent, "public IP must be NotSent; got " + r1.outcome);
            Assert(r1.note.Contains("مجاز نیست"), "policy note expected: " + r1.note);
            var r2 = await LocalNet.RebootMciAsync("example.com", 80, "admin", "secretpass", 1500, false);
            Assert(r2.outcome == RebootOutcome.NotSent, "public domain must be NotSent; got " + r2.outcome);
            // PolicyBlocked در طبقه‌بندی خطای ارسال = قطعاً ارسال‌نشده (NotSent)
            Assert(LocalNet.ClassifySendFailure(ModemHttpTransport.PolicyBlockedPrefix + "x") == RebootOutcome.NotSent,
                "policy-blocked error must classify as NotSent");
        }
        finally { LocalNet.ResetMci(); }
    }

    /// <summary>سرور loopback کوچک برای ثبت هدرهای خام درخواست — پاسخ ۲۰۰ یا Redirect به مقصد دلخواه</summary>
    private sealed class HeaderCaptureServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly string? _redirectTo;
        public int Port { get; }
        public System.Collections.Generic.List<string> Heads { get; } = new();

        public HeaderCaptureServer(string? redirectTo = null)
        {
            _redirectTo = redirectTo;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(Loop);
        }

        private async Task Loop()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient c;
                try { c = await _listener.AcceptTcpClientAsync(_cts.Token); }
                catch { break; }
                _ = Task.Run(() => Serve(c));
            }
        }

        private async Task Serve(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var s = client.GetStream();
                    var sb = new StringBuilder();
                    var one = new byte[1];
                    while (!sb.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
                    {
                        int n = await s.ReadAsync(one, 0, 1, _cts.Token);
                        if (n <= 0) return;
                        sb.Append((char)one[0]);
                    }
                    lock (Heads) Heads.Add(sb.ToString());
                    string resp = _redirectTo != null
                        ? "HTTP/1.1 302 Found\r\nLocation: " + _redirectTo + "\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
                        : "HTTP/1.1 200 OK\r\nContent-Length: 2\r\nContent-Type: text/plain\r\nConnection: close\r\n\r\nok";
                    await s.WriteAsync(Encoding.ASCII.GetBytes(resp), _cts.Token);
                    await s.FlushAsync(_cts.Token);
                }
                catch { }
            }
        }

        public ValueTask DisposeAsync()
        {
            _cts.Cancel();
            try { _listener.Stop(); } catch { }
            return ValueTask.CompletedTask;
        }
    }

    // ───────────── ریبوت خودکار: منطق تصمیم و تأیید (AutoRebootController) ─────────────

    private static readonly DateTime T0 = new(2026, 6, 1, 12, 0, 0);

    private static RebootFacts GoodFacts(int threshold = 5) => new()
    {
        Enabled = true, LocalOn = true, GatewayAlive = true, ModemReady = true, CredsPresent = true,
        GatewayIp = "192.168.0.1", ThresholdMinutes = threshold
    };

    private static Task PolicyIndeterminateBlocksResend()
    {
        var c = new AutoRebootController();
        c.ObserveExternal(true, false, T0);
        var r0 = c.Evaluate(GoodFacts(), T0.AddMinutes(6));
        Assert(r0 == RebootBlockReason.Allow, "conditions met → Allow; got " + r0);
        c.RecordAttempt(RebootOutcome.Indeterminate, "قطع ارتباط پس از ارسال", T0.AddMinutes(6));
        Assert(c.Verify == RebootVerify.Pending, "indeterminate send must enter Pending; got " + c.Verify);

        c.ObserveExternal(true, false, T0.AddMinutes(10));
        var r1 = c.Evaluate(GoodFacts(), T0.AddMinutes(10));
        Assert(r1 == RebootBlockReason.PendingVerification, "resend must be blocked while the previous result is unknown; got " + r1);
        var r2 = c.Evaluate(GoodFacts(), T0.AddMinutes(20));
        Assert(r2 == RebootBlockReason.PendingVerification, "still blocked inside the verification window; got " + r2);

        // بعد از انقضای پنجره هم فرمان تازه تا سه ساعت آزاد نیست
        var r3 = c.Evaluate(GoodFacts(), T0.AddMinutes(25));
        Assert(r3 == RebootBlockReason.CooldownActive, "after the window the 3-hour gap must still block; got " + r3);
        Assert(c.Verify == RebootVerify.Unknown, "expired window must end as Unknown; got " + c.Verify);
        return Task.CompletedTask;
    }

    private static Task PolicyGatewayCycleAloneNotEnough()
    {
        // گزارش بازبینی §4: قطع‌وبازگشت Gateway به‌تنهایی تأیید قطعی نیست (کابل/وای‌فای هم می‌تواند باشد)
        var c = new AutoRebootController();
        c.ObserveExternal(true, false, T0);
        c.RecordAttempt(RebootOutcome.Succeeded, "ok", T0.AddMinutes(5));
        c.ObserveGateway(true, T0.AddMinutes(5));
        c.ObserveGateway(false, T0.AddMinutes(6));   // شاید مودم در حال ریبوت…
        c.ObserveGateway(true, T0.AddMinutes(7));    // …یا شاید کابل لحظه‌ای قطع شد
        Assert(c.Verify == RebootVerify.Pending,
            "gateway cycle alone must NOT confirm the reboot; got " + c.Verify);
        var r = c.Evaluate(GoodFacts(), T0.AddMinutes(8));
        Assert(r == RebootBlockReason.PendingVerification, "still pending; got " + r);
        // در نبود شواهد کافی، بعد از پنجره نتیجه «نامشخص» می‌ماند — نه تأیید
        var r2 = c.Evaluate(GoodFacts(), T0.AddMinutes(25));
        Assert(c.Verify == RebootVerify.Unknown, "without enough evidence the result stays Unknown; got " + c.Verify);
        Assert(r2 != RebootBlockReason.PendingVerification, "expired window clears the pending block; got " + r2);
        return Task.CompletedTask;
    }

    private static Task PolicyGatewayCyclePlusRecoveryConfirms()
    {
        // §4: دو نشانه‌ی مستقل — چرخه‌ی Gateway «همراه با» بازگشت اینترنت خارجی → تأیید ریبوت
        var c = new AutoRebootController();
        c.ObserveExternal(true, false, T0);
        c.RecordAttempt(RebootOutcome.Indeterminate, "", T0.AddMinutes(5));
        c.ObserveGateway(true, T0.AddMinutes(5));
        c.ObserveGateway(false, T0.AddMinutes(6));   // مودم در حال ریبوت
        c.ObserveGateway(true, T0.AddMinutes(7));    // برگشت Gateway — هنوز به‌تنهایی کافی نیست
        Assert(c.Verify == RebootVerify.Pending, "gateway cycle alone is not enough; got " + c.Verify);
        c.ObserveInternet(true, T0.AddMinutes(9));   // بازگشت اینترنت — نشانه‌ی دوم مستقل
        Assert(c.Verify == RebootVerify.Confirmed,
            "gateway cycle + internet recovery (two independent signs) must confirm; got " + c.Verify);
        c.ObserveExternal(false, null, T0.AddMinutes(9));
        var r = c.Evaluate(GoodFacts(), T0.AddMinutes(10));
        Assert(r == RebootBlockReason.ExternalUp, "confirmed reboot + internet up → no new reboot; got " + r);
        return Task.CompletedTask;
    }

    private static Task PolicyUptimeDropConfirms()
    {
        var c = new AutoRebootController();
        c.ObserveUptime(5 * 3600 + 35 * 60 + 44, T0);
        c.ObserveExternal(true, false, T0);
        c.RecordAttempt(RebootOutcome.Indeterminate, "", T0.AddMinutes(5));
        c.ObserveUptime(25, T0.AddMinutes(7));   // Uptime مودم بعد از ریبوت
        Assert(c.Verify == RebootVerify.Confirmed, "uptime decrease must confirm the reboot; got " + c.Verify);
        return Task.CompletedTask;
    }

    private static Task PolicyRecoveryResolves()
    {
        var c = new AutoRebootController();
        c.ObserveExternal(true, false, T0);
        c.RecordAttempt(RebootOutcome.Succeeded, "", T0.AddMinutes(5));
        c.ObserveInternet(true, T0.AddMinutes(8));
        Assert(c.Verify == RebootVerify.Recovered, "internet recovery must resolve pending as Recovered; got " + c.Verify);
        c.ObserveExternal(false, null, T0.AddMinutes(8));
        var r = c.Evaluate(GoodFacts(), T0.AddMinutes(8));
        Assert(r == RebootBlockReason.ExternalUp, "recovered internet → no reboot; got " + r);
        return Task.CompletedTask;
    }

    private static Task PolicyPendingExpiry()
    {
        var c = new AutoRebootController();
        c.ObserveExternal(true, false, T0);
        c.RecordAttempt(RebootOutcome.Succeeded, "", T0);
        var r1 = c.Evaluate(GoodFacts(), T0.AddMinutes(10));
        Assert(r1 == RebootBlockReason.PendingVerification, "blocked inside the window; got " + r1);
        var r2 = c.Evaluate(GoodFacts(), T0.AddMinutes(16));
        Assert(c.Verify == RebootVerify.Unknown, "window end must be Unknown; got " + c.Verify);
        Assert(r2 == RebootBlockReason.CooldownActive, "no new send before the 3-hour gap; got " + r2);
        return Task.CompletedTask;
    }

    private static Task PolicyRateLimits()
    {
        // دو ریبوت در ۶ ساعت اخیر → سقف پر
        var c = new AutoRebootController(new[] { T0.AddHours(-5), T0.AddHours(-4) });
        c.ObserveExternal(true, false, T0.AddMinutes(-6));
        var r1 = c.Evaluate(GoodFacts(), T0);
        Assert(r1 == RebootBlockReason.RateLimited, "two reboots inside 6h must be rate-limited; got " + r1);

        // یک ریبوت ۴ ساعت پیش → آزاد
        var c2 = new AutoRebootController(new[] { T0.AddHours(-4) });
        c2.ObserveExternal(true, false, T0.AddMinutes(-6));
        var r2 = c2.Evaluate(GoodFacts(), T0);
        Assert(r2 == RebootBlockReason.Allow, "one reboot 4h ago must allow a new one; got " + r2);

        // یک ریبوت ۱ ساعت پیش → فاصله‌ی ۳ ساعته
        var c3 = new AutoRebootController(new[] { T0.AddHours(-1) });
        c3.ObserveExternal(true, false, T0.AddMinutes(-6));
        var r3 = c3.Evaluate(GoodFacts(), T0);
        Assert(r3 == RebootBlockReason.CooldownActive, "3-hour gap must block; got " + r3);
        return Task.CompletedTask;
    }

    private static Task PolicyPersistAcrossRestart()
    {
        // ذخیره‌ی تاریخچه در settings.json و بازیابی پس از Restart — محدودیت نباید دور زده شود (گزارش ۵.۲)
        string dir = Path.Combine(Path.GetTempPath(), "netsanj-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("NETSANJ_DATA_DIR", dir);
        try
        {
            var s = new AppSettings
            {
                AutoRebootEnabled = true,
                AutoRebootHistory = new List<DateTime> { T0.AddMinutes(-2) },
                LastAutoRebootAt = T0.AddMinutes(-2),
                LastAutoRebootOutcome = nameof(RebootOutcome.Succeeded),
                LastAutoRebootVerify = nameof(RebootVerify.Pending),
                LastAutoRebootNote = "test"
            };
            SettingsStore.Save(s);
            var loaded = SettingsStore.Load();
            Assert(loaded.AutoRebootHistory.Count == 1, "history must survive save/load; got " + loaded.AutoRebootHistory.Count);
            Assert(loaded.LastAutoRebootAt == T0.AddMinutes(-2), "last attempt must survive; got " + loaded.LastAutoRebootAt);
            Assert(loaded.LastAutoRebootOutcome == nameof(RebootOutcome.Succeeded), "outcome must survive; got " + loaded.LastAutoRebootOutcome);

            // «Restart»: کنترلر تازه از همان تنظیمات — وضعیت Pending باید ادامه یابد
            var c = new AutoRebootController(loaded.AutoRebootHistory, loaded.LastAutoRebootAt,
                RebootOutcome.Succeeded, RebootVerify.Pending, loaded.LastAutoRebootNote);
            c.ObserveExternal(true, false, T0.AddMinutes(-6));
            var r1 = c.Evaluate(GoodFacts(), T0);
            Assert(r1 == RebootBlockReason.PendingVerification, "pending must continue across restart; got " + r1);

            // و فاصله‌ی ۳ ساعته هم پابرجاست
            var c2 = new AutoRebootController(loaded.AutoRebootHistory, loaded.LastAutoRebootAt,
                RebootOutcome.Succeeded, RebootVerify.None, "");
            c2.ObserveExternal(true, false, T0.AddMinutes(-6));
            var r2 = c2.Evaluate(GoodFacts(), T0);
            Assert(r2 == RebootBlockReason.CooldownActive, "3-hour gap must survive restart; got " + r2);
        }
        finally
        {
            Environment.SetEnvironmentVariable("NETSANJ_DATA_DIR", null);
            try { Directory.Delete(dir, true); } catch { }
        }
        return Task.CompletedTask;
    }

    private static Task PolicyDnsFailureBlocks()
    {
        var c = new AutoRebootController();
        // گزارش ۳.۴: خرابی DNS فقط وقتی «تأیید شده» که تست DNS مستقل شکست خورده و مسیر IP باز باشد
        c.ObserveExternal(true, false /*DNS واقعاً خراب*/, true /*مسیر IP باز*/, T0);
        var r1 = c.Evaluate(GoodFacts(), T0.AddMinutes(30));
        Assert(r1 == RebootBlockReason.DnsOnlyFailure, "confirmed DNS failure must never reboot; got " + r1);
        var r2 = c.Evaluate(GoodFacts(), T0.AddMinutes(60));
        Assert(r2 == RebootBlockReason.DnsOnlyFailure, "still blocked after an hour; got " + r2);

        // اگر بعداً مسیر IP هم بسته شد، قطعی واقعی از همان لحظه شمرده می‌شود
        c.ObserveExternal(true, null, false, T0.AddMinutes(61));
        var r3 = c.Evaluate(GoodFacts(), T0.AddMinutes(62));
        Assert(r3 == RebootBlockReason.BelowThreshold, "real outage restarts the threshold; got " + r3);
        return Task.CompletedTask;
    }

    private static Task PolicyIpPathAvailableNoReboot()
    {
        // گزارش ۳.۴: موفقیت TCP به‌تنهایی «خرابی DNS» را ثابت نمی‌کند — بدون تست DNS ناموفق،
        // وضعیت IpPathAvailable است و ریبوت هم انجام نمی‌شود
        var c = new AutoRebootController();
        c.ObserveExternal(true, true /*DNS کار می‌کند*/, true /*مسیر IP باز*/, T0);
        var r1 = c.Evaluate(GoodFacts(), T0.AddMinutes(30));
        Assert(r1 == RebootBlockReason.IpPathAvailable,
            "DNS fine + IP open must be IpPathAvailable, not DnsOnlyFailure; got " + r1);

        // حتی بدون نتیجه‌ی تست DNS (null) هم نباید برچسب «خرابی DNS» بخورد
        var c2 = new AutoRebootController();
        c2.ObserveExternal(true, null, true, T0);
        var r2 = c2.Evaluate(GoodFacts(), T0.AddMinutes(30));
        Assert(r2 == RebootBlockReason.IpPathAvailable,
            "unknown DNS state + IP open must NOT be labeled DNS failure; got " + r2);
        Assert(r2 != RebootBlockReason.DnsOnlyFailure, "DnsOnlyFailure requires a confirmed DNS test");
        return Task.CompletedTask;
    }

    private static Task PolicyThreshold()
    {
        var c = new AutoRebootController();
        c.ObserveExternal(true, false, T0);
        var r1 = c.Evaluate(GoodFacts(threshold: 5), T0.AddMinutes(2));
        Assert(r1 == RebootBlockReason.BelowThreshold, "2 min < 5 min threshold; got " + r1);

        // اینترنت برگشت → شمارنده صفر می‌شود
        c.ObserveExternal(false, null, T0.AddMinutes(3));
        var r2 = c.Evaluate(GoodFacts(threshold: 5), T0.AddMinutes(3));
        Assert(r2 == RebootBlockReason.ExternalUp, "recovered → no outage; got " + r2);

        // قطعی تازه باید از نو شمرده شود
        c.ObserveExternal(true, false, T0.AddMinutes(10));
        var r3 = c.Evaluate(GoodFacts(threshold: 5), T0.AddMinutes(14));
        Assert(r3 == RebootBlockReason.BelowThreshold, "new outage restarts the timer; got " + r3);
        var r4 = c.Evaluate(GoodFacts(threshold: 5), T0.AddMinutes(15));
        Assert(r4 == RebootBlockReason.Allow, "after 5 continuous minutes → Allow; got " + r4);
        return Task.CompletedTask;
    }

    private static Task PolicySignalQualityTrigger()
    {
        var c = new AutoRebootController();
        c.ObserveSignalQuality(true, T0);
        var r1 = c.Evaluate(GoodFacts(), T0.AddMinutes(4));
        Assert(r1 == RebootBlockReason.BelowThreshold, "signal degradation must wait for the configured duration; got " + r1);
        var r2 = c.Evaluate(GoodFacts(), T0.AddMinutes(5));
        Assert(r2 == RebootBlockReason.Allow, "persistent severe signal loss must allow reboot; got " + r2);
        c.ObserveSignalQuality(false, T0.AddMinutes(6));
        var r3 = c.Evaluate(GoodFacts(), T0.AddMinutes(6));
        Assert(r3 == RebootBlockReason.ExternalUp, "signal recovery must clear the trigger; got " + r3);
        return Task.CompletedTask;
    }

    private static Task PolicySignalOverridesIpPath()
    {
        var c = new AutoRebootController();
        c.ObserveExternal(true, true, true, T0);
        c.ObserveSignalQuality(true, T0);
        var r = c.Evaluate(GoodFacts(), T0.AddMinutes(5));
        Assert(r == RebootBlockReason.Allow, "severe signal quality must trigger even while IP path is reachable; got " + r);
        return Task.CompletedTask;
    }

    private static Task PolicyIntermittentLossTrigger()
    {
        var c = new AutoRebootController();
        c.ObserveExternalQuality(90, T0);
        c.ObserveExternalQuality(0, T0.AddMinutes(1));
        c.ObserveExternalQuality(90, T0.AddMinutes(2));
        c.ObserveExternalQuality(90, T0.AddMinutes(3));
        var r1 = c.Evaluate(GoodFacts(), T0.AddMinutes(7));
        Assert(r1 == RebootBlockReason.Allow, "intermittent but sustained high packet loss must trigger; got " + r1);
        c.ObserveExternalQuality(0, T0.AddMinutes(8));
        c.ObserveExternalQuality(0, T0.AddMinutes(9));
        c.ObserveExternalQuality(0, T0.AddMinutes(10));
        var r2 = c.Evaluate(GoodFacts(), T0.AddMinutes(10));
        Assert(r2 == RebootBlockReason.ExternalUp, "stable low loss must clear the trigger; got " + r2);
        return Task.CompletedTask;
    }

    private static Task PolicyGatewayDownBlocks()
    {
        var c = new AutoRebootController();
        c.ObserveExternal(true, false, T0);
        var f = GoodFacts();
        f.GatewayAlive = false;
        var r = c.Evaluate(f, T0.AddMinutes(10));
        Assert(r == RebootBlockReason.GatewayDown, "dead gateway must block; got " + r);
        return Task.CompletedTask;
    }

    private static Task PolicyModemNotReadyBlocks()
    {
        var c = new AutoRebootController();
        c.ObserveExternal(true, false, T0);
        var f = GoodFacts();
        f.ModemReady = false;
        var r1 = c.Evaluate(f, T0.AddMinutes(10));
        Assert(r1 == RebootBlockReason.ModemNotReady, "unreadable modem must block; got " + r1);

        var c2 = new AutoRebootController();
        c2.ObserveExternal(true, false, T0);
        var f2 = GoodFacts();
        f2.CredsPresent = false;
        var r2 = c2.Evaluate(f2, T0.AddMinutes(10));
        Assert(r2 == RebootBlockReason.MissingCredentials, "missing credentials must block; got " + r2);

        var c3 = new AutoRebootController();
        c3.ObserveExternal(true, false, T0);
        var f3 = GoodFacts();
        f3.GatewayIp = "";
        var r3 = c3.Evaluate(f3, T0.AddMinutes(10));
        Assert(r3 == RebootBlockReason.NoGatewayIp, "unknown gateway ip must block; got " + r3);
        return Task.CompletedTask;
    }

    private static Task PolicyAllowWhenAllConditions()
    {
        var c = new AutoRebootController();
        c.ObserveExternal(true, false, T0);
        var r1 = c.Evaluate(GoodFacts(), T0.AddMinutes(6));
        Assert(r1 == RebootBlockReason.Allow, "all conditions met → Allow; got " + r1);

        var c2 = new AutoRebootController();
        c2.ObserveExternal(true, false, T0);
        var off = GoodFacts();
        off.Enabled = false;
        var r2 = c2.Evaluate(off, T0.AddMinutes(6));
        Assert(r2 == RebootBlockReason.Disabled, "disabled feature must not reboot; got " + r2);

        var c3 = new AutoRebootController();
        c3.ObserveExternal(true, false, T0);
        var localOff = GoodFacts();
        localOff.LocalOn = false;
        var r3 = c3.Evaluate(localOff, T0.AddMinutes(6));
        Assert(r3 == RebootBlockReason.LocalOff, "local layer off must block; got " + r3);
        return Task.CompletedTask;
    }

    private static Task UptimeParsing()
    {
        double u = AutoRebootController.ParseUptimeSeconds("5 hours, 35 mins, 44 secs");
        Assert(Math.Abs(u - (5 * 3600 + 35 * 60 + 44)) < 0.001, "5h35m44s must parse; got " + u);
        double d = AutoRebootController.ParseUptimeSeconds("2 days, 1 hour, 5 mins");
        Assert(Math.Abs(d - (2 * 86400 + 3600 + 300)) < 0.001, "2d1h5m must parse; got " + d);
        Assert(double.IsNaN(AutoRebootController.ParseUptimeSeconds("")), "empty → NaN");
        Assert(double.IsNaN(AutoRebootController.ParseUptimeSeconds("بدون عدد")), "no numbers → NaN");
        return Task.CompletedTask;
    }

    private static async Task PoolConcurrentRequests()
    {
        await using var server = new HttpServer("normal");
        var tasks = Enumerable.Range(0, 20)
            .Select(_ => Net.OneShotAsync("127.0.0.1", server.Port, false, "/", CancellationToken.None))
            .ToArray();
        var results = await Task.WhenAll(tasks);
        Assert(results.All(r => r.ok), "all 20 concurrent requests must succeed; failures: " + results.Count(r => !r.ok));
        var again = await Net.OneShotAsync("127.0.0.1", server.Port, false, "/", CancellationToken.None);
        Assert(again.ok, "pool must stay healthy after the burst");
        Net.ResetPool();
    }

    // ─────────── پایش مودم و ریبوت کامل (۱.۷.۰) ───────────

    private static Task ModemMonitoringActiveMatrix()
    {
        // تب مودم فقط با فعال بودن «پایش مودم» و انتخاب نوع مودم دیده می‌شود (شرط صریح کاربر)
        var s = new AppSettings { LocalEnabled = true, ModemType = "" };
        Assert(!s.ModemMonitoringActive, "نوع مودم انتخاب نشده → پایش غیرفعال");
        s.ModemType = "auto";
        Assert(s.ModemMonitoringActive, "فعال + auto → فعال");
        s.ModemType = "mci-lt643";
        Assert(s.ModemMonitoringActive, "فعال + mci-lt643 → فعال");
        s.LocalEnabled = false;
        Assert(!s.ModemMonitoringActive, "پایش خاموش → غیرفعال حتی با نوع انتخاب‌شده");
        s.LocalEnabled = true;
        s.ModemType = " ";
        Assert(!s.ModemMonitoringActive, "نوع فقط فاصله → مثل انتخاب‌نشده");
        return Task.CompletedTask;
    }

    private static Task LegacySettingsMigration()
    {
        string dir = Path.Combine(Path.GetTempPath(), "netsanj-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("NETSANJ_DATA_DIR", dir);
        try
        {
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "settings.json");

            // ۱) فایل قدیمی بدون کلید ModemType → auto تا کاربران قبلی تب مودم را از دست ندهند
            File.WriteAllText(path, "{\"LocalEnabled\":true,\"Language\":\"fa\"}");
            var s1 = SettingsStore.Load();
            Assert(s1.ModemType == "auto", "legacy file must migrate to auto; got '" + s1.ModemType + "'");
            Assert(s1.ModemMonitoringActive, "legacy user keeps the modem tab");

            // ۲) انتخاب صریح «بدون مودم» باید بماند و تب پنهان بماند
            File.WriteAllText(path, "{\"LocalEnabled\":true,\"ModemType\":\"\"}");
            var s2 = SettingsStore.Load();
            Assert(s2.ModemType == "", "explicit empty choice must survive; got '" + s2.ModemType + "'");
            Assert(!s2.ModemMonitoringActive, "explicit none → tab hidden");

            // ۳) نوع انتخاب‌شده‌ی صریح دست نمی‌خورد
            File.WriteAllText(path, "{\"LocalEnabled\":true,\"ModemType\":\"mci-ha6400\"}");
            var s3 = SettingsStore.Load();
            Assert(s3.ModemType == "mci-ha6400", "explicit type must be preserved; got '" + s3.ModemType + "'");

            // ۴) نصب تازه (بدون فایل) → نوع انتخاب نشده، تب پنهان
            File.Delete(path);
            var s4 = SettingsStore.Load();
            Assert(s4.ModemType == "", "fresh install must have no modem type; got '" + s4.ModemType + "'");
            return Task.CompletedTask;
        }
        finally { Environment.SetEnvironmentVariable("NETSANJ_DATA_DIR", null); }
    }

    private static Task PolicyCustomLimits()
    {
        // فاصله‌ی سفارشی ۱ ساعت: ریبوت ۲ ساعت پیش → آزاد (پیش‌فرض ۳ ساعت بود و می‌بست)
        var c = new AutoRebootController(new[] { T0.AddHours(-2) })
        { Limits = new RebootLimits { MaxPerWindow = 2, MinGap = TimeSpan.FromHours(1), MaxPerDay = 0 } };
        c.ObserveExternal(true, false, T0.AddMinutes(-6));
        var r1 = c.Evaluate(GoodFacts(), T0);
        Assert(r1 == RebootBlockReason.Allow, "custom 1h gap must allow a reboot 2h later; got " + r1);

        // سقف سفارشی ۱ در ۶ ساعت: همان تاریخچه → سقف پر (پیش‌فرض ۲ بود و آزاد می‌داد)
        var c2 = new AutoRebootController(new[] { T0.AddHours(-2) })
        { Limits = new RebootLimits { MaxPerWindow = 1, MinGap = TimeSpan.FromHours(1) } };
        c2.ObserveExternal(true, false, T0.AddMinutes(-6));
        var r2 = c2.Evaluate(GoodFacts(), T0);
        Assert(r2 == RebootBlockReason.RateLimited, "custom max-per-window=1 must rate-limit; got " + r2);

        // فاصله‌ی سفارشی هنوز اعمال می‌شود: ریبوت ۳۰ دقیقه پیش → Cooldown
        var c3 = new AutoRebootController(new[] { T0.AddMinutes(-30) })
        { Limits = new RebootLimits { MaxPerWindow = 2, MinGap = TimeSpan.FromHours(1) } };
        c3.ObserveExternal(true, false, T0.AddMinutes(-6));
        var r3 = c3.Evaluate(GoodFacts(), T0);
        Assert(r3 == RebootBlockReason.CooldownActive, "custom 1h gap must still block 30min later; got " + r3);

        // محدودیت‌های پیش‌فرض دست‌نخورده‌اند (رفتار ۱.۶ حفظ شده)
        var c4 = new AutoRebootController(new[] { T0.AddHours(-1) });
        c4.ObserveExternal(true, false, T0.AddMinutes(-6));
        var r4 = c4.Evaluate(GoodFacts(), T0);
        Assert(r4 == RebootBlockReason.CooldownActive, "default 3h gap must remain; got " + r4);
        return Task.CompletedTask;
    }

    private static Task PolicyDailyCap()
    {
        // دو ریبوت در ۲۴ ساعت اخیر (خارج از پنجره‌ی ۶ ساعته) → سقف روزانه‌ی ۲ پر است
        var c = new AutoRebootController(new[] { T0.AddHours(-10), T0.AddHours(-8) })
        { Limits = new RebootLimits { MaxPerWindow = 5, MinGap = TimeSpan.FromHours(1), MaxPerDay = 2 } };
        c.ObserveExternal(true, false, T0.AddMinutes(-6));
        var r1 = c.Evaluate(GoodFacts(), T0);
        Assert(r1 == RebootBlockReason.DailyLimitReached, "2 reboots in 24h must hit the daily cap; got " + r1);

        // ۰ = بدون سقف روزانه → همان تاریخچه آزاد است
        var c2 = new AutoRebootController(new[] { T0.AddHours(-10), T0.AddHours(-8) })
        { Limits = new RebootLimits { MaxPerWindow = 5, MinGap = TimeSpan.FromHours(1), MaxPerDay = 0 } };
        c2.ObserveExternal(true, false, T0.AddMinutes(-6));
        var r2 = c2.Evaluate(GoodFacts(), T0);
        Assert(r2 == RebootBlockReason.Allow, "daily cap 0 must mean no cap; got " + r2);

        // یک ریبوت در ۲۴ ساعت با سقف ۲ → هنوز جا هست
        var c3 = new AutoRebootController(new[] { T0.AddHours(-10) })
        { Limits = new RebootLimits { MaxPerWindow = 5, MinGap = TimeSpan.FromHours(1), MaxPerDay = 2 } };
        c3.ObserveExternal(true, false, T0.AddMinutes(-6));
        var r3 = c3.Evaluate(GoodFacts(), T0);
        Assert(r3 == RebootBlockReason.Allow, "1 of 2 daily reboots used → allowed; got " + r3);
        return Task.CompletedTask;
    }

    private static Task PolicyDryRun()
    {
        var c = new AutoRebootController();
        c.ObserveExternal(true, false, T0);
        var f = GoodFacts();
        f.DryRun = true;
        var r1 = c.Evaluate(f, T0.AddMinutes(6));
        Assert(r1 == RebootBlockReason.DryRun, "dry-run must never Allow; got " + r1);
        Assert(c.LastBlock == RebootBlockReason.DryRun, "dry-run must be visible in status; got " + c.LastBlock);

        f.DryRun = false;
        var r2 = c.Evaluate(f, T0.AddMinutes(6));
        Assert(r2 == RebootBlockReason.Allow, "same facts without dry-run → Allow; got " + r2);
        return Task.CompletedTask;
    }

    private static async Task HttpProbeStrictVerification()
    {
        // مقصد سوم (Firefox): پاسخ درست باید 200 + متن «success» باشد
        await using var srv = new HttpServer("success-text");
        var ok1 = await Net.HttpProbeAsync("127.0.0.1", srv.Port, false, "/success.txt", 200, "success", CancellationToken.None);
        Assert(ok1.ok, "correct 200+success body must pass; err=" + ok1.err);

        // جعل فایروال: به‌جای 204 مورد انتظار، پاسخ 200 جعلی می‌آید → باید رد شود
        var forged1 = await Net.HttpProbeAsync("127.0.0.1", srv.Port, false, "/generate_204", 204, "", CancellationToken.None);
        Assert(!forged1.ok, "200 where 204 expected must be rejected as forged");

        // جعل محتوا: 200 با بدنه‌ی اشتباه به‌جای «success» → باید رد شود
        await using var forgedSrv = new HttpServer("forged");
        var forged2 = await Net.HttpProbeAsync("127.0.0.1", forgedSrv.Port, false, "/success.txt", 200, "success", CancellationToken.None);
        Assert(!forged2.ok, "wrong body must be rejected as forged");

        // پاسخ درست 204 بدون بدنه → قبول؛ و 204 به‌جای 200+success → رد
        await using var okSrv = new HttpServer("close");
        var ok2 = await Net.HttpProbeAsync("127.0.0.1", okSrv.Port, false, "/generate_204", 204, "", CancellationToken.None);
        Assert(ok2.ok, "true 204 must pass; err=" + ok2.err);
        var forged3 = await Net.HttpProbeAsync("127.0.0.1", okSrv.Port, false, "/success.txt", 200, "success", CancellationToken.None);
        Assert(!forged3.ok, "204 where 200+success expected must be rejected");
    }

    private sealed class MciSimServer : IAsyncDisposable
    {
        public int Port { get; }
        public readonly List<string> Log = new();
        public bool WrongPassword;      // setUserCheck → state 4
        public int StateTwoTimes;       // این‌ تعداد اولین setUserCheck → state 2 (کاربر دیگر وارد است)

        // ── ریبوت (LT643: systemreboot.cgi?Command=Reset) — حالات واقعی پاسخ مودم ──
        public bool HasSessionStok;     // LT643: maintenance.cgi?Command=getSessinStok → توکن X-Stok
        public bool FailSessinStok;     // خطای ارتباطی روی getSessinStok (برای LT643 یعنی ریبوت ارسال نمی‌شود)
        public bool FailSysInfo;        // systeminfo.cgi صفحه‌ی ورود می‌دهد → مدل شناسایی نمی‌شود
        public string ModelName = "HA6400";   // مدل گزارش‌شده در systeminfo.cgi (product_model واقعی)
        public bool StopListenerAfterSysInfo; // بعد از پاسخ systeminfo شنونده بسته می‌شود (گزارش ۳.۳ — قطع پیش از ارسال)
        public bool ServePageMeta = true;     // GET /system_reboot.html → صفحهٔ واقعی با <meta name="stok"> (رفتار HA6400)
        public SimRebootMode RebootMode = SimRebootMode.Ok;
        public int RebootCommands;      // تعداد فرمان‌های systemreboot دریافت‌شده
        private int _stateTwoSeen;
        private bool _listenerStopped;
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();

        private const string User = "admin";
        private const string Pass = "secretpass";
        private const string Session = "0b09a9949840ad770ade910ee6a6c2773fcfe0ef";

        public MciSimServer()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptLoop);
        }

        private async Task AcceptLoop()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient c;
                try { c = await _listener.AcceptTcpClientAsync(_cts.Token); }
                catch { break; }
                _ = Task.Run(() => Serve(c));
            }
        }

        private async Task Serve(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var s = client.GetStream();
                    string head = await ReadHead(s);
                    if (head.Length == 0) return;
                    int len = ContentLength(head);
                    string body = len > 0 ? Encoding.UTF8.GetString(await ReadExact(s, len)) : "";
                    var parts = head.Split("\r\n")[0].Split(' ');
                    string method = parts.Length > 0 ? parts[0] : "GET";
                    string path = parts.Length > 1 ? parts[1] : "/";
                    var response = Route(method, path, body, head);
                    if (response != null) await s.WriteAsync(response, _cts.Token);
                    // حالت Drop: درخواست خوانده شد ولی اتصال بدون پاسخ بسته می‌شود (مثل مودمی که ریبوت کرده)
                    // Connection: close — هر درخواست اتصال تازه‌اش را می‌سازد
                }
                catch { /* تست‌ها خودشان assert می‌کنند */ }
            }
        }

        private byte[]? Route(string method, string path, string body, string head)
        {
            lock (Log) Log.Add(method + " " + path + (body.Length > 0 ? "  body=" + body : ""));
            bool hasSession = head.Contains("session_id=" + Session, StringComparison.OrdinalIgnoreCase);

            if (method == "GET" && path.Contains("login.cgi", StringComparison.Ordinal))
            {
                if (path.Contains("Command=getLoginStok", StringComparison.Ordinal))
                    return Xml("<xml><login_stok>STOK123456</login_stok></xml>");
                if (path.Contains("Command=getLoginInit", StringComparison.Ordinal))
                    return Xml("<xml><getLoginInit><retry_count>0</retry_count><lock_state>0</lock_state>" +
                               "<web_mode>1</web_mode><account_modify>0</account_modify></getLoginInit></xml>");
                return LoginPage();
            }
            if (method == "POST" && path.Contains("login.cgi", StringComparison.Ordinal))
            {
                bool credsOk = body.Contains("input_URN=" + User, StringComparison.Ordinal)
                            && body.Contains("rand_PWD=" + Pass, StringComparison.Ordinal);
                if (body.Contains("Command=setUserCheck", StringComparison.Ordinal))
                {
                    if (!credsOk || WrongPassword) return Xml("<xml><usercheck><state>4</state></usercheck></xml>");
                    if (StateTwoTimes > _stateTwoSeen)
                    {
                        _stateTwoSeen++;
                        return Xml("<xml><usercheck><state>2</state></usercheck></xml>");
                    }
                    return Xml("<xml><usercheck><state>1</state></usercheck></xml>");
                }
                if (body.Contains("Command=logoutAllusers", StringComparison.Ordinal))
                    return Xml("<xml><logout><state>1</state></logout></xml>");
                if (body.Contains("Command=setLOGINvalue", StringComparison.Ordinal))
                {
                    if (!credsOk || WrongPassword) return Xml("<xml><login><state>4</state></login></xml>");
                    return Resp("<xml><login><state>1</state><retry_count>0</retry_count>" +
                                "<PinData>3</PinData><cpe_update>0</cpe_update></login></xml>",
                                extra: "Set-Cookie: session_id=" + Session + "; Path=/");
                }
                return LoginPage();
            }
            if (path.Contains("maintenance.cgi", StringComparison.Ordinal))
            {
                if (FailSessinStok) return null;   // اتصال بدون پاسخ بسته می‌شود — خطای ارتباطی
                // LT643: maintenance.cgi?Command=getSessinStok → توکن X-Stok برای POSTها
                if (HasSessionStok && path.Contains("Command=getSessinStok", StringComparison.Ordinal))
                    return Xml("<xml><sess_stok>SESS789</sess_stok></xml>");
                // HA6400 واقعی (شواهد دستگاه): همین endpoint با sess_stok خالی جواب می‌دهد —
                // توکن این خانواده از meta صفحات می‌آید نه از این endpoint
                if (path.Contains("Command=getSessinStok", StringComparison.Ordinal))
                    return Xml("<xml><sessinfo><sess_stok></sess_stok></sessinfo></xml>");
                return LoginPage();
            }   // HA6400 توکنش را نه از این endpoint بلکه از meta صفحات می‌گیرد

            if (!hasSession) return LoginPage();

            if (method == "POST" && path.Contains("systemreboot.cgi", StringComparison.Ordinal))
            {
                RebootCommands++;
                string stok = HeaderVal(head, "X-Stok");
                lock (Log) Log.Add("xstok=" + (stok.Length > 0 ? "True val=" + stok : "False"));
                // رفتار واقعی HA6400 (تأیید روی دستگاه): POST ریبوت فقط با توکنِ جاری پذیرفته می‌شود؛
                // توکن غلط/کهنه/ناموجود → صفحهٔ ورود (web server catch-all)
                bool stokOk = stok == PageMetaStok || (HasSessionStok && stok == "SESS789");
                if (!stokOk) return LoginPage();
                return RebootMode switch
                {
                    // پاسخ موفق واقعی ریبوت HA6400 (شواهد دستگاه): lan_ip + http_port
                    SimRebootMode.Ok => Xml("<xml><webservice><http_port>80</http_port><https_port>443</https_port><lan_ip>192.168.1.1</lan_ip></webservice></xml>"),
                    SimRebootMode.Error500 => Resp("<xml><error>busy</error></xml>", code: "500 Internal Server Error"),
                    SimRebootMode.Login => LoginPage(),
                    // Redirect هم‌مبدأ: به همان میزبان برمی‌گردد و در نهایت موفق می‌شود
                    SimRebootMode.RedirectSame => Resp("", code: "302 Found", extra: "Location: /reboot-done.cgi"),
                    // Redirect غیرهم‌مبدأ: هرگز نباید دنبال شود و نباید «موفق» حساب شود
                    SimRebootMode.RedirectCross => Resp("", code: "302 Found", extra: "Location: http://evil.example/steal"),
                    _ => null
                };
            }   // catch-all: بدون نشست، همه‌چیز = صفحهٔ ورود

            if (method == "GET" && path.Contains("reboot-done.cgi", StringComparison.Ordinal))
                return Xml("<xml><reboot><state>1</state></reboot></xml>");
            if (method == "GET")
            {
                if (path.Contains("system_reboot.html", StringComparison.Ordinal))
                    return Resp(ServePageMeta ? RebootPageHtml : RebootPageNoMetaHtml, "text/html");
                if (path.Contains("wirelessstatus.cgi", StringComparison.Ordinal)) return Xml(WirelessXml);
                if (path.Contains("systeminfo.cgi", StringComparison.Ordinal))
                {
                    if (FailSysInfo) return LoginPage();
                    var resp = Xml(SysInfoXml.Replace("<product_model>HA6400</product_model>",
                        "<product_model>" + ModelName + "</product_model>"));
                    if (StopListenerAfterSysInfo && !_listenerStopped)
                    {
                        _listenerStopped = true;
                        try { _listener.Stop(); } catch { }   // از این لحظه اتصال تازه‌ای پذیرفته نمی‌شود
                    }
                    return resp;
                }
                if (path.Contains("throughput.cgi", StringComparison.Ordinal)) return Xml(ThroughputXml);
                if (path.Contains("pdn_info.cgi", StringComparison.Ordinal)) return Xml(PdnXml);
                if (path.Contains("dhcpcliinfo.cgi", StringComparison.Ordinal)) return Xml(DhcpXml);
                // net_statistics.cgi عمداً پیاده نشده — مثل مودم واقعی به catch-all می‌افتد
            }
            return LoginPage();
        }

        // توکن meta صفحهٔ system_reboot.html — مدل رفتار واقعی HA6400: توکن با هر لود/پاسخ می‌چرخد و
        // POST ریبوت فقط با همین مقدارِ جاری پذیرفته می‌شود (شواهد tools/reboot-test.ps1 روی دستگاه)
        public const string PageMetaStok = "A1B2C3D4E5F60718293A4B5C6D7E8F90";

        public const string RebootPageHtml =
            "<html><head><meta name=\"page\" content=\"system_reboot\" />" +
            "<meta name=\"stok\" content=\"" + PageMetaStok + "\" />" +
            "<title>4G LTE WiFi Router</title></head>" +
            "<body onload=\"initialize();\"><h2>System Reboot</h2>" +
            "<script>function initializeReset(){ var param = \"Command=\"; param+= \"Reset\"; " +
            "XHRPost_reboot(restore_defaultHandle2, \"./cgi-bin/systemreboot.cgi\", param, true); }</script>" +
            "</body></html>";

        public const string RebootPageNoMetaHtml =
            "<html><head><meta name=\"page\" content=\"system_reboot\" />" +
            "<meta name=\"stok\" content=\"\" />" +
            "<title>4G LTE WiFi Router</title></head><body><h2>System Reboot</h2></body></html>";

        private static string HeaderVal(string head, string name)
        {
            foreach (var line in head.Split("\r\n"))
            {
                int c = line.IndexOf(':');
                if (c > 0 && line[..c].Trim().Equals(name, StringComparison.OrdinalIgnoreCase))
                    return line[(c + 1)..].Trim();
            }
            return "";
        }

        // صفحهٔ ورود واقعی (نسخهٔ خلاصه‌شده اما با همهٔ نشانه‌ها: عنوان، اسکریپت‌ها، فیلدها، JS لاگین)
        public const string LoginPageHtml =
            "<html><head><meta name=\"page\" content=\"Login\" /><meta name=\"stok\" content=\"\" />" +
            "<title>4G LTE WiFi Router</title>" +
            "<script src=\"js/jquery-1.11.2.min.js\"></script><script src=\"js/ajaxbasic.js\"></script>" +
            "<script src=\"js/cpe_api/cpe_basic.js\"></script><script src=\"js/cpe_api/cpe_api.js\"></script>" +
            "<script src=\"js/enc.js\"></script></head><body>" +
            "<input type=\"text\" id=\"input_URN\" placeholder=\"Username\">" +
            "<input type=\"password\" id=\"input_PWD\" autocomplete=\"off\" placeholder=\"Password\">" +
            "<img src=\"./img/mci-login.png\" style=\"width: 100px;\">" +
            "<script>var pswd; function getLoginStok(){ XHRGet(getLoginStokHandle, \"./cgi-bin/login.cgi?Command=getLoginStok\", true); }" +
            "function UserCheckSetting(){ var ispost=1; var newpswd=RSA.encryptByDefaultKey(pswd, ispost);" +
            "var param='Command=setUserCheck&input_URN='+username+'&rand_PWD='+newpswd;" +
            "XHRPost(UserCheckSettingHandle, \"./cgi-bin/login.cgi\",param,true); }</script>" +
            "</body></html>";

        // از HAR واقعی — با entityهای خود مودم
        public const string WirelessXml =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" ?>\n<xml>\n<wireless>\n" +
            "<interPLMN>43235</interPLMN>\n<ue_state>Connected</ue_state>\n" +
            "<interFrequency>2120.0</interFrequency>\n<interULFrequency>1930.0</interULFrequency>\n" +
            "<interTDDFDD>FDD</interTDDFDD>\n<interBandwidth>20000</interBandwidth>\n" +
            "<interBand>1</interBand>\n<interCellID>72</interCellID>\n<interpci>67</interpci>\n" +
            "<interrssi>&#45;55.4&#32;&#47;&#32;&#45;58.0&#32;&#47;&#32;&#45;55.4&#32;&#47;&#32;&#45;58.0</interrssi>\n" +
            "<interrsrp>&#45;82.6&#32;&#47;&#32;&#45;85.1&#32;&#47;&#32;&#45;82.6&#32;&#47;&#32;&#45;85.2</interrsrp>\n" +
            "<interrsrq>&#45;6.6&#32;&#47;&#32;&#45;6.9&#32;&#47;&#32;&#45;6.6&#32;&#47;&#32;&#45;6.9</interrsrq>\n" +
            "<intercinr>15.6&#32;&#47;&#32;14.1&#32;&#47;&#32;15.6&#32;&#47;&#32;14.1</intercinr>\n" +
            "<intersinr>18</intersinr>\n<intercqi>14&#32;&#47;&#32;14</intercqi>\n" +
            "<interulmcs>22</interulmcs>\n<intertxpwr>21.0</intertxpwr>\n" +
            "<Status_Roam>NO</Status_Roam>\n<CURBAND>1</CURBAND>\n<interEARFCN>100</interEARFCN>\n" +
            "</wireless>\n</xml>\n";

        public const string SysInfoXml =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" ?><xml><sysinfo>" +
            "<uboot_ver></uboot_ver><fw_ver>3.1.4</fw_ver><lte_fw>0.3.4.1</lte_fw>" +
            "<lte_status>Connected</lte_status><imestr>358215107383921</imestr>" +
            "<mb_hw_ver>A</mb_hw_ver><modem_ver>0.0</modem_ver><mb_sn></mb_sn>" +
            "<uptime>5 hours, 35 mins, 44 secs</uptime><lte_up_time>5 hours, 33 mins, 22 secs</lte_up_time>" +
            "<product_model>HA6400</product_model></sysinfo></xml>";

        public const string ThroughputXml =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" ?><xml><netratelist>" +
            "<time>20240</time><dl_rate>4619</dl_rate><rxp>1899470</rxp><rxb>1660638967</rxb>" +
            "<ul_rate>4300</ul_rate><txp>1208897</txp><txb>286514566</txb></netratelist></xml>";

        public const string PdnXml =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" ?><xml><pdn_info><PDN>" +
            "<profile>APN1</profile><ip_type>ipv4</ip_type><ipaddr>26.191.128.201</ipaddr>" +
            "<subnet>255.0.0.0</subnet><gateway>26.0.0.54</gateway>" +
            "<prim_dns>10.255.255.254</prim_dns><sec_dns>10.10.10.10</sec_dns>" +
            "<conn_uptime>150</conn_uptime></PDN></pdn_info></xml>";

        public const string DhcpXml =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" ?><xml>" +
            "<clilist><lease_nip>192.168.1.10</lease_nip><lease_mac>2e:54:14:65:42:4e</lease_mac><lease_hostname>Apple</lease_hostname></clilist>" +
            "<clilist><lease_nip>192.168.1.13</lease_nip><lease_mac>6a:84:73:e2:cc:2d</lease_mac><lease_hostname>Siavash&#45;s&#45;A26</lease_hostname></clilist>" +
            "<clilist><lease_nip>192.168.1.17</lease_nip><lease_mac>b8:57:d8:8f:f2:c3</lease_mac><lease_hostname>android&#45;d4db47fc2b50aca6</lease_hostname></clilist>" +
            "<clilist><lease_nip>192.168.1.11</lease_nip><lease_mac>e2:87:53:c3:f4:b2</lease_mac><lease_hostname>POCO&#45;X5&#45;5G</lease_hostname></clilist>" +
            "<clilist><lease_nip>192.168.1.100</lease_nip><lease_mac>54:27:1e:ef:a4:c3</lease_mac><lease_hostname>DESKTOP&#45;HFOLGPJ</lease_hostname></clilist>" +
            "</xml>";

        private static byte[] Resp(string bodyText, string contentType = "text/xml", string extra = "", string code = "200 OK")
        {
            var b = Encoding.UTF8.GetBytes(bodyText);
            var head = Encoding.ASCII.GetBytes(
                "HTTP/1.1 " + code + "\r\nContent-Type: " + contentType + "; charset=utf-8\r\n" +
                "Content-Length: " + b.Length + "\r\nConnection: close\r\nCache-Control: no-store\r\n" +
                (extra.Length > 0 ? extra + "\r\n" : "") + "\r\n");
            var all = new byte[head.Length + b.Length];
            head.CopyTo(all, 0);
            b.CopyTo(all, head.Length);
            return all;
        }

        private static byte[] Xml(string inner) => Resp(inner);
        private static byte[] LoginPage() => Resp(LoginPageHtml, "text/html");

        private static async Task<string> ReadHead(NetworkStream s)
        {
            var buf = new StringBuilder();
            var one = new byte[1];
            while (!buf.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                int n = await s.ReadAsync(one, 0, 1);
                if (n <= 0) break;
                buf.Append((char)one[0]);
            }
            return buf.ToString();
        }

        private static int ContentLength(string head)
        {
            var m = System.Text.RegularExpressions.Regex.Match(
                head, @"Content-Length:\s*(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return m.Success ? int.Parse(m.Groups[1].Value) : 0;
        }

        private static async Task<byte[]> ReadExact(NetworkStream s, int len)
        {
            var data = new byte[len];
            int got = 0;
            while (got < len)
            {
                int n = await s.ReadAsync(data, got, len - got);
                if (n <= 0) break;
                got += n;
            }
            return data;
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            try { _listener.Stop(); } catch { }
            await Task.Delay(20);
            _cts.Dispose();
        }
    }

    private static Task Ha6400RadioParsing()
    {
        var sig = new LinkSignal { Enabled = true, Kind = "Lte", Source = "MCI" };
        var stats = new ModemStats();
        LocalNet.ParseMciWireless(MciSimServer.WirelessXml, sig, stats);

        // مقادیر اسلش‌دار چهارآنتنه: اولین عدد باید برداشته شود (نه جمع، نه آخرین)
        Assert(Math.Abs(sig.Rsrp - (-82.6)) < 0.01, "rsrp=" + sig.Rsrp);
        Assert(Math.Abs(sig.RssiDbm - (-55.4)) < 0.01, "rssi=" + sig.RssiDbm);
        Assert(Math.Abs(sig.Rsrq - (-6.6)) < 0.01, "rsrq=" + sig.Rsrq);
        Assert(Math.Abs(sig.Sinr - 18) < 0.01, "sinr=" + sig.Sinr);
        Assert(sig.Band == 1, "band=" + sig.Band);
        Assert(sig.NetworkType == "LTE-FDD", "net=" + sig.NetworkType);
        Assert(sig.Operator.Contains("Irancell"), "op=" + sig.Operator);   // 432-35 = MTN Irancell (GSMA)
        Assert(stats.Plmn == "43235", "plmn=" + stats.Plmn);
        Assert(stats.UeState == "Connected", "ue=" + stats.UeState);

        // پهنای‌باند کیلوهرتزی (20000 kHz) باید 20 MHz تفسیر شود — نه «20000 MHz»!
        Assert(stats.RadioExtra.Contains("20 MHz BW"), "bw extra=" + stats.RadioExtra);
        Assert(!stats.RadioExtra.Contains("20000"), "raw kHz must be normalized: " + stats.RadioExtra);
        Assert(stats.RadioExtra.Contains("PCI 67"), "pci extra=" + stats.RadioExtra);
        Assert(stats.RadioExtra.Contains("EARFCN 100"), "earfcn extra=" + stats.RadioExtra);

        Assert(sig.SignalPct is > 60 and < 90, "pct=" + sig.SignalPct);   // RSRP −82.6 → ~۷۵٪

        LocalNet.ParseMciSysInfo(MciSimServer.SysInfoXml, stats);
        Assert(stats.Model == "HA6400", "model=" + stats.Model);
        Assert(stats.Firmware == "3.1.4", "fw=" + stats.Firmware);
        Assert(stats.LteFirmware == "0.3.4.1", "ltefw=" + stats.LteFirmware);

        LocalNet.ParseMciDhcpList(MciSimServer.DhcpXml, stats);
        Assert(stats.ConnectedDevices == 5, "devices=" + stats.ConnectedDevices);

        LocalNet.ParseMciPdn(MciSimServer.PdnXml, stats);
        Assert(stats.WanIp == "26.191.128.201", "wan=" + stats.WanIp);
        Assert(stats.Dns.Contains("10.255.255.254") && stats.Dns.Contains("10.10.10.10"), "dns=" + stats.Dns);
        return Task.CompletedTask;
    }

    private static Task Ha6400FamilyDetection()
    {
        // صفحهٔ ورود واقعی: فرم ندارد ولی نشانه‌های JS لاگین را دارد
        Assert(LocalNet.LooksLikeHtmlLogin(MciSimServer.LoginPageHtml), "real login page must look like a login page");
        Assert(LocalNet.LooksLikeMciFamilyLogin(MciSimServer.LoginPageHtml), "must fingerprint the MCI-family login");
        Assert(!LocalNet.LooksLikeMciFamilyLogin(
            "<html><title>Router</title><form action=/login><input type=password name=pw></form></html>"),
            "a plain form login is not the MCI-family JS login");
        Assert(!LocalNet.LooksLikeMciFamilyLogin("<html><body>hello</body></html>"), "no markers → false");
        // عنوان «4G LTE WiFi Router» به‌تنهایی کافی نیست؛ باید getLoginStok+rand_PWD هم باشد
        Assert(!LocalNet.LooksLikeMciFamilyLogin("<html><title>4G LTE WiFi Router</title></html>"), "title alone is not enough");
        return Task.CompletedTask;
    }

    private static async Task Ha6400EndToEnd()
    {
        await using var sim = new MciSimServer();
        LocalNet.ResetMci();
        try
        {
            var r = await LocalNet.ReadMciAsync("127.0.0.1", sim.Port, "admin", "secretpass",
                3000, CancellationToken.None, httpsFirst: false);
            Assert(r != null, "family login must not return null");
            var (sig, stats) = r!.Value;

            Assert(stats.MciDetected, "must be detected as MCI family");
            Assert(stats.Readable, "stats.Readable");
            Assert(Math.Abs(sig.Rsrp - (-82.6)) < 0.01, "rsrp=" + sig.Rsrp);
            Assert(sig.Band == 1, "band=" + sig.Band);
            Assert(sig.NetworkType == "LTE-FDD", "net=" + sig.NetworkType);
            Assert(stats.Model == "HA6400", "model=" + stats.Model);
            Assert(stats.ConnectedDevices == 5, "devices=" + stats.ConnectedDevices);
            Assert(stats.WanIp == "26.191.128.201", "wan=" + stats.WanIp);
            Assert(Math.Abs(stats.DlRate - 4619) < 1, "dl=" + stats.DlRate);
            Assert(sig.Source == "MCI HA6400 API", "source=" + sig.Source);
            Assert(sig.SignalPct >= 0, "pct=" + sig.SignalPct);

            var diag = LocalNet.Diag;
            Assert(diag != null && diag.Ok, "diag must report success");
            Assert(diag!.Text.Contains("توکن لاگین گرفته شد"), "stok step must be logged: " + diag.Text);
            Assert(diag.Text.Contains("دستگاه متصل"), "device count must be logged");

            lock (sim.Log)
            {
                Assert(sim.Log.Any(l => l.Contains("getLoginStok")), "getLoginStok must be called");
                Assert(sim.Log.Any(l => l.Contains("setUserCheck")), "setUserCheck must be called");
                Assert(sim.Log.Any(l => l.Contains("setLOGINvalue")), "setLOGINvalue must be called");
            }
        }
        finally { LocalNet.ResetMci(); }
    }

    private static async Task Ha6400StateTwoLogout()
    {
        await using var sim = new MciSimServer { StateTwoTimes = 1 };
        LocalNet.ResetMci();
        try
        {
            var r = await LocalNet.ReadMciAsync("127.0.0.1", sim.Port, "admin", "secretpass",
                3000, CancellationToken.None, httpsFirst: false);
            Assert(r != null && r.Value.stats.MciDetected && r.Value.signal.SignalPct >= 0,
                "state=2 must be resolved via logoutAllusers");
            lock (sim.Log)
            {
                Assert(sim.Log.Any(l => l.Contains("logoutAllusers")), "logoutAllusers must be sent: " +
                    string.Join(" | ", sim.Log.Take(12)));
                // بعد از logoutAllusers باید دوباره setUserCheck بیاید و امتیاز یک شود
                Assert(sim.Log.Count(l => l.Contains("setUserCheck")) >= 2, "setUserCheck retried after logout");
            }
            var diag = LocalNet.Diag!;
            Assert(diag.Text.Contains("کاربر دیگری وارد است"), "state=2 must be explained: " + diag.Text);
        }
        finally { LocalNet.ResetMci(); }
    }

    private static async Task Ha6400WrongPassword()
    {
        await using var sim = new MciSimServer { WrongPassword = true };
        LocalNet.ResetMci();
        try
        {
            var diag = await LocalNet.TestModemAsync("127.0.0.1", sim.Port, "admin", "WRONG-pass",
                false, 3000);
            Assert(!diag.Ok, "wrong password must not succeed");
            Assert(diag.Text.Contains("رمز مودم اشتباه است"), "state=4 must be explained: " + diag.Summary);
            Assert(diag.Text.Contains("setUserCheck"), "the failing step must be named");
        }
        finally { LocalNet.ResetMci(); }
    }

    private static async Task Ha6400ProbeWithCreds()
    {
        await using var sim = new MciSimServer();
        LocalNet.ResetMci();
        try
        {
            var probe = await LocalNet.ProbeModemAsync("127.0.0.1", sim.Port, false, 500,
                CancellationToken.None, "admin", "secretpass");
            Assert(probe.Ok, "probe with creds must find signal endpoints: " + probe.Summary);
            Assert(probe.Text.Contains("★"), "star lines expected: " + probe.Text);
            Assert(probe.Text.Contains("wirelessstatus"), "wirelessstatus must be among found: " + probe.Text);
            lock (sim.Log)
                Assert(sim.Log.Any(l => l.Contains("setLOGINvalue")), "probe must log in like the browser");
        }
        finally { LocalNet.ResetMci(); }
    }

    // ───────────── استاندارد NMP-1: پروفایل‌های مودم (فاز ۲ گزارش بازبینی) ─────────────

    private static string ShippedModemsDir => Path.Combine(AppContext.BaseDirectory, "modems");
    private static string InvalidFixturesDir => Path.Combine(AppContext.BaseDirectory, "fixtures", "invalid");

    private static ModemProfile LoadShipped(string fileName)
    {
        string path = Path.Combine(ShippedModemsDir, fileName);
        Assert(File.Exists(path), "shipped profile missing: " + path);
        var p = ModemProfileJson.Parse(File.ReadAllText(path));
        Assert(p != null, "shipped profile must parse: " + fileName);
        return p!;
    }

    private static Task ShippedProfilesValid()
    {
        Assert(Directory.Exists(ShippedModemsDir), "modems folder must be copied next to tests: " + ShippedModemsDir);
        var files = Directory.GetFiles(ShippedModemsDir, "*.json")
            .Where(f => !Path.GetFileName(f).Equals("index.json", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert(files.Count >= 6, "at least 6 shipped profiles expected; got " + files.Count);
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files)
        {
            var p = ModemProfileJson.Parse(File.ReadAllText(f));
            Assert(p != null, "must parse: " + Path.GetFileName(f));
            var errors = ModemProfileValidator.Validate(p).Where(e => !e.IsWarning).ToList();
            Assert(errors.Count == 0, Path.GetFileName(f) + " must be valid; first error: " +
                (errors.Count > 0 ? errors[0].Path + " — " + errors[0].En : ""));
            ids.Add(p!.Id ?? "");
        }
        foreach (var expected in new[] { "mci-lt643", "mci-ha6400", "huawei-lte", "zte-lte", "generic", "mikrotik-routeros-lte" })
            Assert(ids.Contains(expected), "expected shipped profile id missing: " + expected);
        return Task.CompletedTask;
    }

    private static Task ProfileIndexAndHashes()
    {
        string indexPath = Path.Combine(ShippedModemsDir, "index.json");
        Assert(File.Exists(indexPath), "index.json must ship with profiles");
        var entries = ModemProfileStore.ParseIndex(File.ReadAllText(indexPath));
        Assert(entries != null && entries.Count >= 6, "index must parse with ≥6 entries");
        foreach (var e in entries!)
        {
            string file = Path.Combine(ShippedModemsDir, e.File);
            Assert(File.Exists(file), "indexed file missing: " + e.File);
            using var sha = System.Security.Cryptography.SHA256.Create();
            string actual = Convert.ToHexString(sha.ComputeHash(File.ReadAllBytes(file))).ToLowerInvariant();
            Assert(actual == e.Sha256, $"sha256 mismatch for {e.File}: index={e.Sha256} actual={actual}");
        }
        return Task.CompletedTask;
    }

    private static Task InvalidFixturesRejected()
    {
        Assert(Directory.Exists(InvalidFixturesDir), "invalid fixtures must be copied next to tests");
        var files = Directory.GetFiles(InvalidFixturesDir, "*.json");
        Assert(files.Length >= 6, "6 invalid fixtures expected; got " + files.Length);
        foreach (var f in files)
        {
            var p = ModemProfileJson.Parse(File.ReadAllText(f));
            Assert(p != null, "fixture must be valid JSON (invalidity is semantic): " + Path.GetFileName(f));
            var errors = ModemProfileValidator.Validate(p).Where(e => !e.IsWarning).ToList();
            Assert(errors.Count > 0, "invalid fixture must be rejected: " + Path.GetFileName(f));
        }
        // هر ایراد باید در مسیر درست گزارش شود (بند ۴: «پروفایل + مسیر + دلیل»)
        string PathOf(string name, Func<ProfileValidationError, bool> pred)
        {
            var p = ModemProfileJson.Parse(File.ReadAllText(Path.Combine(InvalidFixturesDir, name)))!;
            var errs = ModemProfileValidator.Validate(p).Where(pred).ToList();
            return errs.Count > 0 ? errs[0].Path : "";
        }
        Assert(PathOf("public-host.json", e => e.Path.StartsWith("connection.defaultHosts")).Length > 0, "public host must fail at connection.defaultHosts");
        Assert(PathOf("header-injection.json", e => e.Path.StartsWith("connection.defaultHeaders")).Length > 0, "CRLF header must fail at connection.defaultHeaders");
        Assert(PathOf("ambiguous-extract.json", e => e.Path.Contains("extract")).Length > 0, "ambiguous extract must fail at the extract path");
        Assert(PathOf("duplicate-step-ids.json", e => e.En.Contains("duplicate step id")).Length > 0, "duplicate step id must be reported");
        Assert(PathOf("capability-mismatch.json", e => e.Path == "capabilities.signal").Length > 0, "capability without command must fail at capabilities.signal");
        Assert(PathOf("bad-retry-ref.json", e => e.En.Contains("retry target")).Length > 0, "missing retry target must be reported");
        return Task.CompletedTask;
    }

    private static Task UnknownFormatVersionRejected()
    {
        var p = LoadShipped("LT643.json");
        p.FormatVersion = 2;
        var errors = ModemProfileValidator.Validate(p);
        Assert(errors.Any(e => e.Path == "formatVersion" && !e.IsWarning), "formatVersion 2 must be rejected");
        p.FormatVersion = 1;
        p.Format = "something-else";
        errors = ModemProfileValidator.Validate(p);
        Assert(errors.Any(e => e.Path == "format" && !e.IsWarning), "wrong format string must be rejected");
        return Task.CompletedTask;
    }

    private static Task DangerousCommandNeedsPolicy()
    {
        var p = LoadShipped("LT643.json");
        Assert(!ModemProfileValidator.HasErrors(ModemProfileValidator.Validate(p)), "shipped LT643 must be valid before mutation");

        p.Safety!.CommandPolicy = null;
        var errors = ModemProfileValidator.Validate(p);
        Assert(errors.Any(e => e.Path.StartsWith("safety.commandPolicy") && !e.IsWarning),
            "reboot without commandPolicy must be rejected (بند ۵)");

        p = LoadShipped("LT643.json");
        p.Commands!["reboot"].Confirm = null;
        errors = ModemProfileValidator.Validate(p);
        Assert(errors.Any(e => e.Path.StartsWith("commands.reboot.confirm") && !e.IsWarning),
            "reboot without confirm must be rejected");

        p = LoadShipped("LT643.json");
        p.Commands!["reboot"].OnIndeterminate = "resend-anyway";
        errors = ModemProfileValidator.Validate(p);
        Assert(errors.Any(e => e.Path.Contains("onIndeterminate") && !e.IsWarning),
            "blind resend on indeterminate must be rejected (بند ۵)");

        p = LoadShipped("LT643.json");
        p.Safety!.ForbiddenRequestPatterns = null;
        errors = ModemProfileValidator.Validate(p);
        Assert(errors.Any(e => e.Path.StartsWith("safety.forbiddenRequestPatterns") && !e.IsWarning),
            "reboot without factory-reset forbidden pattern must be rejected");
        return Task.CompletedTask;
    }

    private static Task MetricValidationRules()
    {
        var p = LoadShipped("LT643.json");
        p.Metrics!["fooBar"] = new MetricSpec
        {
            Type = "number", Unit = "dB", Direction = "higher-is-better",
            NullBehavior = "unknown", Technologies = new List<string> { "lte" }
        };
        var q = p.Metrics["rsrp"].Quality!;
        q.Excellent = -120; q.Good = -110; q.Fair = -100; // برای higher-is-better باید excellent ≥ good ≥ fair
        p.Metrics["sinr"].MinValid = 50; p.Metrics["sinr"].MaxValid = -50;
        var errors = ModemProfileValidator.Validate(p);
        Assert(errors.Any(e => e.Path == "metrics.fooBar" && !e.IsWarning), "unknown metric name must be rejected");
        Assert(errors.Any(e => e.Path.StartsWith("metrics.rsrp.quality") && !e.IsWarning), "wrong quality ordering must be rejected");
        Assert(errors.Any(e => e.Path == "metrics.sinr" && !e.IsWarning), "minValid ≥ maxValid must be rejected");
        return Task.CompletedTask;
    }

    private static Task LoginVariableAndCycleChecks()
    {
        // استفاده از متغیر تعریف‌نشده
        string json1 = """
        {"format":"netsanj.modem-profile","formatVersion":1,"id":"t-var","profileVersion":"1.0.0",
         "label":{"fa":"تست","en":"Test"},"technology":"lte",
         "connection":{"transport":"http","style":"form-html","defaultHosts":["192.168.1.1"],"defaultPort":80},
         "auth":{"method":"form-session","login":{"totalTimeoutMs":5000,"steps":[
           {"id":"s1","request":{"method":"POST","path":"/login.cgi","body":"u={username}&t={stok}"}}]}},
         "capabilities":{"signal":false,"usage":false,"devices":false,"wan":false,"uptime":false,"reboot":false},
         "commands":{}}
        """;
        var p1 = ModemProfileJson.Parse(json1);
        Assert(p1 != null, "json1 must parse");
        var e1 = ModemProfileValidator.Validate(p1);
        Assert(e1.Any(e => !e.IsWarning && e.En.Contains("undefined")), "use of undefined {stok} must be rejected (بند ۳.۴)");

        // چرخه‌ی then بین دو مرحله
        string json2 = """
        {"format":"netsanj.modem-profile","formatVersion":1,"id":"t-cycle","profileVersion":"1.0.0",
         "label":{"fa":"تست","en":"Test"},"technology":"lte",
         "connection":{"transport":"http","style":"form-html","defaultHosts":["192.168.1.1"],"defaultPort":80},
         "auth":{"method":"form-session","login":{"totalTimeoutMs":5000,"steps":[
           {"id":"aa","request":{"method":"GET","path":"/a"},"branches":[{"when":{"var":"username","exists":true},"then":"bb"}]},
           {"id":"bb","request":{"method":"GET","path":"/b"},"branches":[{"when":{"var":"username","exists":true},"then":"aa"}]}]}},
         "capabilities":{"signal":false,"usage":false,"devices":false,"wan":false,"uptime":false,"reboot":false},
         "commands":{}}
        """;
        var p2 = ModemProfileJson.Parse(json2);
        Assert(p2 != null, "json2 must parse");
        var e2 = ModemProfileValidator.Validate(p2);
        Assert(e2.Any(e => !e.IsWarning && e.En.Contains("cycle")), "then cycle must be rejected (بند ۳.۴)");

        // retry بدون سقف
        string json3 = """
        {"format":"netsanj.modem-profile","formatVersion":1,"id":"t-retry","profileVersion":"1.0.0",
         "label":{"fa":"تست","en":"Test"},"technology":"lte",
         "connection":{"transport":"http","style":"form-html","defaultHosts":["192.168.1.1"],"defaultPort":80},
         "auth":{"method":"form-session","login":{"totalTimeoutMs":5000,"steps":[
           {"id":"aa","request":{"method":"GET","path":"/a"},
            "extract":{"st":{"from":"status"}},
            "branches":[{"when":{"var":"st","equals":"2"},"retry":"aa"}]}]}},
         "capabilities":{"signal":false,"usage":false,"devices":false,"wan":false,"uptime":false,"reboot":false},
         "commands":{}}
        """;
        var p3 = ModemProfileJson.Parse(json3);
        Assert(p3 != null, "json3 must parse");
        var e3 = ModemProfileValidator.Validate(p3);
        Assert(e3.Any(e => !e.IsWarning && e.En.Contains("maxRetries")), "retry without maxRetries must be rejected (بند ۳.۴)");
        return Task.CompletedTask;
    }

    private static Task VariableResolverSecurity()
    {
        var vars = new Dictionary<string, string?>
        {
            ["username"] = "admin",
            ["password"] = "p@ss&word",
            ["evil"] = "x\r\nX-Injected: yes"
        };
        // Query/Form — رمزگذاری کامل
        var q = VariableResolver.Resolve("u={username}&p={password}", vars, VariableContext.Query);
        Assert(q.Ok && q.Value == "u=admin&p=p%40ss%26word", "query encoding failed: " + q.Value);
        // متغیر ناشناخته — فقط «نام» گزارش می‌شود
        var u = VariableResolver.Resolve("/a/{stok}/b", vars, VariableContext.Path);
        Assert(!u.Ok && u.UnknownVariable == "stok" && !u.ErrorFa.Contains("p@ss"), "unknown variable must fail without leaking values");
        // Path Traversal — هم از مقدار هم از خود قالب
        var t1 = VariableResolver.Resolve("a/../b", vars, VariableContext.Path);
        Assert(!t1.Ok, "literal .. in path must be rejected");
        vars["seg"] = "a/b";
        var t2 = VariableResolver.Resolve("/x/{seg}", vars, VariableContext.Path);
        Assert(!t2.Ok, "slash in path variable must be rejected");
        // Header Injection
        var h = VariableResolver.Resolve("{evil}", vars, VariableContext.Header);
        Assert(!h.Ok, "CR/LF in header variable must be rejected");
        // سقف طول
        var longT = VariableResolver.Resolve(new string('a', 1100), vars, VariableContext.Literal);
        Assert(!longT.Ok, "over-long output must be rejected");
        // جانگهدارها و حذف راز از لاگ
        var names = VariableResolver.ExtractPlaceholders("/{aa}/{bb}/{aa}");
        Assert(names.Count == 2 && names[0] == "aa" && names[1] == "bb", "placeholder extraction failed");
        string redacted = VariableResolver.RedactSecrets("log p@ss&word end", vars);
        Assert(!redacted.Contains("p@ss&word") && redacted.Contains("***"), "password must be redacted from logs");
        return Task.CompletedTask;
    }

    private static Task TargetPolicyRules()
    {
        // IPv4
        Assert(ModemTargetPolicy.IsPrivateIp(IPAddress.Parse("192.168.1.1")), "192.168/16 must be private");
        Assert(ModemTargetPolicy.IsPrivateIp(IPAddress.Parse("10.0.0.5")), "10/8 must be private");
        Assert(ModemTargetPolicy.IsPrivateIp(IPAddress.Parse("172.16.0.1")), "172.16/12 must be private");
        Assert(!ModemTargetPolicy.IsPrivateIp(IPAddress.Parse("172.32.0.1")), "172.32/16 must NOT be private");
        // گزارش ۳.۲: Loopback به‌صورت پیش‌فرض «مسدود» است و فقط با opt-in صریح باز می‌شود
        Assert(!ModemTargetPolicy.IsPrivateIp(IPAddress.Parse("127.0.0.1")), "loopback must be blocked by default (۳.۲)");
        Assert(ModemTargetPolicy.IsPrivateIp(IPAddress.Parse("127.0.0.1"), allowLoopback: true), "loopback must open with explicit opt-in");
        Assert(ModemTargetPolicy.IsLoopback(IPAddress.Parse("127.0.0.1")) && ModemTargetPolicy.IsLoopback(IPAddress.Parse("::1")), "IsLoopback detection");
        Assert(!ModemTargetPolicy.IsLoopback(IPAddress.Parse("192.168.1.1")), "private is not loopback");
        Assert(ModemTargetPolicy.IsPrivateIp(IPAddress.Parse("169.254.1.1")), "link-local must be allowed");
        Assert(!ModemTargetPolicy.IsPrivateIp(IPAddress.Parse("8.8.8.8")), "public IP must be rejected");
        // IPv6
        Assert(!ModemTargetPolicy.IsPrivateIp(IPAddress.Parse("::1")), "::1 must be blocked by default (۳.۲)");
        Assert(ModemTargetPolicy.IsPrivateIp(IPAddress.Parse("::1"), allowLoopback: true), "::1 with explicit opt-in");
        Assert(!ModemTargetPolicy.IsAllowedHostString("127.0.0.1"), "loopback literal host must be blocked by default");
        Assert(ModemTargetPolicy.IsAllowedHostString("127.0.0.1", allowLoopback: true), "loopback literal host with opt-in");
        Assert(!ModemTargetPolicy.IsAllowedHostString("[::1]"), "bracketed IPv6 loopback blocked by default");
        Assert(ModemTargetPolicy.IsAllowedHostString("[fd00::1]"), "bracketed ULA host must be allowed");
        Assert(ModemTargetPolicy.IsPrivateIp(IPAddress.Parse("fe80::1")), "fe80::/10 must be allowed");
        Assert(ModemTargetPolicy.IsPrivateIp(IPAddress.Parse("fd00::1")), "fc00::/7 must be allowed");
        Assert(!ModemTargetPolicy.IsPrivateIp(IPAddress.Parse("2001:4860::8888")), "public IPv6 must be rejected");
        Assert(ModemTargetPolicy.IsPrivateIp(IPAddress.Parse("::ffff:192.168.1.1")), "IPv4-mapped private must be unwrapped and allowed");
        Assert(!ModemTargetPolicy.IsPrivateIp(IPAddress.Parse("::ffff:127.0.0.1")), "IPv4-mapped loopback must stay blocked by default");
        // نام میزبان
        Assert(ModemTargetPolicy.IsAllowedHostString("192.168.1.1"), "private IP literal must be allowed");
        Assert(ModemTargetPolicy.IsAllowedHostString("modem"), "single-label hostname must be allowed");
        Assert(ModemTargetPolicy.IsAllowedHostString("hi.link"), "hi.link must be allowed");
        Assert(ModemTargetPolicy.IsAllowedHostString("myrouter.local"), ".local must be allowed");
        Assert(!ModemTargetPolicy.IsAllowedHostString("google.com"), "public FQDN must be rejected");
        Assert(!ModemTargetPolicy.IsAllowedHostString("a\r\nb"), "CR/LF host must be rejected");
        Assert(!ModemTargetPolicy.IsAllowedHostString(""), "empty host must be rejected");
        // پورت و DNS
        Assert(ModemTargetPolicy.IsAllowedPort(80) && ModemTargetPolicy.IsAllowedPort(443) && ModemTargetPolicy.IsAllowedPort(22), "standard modem ports must be allowed");
        Assert(!ModemTargetPolicy.IsAllowedPort(445) && !ModemTargetPolicy.IsAllowedPort(25), "non-modem ports must be rejected");
        Assert(ModemTargetPolicy.AreAllResolvedAddressesAllowed(new[] { IPAddress.Parse("192.168.1.1"), IPAddress.Parse("10.0.0.1") }), "all-private DNS answers must pass");
        Assert(!ModemTargetPolicy.AreAllResolvedAddressesAllowed(new[] { IPAddress.Parse("192.168.1.1"), IPAddress.Parse("127.0.0.1") }), "one loopback in DNS answers must fail by default");
        Assert(ModemTargetPolicy.AreAllResolvedAddressesAllowed(new[] { IPAddress.Parse("127.0.0.1") }, allowLoopback: true), "loopback DNS answers pass only with opt-in");
        Assert(!ModemTargetPolicy.AreAllResolvedAddressesAllowed(new[] { IPAddress.Parse("192.168.1.1"), IPAddress.Parse("8.8.8.8") }), "mixed DNS answers must fail (ضد rebinding)");
        Assert(!ModemTargetPolicy.AreAllResolvedAddressesAllowed(Array.Empty<IPAddress>()), "empty DNS answers must fail");
        return Task.CompletedTask;
    }

    private static Task StoreReloadAndUserOverride()
    {
        string dir = Path.Combine(Path.GetTempPath(), "netsanj-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("NETSANJ_DATA_DIR", dir);
        try
        {
            string userModems = Path.Combine(dir, "modems");
            Directory.CreateDirectory(userModems);
            // نسخه‌ی کاربر از LT643 با برچسب متفاوت — باید بر نسخه‌ی داخلی مقدم شود
            var lt = LoadShipped("LT643.json");
            lt.Label = new BilingualText { Fa = "LT643 سفارشی کاربر", En = "User custom LT643" };
            File.WriteAllText(Path.Combine(userModems, "LT643.json"),
                System.Text.Json.JsonSerializer.Serialize(lt, new System.Text.Json.JsonSerializerOptions
                { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            // فایل خراب — باید گزارش شود ولی بارگذاری را نکشد
            File.WriteAllText(Path.Combine(userModems, "broken.json"), "{ not json ");
            // index.json در پوشه‌ی کاربر — پروفایل نیست و نباید خطا بسازد
            File.WriteAllText(Path.Combine(userModems, "index.json"), "{}");

            ModemProfileStore.Reload();
            var got = ModemProfileStore.Get("mci-lt643");
            Assert(got != null && got.Label!.Fa == "LT643 سفارشی کاربر", "user-dir profile must load");
            Assert(ModemProfileStore.Profiles.Count == 1, "ONLY user-dir profiles load — nothing is bundled in the app (req 1); got " + ModemProfileStore.Profiles.Count);
            Assert(ModemProfileStore.LoadErrors.Any(e => e.File == "broken.json"), "broken user file must be reported in LoadErrors");
            Assert(!ModemProfileStore.LoadErrors.Any(e => e.File == "index.json"), "index.json must not be treated as a profile");
        }
        finally
        {
            Environment.SetEnvironmentVariable("NETSANJ_DATA_DIR", null);
            try { Directory.Delete(dir, true); } catch { }
            ModemProfileStore.Reload();
        }
        return Task.CompletedTask;
    }

    private static Task StoreIndexParseAndDiff()
    {
        string good = "{\"format\":\"netsanj.modem-profile-index\",\"formatVersion\":1,\"profiles\":[" +
            "{\"id\":\"a-one\",\"file\":\"A.json\",\"profileVersion\":\"1.0.0\",\"sha256\":\"" + new string('a', 64) + "\"}," +
            "{\"id\":\"b-two\",\"file\":\"B.json\",\"profileVersion\":\"2.1.0\",\"sha256\":\"" + new string('b', 64) + "\"}]}";
        var entries = ModemProfileStore.ParseIndex(good);
        Assert(entries != null && entries.Count == 2 && entries[1].ProfileVersion == "2.1.0", "valid index must parse");
        // برچسب‌های دوزبانه‌ی اختیاری (بند ۳: فهرست مودم‌ها بدون دانلود پروفایل‌ها نمایش داده می‌شود)
        string labeled = "{\"format\":\"netsanj.modem-profile-index\",\"formatVersion\":1,\"profiles\":[" +
            "{\"id\":\"a-one\",\"file\":\"A.json\",\"profileVersion\":\"1.0.0\",\"sha256\":\"" + new string('a', 64) + "\"," +
            "\"labelFa\":\"مودم یک\",\"labelEn\":\"Modem One\"}]}";
        var lentries = ModemProfileStore.ParseIndex(labeled);
        Assert(lentries != null && lentries.Count == 1, "labeled index must parse");
        Assert(lentries![0].LabelFa == "مودم یک" && lentries[0].LabelEn == "Modem One", "labels must be read from the index");
        Assert(lentries[0].Label(true) == "مودم یک" && lentries[0].Label(false) == "Modem One", "Label() must pick the right language");
        Assert(ModemProfileStore.ParseIndex("{\"format\":\"other\"}") == null, "wrong format must return null");
        Assert(ModemProfileStore.ParseIndex("{\"format\":\"netsanj.modem-profile-index\",\"formatVersion\":2,\"profiles\":[]}") == null, "unknown index formatVersion must return null");
        string badSha = "{\"format\":\"netsanj.modem-profile-index\",\"formatVersion\":1,\"profiles\":[" +
            "{\"id\":\"a-one\",\"file\":\"A.json\",\"profileVersion\":\"1.0.0\",\"sha256\":\"xyz\"}]}";
        Assert(ModemProfileStore.ParseIndex(badSha) == null, "bad sha256 must return null");
        string badFile = "{\"format\":\"netsanj.modem-profile-index\",\"formatVersion\":1,\"profiles\":[" +
            "{\"id\":\"a-one\",\"file\":\"../evil.json\",\"profileVersion\":\"1.0.0\",\"sha256\":\"" + new string('a', 64) + "\"}]}";
        Assert(ModemProfileStore.ParseIndex(badFile) == null, "path traversal in file name must return null (بند ۳.۲)");

        var current = new Dictionary<string, string?> { ["a-one"] = "1.0.0" }; // b-two «نصب نیست»
        var upd = ModemProfileStore.ProfilesToUpdate(entries, id => current.TryGetValue(id, out var v) ? v : null);
        Assert(upd.Count == 1 && upd[0].Id == "b-two", "only missing/outdated profiles must be selected; got " + upd.Count);
        return Task.CompletedTask;
    }

    private static Task StoreLegacyTypeNormalization()
    {
        Assert(ModemProfileStore.NormalizeLegacyType("huawei") == "huawei-lte", "huawei → huawei-lte");
        Assert(ModemProfileStore.NormalizeLegacyType("zte") == "zte-lte", "zte → zte-lte");
        Assert(ModemProfileStore.NormalizeLegacyType("generic") == "generic", "generic stays");
        Assert(ModemProfileStore.NormalizeLegacyType("mci-lt643") == "mci-lt643", "mci-lt643 stays");
        Assert(ModemProfileStore.NormalizeLegacyType("") == "" && ModemProfileStore.NormalizeLegacyType(null) == "", "empty stays empty");
        Assert(ModemProfileStore.NormalizeLegacyType("auto") == "auto", "auto stays");
        return Task.CompletedTask;
    }

    /// <summary>سرور محلی با چند پروفایل شاخص‌دار — مشترک تست‌های فروشگاه</summary>
    private static (Dictionary<string, byte[]> files, string indexJson, string goodJson) BuildLocalProfileServerContent()
    {
        string goodJson =
            "{\"format\":\"netsanj.modem-profile\",\"formatVersion\":1,\"id\":\"test-modem-x\",\"profileVersion\":\"1.0.0\"," +
            "\"label\":{\"fa\":\"مودم تست\",\"en\":\"Test modem\"},\"technology\":\"other\"," +
            "\"connection\":{\"transport\":\"http\",\"style\":\"html-scrape\",\"defaultHosts\":[\"192.168.1.1\"],\"defaultPort\":80}," +
            "\"auth\":{\"method\":\"none\"}," +
            "\"capabilities\":{\"signal\":false,\"usage\":false,\"devices\":false,\"wan\":false,\"uptime\":false,\"reboot\":false}," +
            "\"commands\":{}}";
        byte[] goodBytes = Encoding.UTF8.GetBytes(goodJson);
        using var sha = System.Security.Cryptography.SHA256.Create();
        string goodSha = Convert.ToHexString(sha.ComputeHash(goodBytes)).ToLowerInvariant();
        string indexJson = "{\"format\":\"netsanj.modem-profile-index\",\"formatVersion\":1,\"profiles\":[" +
            "{\"id\":\"test-modem-x\",\"file\":\"GoodProfile.json\",\"profileVersion\":\"1.0.0\",\"sha256\":\"" + goodSha + "\"," +
            "\"labelFa\":\"مودم تست\",\"labelEn\":\"Test modem\"}," +
            "{\"id\":\"test-badsha\",\"file\":\"BadSha.json\",\"profileVersion\":\"1.0.0\",\"sha256\":\"" + new string('0', 64) + "\"}," +
            "{\"id\":\"test-badcontent\",\"file\":\"BadContent.json\",\"profileVersion\":\"1.0.0\",\"sha256\":\"" +
            Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes("{ not a profile "))).ToLowerInvariant() + "\"}]}";
        var files = new Dictionary<string, byte[]>
        {
            ["index.json"] = Encoding.UTF8.GetBytes(indexJson),
            ["GoodProfile.json"] = goodBytes,
            ["BadSha.json"] = Encoding.UTF8.GetBytes("{}"),
            ["BadContent.json"] = Encoding.UTF8.GetBytes("{ not a profile ")
        };
        return (files, indexJson, goodJson);
    }

    private static async Task StoreFetchIndexDownloadsNothing()
    {
        // بند ۳: برنامه فقط «فهرست» مودم‌ها را می‌گیرد — هیچ پروفایلی دانلود نمی‌شود
        string dir = Path.Combine(Path.GetTempPath(), "netsanj-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("NETSANJ_DATA_DIR", dir);
        try
        {
            var (files, _, _) = BuildLocalProfileServerContent();
            await using var srv = new ProfileWebServer(files);
            ModemProfileStore.Reload();
            Assert(ModemProfileStore.Profiles.Count == 0, "fresh user dir must have zero profiles (nothing bundled)");
            var (entries, errFa, errEn) = await ModemProfileStore.FetchIndexAsync(null, CancellationToken.None, $"http://127.0.0.1:{srv.Port}/");
            Assert(entries != null && entries.Count == 3, "index must fetch with 3 entries: " + errFa);
            Assert(entries![0].LabelFa == "مودم تست" && entries[0].LabelEn == "Test modem", "labels must come from the index");
            Assert(ModemProfileStore.Profiles.Count == 0, "fetching the LIST must not download any profile; got " + ModemProfileStore.Profiles.Count);
            Assert(!Directory.Exists(Path.Combine(dir, "modems")) || Directory.GetFiles(Path.Combine(dir, "modems")).Length == 0,
                "no profile file may be written by an index fetch");
            Assert(errFa.Length == 0 && errEn.Length == 0, "no error expected");
        }
        finally
        {
            Environment.SetEnvironmentVariable("NETSANJ_DATA_DIR", null);
            try { Directory.Delete(dir, true); } catch { }
            ModemProfileStore.Reload();
        }
    }

    private static async Task StoreDownloadSingleProfileRules()
    {
        // بند ۲: دانلود «تکی» — سالم ذخیره می‌شود؛ bad-sha و bad-content رد می‌شوند و چیزی ذخیره نمی‌شود
        string dir = Path.Combine(Path.GetTempPath(), "netsanj-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("NETSANJ_DATA_DIR", dir);
        try
        {
            var (files, _, _) = BuildLocalProfileServerContent();
            await using var srv = new ProfileWebServer(files);
            string baseUrl = $"http://127.0.0.1:{srv.Port}/";
            ModemProfileStore.Reload();
            var (entries, _, _) = await ModemProfileStore.FetchIndexAsync(null, CancellationToken.None, baseUrl);
            Assert(entries != null && entries.Count == 3, "index must parse");

            var good = await ModemProfileStore.DownloadProfileAsync(entries![0], null, CancellationToken.None, baseUrl);
            Assert(good.Ok && good.Added == 1, "valid profile must download: " + good.MessageEn);
            Assert(File.Exists(Path.Combine(dir, "modems", "GoodProfile.json")), "valid profile must be saved atomically");
            Assert(ModemProfileStore.Get("test-modem-x") != null, "saved profile must load into the store");

            var badSha = await ModemProfileStore.DownloadProfileAsync(entries![1], null, CancellationToken.None, baseUrl);
            Assert(!badSha.Ok && badSha.FailedFiles.Contains("BadSha.json"), "bad sha must be rejected");
            Assert(!File.Exists(Path.Combine(dir, "modems", "BadSha.json")), "bad-sha file must never be saved");

            var badContent = await ModemProfileStore.DownloadProfileAsync(entries[2], null, CancellationToken.None, baseUrl);
            Assert(!badContent.Ok && badContent.FailedFiles.Contains("BadContent.json"), "bad content must be rejected");
            Assert(!File.Exists(Path.Combine(dir, "modems", "BadContent.json")), "bad-content file must never be saved");
        }
        finally
        {
            Environment.SetEnvironmentVariable("NETSANJ_DATA_DIR", null);
            try { Directory.Delete(dir, true); } catch { }
            ModemProfileStore.Reload();
        }
    }

    private static async Task StoreEnsureDownloadsOnlyThatOne()
    {
        // بند ۱ و ۲: EnsureProfile فقط «همان یک پروفایل» را می‌گیرد؛ بار دوم دانلودی در کار نیست
        string dir = Path.Combine(Path.GetTempPath(), "netsanj-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("NETSANJ_DATA_DIR", dir);
        try
        {
            var (files, _, _) = BuildLocalProfileServerContent();
            await using var srv = new ProfileWebServer(files);
            string baseUrl = $"http://127.0.0.1:{srv.Port}/";
            ModemProfileStore.Reload();

            var res = await ModemProfileStore.EnsureProfileAsync("test-modem-x", null, CancellationToken.None, baseUrl);
            Assert(res.Ok && res.Added == 1, "ensure must download exactly one profile: " + res.MessageEn);
            Assert(Directory.GetFiles(Path.Combine(dir, "modems")).Length == 1, "exactly ONE file may exist after ensure");
            Assert(ModemProfileStore.Profiles.Count == 1, "exactly one profile in the store");

            string oldJson = Encoding.UTF8.GetString(files["GoodProfile.json"]);
            string oldSha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(files["GoodProfile.json"])).ToLowerInvariant();
            string updatedJson = oldJson.Replace("\"1.0.0\"", "\"1.1.0\"", StringComparison.Ordinal);
            byte[] updatedBytes = Encoding.UTF8.GetBytes(updatedJson);
            string updatedSha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(updatedBytes)).ToLowerInvariant();
            string index = Encoding.UTF8.GetString(files["index.json"]);
            index = index.Replace(
                "\"profileVersion\":\"1.0.0\",\"sha256\":\"" + oldSha + "\"",
                "\"profileVersion\":\"1.1.0\",\"sha256\":\"" + updatedSha + "\"",
                StringComparison.Ordinal);
            files["GoodProfile.json"] = updatedBytes;
            files["index.json"] = Encoding.UTF8.GetBytes(index);

            var updated = await ModemProfileStore.EnsureProfileAsync("test-modem-x", null, CancellationToken.None, baseUrl);
            Assert(updated.Ok && updated.Updated == 1, "ensure must update an installed profile when index version/hash changes: " + updated.MessageEn);
            Assert(ModemProfileStore.Get("test-modem-x")?.ProfileVersion == "1.1.0", "updated profile version must be loaded");
            Assert(Directory.GetFiles(Path.Combine(dir, "modems"), "*.json").Length == 1, "update must not leave duplicate profile files");

            var again = await ModemProfileStore.EnsureProfileAsync("test-modem-x", null, CancellationToken.None, baseUrl);
            Assert(again.Ok && again.Added == 0 && again.Updated == 0, "current profile must not download again: " + again.MessageEn);
            Assert(again.MessageFa.Contains("به‌روز") && again.MessageEn.Contains("up to date"), "clear bilingual up-to-date message expected");

            var missing = await ModemProfileStore.EnsureProfileAsync("no-such-profile", null, CancellationToken.None, baseUrl);
            Assert(!missing.Ok && missing.MessageFa.Contains("در فهرست گیتهاب نیست"), "unknown id must be reported clearly: " + missing.MessageFa);
        }
        finally
        {
            Environment.SetEnvironmentVariable("NETSANJ_DATA_DIR", null);
            try { Directory.Delete(dir, true); } catch { }
            ModemProfileStore.Reload();
        }
    }

    private static Task StoreProfileIdForModelAndVendor()
    {
        // بند ۱: نگاشت مدل/برند شناسایی‌شده به شناسه‌ی پروفایل — فقط خانواده‌های مستند
        Assert(ModemProfileStore.ProfileIdFor("EG3013TW") == "mci-lt643", "EG3013 → mci-lt643");
        Assert(ModemProfileStore.ProfileIdFor("HA6400") == "mci-ha6400", "HA6400 → mci-ha6400");
        Assert(ModemProfileStore.ProfileIdFor("B315s-22 HUAWEI") == "huawei-lte", "Huawei model → huawei-lte");
        Assert(ModemProfileStore.ProfileIdFor("MF283U ZTE") == "zte-lte", "ZTE model → zte-lte");
        Assert(ModemProfileStore.ProfileIdFor("", "Huawei") == "huawei-lte", "vendor Huawei → huawei-lte");
        Assert(ModemProfileStore.ProfileIdFor("", "ZTE") == "zte-lte", "vendor ZTE → zte-lte");
        Assert(ModemProfileStore.ProfileIdFor("XYZ999") == "", "unknown model → nothing is downloaded");
        Assert(ModemProfileStore.ProfileIdFor(null, null) == "", "null → nothing");
        Assert(ModemProfileStore.ProfileIdFor("") == "", "empty → nothing");
        return Task.CompletedTask;
    }

    private static async Task StoreUpdateUnreachableGraceful()
    {
        string dir = Path.Combine(Path.GetTempPath(), "netsanj-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("NETSANJ_DATA_DIR", dir);
        try
        {
            // پورت بسته روی loopback — اتصال فوراً رد می‌شود؛ نباید استثنا پرتاب شود
            var (entries, errFa, errEn) = await ModemProfileStore.FetchIndexAsync(null, CancellationToken.None, "http://127.0.0.1:1/");
            Assert(entries == null, "unreachable source must report failure");
            Assert(errFa.Length > 0 && errEn.Length > 0, "both languages must have a message");
            Assert(ModemProfileStore.Profiles.Count == 0, "nothing may be loaded after a failed index fetch");
        }
        finally
        {
            Environment.SetEnvironmentVariable("NETSANJ_DATA_DIR", null);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static async Task GuardedHttpLoopbackPolicy()
    {
        // گزارش ۳.۲: loopback به‌صورت پیش‌فرض مسدود است — حتی برای سرور محلی خودمان
        var files = new Dictionary<string, byte[]> { ["hello"] = Encoding.UTF8.GetBytes("world") };
        await using var srv = new ProfileWebServer(files);

        using var strict = GuardedModemHttp.CreateClient(2500);   // پیش‌فرض برنامه
        bool blocked = false;
        try
        {
            using var resp = await GuardedModemHttp.SendWithPolicyAsync(strict,
                new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{srv.Port}/hello"), false, 3, CancellationToken.None);
        }
        catch (Exception) { blocked = true; }
        Assert(blocked, "loopback target must be blocked by default (سیاست مقصد — ۳.۲)");

        // فقط با opt-in صریح (مخصوص تست) باز می‌شود
        using var testing = GuardedModemHttp.CreateClient(2500, allowLoopbackForTesting: true);
        using var ok = await GuardedModemHttp.SendWithPolicyAsync(testing,
            new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{srv.Port}/hello"), true, 3, CancellationToken.None);
        Assert((int)ok.StatusCode == 200, "explicit opt-in must reach the local test server; got " + (int)ok.StatusCode);
    }

    private static async Task GuardedHttpRedirectAndPublicBlocked()
    {
        // سرور محلی: /redirect-public → 302 به example.com (عمومی)؛ /redirect-ok → 302 به /hello؛ /hello → 200
        var files = new Dictionary<string, byte[]> { ["hello"] = Encoding.UTF8.GetBytes("world") };
        var redirects = new Dictionary<string, string>
        {
            ["redirect-public"] = "http://example.com/steal",
            ["redirect-ok"] = "/hello"
        };
        await using var srv = new ProfileWebServer(files, redirects);

        using var client = GuardedModemHttp.CreateClient(2500, allowLoopbackForTesting: true);

        // ۱) مقصد عمومی در همان درخواست اول — پیش از هر اتصالی رد می‌شود (آفلاین هم قطعی است)
        bool publicBlocked = false;
        try
        {
            using var resp = await GuardedModemHttp.SendWithPolicyAsync(client,
                new HttpRequestMessage(HttpMethod.Get, "http://example.com/"), true, 3, CancellationToken.None);
        }
        catch (ModemTargetPolicyException) { publicBlocked = true; }
        Assert(publicBlocked, "public host must be rejected before any connection (۳.۲)");

        // ۲) Redirect به مقصد عمومی — کل درخواست رد می‌شود (اعتبارسنجی دوباره‌ی هر پرش)
        bool redirectBlocked = false;
        try
        {
            using var resp = await GuardedModemHttp.SendWithPolicyAsync(client,
                new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{srv.Port}/redirect-public"), true, 3, CancellationToken.None);
        }
        catch (ModemTargetPolicyException) { redirectBlocked = true; }
        Assert(redirectBlocked, "redirect to a public host must be rejected (۳.۲)");

        // ۳) Redirect به مقصد مجاز — دنبال می‌شود
        using var followed = await GuardedModemHttp.SendWithPolicyAsync(client,
            new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{srv.Port}/redirect-ok"), true, 3, CancellationToken.None);
        Assert((int)followed.StatusCode == 200, "redirect to an allowed target must be followed; got " + (int)followed.StatusCode);
    }

    private static Task ResolverRedactionAndControlChars()
    {
        // گزارش ۳.۶: راز کوتاه هم باید حذف شود (قبلاً طول کمتر از ۳ نادیده گرفته می‌شد)
        var vars = new Dictionary<string, string?>
        {
            ["password"] = "xy9",     // کوتاه — قبلاً ردکت نمی‌شد
            ["tan"] = "9981",         // نام حساس نیست؛ فقط با فهرست صریح حساس می‌شود
            ["username"] = "admin"
        };
        string log1 = VariableResolver.RedactSecrets("ورود با xy9 انجام شد", vars);
        Assert(!log1.Contains("xy9") && log1.Contains("***"), "short password must be redacted: " + log1);

        string log2 = VariableResolver.RedactSecrets("کد 9981 و کاربر admin", vars, new[] { "tan" });
        Assert(!log2.Contains("9981") && log2.Contains("admin"), "explicitly declared sensitive var must be redacted; non-sensitive kept: " + log2);
        // بدون فهرست صریح، «tan» حساس نیست — رفتار باید صریح و قابل پیش‌بینی باشد
        string log3 = VariableResolver.RedactSecrets("کد 9981", vars);
        Assert(log3.Contains("9981"), "without explicit declaration, non-sensitive name is kept (قانون صریح)");

        // نویسه‌ی کنترلی غیر از CR/LF در هدر هم باید رد شود
        vars["bad"] = "a\u0001b";
        var h = VariableResolver.Resolve("{bad}", vars, VariableContext.Header);
        Assert(!h.Ok, "control character in header variable must be rejected (۳.۶)");
        // تشخیص نام حساس
        Assert(VariableResolver.IsSensitiveName("password") && VariableResolver.IsSensitiveName("sess_stok") &&
               VariableResolver.IsSensitiveName("api_key"), "sensitive name heuristic");
        Assert(!VariableResolver.IsSensitiveName("username") && !VariableResolver.IsSensitiveName("host"), "non-sensitive names");
        return Task.CompletedTask;
    }

    private static Task ValidatorPortAndExtractRules()
    {
        // ۳.۷: پورت پیش‌فرض خارج از فهرست مجاز
        var p = LoadShipped("LT643.json");
        p.Connection!.DefaultPort = 9999;
        var errs = ModemProfileValidator.Validate(p);
        Assert(errs.Any(e => e.Path == "connection.defaultPort" && !e.IsWarning), "port outside allowed list must be rejected (۳.۲/۳.۷)");
        p.Connection.DefaultPort = 80;
        Assert(!ModemProfileValidator.HasErrors(ModemProfileValidator.Validate(p)), "port 80 is allowed — profile valid again");

        // ۳.۷: استخراج با نام رزروشده
        string jsonReserved = """
        {"format":"netsanj.modem-profile","formatVersion":1,"id":"t-reserved","profileVersion":"1.0.0",
         "label":{"fa":"تست","en":"Test"},"technology":"lte",
         "connection":{"transport":"http","style":"form-html","defaultHosts":["192.168.1.1"],"defaultPort":80},
         "auth":{"method":"form-session","login":{"totalTimeoutMs":5000,"steps":[
           {"id":"s1","request":{"method":"GET","path":"/a"},"extract":{"password":{"from":"body","xmlTag":"pw"}}}]}},
         "capabilities":{"signal":false,"usage":false,"devices":false,"wan":false,"uptime":false,"reboot":false},
         "commands":{}}
        """;
        var pr = ModemProfileJson.Parse(jsonReserved);
        Assert(pr != null, "reserved json must parse");
        var er = ModemProfileValidator.Validate(pr);
        Assert(er.Any(e => e.Path.Contains("extract.password") && !e.IsWarning), "extract into reserved name must be rejected (۳.۷)");

        // ۳.۷: بازتعریف متغیر استخراج‌شده در دو مرحله
        string jsonRedefine = """
        {"format":"netsanj.modem-profile","formatVersion":1,"id":"t-redefine","profileVersion":"1.0.0",
         "label":{"fa":"تست","en":"Test"},"technology":"lte",
         "connection":{"transport":"http","style":"form-html","defaultHosts":["192.168.1.1"],"defaultPort":80},
         "auth":{"method":"form-session","login":{"totalTimeoutMs":5000,"steps":[
           {"id":"s1","request":{"method":"GET","path":"/a"},"extract":{"st":{"from":"body","xmlTag":"st"}}},
           {"id":"s2","request":{"method":"GET","path":"/b"},"extract":{"st":{"from":"body","xmlTag":"st2"}}}]}},
         "capabilities":{"signal":false,"usage":false,"devices":false,"wan":false,"uptime":false,"reboot":false},
         "commands":{}}
        """;
        var pd = ModemProfileJson.Parse(jsonRedefine);
        Assert(pd != null, "redefine json must parse");
        var ed = ModemProfileValidator.Validate(pd);
        Assert(ed.Any(e => !e.IsWarning && e.En.Contains("redefin")), "redefining an extracted variable must be rejected (۳.۷)");

        // ۳.۶: sensitiveVars نامعتبر
        var ps = LoadShipped("LT643.json");
        ps.Auth!.SensitiveVars = new List<string> { "okName", "1bad" };
        var es = ModemProfileValidator.Validate(ps);
        Assert(es.Any(e => e.Path.StartsWith("auth.sensitiveVars") && !e.IsWarning), "invalid sensitiveVars name must be rejected");
        return Task.CompletedTask;
    }

    private static Task StoreIndexDuplicatesAndVersionMessage()
    {
        string E(string id, string file) =>
            "{\"id\":\"" + id + "\",\"file\":\"" + file + "\",\"profileVersion\":\"1.0.0\",\"sha256\":\"" + new string('a', 64) + "\"}";
        string idx = "{\"format\":\"netsanj.modem-profile-index\",\"formatVersion\":1,\"profiles\":[";

        // شناسه‌ی تکراری → کل فهرست رد
        string dupId = idx + E("same-id", "A.json") + "," + E("same-id", "B.json") + "]}";
        Assert(ModemProfileStore.TryParseIndex(dupId, out string fa1, out _) == null, "duplicate id must reject the whole index (۳.۸)");
        Assert(fa1.Contains("تکراری"), "message must say duplicate: " + fa1);

        // نام فایل تکراری → کل فهرست رد
        string dupFile = idx + E("one-a", "A.json") + "," + E("two-b", "A.json") + "]}";
        Assert(ModemProfileStore.TryParseIndex(dupFile, out string fa2, out _) == null, "duplicate file must reject the whole index (۳.۸)");
        Assert(fa2.Contains("تکراری"), "message must say duplicate: " + fa2);

        // نسخه‌ی قالب ناشناخته → پیام روشن
        string badVer = "{\"format\":\"netsanj.modem-profile-index\",\"formatVersion\":2,\"profiles\":[]}";
        Assert(ModemProfileStore.TryParseIndex(badVer, out string fa3, out string en3) == null, "unknown formatVersion must be rejected");
        Assert(fa3.Contains("پشتیبانی نمی‌شود") && en3.Contains("not supported"), "clear bilingual message required: " + fa3);

        // مسیر خارج از پوشه (../) → رد
        string traversal = idx + E("ok-id", "../evil.json") + "]}";
        Assert(ModemProfileStore.TryParseIndex(traversal, out _, out _) == null, "path traversal in file name must be rejected (۳.۸)");

        // فهرست سالم → قبول
        string good = idx + E("one-a", "A.json") + "," + E("two-b", "B.json") + "]}";
        var okList = ModemProfileStore.TryParseIndex(good, out _, out _);
        Assert(okList != null && okList.Count == 2, "healthy index must still parse");
        return Task.CompletedTask;
    }

    /// <summary>سرور HTTP کوچک مسیرمحور برای تست «دریافت پروفایل از گیتهاب» و سیاست مقصد — بدون وابستگی</summary>
    private sealed class ProfileWebServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly Dictionary<string, byte[]> _files;
        private readonly Dictionary<string, string>? _redirects;
        private readonly CancellationTokenSource _cts = new();
        public int Port { get; }

        public ProfileWebServer(Dictionary<string, byte[]> files, Dictionary<string, string>? redirects = null)
        {
            _files = files;
            _redirects = redirects;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(Loop);
        }

        private async Task Loop()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient c;
                try { c = await _listener.AcceptTcpClientAsync(_cts.Token); }
                catch { break; }
                _ = Task.Run(() => Serve(c));
            }
        }

        private async Task Serve(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var s = client.GetStream();
                    var buf = new byte[8192];
                    int n = await s.ReadAsync(buf, _cts.Token);
                    if (n <= 0) return;
                    string req = Encoding.ASCII.GetString(buf, 0, n);
                    var parts = req.Split(' ');
                    string path = parts.Length >= 2 ? parts[1].TrimStart('/') : "";
                    if (_redirects != null && _redirects.TryGetValue(path, out string? location))
                    {
                        string rhead = "HTTP/1.1 302 Found\r\nLocation: " + location +
                            "\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
                        await s.WriteAsync(Encoding.ASCII.GetBytes(rhead), _cts.Token);
                        await s.FlushAsync(_cts.Token);
                        return;
                    }
                    byte[] body = _files.TryGetValue(path, out var b) ? b : Array.Empty<byte>();
                    string head = "HTTP/1.1 " + (body.Length > 0 ? "200 OK" : "404 Not Found") +
                        "\r\nContent-Length: " + body.Length + "\r\nContent-Type: application/json\r\nConnection: close\r\n\r\n";
                    await s.WriteAsync(Encoding.ASCII.GetBytes(head), _cts.Token);
                    if (body.Length > 0) await s.WriteAsync(body, _cts.Token);
                    await s.FlushAsync(_cts.Token);
                }
                catch { }
            }
        }

        public ValueTask DisposeAsync()
        {
            _cts.Cancel();
            try { _listener.Stop(); } catch { }
            return ValueTask.CompletedTask;
        }
    }

    // ───────────── Geo parsers ─────────────

    private static Task GeoParsing()
    {
        var a = GeoInfo.ParseIpApi("{\"status\":\"success\",\"country\":\"Germany\",\"countryCode\":\"DE\",\"isp\":\"Hetzner\",\"query\":\"1.2.3.4\"}");
        Assert(a != null && a.Ip == "1.2.3.4" && a.CountryCode == "DE" && !a.IsIran, "ip-api parse");

        var b = GeoInfo.ParseIpWhoIs("{\"success\":true,\"ip\":\"5.6.7.8\",\"country\":\"Iran\",\"country_code\":\"IR\",\"city\":\"Tehran\",\"connection\":{\"isp\":\"TCI\",\"org\":\"TCI\",\"asn\":\"58224\"}}");
        Assert(b != null && b.IsIran && b.Isp == "TCI" && b.Asn == "AS58224", "ipwho.is parse");

        var c = GeoInfo.ParseIpInfo("{\"ip\":\"9.9.9.9\",\"country\":\"NL\",\"city\":\"Amsterdam\",\"org\":\"AS12345 Foo BV\"}");
        Assert(c != null && c.CountryCode == "NL" && c.Isp == "Foo BV", "ipinfo parse");

        Assert(GeoInfo.ParseIpApi("{\"status\":\"fail\"}") == null, "fail status must return null");
        return Task.CompletedTask;
    }
}
