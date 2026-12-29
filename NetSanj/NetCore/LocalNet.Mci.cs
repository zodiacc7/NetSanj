using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Xml.Linq;

namespace NetSanj;

/// <summary>
/// درایور اختصاصی مودم‌های <b>خانوادهٔ MCI CGI</b> — دو فریم‌ور شناخته‌شده:
/// <list type="bullet">
/// <item><b>MCI LT643</b> (کد محصول EG3013TW، چیپست GCT GDM7243QT، فریم‌ور B7243QT 3.1.4، LAN 192.168.0.1)
///       — <c>topicons.cgi</c> بدون لاگین جواب می‌دهد و برای تشخیص/سطح سیگنال کافی است.</item>
/// <item><b>MCI HA6400</b> («4G LTE WiFi Router»، فریم‌ور 3.1.4، lte_fw 0.3.4.1، LAN 192.168.1.1)
///       — وب‌سرور <b>catch-all</b> است: هر آدرسی بدون نشست، همان صفحهٔ ورود را برمی‌گرداند
///       (حتی <c>login.cgi?Command=getLoginStok</c> بدون هدرهای مرورگر). همهٔ داده‌ها پشت لاگین است.</item>
/// </list>
///
/// هر دو REST/JSON ندارند؛ همه‌ی APIها به شکل
///   <c>GET /cgi-bin/&lt;name&gt;.cgi?Command=&lt;Command&gt;</c>  → XML
///   <c>POST /cgi-bin/&lt;name&gt;.cgi</c> با بدنه‌ی <c>Command=…</c> (+ هدر <c>X-Stok</c> روی LT643)
/// هستند و نشستشان با کوکی <c>session_id</c> است:
///   ۱) <c>login.cgi?Command=getLoginInit</c>            → وضعیت قفل (مثل GetLoginInitState در صفحهٔ ورود)
///   ۲) <c>login.cgi?Command=getLoginStok</c>           → login_stok
///   ۳) <c>login.cgi</c> با <c>setUserCheck</c>          → state: ۱=OK، ۲=کاربر دیگر، ۳=ادمین، ۴=رمز غلط
///   ۴) اگر state=۲: <c>logoutAllusers</c> (همان دکمهٔ تأیید پنل) و دوباره <c>setUserCheck</c>
///   ۵) <c>login.cgi</c> با <c>setLOGINvalue</c>          → نشست برقرار
///   ۶) LT643 فقط: <c>maintenance.cgi?Command=getSessinStok</c> → sess_stok (برای POSTها: هدر X-Stok)
///
/// نکته‌ی امنیتیِ فریم‌ور: در بیلد LT643 <c>RSA.encryptByDefaultKey</c> در js/enc.js هویت است، پس رمز
/// <b>متن ساده</b> می‌رود؛ HA6400 هم همان جریان JS را دارد. اگر روزی لاگین با رمز درست رد شد (state=۴)،
/// احتمالاً این بیلد RSA واقعی دارد — «کاوش مودم» صفحهٔ ورود و <c>js/enc.js</c> را ذخیره می‌کند تا بررسی شود.
///
/// قفل حساب: بعد از ۳ تلاش ناموفق، مودم ۳ دقیقه قفل می‌کند. پس تلاش ورود را کش و محدود می‌کنیم
/// (<see cref="LockoutCooldown"/> ثانیه صبر بعد از هر شکست).
/// </summary>
public static partial class LocalNet
{
    public static readonly TimeSpan MciSessionTtl = TimeSpan.FromMinutes(8);
    public static readonly TimeSpan LockoutCooldown = TimeSpan.FromMinutes(5);

    /// <summary>
    /// سازوکار توکن نشست (X-Stok) در فریم‌ور MCI — گزارش بازبینی ۳.۱:
    ///   • Required — فریم‌ور endpoint توکن نشست دارد و توکن گرفته شد (خانواده‌ی LT643)؛ POSTها با X-Stok.
    ///   • None     — endpoint توکن نشست پاسخ خالی می‌دهد (HA6400 واقعی: getSessinStok → sess_stok خالی)؛
    ///                توکن CSRF این خانواده در <c>&lt;meta name="stok"&gt;</c> صفحات است و با هر پاسخ AJAX
    ///                می‌چرخد — در زمان ریبوت، توکن تازه مستقیم از صفحهٔ system_reboot.html خوانده می‌شود
    ///                (سازوکار تأییدشده روی دستگاه واقعی HA6400 fw 3.1.4 با tools/reboot-test.ps1).
    ///   • Unknown  — خطای ارتباطی هنگام دریافت توکن؛ سازوکار مدل «نامشخص» است و فرمان خطرناک ارسال نمی‌شود.
    /// </summary>
    public enum MciStokMode { Unknown, Required, None }

    /// <summary>خانواده‌ی مدل شناسایی‌شده‌ی مودم — پایه‌ی تصمیم ارسال فرمان خطرناک (گزارش جدید — ایراد ۱)</summary>
    public enum MciModelFamily { Unknown, Lt643, Ha6400 }

    private sealed class MciContext : IDisposable
    {
        public string Key = "";
        public string Base = "";
        public HttpClient Http = null!;
        public CookieContainer Jar = null!;
        public string Stok = "";
        public MciStokMode StokMode = MciStokMode.Unknown;
        public string Model = "";                              // از systeminfo.cgi?Command=GetSetting (API موجود)
        public MciModelFamily Family = MciModelFamily.Unknown; // فقط از روی مدل واقعی — نه از نبودِ X-Stok
        public DateTime Born = DateTime.Now;
        public bool LoggedIn;

        public void Dispose()
        {
            // پاک‌سازی اطلاعات نشست (گزارش ۵.۶) — توکن و نشانه‌های نشست نباید بیش از حد لازم در حافظه بمانند
            Stok = "";
            LoggedIn = false;
            Key = "";
            Model = "";
            Family = MciModelFamily.Unknown;
            Http.Dispose();
        }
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

    private static void InvalidateMciSession()
    {
        lock (MciLock)
        {
            _mci?.Dispose();
            _mci = null;
            _mciLastNote = "";
        }
    }

    // ─────────────────────────── HTTP ───────────────────────────

    private static HttpClient NewClient(CookieContainer jar, int timeoutMs)
    {
        // لایه‌ی یکپارچه‌ی HTTP مودم (گزارش جدید — ایراد ۲): بدون پروکسی، بدون Redirect خودکار،
        // TLS خودامضا فقط برای مقصد خصوصی، کوکی فقط در ظرف همین نشست
        var http = ModemHttpTransport.NewClient(jar, timeoutMs, "NetSanj/2.0");
        http.DefaultRequestHeaders.Accept.ParseAdd("text/xml, text/html, */*");
        return http;
    }

    private static async Task<(bool ok, string body, int code, string err, string redirectTo)> SendAsync(
        HttpClient http, HttpMethod method, string url, string? form, string stok, CancellationToken ct,
        string referer = "", bool xhr = false)
    {
        try
        {
            var uri = new Uri(url);
            var m = method;
            string? f = form;
            // Redirect خودکار خاموش است (لایه‌ی یکپارچه — ایراد ۲)؛ فقط Redirect «هم‌مبدأ» و حداکثر
            // ۳ بار دنبال می‌شود تا X-Stok و کوکی نشست هرگز به مبدأ دیگر نروند.
            for (int hop = 0; ; hop++)
            {
                // ── بند ۴.۴ و ۹.۵ گزارش چهارم: سیاست مقصد برای «هر» درخواست واقعی مودم —
                // پیش از ساخت درخواست؛ اگر رد شود هیچ چیزی (نه X-Stok، نه کوکی) ارسال نمی‌شود
                var allowed = await ModemHttpTransport.ValidateTargetAsync(uri, ModemHttpTransport.LegacyAllowLoopback, ct);
                if (!allowed.ok)
                    return (false, "", 0, ModemHttpTransport.PolicyBlockedPrefix + allowed.reason, "");

                using var req = new HttpRequestMessage(m, uri);
                if (f != null)
                    req.Content = new StringContent(f, Encoding.UTF8, "application/x-www-form-urlencoded");
                if (!string.IsNullOrEmpty(stok))
                    req.Headers.TryAddWithoutValidation("X-Stok", stok);
                // فریم‌ور HA6400 درخواست‌های بدون Referer را با صفحهٔ ورود جواب می‌دهد (رفتار catch-all)؛
                // پس مثل مرورگرِ خود مودم، Referer و نشان XHR هم می‌فرستیم.
                if (!string.IsNullOrEmpty(referer))
                    req.Headers.TryAddWithoutValidation("Referer", referer);
                if (xhr)
                    req.Headers.TryAddWithoutValidation("X-Requested-With", "XMLHttpRequest");

                using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct);
                int code = (int)resp.StatusCode;
                string redirect = resp.Headers.Location?.ToString()
                                  ?? (resp.Headers.TryGetValues("Location", out var ls) ? ls.FirstOrDefault() ?? "" : "");
                if (code is 301 or 302 or 303 or 307 or 308 && redirect.Length > 0 && hop < ModemHttpTransport.MaxRedirects)
                {
                    Uri? next = null;
                    try { next = new Uri(uri, redirect); } catch { }
                    if (next != null && ModemHttpTransport.IsSameOrigin(uri, next))
                    {
                        // هم‌مبدأ: مثل مرورگر دنبال می‌کنیم (301/302/303 با POST → GET؛ 307/308 حفظ متد و بدنه)
                        if (code is 301 or 302 or 303 && m == HttpMethod.Post) { m = HttpMethod.Get; f = null; }
                        uri = next;
                        continue;
                    }
                    // مقصد غیرهم‌مبدأ: هرگز دنبال نمی‌کنیم — پاسخ 3xx به فراخوان برمی‌گردد تا خودش تصمیم بگیرد
                }
                string body = await resp.Content.ReadAsStringAsync(ct);
                return (true, body, code, "", redirect);
            }
        }
        catch (OperationCanceledException) { return (false, "", 0, "تایم‌اوت", ""); }
        // نوع دقیق خطا (HttpRequestError) برای تفکیک NotSent از Indeterminate در ریبوت (گزارش جدید — ایراد ۳)
        catch (HttpRequestException ex) { return (false, "", 0, ex.HttpRequestError.ToString(), ""); }
        catch (Exception ex) { return (false, "", 0, ex.GetType().Name, ""); }
    }

    /// <summary>
    /// خواندن مدل واقعی مودم از API موجود (systeminfo.cgi?Command=GetSetting → product_model/ModelName)؛
    /// نتیجه در نشست کش می‌شود. ناموفق بودن یعنی Family می‌ماند Unknown → فرمان خطرناک ارسال نمی‌شود.
    /// </summary>
    private static async Task DetectModelAsync(MciContext ctx, CancellationToken ct)
    {
        if (ctx.Family != MciModelFamily.Unknown) return;   // قبلاً در همین نشست شناسایی شده
        var res = await SendAsync(ctx.Http, HttpMethod.Get,
            ctx.Base + "/cgi-bin/systeminfo.cgi?Command=GetSetting", null, "", ct,
            referer: ctx.Base + "/overview.html");
        if (res.ok && res.body.Length > 0 && !LooksLikeHtmlLogin(res.body) && !LooksLikeMciFamilyLogin(res.body))
        {
            var st = new ModemStats();
            ParseMciSysInfo(res.body, st);
            if (!string.IsNullOrWhiteSpace(st.Model))
            {
                ctx.Model = st.Model.Trim();
                ctx.Family = ClassifyMciModel(ctx.Model);
            }
        }
    }

    /// <summary>
    /// طبقه‌بندی مدل — فقط مدل‌های «مستند همین مخزن»: EG3013… = خانواده‌ی LT640 (X-Stok لازم)،
    /// HA6400 = خانواده‌ی HA6400 (بدون X-Stok)؛ هر مدل دیگری Unknown است و فرمان خطرناک نمی‌گیرد.
    /// </summary>
    internal static MciModelFamily ClassifyMciModel(string? model)
    {
        if (string.IsNullOrWhiteSpace(model)) return MciModelFamily.Unknown;
        if (model.Contains("EG3013", StringComparison.OrdinalIgnoreCase)) return MciModelFamily.Lt643;
        if (model.Contains("HA6400", StringComparison.OrdinalIgnoreCase)) return MciModelFamily.Ha6400;
        return MciModelFamily.Unknown;
    }

    /// <summary>
    /// طبقه‌بندی خطای SendAsync برای تفکیک دقیق NotSent از Indeterminate (گزارش جدید — ایراد ۳):
    /// خطاهای اتصال/نام/TLS یعنی درخواست هرگز به مودم نرسیده؛ بقیه (قطع حین پاسخ، تایم‌اوت،
    /// پاسخ ناقص) یعنی ممکن است فرمان رفته باشد → نامشخص.
    /// </summary>
    internal static RebootOutcome ClassifySendFailure(string? err)
    {
        string e = err ?? "";
        if (e.StartsWith(ModemHttpTransport.PolicyBlockedPrefix, StringComparison.Ordinal))
            return RebootOutcome.NotSent;   // سیاست مقصد پیش از ساخت درخواست رد کرد — قطعاً ارسال نشده
        return e switch
        {
            // HttpRequestErrorها که پیش از ارسال درخواست رخ می‌دهند
            "ConnectionError" or "NameResolutionError" or "SecureConnectionError" or "ProxyError"
                => RebootOutcome.NotSent,
            // تایم‌اوت، ResponseEnded، خطای پروتکل/پاسخ ناقص و هر چیز ناشناخته → سمت امن: نامشخص
            _ => RebootOutcome.Indeterminate
        };
    }

    /// <summary>سنجش اتصال TCP به مقصدِ base پیش از ارسال فرمان خطرناک (گزارش ۳.۳ — تفکیک پیش از ارسال)</summary>
    private static async Task<bool> TcpReachableAsync(string baseUrl, int timeoutMs, CancellationToken ct)
    {
        try
        {
            var uri = new Uri(baseUrl);
            using var tcp = new System.Net.Sockets.TcpClient { NoDelay = true };
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(Math.Max(500, timeoutMs));
            await tcp.ConnectAsync(uri.Host, uri.Port, cts.Token);
            return tcp.Connected;
        }
        catch { return false; }
    }

    /// <summary>آیا پاسخ، XML مودم است؟ (ریشه‌ی <c>&lt;xml&gt;</c> یا تگ موردانتظار)</summary>
    public static bool LooksLikeMciXml(string body, string rootTag) =>
        !string.IsNullOrEmpty(body) && body.Length > 8 &&
        (body.Contains("<" + rootTag, StringComparison.OrdinalIgnoreCase) ||
         (body.Contains("<xml", StringComparison.OrdinalIgnoreCase) && body.Contains("</xml>", StringComparison.OrdinalIgnoreCase)));

    // ─────────────────────────── خواندن مقدارها ───────────────────────────

    /// <summary>توصیف کوتاه یک پاسخ برای گزارش: نوع و حجم و چند نشانه</summary>
    public static string Describe(string body)
    {
        if (string.IsNullOrEmpty(body)) return "بدنهٔ خالی";
        string kind = body.TrimStart().StartsWith("<", StringComparison.Ordinal)
            ? (body.Contains("<?xml", StringComparison.OrdinalIgnoreCase) || body.Contains("<xml", StringComparison.OrdinalIgnoreCase) ? "XML" : "HTML")
            : body.TrimStart().StartsWith("{", StringComparison.Ordinal) ? "JSON" : "متن";
        string extra = "";
        var t = System.Text.RegularExpressions.Regex.Match(body, @"<title[^>]*>([^<]{2,50})</title>",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200));
        if (t.Success) extra = " · عنوان: " + t.Groups[1].Value.Trim();
        return $"{kind}/{body.Length} بایت" + extra;
    }

    /// <summary>
    /// صفحهٔ ورود را ذخیره می‌کند تا بفهمیم ورودش چطور کار می‌کند (فرم ساده؟ جاوااسکریپت/هش؟).
    /// خروجی: مسیر فایل ذخیره‌شده. فقط برای عیب‌یابی — هیچ رمزی در آن نیست، فقط HTML صفحه.
    /// </summary>
    public static async Task<string> SaveLoginPageAsync(
        string host, int port, bool httpsFirst, int timeoutMs, CancellationToken ct = default)
    {
        string scheme = httpsFirst ? "https" : "http";
        string b = $"{scheme}://{host}:{port}";
        using var http = NewClient(new CookieContainer(), timeoutMs);

        var page = await SendAsync(http, HttpMethod.Get, b + "/", null, "", ct);
        if (!page.ok && scheme == "https")
        {
            b = $"http://{host}:{port}";
            page = await SendAsync(http, HttpMethod.Get, b + "/", null, "", ct);
        }
        if (!page.ok) throw new InvalidOperationException("صفحه باز نشد: " + page.err);

        string dir = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NetSanj");
        System.IO.Directory.CreateDirectory(dir);
        string file = System.IO.Path.Combine(dir, "modem-login.html");
        await System.IO.File.WriteAllTextAsync(file, page.body, ct);

        // خلاصهٔ چیزهای مهم را هم کنارش بگذار
        var notes = new StringBuilder();
        notes.AppendLine("address: " + b);
        notes.AppendLine("http: " + page.code + " · " + page.body.Length + " bytes");
        notes.AppendLine("title: " + System.Text.RegularExpressions.Regex.Match(page.body,
            "<title[^>]*>([^<]*)</title>", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Groups[1].Value);
        notes.AppendLine("has-form: " + page.body.Contains("<form", StringComparison.OrdinalIgnoreCase));
        notes.AppendLine("has-password-input: " + LooksLikeHtmlLogin(page.body));
        notes.AppendLine("scripts: " + string.Join(", ", System.Text.RegularExpressions.Regex.Matches(page.body,
            "<script[^>]+src=[\"']([^\"']+)[\"']", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            .Select(m => m.Groups[1].Value).Take(12)));
        matches_reset(notes, page.body);

        // فایل‌های JS جریان ورود را هم ذخیره کن — برای فهمیدن رمزنگاری rand_PWD (RSA واقعی یا متن ساده)
        var savedJs = new List<string>();
        foreach (var src_ in new[] { "js/enc.js", "js/ajaxbasic.js", "js/cpe_api/cpe_api.js" })
        {
            if (!page.body.Contains(src_, StringComparison.OrdinalIgnoreCase)) continue;
            var js = await SendAsync(http, HttpMethod.Get, b + "/" + src_, null, "", ct);
            if (js.ok && js.body.Length > 8)
            {
                string name = "modem-" + System.IO.Path.GetFileName(src_).Replace(".js", "") + ".js";
                await System.IO.File.WriteAllTextAsync(System.IO.Path.Combine(dir, name), js.body, ct);
                savedJs.Add(name);
            }
        }
        if (savedJs.Count > 0)
            notes.AppendLine("saved-js: " + string.Join(", ", savedJs));

        await System.IO.File.WriteAllTextAsync(file + ".txt", notes.ToString(), ct);
        return file;
    }

    private static void matches_reset(StringBuilder notes, string html)
    {
        foreach (var key in new[] { "rand_PWD", "rsa", "md5", "sha", "encrypt", "login.cgi", "getLoginStok", "goform", "cgi-bin" })
            if (html.Contains(key, StringComparison.OrdinalIgnoreCase))
                notes.AppendLine("mentions: " + key);
    }

    /// <summary>
    /// لاگینِ عمومی با HTML: فرم صفحهٔ ورود را می‌خواند (action/method/فیلدها) و همان را POST می‌کند.
    /// برای فریم‌ورهایی که API MCI ندارند ولی پنلشان فرم معمولی است.
    /// </summary>
    public static async Task<(bool ok, string note)> HtmlLoginAsync(
        HttpClient http, string baseUrl, string user, string pass, int timeoutMs, CancellationToken ct)
    {
        var page = await SendAsync(http, HttpMethod.Get, baseUrl + "/", null, "", ct);
        if (!page.ok) return (false, "صفحهٔ ورود باز نشد (" + page.err + ")");

        string html = page.body;
        string formAction = "/";
        string method = "POST";

        var form = System.Text.RegularExpressions.Regex.Match(html,
            "<form[^>]*>", System.Text.RegularExpressions.RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(300));
        if (form.Success)
        {
            var a = System.Text.RegularExpressions.Regex.Match(form.Value, "action\\s*=\\s*[\"']([^\"']*)[\"']",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200));
            if (a.Success && a.Groups[1].Value.Length > 0) formAction = a.Groups[1].Value;
            var m = System.Text.RegularExpressions.Regex.Match(form.Value, "method\\s*=\\s*[\"']?([a-zA-Z]+)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200));
            if (m.Success) method = m.Groups[1].Value.ToUpperInvariant();
        }

        var fields = new List<(string name, string value)>();
        string passField = "";
        string userField = "";

        foreach (System.Text.RegularExpressions.Match inp in System.Text.RegularExpressions.Regex.Matches(html,
                     "<input[^>]*>", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
        {
            string tag = inp.Value;
            string Attr(string n)
            {
                var mm = System.Text.RegularExpressions.Regex.Match(tag, n + "\\s*=\\s*[\"']([^\"']*)[\"']",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                return mm.Success ? mm.Groups[1].Value : "";
            }
            string name = Attr("name");
            if (name.Length == 0) continue;
            string type = Attr("type").ToLowerInvariant();
            string val = Attr("value");

            if (type == "password") { passField = name; fields.Add((name, pass)); }
            else if (type is "text" or "email" or "tel" or "") { if (userField.Length == 0) userField = name; fields.Add((name, user)); }
            else fields.Add((name, val));
        }

        if (passField.Length == 0)
            return (false, "فیلد رمز در فرم پیدا نشد (شاید ورود با جاوااسکریپت/هش انجام می‌شود)");
        if (userField.Length == 0)
            return (false, "فیلد نام کاربری در فرم پیدا نشد");

        string body = string.Join("&", fields.Select(f =>
            Uri.EscapeDataString(f.name) + "=" + Uri.EscapeDataString(f.value)));

        string url = formAction.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? formAction
            : baseUrl + (formAction.StartsWith("/") ? formAction : "/" + formAction);

        var res = method == "GET"
            ? await SendAsync(http, HttpMethod.Get, url + (url.Contains('?') ? "&" : "?") + body, null, "", ct)
            : await SendAsync(http, HttpMethod.Post, url, body, "", ct);

        if (!res.ok) return (false, "درخواست ورود بی‌پاسخ ماند (" + res.err + ")");

        if (LooksLikeHtmlLogin(res.body))
            return (false, "HTTP " + res.code + " — همان صفحهٔ ورود برگشت (رمز یا نام فیلدها درست نبود)");

        return (true, "HTTP " + res.code + " · " + Describe(res.body));
    }

    /// <summary>
    /// کاوش endpointها: روی فریم‌وری که API MCI را ندارد، نشان می‌دهد چه چیزی <b>هست</b>.
    /// هر مسیر با GET امتحان می‌شود و فقط نوع/کد/حجم گزارش می‌شود (بدون تغییر چیزی در مودم).
    /// ورودی/تنظیمات را دست نمی‌زند؛ فقط می‌خواند.
    /// </summary>
    public static async Task ProbeEndpointsAsync(
        string host, int port, bool useHttps, ModemDiagnostic diag, CancellationToken ct,
        string user = "", string pass = "")
    {
        string scheme = useHttps ? "https" : "http";
        string b = $"{scheme}://{host}:{port}";
        HttpClient http = NewClient(new CookieContainer(), 2200);
        HttpClient? toDispose = http;

        try
        {
            // ── اول ورود: وب‌سرور این فریم‌ورها catch-all است؛ بدون نشست هر آدرسی همان صفحهٔ ورود است ──
            // صفحهٔ خانه را می‌خوانیم تا اگر فریم‌ور خانوادهٔ MCI بود (getLoginStok + rand_PWD)،
            // به‌جای حدسِ فرم HTML، جریان واقعی login.cgi را اجرا کنیم — فرمِ این صفحه با JS کار می‌کند و <form> ندارد.
            var home = await SendAsync(http, HttpMethod.Get, b + "/", null, "", ct);
            if (!home.ok)
            {
                // شاید scheme/پورت ناسازگار است (مثلاً https روی پورت ۸۰) — پروتکل دیگر را هم امتحان کن
                string alt = useHttps ? "http" : "https";
                var altHome = await SendAsync(http, HttpMethod.Get, $"{alt}://{host}:{port}/", null, "", ct);
                if (altHome.ok)
                {
                    useHttps = !useHttps;
                    b = $"{alt}://{host}:{port}";
                    home = altHome;
                }
            }
            bool mciFamily = home.ok && LooksLikeMciFamilyLogin(home.body);
            if (mciFamily)
                diag.Add(true, "صفحهٔ ورود = فریم‌ور خانوادهٔ MCI", "ورود با جریان login.cgi انجام می‌شود");

            bool loggedIn = false;
            if (user.Length == 0 || pass.Length == 0)
            {
                diag.Add(false, "بدون نام کاربری/رمز",
                    mciFamily
                        ? "همه‌ی APIهای این مودم پشت ورود است — نام کاربری و رمز پنل را در تنظیمات بگذارید و کاوش را دوباره بزنید"
                        : "کاوش بدون ورود فقط همان صفحهٔ ورود را برمی‌گرداند");
            }
            else if (mciFamily)
            {
                ResetMci();
                var ctx = await AcquireAsync(host, port, user, pass, 2500, ct, b, diag);
                if (ctx != null)
                {
                    loggedIn = true;
                    toDispose.Dispose();
                    toDispose = null;
                    http = ctx.Http;        // ادامهٔ کاوش با نشست واقعی مودم
                    b = ctx.Base;
                }
                // اگر لاگین نشد، AcquireAsync خودش دلیل گام‌به‌گام را نوشته است
            }

            if (!loggedIn && user.Length > 0 && pass.Length > 0)
            {
                var login = await HtmlLoginAsync(http, b, user, pass, 2200, ct);
                loggedIn = login.ok;
                diag.Add(loggedIn, "ورود به پنل", login.note);
                if (!loggedIn && !mciFamily)
                    diag.Add(false, "بدون ورود، کاوش معنی ندارد",
                        "این وب‌سرور هر آدرسی را به صفحهٔ ورود برمی‌گرداند (catch-all) — اول باید ورود موفق شود");
            }

            (string path, string label)[] paths =
            {
                ("/cgi-bin/wirelessstatus.cgi?Command=GetWireless", "wirelessstatus (MCI)"),
                ("/cgi-bin/topicons.cgi?Command=getTopIcons", "topicons (MCI)"),
                ("/cgi-bin/login.cgi?Command=getLoginStok", "login MCI"),
                ("/cgi-bin/systeminfo.cgi?Command=GetSetting", "systeminfo (MCI)"),
                ("/cgi-bin/pdn_info.cgi?Command=getPDNInfo", "pdn_info (MCI/HA6400)"),
                ("/cgi-bin/dhcpcliinfo.cgi?Command=getDhcpList", "دستگاه‌های متصل (HA6400)"),
                ("/cgi-bin/throughput.cgi?Command=getThroughput", "throughput (MCI)"),
                ("/cgi-bin/common.cgi?Command=GetLoginState", "common GetLoginState"),
                ("/goform/goform_get_cmd_process?cmd=Z5g_RSRP,Z5g_SINR,network_type", "ZTE goform"),
                ("/api/device/signal", "Huawei API"),
                ("/api/monitoring/status", "Huawei status"),
                ("/api/device/information", "Huawei info"),
                ("/cgi-bin/luci/api/modem/status", "OpenWrt LuCI"),
                ("/cgi-bin/status.cgi?Command=getLocalNetworkStatusASP", "status.cgi (MCI-like)"),
                ("/status.html", "صفحهٔ status"),
                ("/html/status.html", "صفحهٔ html/status"),
                ("/cgi-bin/home", "cgi-bin/home"),
                ("/cgi.html", "cgi.html"),
                ("/index.html", "index"),
                ("/login.html", "login.html"),
                ("/", "صفحهٔ خانه"),
                ("/getcfgadv", "getcfgadv (رایج در این فریم‌ورها)"),
                ("/goform/getStatus", "goform/getStatus"),
                ("/goform/getWanStatus", "goform/getWanStatus"),
            };

            int hits = 0;
            int stars = 0;
            int sameAsHome = 0;
            string homeBody = "";
            var starPaths = new List<string>();

            foreach (var (path, label) in paths)
            {
                if (ct.IsCancellationRequested) break;
                var r = await SendAsync(http, HttpMethod.Get, b + path, null, "", ct);
                if (!r.ok)
                    continue;                      // بی‌پاسخ‌ها را گزارش نمی‌کنیم تا لاگ شلوغ نشود
                if (r.code >= 400 && r.code is not (401 or 403))
                    continue;

                // تشخیص «همان صفحهٔ ورودِ قبلی» — این فریم‌ور catch-all است
                bool isLogin = LooksLikeHtmlLogin(r.body);
                if (path == "/") homeBody = r.body;
                else if (homeBody.Length > 0 && r.body.Length == homeBody.Length && isLogin) sameAsHome++;

                hits++;
                string verdict = isLogin ? "صفحهٔ ورود"
                    : MciHasSignalData(r.body) ? "داده دارد ★"
                    : r.code is 401 or 403 ? "نیاز به ورود"
                    : "پاسخ داد";

                bool star = !isLogin && r.code == 200 && verdict.Contains("★");
                if (star) { stars++; starPaths.Add(path); }

                diag.Add(star, label + "  " + path,
                    $"HTTP {r.code} · {Describe(r.body)} · {verdict}");
            }

            // گزارشِ صادقانه: اگر همه چیز همان صفحهٔ ورود بود، نگو «۲۰ مسیر پاسخ داد»
            if (stars == 0 && hits > 0 && sameAsHome >= Math.Max(3, hits - 2))
                diag.Add(false, "همهٔ مسیرها = همان صفحهٔ ورود",
                    "این وب‌سرور catch-all است و ورود موفق نشد؛ کاوش بدون نشست بی‌معنی است");
            else if (stars > 0)
                diag.Add(true, "مسیرهای دارای داده‌ی سیگنال:",
                    string.Join("  ·  ", starPaths.Take(6)));
            else if (hits == 0)
                diag.Add(false, "هیچ endpoint شناخته‌شده‌ای جواب نداد",
                    "فریم‌ور ناشناخته است؛ اگر پنل مودم را در مرورگر باز کردید، آدرس صفحهٔ وضعیت را بفرستید تا پشتیبانی اضافه شود");
            else
                diag.Add(true, "کاوش تمام شد", $"{hits} مسیر پاسخ داد، هیچ‌کدام داده‌ی سیگنال نداشت");
        }
        finally
        {
            // نشستِ لاگین‌شده (ctx.Http) مال کش درایور است و نباید بسته شود؛ فقط کلاینت‌های موقت
            toDispose?.Dispose();
        }
    }

    /// <summary>آیا این پاسخ نشانهٔ داده‌ی رادیویی دارد؟ (RSRP/SINR/سطح سیگنال)</summary>
    public static bool MciHasSignalData(string body)
    {
        if (string.IsNullOrEmpty(body)) return false;
        if (HasRadioData(body)) return true;
        return System.Text.RegularExpressions.Regex.IsMatch(body,
            @"(?i)(rsrp|rsrq|sinr|signal[ _]?(strength|level|quality)|sinal|lte_signal|csq|\bssi\b|rscp|ecio)",
            System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromMilliseconds(250));
    }

    /// <summary>آیا مسیر ریدایرکت، صفحه‌ی ورود است؟</summary>
    public static bool IsLoginPath(string path) =>
        !string.IsNullOrEmpty(path) &&
        (path.Contains("login", StringComparison.OrdinalIgnoreCase) ||
         path.Contains("logon", StringComparison.OrdinalIgnoreCase) ||
         path.Contains("auth", StringComparison.OrdinalIgnoreCase));

    /// <summary>آیا HTML یک فرم رمز دارد؟ (صفحه‌ی ورود وب‌سرور)</summary>
    public static bool LooksLikeHtmlLogin(string html) =>
        !string.IsNullOrEmpty(html) &&
        System.Text.RegularExpressions.Regex.IsMatch(html,
            @"(?i)type\s*=\s*[\""']?password|name\s*=\s*[\""']?(rand_PWD|password|pwd)|<form[^>]+login",
            System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromMilliseconds(250));

    /// <summary>
    /// انگشت‌نگاری فریم‌ور خانوادهٔ MCI (LT643 / HA6400): صفحهٔ ورودش فرم HTML ندارد؛
    /// ورود را با JS انجام می‌دهد — <c>getLoginStok</c> + فیلد <c>rand_PWD</c> (+ عنوان «4G LTE WiFi Router»).
    /// اگر این true باشد، کاوش و درایور به‌جای حدس فرم، جریان login.cgi را اجرا می‌کنند.
    /// </summary>
    public static bool LooksLikeMciFamilyLogin(string html)
    {
        if (string.IsNullOrEmpty(html)) return false;
        bool jsLogin = html.Contains("getLoginStok", StringComparison.OrdinalIgnoreCase)
                    && html.Contains("rand_PWD", StringComparison.OrdinalIgnoreCase);
        if (!jsLogin) return false;
        return html.Contains("4G LTE WiFi Router", StringComparison.OrdinalIgnoreCase)
            || html.Contains("cpe_api", StringComparison.OrdinalIgnoreCase)
            || html.Contains("enc.js", StringComparison.OrdinalIgnoreCase)
            || html.Contains("input_URN", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// حدس نشانه‌ی مودم از عنوان صفحه (وقتی لاگین لازم است و نمی‌توانیم داخل را ببینیم).
    /// خروجی: «MCI LT643» یا «TP-Link» یا «» — فقط برای راهنمایی کاربر، نه تصمیم‌گیری.
    /// </summary>
    public static string VendorHint(string html)
    {
        if (string.IsNullOrEmpty(html)) return "";
        foreach (var (needle, name) in new[]
                 {
                     ("lt643", "MCI LT643"), ("eg3013", "MCI LT643"), ("mci", "MCI"),
                     ("gdm7243", "GCT GDM7243"), ("tp-link", "TP-Link"), ("tplink", "TP-Link"),
                     ("d-link", "D-Link"), ("dlink", "D-Link"), ("huawei", "Huawei"),
                     ("zte", "ZTE"), ("tenda", "Tenda"), ("asus", "ASUS"), ("mercusys", "Mercusys"),
                     ("totolink", "TOTOLINK"), ("mifi", "MIFI"), ("dlink", "D-Link"),
                 })
            if (html.Contains(needle, StringComparison.OrdinalIgnoreCase)) return name;

        // عنوان صفحه را هم ببین
        var m = System.Text.RegularExpressions.Regex.Match(html, @"<title[^>]*>([^<]{2,60})</title>",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(250));
        return m.Success ? m.Groups[1].Value.Trim() : "";
    }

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

        // HA6400 پهنای باند را کیلوهرتز می‌دهد (20000 = 20 MHz)؛ LT643 مگاهرتز. هر دو را به MHz می‌رسانیم.
        if (!double.IsNaN(bw))
            while (bw > 100) bw /= 1000;

        var extra = new List<string>();
        if (!double.IsNaN(freq) && freq > 0) extra.Add($"DL {freq:0.#} MHz");
        if (!double.IsNaN(bw) && bw > 0) extra.Add($"{bw:0.#} MHz BW");
        if (!double.IsNaN(cqi) && cqi > 0) extra.Add($"CQI {cqi:0}");
        if (!double.IsNaN(cinr) && cinr != 0) extra.Add($"CINR {cinr:0.#}");
        double pci = MciNum(MciValue(xml, "interpci", "pci"));
        double earfcn = MciNum(MciValue(xml, "interEARFCN", "earfcn"));
        if (!double.IsNaN(pci) && pci >= 0) extra.Add($"PCI {pci:0}");
        if (!double.IsNaN(earfcn) && earfcn > 0) extra.Add($"EARFCN {earfcn:0}");
        if (MciValue(xml, "Status_Roam").Equals("YES", StringComparison.OrdinalIgnoreCase)) extra.Add("رومینگ");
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

    /// <summary>
    /// <c>dhcpcliinfo.cgi?Command=getDhcpList</c> — هر <c>&lt;clilist&gt;</c> یک کلاینت متصل است (HA6400).
    /// </summary>
    public static void ParseMciDhcpList(string xml, ModemStats stats)
    {
        if (string.IsNullOrEmpty(xml)) return;
        try
        {
            var doc = XDocument.Parse(xml, LoadOptions.None);
            int n = doc.Descendants().Count(e =>
                string.Equals(e.Name.LocalName, "clilist", StringComparison.OrdinalIgnoreCase));
            if (n > 0 && n <= 253) stats.ConnectedDevices = n;
        }
        catch
        {
            int n = System.Text.RegularExpressions.Regex.Matches(
                xml, @"<clilist[\s>]", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Count;
            if (n > 0 && n <= 253) stats.ConnectedDevices = n;
        }
    }

    // ─────────────────────────── نشست و لاگین ───────────────────────────

    private static async Task<MciContext?> AcquireAsync(
        string host, int port, string user, string pass, int timeoutMs, CancellationToken ct,
        string? preferredBase = null, ModemDiagnostic? diag = null)
    {
        string key = $"{host}:{port}|{user}";
        MciContext? ctx = null;
        lock (MciLock)
        {
            if (_mci is { LoggedIn: true } c && c.Key == key && DateTime.Now - c.Born < MciSessionTtl)
                return c;
            if (_mciLockedKey == key && DateTime.Now < _mciLockedUntil)
            {
                diag?.Add(false, "در دوره‌ی خنک‌شدن",
                    $"تا {(_mciLockedUntil - DateTime.Now).TotalSeconds:0} ثانیه‌ی دیگر تلاش نمی‌کنیم (مودم بعد از ۳ ورود ناموفق قفل می‌کند)");
                return null;    // در دوره‌ی خنک‌شدن؛ مودم را قفل نمی‌کنیم
            }
        }

        var jar = new CookieContainer();
        var http = NewClient(jar, timeoutMs);
        string scheme = port == 443 ? "https" : "http";
        string baseUrl = preferredBase ?? $"{scheme}://{host}:{port}";
        var altBase = baseUrl.StartsWith("https", StringComparison.Ordinal)
            ? $"http://{host}:{port}"
            : $"https://{host}:443";

        // ۰) مثل مرورگرِ خود مودم: اول صفحهٔ ورود باز می‌شود (کوکی اولیه می‌نشیند) و getLoginInit خوانده می‌شود.
        //    HA6400 به درخواست‌های CGI بدون Referer با همان صفحهٔ ورود جواب می‌دهد — پس هدرها را مثل مرورگر می‌فرستیم.
        string loginReferer = baseUrl + "/Login.html";
        var entry = await SendAsync(http, HttpMethod.Get, baseUrl + "/", null, "", ct, referer: baseUrl + "/");
        diag?.Add(entry.ok, "باز کردن صفحهٔ ورود",
            entry.ok ? $"HTTP {entry.code} · {Describe(entry.body)}" : "بدون پاسخ (" + entry.err + ")");

        var init = await SendAsync(http, HttpMethod.Get,
            $"{baseUrl}/cgi-bin/login.cgi?Command=getLoginInit", null, "", ct, referer: loginReferer, xhr: true);
        string lockState = MciValue(init.body, "lock_state");
        if (lockState == "1")
        {
            // صفحهٔ ورود خودش می‌گوید: «۳ تلاش ناموفق — ۳ دقیقه بعد دوباره»
            http.Dispose();
            lock (MciLock) { _mciLastNote = "مودم به‌خاطر تلاش‌های ناموفق قبلی قفل است؛ چند دقیقه بعد دوباره تلاش می‌کنیم"; }
            diag?.Add(false, "login.cgi?Command=getLoginInit", "مودم قفل است — تلاش دیگر فقط قفل را طولانی‌تر می‌کند");
            return null;
        }

        // ۱) توکن لاگین
        var stokRes = await SendAsync(http, HttpMethod.Get,
            $"{baseUrl}/cgi-bin/login.cgi?Command=getLoginStok", null, "", ct, referer: loginReferer, xhr: true);
        string loginStok = MciValue(stokRes.body, "login_stok");
        if (!stokRes.ok || loginStok.Length == 0)
        {
            // شاید پورت/پروتکل دیگری باز است
            baseUrl = altBase;
            loginReferer = baseUrl + "/Login.html";
            stokRes = await SendAsync(http, HttpMethod.Get,
                $"{baseUrl}/cgi-bin/login.cgi?Command=getLoginStok", null, "", ct, referer: loginReferer, xhr: true);
            loginStok = MciValue(stokRes.body, "login_stok");
        }
        if (!stokRes.ok || !stokRes.body.Contains("login_stok", StringComparison.OrdinalIgnoreCase))
        {
            http.Dispose();
            lock (MciLock) { _mciLastNote = "مودم به درخواست ورود جواب نداد: " + (stokRes.err.Length > 0 ? stokRes.err : "پاسخ نامعتبر"); }
            // ← اینجا قبلاً هیچ خطی در گزارش نوشته نمی‌شد و لاگ کاربر نیمه‌کاره می‌ماند
            diag?.Add(false, "login.cgi?Command=getLoginStok",
                !stokRes.ok
                    ? "بدون پاسخ (" + (stokRes.err.Length > 0 ? stokRes.err : "تایم‌اوت") + ")"
                    : $"HTTP {stokRes.code} · {Describe(stokRes.body)} — یعنی این فریم‌ور توکن لاگین MCI نمی‌دهد");
            _mciLastNote = "این مودم توکن لاگین MCI نمی‌دهد؛ رابط وبش نسخه‌ی دیگری است";
            return null;
        }
        diag?.Add(true, "login.cgi?Command=getLoginStok", "توکن لاگین گرفته شد");

        string FormWith(string cmd) =>
            "Command=" + cmd + "&input_URN=" + Uri.EscapeDataString(user) +
            "&rand_PWD=" + Uri.EscapeDataString(pass);   // در این خانوادهٔ فریم‌ور رمز متن ساده می‌رود (encryptByDefaultKey هویت است)

        var check = await SendAsync(http, HttpMethod.Post, $"{baseUrl}/cgi-bin/login.cgi",
            FormWith("setUserCheck"), loginStok, ct, referer: loginReferer, xhr: true);
        string state = MciValue(check.body, "state");

        if (state == "2")
        {
            // کاربر دیگری وارد است — همان کاری که دکمهٔ «Yes» پنل می‌کند: logoutAllusers و ادامه
            diag?.Add(true, "کاربر دیگری وارد است", "با logoutAllusers خارجش می‌کنیم (مثل دکمهٔ تأیید پنل)");
            await SendAsync(http, HttpMethod.Post, $"{baseUrl}/cgi-bin/login.cgi",
                FormWith("logoutAllusers"), loginStok, ct, referer: loginReferer, xhr: true);
            await Task.Delay(1200, ct);   // پنل بعد از این مرحله حدود ۲ ثانیه صبر می‌کند
            check = await SendAsync(http, HttpMethod.Post, $"{baseUrl}/cgi-bin/login.cgi",
                FormWith("setUserCheck"), loginStok, ct, referer: loginReferer, xhr: true);
            state = MciValue(check.body, "state");
        }

        // state: 1=OK، 2=کاربر دیگری وارد شده، 3=ادمین وارد است، 4=رمز اشتباه
        if (state is not ("1" or "2" or "3"))
        {
            string why = state switch
            {
                "2" => "کاربر دیگری از صفحه‌ی مودم استفاده می‌کند و خروجش نپذیرفته شد",
                "3" => "یک ادمین از قبل وارد شده است",
                "4" => "رمز مودم اشتباه است (مودم بعد از ۳ تلاش ناموفق، ۳ دقیقه قفل می‌شود)",
                _ => "ورود ناموفق بود"
            };
            http.Dispose();
            lock (MciLock)
            {
                _mciLockedKey = key;
                _mciLockedUntil = DateTime.Now + LockoutCooldown;   // مودم ۳ دقیقه قفل می‌کند؛ ما بیشتر صبر می‌کنیم
                _mciLastNote = why + " — تا ۵ دقیقه دوباره تلاش نمی‌شود";
            }
            diag?.Add(false, "setUserCheck", why + $" (state={state})");
            return null;
        }

        var login = await SendAsync(http, HttpMethod.Post, $"{baseUrl}/cgi-bin/login.cgi",
            FormWith("setLOGINvalue"), loginStok, ct, referer: loginReferer, xhr: true);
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
            diag?.Add(false, "setLOGINvalue", "ورود رد شد (state=" + finalState + ")");
            return null;
        }

        // ۴) توکن نشست برای POSTها — گزارش بازبینی ۳.۱: LT643 و HA6400 اینجا از هم جدا می‌شوند
        var sess = await SendAsync(http, HttpMethod.Get,
            $"{baseUrl}/cgi-bin/maintenance.cgi?Command=getSessinStok", null, "", ct,
            referer: baseUrl + "/overview.html");
        string sessStok = MciValue(sess.body, "sess_stok");

        // وضعیت X-Stok فقط «تشخیصی» است (گزارش جدید — ایراد ۱): نبودِ توکن به‌تنهایی HA6400 بودن را ثابت
        // نمی‌کند؛ تصمیم ریبوت فقط از روی مدل واقعی systeminfo.cgi گرفته می‌شود (DetectModelAsync).
        MciStokMode stokMode = sessStok.Length > 0 ? MciStokMode.Required
            : sess.ok ? MciStokMode.None
            : MciStokMode.Unknown;

        diag?.Add(true, "setLOGINvalue", "لاگین پذیرفته شد" + (sessStok.Length > 0
            ? " · توکن نشست هم آمد (سازوکار X-Stok)"
            : stokMode == MciStokMode.None ? " · توکن CSRF از meta صفحات خوانده می‌شود (در زمان ریبوت — سازوکار تأییدشدهٔ HA6400)" : " · وضعیت X-Stok نامشخص"));

        ctx = new MciContext
        {
            Key = key,
            Base = baseUrl,
            Http = http,
            Jar = jar,
            Stok = sessStok,
            StokMode = stokMode,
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
    /// توکن CSRF تازه از <c>&lt;meta name="stok"&gt;</c> صفحهٔ system_reboot.html — همان کاری که پنل
    /// پیش از POST ریبوت می‌کند (XHRPost_reboot در ajaxbasic.js مودم). توکن با هر پاسخ AJAX می‌چرخد؛
    /// فقط نسخه‌ای که همین لحظه لود شده معتبر است و توکن کهنه با صفحهٔ ورود رد می‌شود
    /// (تأیید روی دستگاه واقعی HA6400 fw 3.1.4 — آپ‌تایم ۳۲۲۷s → ۲۹s بعد از ارسال).
    /// </summary>
    private static async Task<string> FetchFreshPageStokAsync(MciContext ctx, CancellationToken ct)
    {
        try
        {
            var page = await SendAsync(ctx.Http, HttpMethod.Get,
                ctx.Base + "/system_reboot.html", null, "", ct,
                referer: ctx.Base + "/overview.html");
            if (!page.ok) return "";
            var m = System.Text.RegularExpressions.Regex.Match(
                page.body, "<meta\\s+name=\"stok\"\\s+content=\"([0-9A-Fa-f]{16,})\"",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase,
                TimeSpan.FromMilliseconds(300));
            return m.Success ? m.Groups[1].Value : "";
        }
        catch { return ""; }
    }

    /// <summary>
    /// تشخیص + خواندن از مودم MCI. اگر دستگاه MCI نباشد <c>null</c> برمی‌گرداند تا مسیرهای عمومی امتحان شوند.
    /// بدون رمز، فقط سطح سیگنال (۰..۷) از topicons خوانده می‌شود — برای همین توکن نیاز نیست.
    /// </summary>
    /// <summary>
    /// ارسال ریبوت نرم از طریق همان نشست MCI؛ هرگز RestoreDefault را فراخوانی نمی‌کند.
    /// نتیجه فقط «موفق/ناموفق» نیست (گزارش ۵.۱):
    ///   • <see cref="RebootOutcome.Succeeded"/> — پاسخ موفق HTTP رسید.
    ///   • <see cref="RebootOutcome.Indeterminate"/> — فرمان ارسال شد ولی پاسخی نرسید؛ مودم ممکن است ریبوت کرده باشد.
    ///   • <see cref="RebootOutcome.Rejected"/> — پاسخ قطعی «رد» (HTTP خطا یا صفحه‌ی ورود).
    ///   • <see cref="RebootOutcome.NotSent"/> — فرمان اصلاً ارسال نشد (نشست/توکن آماده نشد).
    /// </summary>
    public static async Task<(RebootOutcome outcome, string note)> RebootMciAsync(
        string host, int port, string user, string pass, int timeoutMs, bool httpsFirst,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(user) || string.IsNullOrEmpty(pass))
            return (RebootOutcome.NotSent, "آدرس یا اطلاعات ورود مودم تنظیم نشده است");

        // سخت‌سازی سبک مسیر قدیمی (گزارش بازبینی §5.8): میزبان ریبوت باید نشانی خصوصی/محلی باشد؛
        // سیاست کامل مقصد (پورت/DNS/rebinding) در GuardedModemHttp برای موتور NMP-1 اعمال می‌شود و
        // موتور قدیمی تا اثبات موتور جدید حفظ می‌شود (بند ۸ گزارش).
        if (!ModemTargetPolicy.IsAllowedHostString(host, allowLoopback: true))
            return (RebootOutcome.NotSent, "آدرس مودم مجاز نیست — فقط نشانی خصوصی/محلی؛ فرمان ریبوت ارسال نشد");

        string preferredBase = httpsFirst ? $"https://{host}:443" : $"http://{host}:{port}";
        // فرمان ریبوت نباید از نشست قدیمی و احتمالاً منقضی‌شده‌ی پایش استفاده کند.
        // قفل موقت ورود ناموفق پاک نمی‌شود؛ فقط کوکی/توکن نشست قبلی دور ریخته می‌شود.
        InvalidateMciSession();
        var ctx = await AcquireAsync(host, port, user, pass, timeoutMs, ct, preferredBase);
        if (ctx == null)
            return (RebootOutcome.NotSent, MciNote.Length > 0 ? MciNote : "نشست ورود مودم برقرار نشد");

        // ── ایراد ۱ گزارش جدید: تصمیم فقط از روی «مدل واقعی» مودم — نه از نبودِ X-Stok ──
        // ورود موفق بدون X-Stok به‌تنهایی HA6400 بودن را ثابت نمی‌کند؛ مدل از API موجود
        // (systeminfo.cgi?Command=GetSetting → product_model) خوانده و طبقه‌بندی می‌شود.
        await DetectModelAsync(ctx, ct);
        string stokToSend;
        string familyNote;
        switch (ctx.Family)
        {
            case MciModelFamily.Lt643:
                // LT643 (مدل EG3013…): سازوکار مستند — POSTها فقط با X-Stok؛ بدون توکن هیچ فرمانی نمی‌رود
                if (string.IsNullOrWhiteSpace(ctx.Stok))
                {
                    string modelName = ctx.Model;   // پیش از Dispose ذخیره می‌شود (Dispose نشست را پاک می‌کند)
                    lock (MciLock) { if (ReferenceEquals(_mci, ctx)) _mci = null; _mciLastNote = ""; }
                    ctx.Dispose();
                    return (RebootOutcome.NotSent,
                        $"مدل {modelName} (خانواده‌ی LT643) شناسایی شد ولی X-Stok دریافت نشد — " +
                        "طبق سازوکار مستند این مدل، ریبوت بدون X-Stok ارسال نمی‌شود");
                }
                stokToSend = ctx.Stok;
                familyNote = ctx.Model + " (خانواده‌ی LT643 — با X-Stok)";
                break;
            case MciModelFamily.Ha6400:
            {
                // HA6400: سازوکار تأییدشده روی دستگاه واقعی (fw 3.1.4 — tools/reboot-test.ps1):
                // توکن CSRF در <meta name="stok"> صفحات است و با هر پاسخ AJAX می‌چرخد؛ POST ریبوت
                // فقط با توکنِ «همین لحظه» پذیرفته می‌شود و توکن کهنه با صفحهٔ ورود رد می‌شود.
                // پس درست پیش از ارسال، system_reboot.html مثل خود پنل لود و توکنش خوانده می‌شود.
                string freshStok = await FetchFreshPageStokAsync(ctx, ct);
                stokToSend = freshStok;
                familyNote = ctx.Model + (freshStok.Length > 0
                    ? " (خانواده‌ی HA6400 — با توکن تازهٔ meta صفحه، همان XHRPost_reboot پنل)"
                    : " (خانواده‌ی HA6400 — توکن صفحه در دسترس نبود؛ تلاش بدون X-Stok)");
                break;
            }
            default:
                // مدل شناسایی نشد یا شناخته‌شده نیست — برای مدل تأییدنشده هیچ فرمان خطرناکی ارسال نمی‌شود
                string detected = ctx.Model;   // پیش از Dispose ذخیره می‌شود (Dispose نشست را پاک می‌کند)
                lock (MciLock) { if (ReferenceEquals(_mci, ctx)) _mci = null; _mciLastNote = ""; }
                ctx.Dispose();
                return (RebootOutcome.NotSent,
                    detected.Length == 0
                        ? "مدل مودم از systeminfo.cgi شناسایی نشد — طبق سیاست ایمنی فرمان ریبوت ارسال نشد " +
                          "(ورود موفق بدون X-Stok به‌تنهایی HA6400 بودن را ثابت نمی‌کند)"
                        : $"مدل «{detected}» شناخته‌شده نیست — برای مدل تأییدنشده فرمان خطرناک ارسال نمی‌شود");
        }

        // ── ۳.۳ گزارش بازبینی: تفکیک «شکست پیش از ارسال» از «شکست پس از ارسال» ──
        // اول اتصال TCP به مقصد سنجیده می‌شود؛ اگر همین هم برقرار نشود، فرمان قطعاً ارسال نشده (NotSent)
        // نه «نامشخص». فقط اگر اتصال برقرار بود و بعد پاسخ نرسید، نتیجه Indeterminate است.
        if (!await TcpReachableAsync(ctx.Base, Math.Min(Math.Max(timeoutMs, 800), 2500), ct))
        {
            lock (MciLock) { if (ReferenceEquals(_mci, ctx)) _mci = null; _mciLastNote = ""; }
            ctx.Dispose();
            return (RebootOutcome.NotSent,
                "اتصال به مودم پیش از ارسال فرمان برقرار نشد؛ فرمان ریبوت ارسال نشد (قطعی یا ریبوت در جریان)");
        }

        // دقیقاً مثل XHRPost_reboot پنل: بدنهٔ urlencoded + هدر X-Stok + کوکی نشست + Referer صفحهٔ
        // system_reboot.html — بدون X-Requested-With (XHR بومی پنل چنین هدری نمی‌فرستد؛ تأیید روی دستگاه)
        var result = await SendAsync(ctx.Http, HttpMethod.Post,
            ctx.Base + "/cgi-bin/systemreboot.cgi", "Command=Reset", stokToSend, ct,
            referer: ctx.Base + "/system_reboot.html", xhr: false);

        RebootOutcome outcome;
        string note;
        if (!result.ok)
        {
            // ایراد ۳ گزارش جدید: تفکیک دقیق بر اساس «نوع خطا» — خطاهای اتصال/نام یعنی درخواست
            // هرگز ارسال نشده (NotSent)؛ قطع حین پاسخ/تایم‌اوت یعنی ممکن است رفته باشد (Indeterminate).
            outcome = ClassifySendFailure(result.err);
            note = outcome == RebootOutcome.NotSent
                ? (result.err.StartsWith(ModemHttpTransport.PolicyBlockedPrefix, StringComparison.Ordinal)
                    ? "سیاست مقصد: " + result.err[ModemHttpTransport.PolicyBlockedPrefix.Length..] + " — فرمان ریبوت ارسال نشد"
                    : "اتصال/ارسال فرمان ریبوت برقرار نشد (" + (result.err.Length > 0 ? result.err : "خطای اتصال") +
                  ") — فرمان ارسال نشد")
                : "فرمان ریبوت به " + familyNote + " ارسال شد ولی پاسخی نرسید (" +
                  (result.err.Length > 0 ? result.err : "قطع ارتباط") + ")؛ نتیجه نامشخص است";
        }
        else if (LooksLikeHtmlLogin(result.body) || LooksLikeMciFamilyLogin(result.body))
        {
            // وب‌سرور catch-all مودم به درخواست بدون نشست، صفحه‌ی ورود می‌دهد — یعنی فرمان اجرا نشده
            outcome = RebootOutcome.Rejected;
            note = "مودم به‌جای پاسخ فرمان، صفحه‌ی ورود برگرداند (نشست منقضی شده)؛ ریبوت انجام نشد";
        }
        else if (result.code is >= 200 and < 300)
        {
            // ایراد ۳: فقط 2xx «موفق» است — کدهای 3xx (ازجمله Redirect دنبال‌نشده‌ی غیرهم‌مبدأ) موفقیت حساب نمی‌شوند
            // پاسخ موفق واقعی ریبوت HA6400 (شواهد دستگاه):
            //   <webservice><http_port>…</http_port><https_port>…</https_port><lan_ip>…</lan_ip></webservice>
            string errTag = MciValue(result.body, "Error");
            string lanIp = MciValue(result.body, "lan_ip");
            string httpPort = MciValue(result.body, "http_port");
            if (errTag.Length > 0)
            {
                outcome = RebootOutcome.Rejected;
                note = "مودم فرمان ریبوت را با برچسب خطا رد کرد («" + errTag + "»)؛ ریبوت انجام نشد";
            }
            else if (lanIp.Length > 0 || httpPort.Length > 0)
            {
                outcome = RebootOutcome.Succeeded;
                note = "مودم فرمان ریبوت را پذیرفت (" + familyNote +
                       (lanIp.Length > 0 ? " · lan_ip=" + lanIp : "") +
                       (httpPort.Length > 0 ? " · http_port=" + httpPort : "") +
                       ")؛ قطع ارتباط مودم طی چند ثانیه طبیعی است";
            }
            else
            {
                outcome = RebootOutcome.Succeeded;
                note = "فرمان Command=Reset به " + familyNote + " ارسال و پاسخ موفق دریافت شد؛ قطع ارتباط مودم طبیعی است";
            }
        }
        else
        {
            outcome = RebootOutcome.Rejected;
            note = result.code is >= 300 and < 400
                ? "پاسخ غیرمنتظره‌ی Redirect (HTTP " + result.code + ") — ریبوت تأیید نشد"
                : "مودم فرمان ریبوت را رد کرد (HTTP " + result.code + ")؛ ریبوت انجام نشد";
        }

        lock (MciLock)
        {
            if (ReferenceEquals(_mci, ctx)) _mci = null;
            _mciLastNote = outcome == RebootOutcome.Succeeded ? "فرمان ریبوت ارسال شد" : note;
        }
        ctx.Dispose();
        return (outcome, note);
    }

    public static async Task<(LinkSignal signal, ModemStats stats)?> ReadMciAsync(
        string host, int port, string user, string pass, int timeoutMs, CancellationToken ct = default,
        bool httpsFirst = true)
    {
        var diag = new ModemDiagnostic { MciDetected = false };
        var r = await ReadMciCoreAsync(host, port, user, pass, timeoutMs, ct, httpsFirst, diag);
        Diag = diag;
        return r;
    }

    private static ModemDiagnostic? _diag;
    /// <summary>گزارش گام‌به‌گام آخرین تلاش خواندن مودم (برای دکمه‌ی «تست اتصال مودم»)</summary>
    public static ModemDiagnostic? Diag { get => _diag; private set => _diag = value; }

    /// <summary>
    /// هستهٔ درایور MCI. اگر دستگاه MCI نباشد، <c>null</c> برمی‌گرداند ولی دلیلش در <paramref name="diag"/> می‌ماند.
    /// </summary>
    private static async Task<(LinkSignal signal, ModemStats stats)?> ReadMciCoreAsync(
        string host, int port, string user, string pass, int timeoutMs, CancellationToken ct,
        bool httpsFirst, ModemDiagnostic diag)
    {
        var stats = new ModemStats { MciDetected = false };
        var sig = new LinkSignal { Enabled = true, Kind = "Lte", Source = "MCI" };
        string vendorHint = "";

        diag.Add($"میزبان: {host} · پورت: {port} · کاربر: {(user.Length > 0 ? user : "(خالی)")} · رمز: {(pass.Length > 0 ? "دارد" : "(خالی)")}");

        // آدرس‌هایی که امتحان می‌کنیم: اول آن‌که کاربر داده، بعد بقیه
        var tries = new List<string>();
        if (port == 443) tries.Add($"https://{host}:443");
        else if (httpsFirst && pass.Length > 0) { tries.Add($"https://{host}:443"); tries.Add($"http://{host}:{port}"); }
        else { tries.Add($"http://{host}:{port}"); tries.Add($"https://{host}:443"); }
        if (!tries.Contains($"http://{host}:{port}")) tries.Add($"http://{host}:{port}");

        using var probeHttp = NewClient(new CookieContainer(), timeoutMs);
        string? workingBase = null;
        string topBody = "";

        foreach (var candidate in tries)
        {
            var top = await SendAsync(probeHttp, HttpMethod.Get,
                $"{candidate}/cgi-bin/topicons.cgi?Command=getTopIcons", null, "", ct);

            if (!top.ok)
            {
                diag.Add(false, candidate, "بدون پاسخ (" + (top.err.Length > 0 ? top.err : "تایم‌اوت") + ")");
                continue;
            }
            if (LooksLikeMciXml(top.body, "topIcons"))
            {
                diag.Add(true, candidate + "/cgi-bin/topicons.cgi", "پاسخ XML مودم MCI");
                workingBase = candidate;
                topBody = top.body;
                break;
            }

            // صفحه‌ی ورودِ وب‌سرور (نه خود MCI) — کاملاً طبیعی است، رمز می‌خواهد.
            // ۳۰۳ با Location=/login.html هم همین معنی را می‌دهد.
            bool loginPage = top.code is 401 or 403
                          || (top.code is 301 or 302 or 303 or 307 or 308 && IsLoginPath(top.redirectTo))
                          || LooksLikeHtmlLogin(top.body);
            if (loginPage)
            {
                bool family = LooksLikeMciFamilyLogin(top.body);
                diag.Add(true, candidate, top.code is 401 or 403
                    ? $"زنده است؛ صفحه‌ی ورود (HTTP {top.code})"
                    : $"زنده است؛ صفحه‌ی ورود دارد (HTTP {top.code})" +
                      (family ? " — فریم‌ور خانوادهٔ MCI با ورود وب (همه‌ی APIها پشت لاگین است)" : " — برای اطمینان، ورود را هم امتحان می‌کنیم"));
                workingBase = candidate;
                vendorHint = VendorHint(top.body);
                if (family)
                {
                    stats.MciDetected = true;      // دستگاه را شناختیم حتی قبل از لاگین
                    diag.MciDetected = true;
                    vendorHint = "MCI خانوادهٔ CGI (4G LTE WiFi Router)";
                }
                break;
            }

            string hint = top.body.Length == 0 ? "بدنه‌ی خالی" : "HTML/" + top.body.Length + " بایت";
            diag.Add(false, candidate + "/cgi-bin/topicons.cgi", $"پاسخ MCI نبود (HTTP {top.code}, {hint})");
        }

        if (workingBase == null)
        {
            diag.Summary = "به مودم در این آدرس/پورت نمی‌رسیم. " +
                           "برای مودم MCI LT643 آدرس پیش‌فرض ۱۹۲.۱۶۸.۰.۱ است (نه .۱.۱)؛ " +
                           "پورت را ۸۰ یا ۴۴۳ بگذارید و مطمئن شوید به وای‌فای همان مودم وصل هستید.";
            stats.Note = diag.Summary;
            sig.Note = diag.Summary;
            return (sig, stats);   // ← دیگر null برنمی‌گردانیم: دلیل شکست نمایش داده می‌شود
        }

        stats.Scheme = workingBase.StartsWith("https", StringComparison.Ordinal) ? "https" : "http";

        if (topBody.Length > 0)
        {
            ParseMciTopIcons(topBody, sig, stats);
            stats.Readable = true;
            stats.MciDetected = true;
            diag.MciDetected = true;
            diag.Add(true, "مودم MCI LT643 شناسایی شد", "سطح سیگنال خام: " + (stats.SignalLevel >= 0 ? stats.SignalLevel + " از ۷" : "نامشخص"));
        }
        else
        {
            // صفحه‌ی ورود گرفتیم؛ خودِ MCI را هنوز ندیده‌ایم ولی login.cgi را امتحان می‌کنیم
            diag.Add(true, "topicons.cgi", "بدون ورود، داده نداد (طبیعی است) — سراغ جریان لاگین می‌رویم");
        }

        if (user.Length == 0 || pass.Length == 0)
        {
            stats.LoginRequired = true;
            stats.Note = "برای RSRP/RSRQ/SINR/باند، نام کاربری و رمز صفحه‌ی مودم را در تنظیمات وارد کنید";
            sig.Note = stats.Note;
            sig.Source = "MCI (topicons)";
            diag.Summary = "مودم شناسایی شد" + (stats.SignalLevel >= 0 ? $" و سطح سیگنال {stats.SignalLevel} از ۷" : "") +
                           " — برای اعداد دقیق، نام کاربری و رمز را وارد کنید.";
            return (sig, stats);
        }

        // ── ورود ──
        var ctx = await AcquireAsync(host, port, user, pass, timeoutMs, ct, workingBase, diag);
        if (ctx == null)
        {
            stats.LoginRequired = true;
            stats.Note = MciNote.Length > 0 ? MciNote : "ورود به مودم ناموفق بود";
            sig.Note = stats.Note;
            sig.Source = "MCI (topicons)";
            diag.Summary = (stats.MciDetected ? "مودم MCI شناسایی شد" : "مودم" + (vendorHint.Length > 0 ? " (" + vendorHint + ")" : "")) +
                           " ولی ورود انجام نشد: " + stats.Note;
            return (sig, stats);
        }

        diag.Add(true, "ورود موفق", "توکن نشست دریافت شد");

        string b = ctx.Base;
        string pageRef = b + "/overview.html";   // مرورگر خود مودم هم Referer صفحهٔ وضعیت را می‌فرستد
        var wireless = SendAsync(ctx.Http, HttpMethod.Get, $"{b}/cgi-bin/wirelessstatus.cgi?Command=GetWireless", null, "", ct, referer: pageRef);
        var sysinfo = SendAsync(ctx.Http, HttpMethod.Get, $"{b}/cgi-bin/systeminfo.cgi?Command=GetSetting", null, "", ct, referer: pageRef);
        var throughput = SendAsync(ctx.Http, HttpMethod.Get, $"{b}/cgi-bin/throughput.cgi?Command=getThroughput", null, "", ct, referer: pageRef);
        var netstat = SendAsync(ctx.Http, HttpMethod.Get, $"{b}/cgi-bin/net_statistics.cgi?Command=getNetStat", null, "", ct, referer: pageRef);
        var pdn = SendAsync(ctx.Http, HttpMethod.Get, $"{b}/cgi-bin/pdn_info.cgi?Command=getPDNInfo", null, "", ct, referer: pageRef);
        var dhcp = SendAsync(ctx.Http, HttpMethod.Get, $"{b}/cgi-bin/dhcpcliinfo.cgi?Command=getDhcpList", null, "", ct, referer: pageRef);
        await Task.WhenAll(wireless, sysinfo, throughput, netstat, pdn, dhcp);

        var w = await wireless;
        if (w.ok && LooksLikeMciXml(w.body, "wireless"))
        {
            ParseMciWireless(w.body, sig, stats);
            stats.Readable = true;
            stats.MciDetected = true;
            stats.LoginRequired = false;
            diag.Add(true, "wirelessstatus.cgi", sig.SignalPct >= 0 ? $"سیگنال {sig.SignalPct}٪" : "پاسخ آمد ولی مقدار سیگنال NONE بود");
        }
        else
        {
            ResetMci();   // نشست دیگر معتبر نیست (یا پاسخ عوض شده) — دورهٔ بعد دوباره لاگین می‌کنیم
            if (w.ok && LooksLikeHtmlLogin(w.body))
                diag.Add(false, "wirelessstatus.cgi", "پاسخ، صفحهٔ ورود بود — نشست منقضی/نپذیرفته شده است");
            else
                diag.Add(false, "wirelessstatus.cgi", w.ok ? "پاسخ XML موردانتظار نبود (" + Describe(w.body) + ")" : "بدون پاسخ (" + w.err + ")");
            stats.Note = "پاسخ وضعیت سیگنال از مودم نیامد";
        }

        var si = await sysinfo;
        if (si.ok && LooksLikeMciXml(si.body, "sysinfo"))
        {
            ParseMciSysInfo(si.body, stats);
            if (stats.Model.Length > 0)
            {
                sig.Source = "MCI " + stats.Model + " API";
                diag.Add(true, "systeminfo.cgi", stats.Model + " · فرم‌ور " + (stats.Firmware.Length > 0 ? stats.Firmware : "؟"));
            }
            else diag.Add(true, "systeminfo.cgi", "خوانده شد");
        }
        else diag.Add(false, "systeminfo.cgi", si.ok ? "پاسخ XML نبود (" + Describe(si.body) + ")" : si.err);

        var th = await throughput;
        if (th.ok && LooksLikeMciXml(th.body, "netratelist"))
        {
            ParseMciThroughput(th.body, stats);
            if (!double.IsNaN(stats.DlRate))
                diag.Add(true, "throughput.cgi", $"سرعت لحظه‌ای: DL {stats.DlRate / 1024:0} KB/s");
        }

        var ns = await netstat;
        if (ns.ok && LooksLikeMciXml(ns.body, "total_month_"))
        {
            ParseMciNetStat(ns.body, stats);   // ← قبلاً گرفته می‌شد ولی هرگز پارس نمی‌شد
            if (!double.IsNaN(stats.MonthGb)) diag.Add(true, "net_statistics.cgi", $"مصرف ماه: {stats.MonthGb:0.##} GB");
        }

        var pd = await pdn;
        if (pd.ok && LooksLikeMciXml(pd.body, "pdn_info"))
        {
            ParseMciPdn(pd.body, stats);
            if (stats.WanIp.Length > 0) diag.Add(true, "pdn_info.cgi", "WAN: " + stats.WanIp);
        }

        var dh = await dhcp;
        if (dh.ok && LooksLikeMciXml(dh.body, "clilist"))
        {
            ParseMciDhcpList(dh.body, stats);
            if (stats.ConnectedDevices > 0) diag.Add(true, "dhcpcliinfo.cgi", stats.ConnectedDevices + " دستگاه متصل");
        }

        if (stats.Scheme == "http" && pass.Length > 0)
            stats.SecurityNote = "رمز روی HTTP (پورت ۸۰) فرستاده شد؛ اگر مودم HTTPS دارد پورت ۴۴۳ را تنظیم کنید";

        if (sig.SignalPct < 0 && sig.Bars >= 0) sig.SignalPct = sig.Bars * 20;
        if (sig.SignalPct < 0 && double.IsNaN(sig.Rsrp))
            sig.Note = "مودم پاسخ داد ولی مقدار سیگنال NONE بود (شاید آنتن/سیم‌کارت وصل نیست)";

        diag.Ok = stats.Readable;
        diag.Summary = sig.SignalPct >= 0
            ? $"سیگنال {sig.SignalPct}٪" + (double.IsNaN(sig.Rsrp) ? "" : $" · RSRP {sig.Rsrp:0} dBm") + " — همه‌چیز کار می‌کند"
            : "مودم پاسخ داد ولی مقدار سیگنال ناموجود بود";
        return (sig, stats);
    }

    /// <summary>
    /// وقتی آدرس داده‌شده مودم MCI نیست: صفحه را باز می‌کند، نام سازنده را حدس می‌زند،
    /// و آدرس‌های محتمل دیگر در همان شبکه را هم می‌گردد. برای این‌که کاربر حدس نزند.
    /// </summary>
    public static async Task IdentifyAsync(
        string host, int port, int timeoutMs, ModemDiagnostic diag, CancellationToken ct)
    {
        using var http = NewClient(new CookieContainer(), timeoutMs);
        string url = $"http://{host}:{port}/";

        var home = await SendAsync(http, HttpMethod.Get, url, null, "", ct);
        if (!home.ok)
        {
            diag.Add(false, "باز کردن صفحه‌ی خانه", home.err);
            return;
        }

        string title = System.Text.RegularExpressions.Regex.Match(home.body,
            @"<title[^>]*>([^<]{2,60})</title>",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase,
            TimeSpan.FromMilliseconds(250)) is { Success: true } tm ? tm.Groups[1].Value.Trim() : "";

        string vendor = VendorHint(home.body);
        diag.Add(true, "صفحه‌ی خانه باز شد",
            $"HTTP {home.code} · {home.body.Length} بایت" + (title.Length > 0 ? " · عنوان: " + title : ""));
        bool looksLteRouter = System.Text.RegularExpressions.Regex.IsMatch(home.body,
            @"(?i)4g|lte|td-?lte|router", System.Text.RegularExpressions.RegexOptions.None,
            TimeSpan.FromMilliseconds(250));

        if (vendor.Length > 0)
            diag.Add(true, "احتمال سازنده", vendor +
                (vendor.Contains("MCI")
                    ? (LooksLikeMciFamilyLogin(home.body)
                        ? " — خودِ مودم ۴G خانوادهٔ MCI است؛ APIهایش پشت ورود هستند"
                        : looksLteRouter
                            ? " — به‌نظر خودِ مودم ۴G/LTE است، ولی API استاندارد MCI را ندارد (فریم‌ور متفاوت)"
                            : " — ولی CGI آن جواب نداد؛ شاید آدرس اشتباه است")
                    : ""));
        else
            diag.Add(false, "سازنده ناشناخته", "هیچ نشانه‌ای از MCI/TP-Link/Huawei/ZTE… در صفحه نبود");

        if (LooksLikeMciFamilyLogin(home.body))
            diag.Add(true, "فریم‌ور خانوادهٔ MCI (ورود وب)",
                "همه‌ی APIهای این فریم‌ور پشت لاگین است — نام کاربری/رمز را در تنظیمات بگذارید و «تست اتصال مودم» را بزنید؛ کاوش با رمز هم جریان لاگین را امتحان می‌کند");

        // آدرس‌های محتمل دیگر در همان /24
        string? gw = DetectAdapter("")?.GatewayIp is { Length: > 0 } g ? g
                   : DetectAdapter()?.GatewayIp;
        if (string.IsNullOrEmpty(gw))
            gw = host;

        string sub = Subnet24(gw);
        // آدرس پیش‌فرض MCI LT643 اول، بعد گیت‌وی واقعی، بعد میزبان‌های رایج همان /24
        var candidates = new[] { "192.168.0.1", "192.168.1.1", gw, $"{sub}1", $"{sub}254", "192.168.8.1", "192.168.100.1" }
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct()
            .Where(x => x != host)
            .Take(7)
            .ToArray();

        var found = new List<string>();
        foreach (var cand in candidates)
        {
            if (ct.IsCancellationRequested) break;
            var t = await SendAsync(http, HttpMethod.Get,
                $"http://{cand}/cgi-bin/topicons.cgi?Command=getTopIcons", null, "", ct);
            if (t.ok && LooksLikeMciXml(t.body, "topIcons"))
            {
                found.Add(cand);
                diag.Add(true, "مودم MCI پیدا شد", cand + " ← این آدرس را در «آدرس مودم» بگذارید");
                continue;
            }
            var h = await SendAsync(http, HttpMethod.Get, $"http://{cand}/", null, "", ct);
            if (h.ok && (h.code == 200 || h.code is 401 or 403))
            {
                string v = VendorHint(h.body);
                diag.Add(true, "دستگاه دیگری پاسخ داد",
                    cand + $" (HTTP {h.code}" + (v.Length > 0 ? ", " + v : "") + ") — مودم MCI نیست");
            }
        }

        if (found.Count == 0)
            diag.Add(false, "هیچ MCI بدون رمز در آدرس‌های نزدیک پیدا نشد",
                LooksLikeMciFamilyLogin(home.body)
                    ? "خودِ همین آدرس مودم خانوادهٔ MCI است — رمز پنل را در تنظیمات بگذارید و «تست اتصال مودم» را بزنید"
                    : "اگر خودِ همین آدرس مودم است (عنوان «4G LTE WiFi Router»)، فریم‌ورش API MCI ندارد — دکمهٔ «کاوش مودم» را بزنید");
    }

    /// <summary>
    /// «کاوش مودم»: آدرس را می‌شناسد و endpointهای شناخته‌شده را امتحان می‌کند.
    /// برای وقتی که فریم‌ور با MCI LT643 استاندارد فرق دارد.
    /// </summary>
    public static async Task<ModemDiagnostic> ProbeModemAsync(
        string host, int port, bool httpsFirst, int timeoutMs, CancellationToken ct = default,
        string user = "", string pass = "")
    {
        var diag = new ModemDiagnostic();
        if (string.IsNullOrWhiteSpace(host))
        {
            diag.Add(false, "آدرس خالی است", "مثلاً 192.168.1.1");
            diag.Summary = "آدرس مودم وارد نشده.";
            return diag;
        }
        ResetMci();
        try
        {
            await IdentifyAsync(host.Trim(), port, timeoutMs, diag, ct);
            diag.Add("— کاوش endpointهای API —");
            await ProbeEndpointsAsync(host.Trim(), port, httpsFirst, diag, ct, user, pass);
            diag.Ok = diag.Lines.Any(l => l.Contains("★"));
            bool loginFailed = diag.Lines.Any(l => l.Contains("همان صفحهٔ ورود") || l.Contains("بدون ورود، کاوش معنی ندارد"));
            diag.Summary = diag.Ok
                ? "پیدا شد! endpointهای سیگنال جواب می‌دهند (خطوط ★) — حالا «تست اتصال مودم» را بزنید تا پایش شروع شود"
                : loginFailed
                    ? "ورود به پنل انجام نشد، پس کاوش بی‌معنی است. رمز پنل مودم را در تنظیمات بگذارید و دوباره بزنید"
                    : "هیچ مسیری داده‌ی سیگنال نداد؛ اگر پنل مودم را در مرورگر باز کردید، آدرس صفحهٔ وضعیت را بفرستید";
        }
        catch (Exception ex)
        {
            diag.Add(false, "خطا", ex.GetType().Name + ": " + ex.Message);
            diag.Summary = "کاوش با خطا تمام شد: " + ex.GetType().Name;
        }
        return diag;
    }

    /// <summary>تست مستقل اتصال مودم برای دکمه‌ی تنظیمات — با آدرس و رمزِ همان لحظه‌ی فرم (دور زدن کش)</summary>
    public static async Task<ModemDiagnostic> TestModemAsync(
        string host, int port, string user, string pass, bool httpsFirst, int timeoutMs, CancellationToken ct = default)
    {
        ResetMci();
        var diag = new ModemDiagnostic();
        if (string.IsNullOrWhiteSpace(host))
        {
            diag.Add(false, "آدرس مودم خالی است", "مثلاً 192.168.0.1 را وارد کنید");
            diag.Summary = "آدرس مودم وارد نشده.";
            return diag;
        }
        try
        {
            var r = await ReadMciCoreAsync(host.Trim(), port, user, pass, timeoutMs, ct, httpsFirst, diag);
            if (r == null)
            {
                diag.Summary = "پاسخ MCI نبود — مودم احتمالاً از خانوادهٔ MCI LT643 نیست. " +
                               "در این حالت از مسیر عمومی (صفحه‌ی مودم) استفاده می‌شود.";
                return diag;
            }
            var (sig, stats) = r.Value;
            if (!stats.MciDetected)
            {
                diag.Add("— بررسی این‌که چه دستگاهی روی این آدرس است —");
                try { await IdentifyAsync(host.Trim(), port, timeoutMs, diag, ct); }
                catch (Exception ex) { diag.Add(false, "شناسایی دستگاه", ex.GetType().Name); }
            }
            if (diag.Summary.Length == 0 || !diag.Ok)
            {
                if (sig.SignalPct >= 0)
                    diag.Summary = $"سیگنال {sig.SignalPct}٪" + (double.IsNaN(sig.Rsrp) ? "" : $" · RSRP {sig.Rsrp:0} dBm");
                else if (stats.Note.Length > 0) diag.Summary = stats.Note;
            }
            return diag.Summary.Length > 0 ? diag : new ModemDiagnostic { Summary = "پاسخ گرفتیم ولی داده‌ی سیگنال نبود." };
        }
        catch (Exception ex)
        {
            diag.Add(false, "خطای غیرمنتظره", ex.GetType().Name + ": " + ex.Message);
            diag.Summary = "خطا در تست: " + ex.GetType().Name;
            return diag;
        }
    }
}
