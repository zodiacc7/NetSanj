using System.Text.RegularExpressions;

namespace NetSanj;

// ───────────────────────────── استاندارد NMP-1: اعتبارسنج معنایی پروفایل (بند ۴ گزارش بازبینی) ─────────────────────────────
// JSON Schema فقط ساختار را می‌سنجد؛ این کلاس منطق و ارتباط اجزا را بررسی می‌کند و خطا را با
// «نام پروفایل + مسیر JSON + دلیل (fa/en)» برمی‌گرداند. هیچ وابستگی به WPF/Lang ندارد.

public sealed class ProfileValidationError
{
    public string ProfileId { get; set; } = "";
    public string Path { get; set; } = "";
    public string Fa { get; set; } = "";
    public string En { get; set; } = "";
    /// <summary>هشدار پروفایل را رد نمی‌کند؛ خطا نمی‌گذارد پروفایل استفاده شود</summary>
    public bool IsWarning { get; set; }
    public override string ToString() => $"{ProfileId} @ {Path}: {Fa}";
}

public static class ModemProfileValidator
{
    public static readonly string[] Technologies = { "adsl", "vdsl", "ftth", "cable", "lte", "5g", "ethernet", "other" };
    public static readonly string[] Transports = { "http", "ssh", "telnet", "snmp", "upnp" };
    public static readonly string[] Styles = { "cgi-xml", "huawei-xml", "zte-goform", "rest-json", "form-html", "html-scrape" };
    public static readonly string[] AuthMethods = { "none", "basic", "digest", "form-session", "token-header", "ssh-password", "snmp-community" };
    public static readonly string[] CanonicalCommands = { "info", "signal", "usage", "devices", "wan", "reboot" };
    public static readonly string[] CapabilityKeys = { "signal", "usage", "devices", "wan", "uptime", "reboot" };
    public static readonly string[] MetricNames =
    {
        "rsrp", "rsrq", "sinr", "rssi",
        "snrMarginDown", "snrMarginUp", "attenuationDown", "attenuationUp",
        "opticalRxPower", "opticalTxPower",
        "downstreamPower", "upstreamPower", "snrDown",
        "linkRateMbps"
    };
    /// <summary>نگاشت هر قابلیت فعال به فرمان لازم (بند ۳.۵ — uptime از فرمان info می‌آید)</summary>
    private static readonly Dictionary<string, string> CapabilityCommandMap = new()
    {
        ["signal"] = "signal", ["usage"] = "usage", ["devices"] = "devices",
        ["wan"] = "wan", ["uptime"] = "info", ["reboot"] = "reboot"
    };

    private static readonly Regex IdRx = new("^[a-z0-9][a-z0-9-]{1,63}$", RegexOptions.Compiled);
    private static readonly Regex StepIdRx = new("^[a-zA-Z][a-zA-Z0-9]{0,31}$", RegexOptions.Compiled);
    private static readonly Regex ErrorKeyRx = new("^[a-zA-Z][a-zA-Z0-9]{0,63}$", RegexOptions.Compiled);
    private static readonly Regex FieldKeyRx = new("^[a-zA-Z][a-zA-Z0-9]{0,31}$", RegexOptions.Compiled);
    private static readonly Regex ProfileVersionRx = new("^[0-9]+\\.[0-9]+\\.[0-9]+$", RegexOptions.Compiled);

    public static bool HasErrors(IEnumerable<ProfileValidationError> errors) =>
        errors.Any(e => !e.IsWarning);

    /// <summary>اعتبارسنجی کامل — فهرست خطاها/هشدارها (خالی = سالم). هرگز استثنا پرتاب نمی‌کند.</summary>
    public static List<ProfileValidationError> Validate(ModemProfile? p)
    {
        var list = new List<ProfileValidationError>();
        if (p == null)
        {
            Add(list, "", "(root)", "پروفایل خالی یا JSON نامعتبر است", "Profile is empty or JSON is invalid");
            return list;
        }
        string pid = p.Id ?? "(بدون id)";

        // ── ۱) شناسه، برچسب، نسخه‌گذاری (بند ۳.۸) ──
        if (p.Format != "netsanj.modem-profile")
            Add(list, pid, "format", "قالب باید دقیقاً netsanj.modem-profile باشد", "format must be exactly 'netsanj.modem-profile'");
        if (p.FormatVersion != 1)
            Add(list, pid, "formatVersion",
                $"نسخه‌ی قالب {p.FormatVersion} پشتیبانی نمی‌شود (نسخه‌ی ۱) — پروفایل رد می‌شود",
                $"formatVersion {p.FormatVersion} is not supported (version 1) — profile rejected");
        if (string.IsNullOrWhiteSpace(p.Id) || !IdRx.IsMatch(p.Id))
            Add(list, pid, "id", "شناسه باید با حروف کوچک/عدد شروع شود و فقط شامل a-z، 0-9 و خط تیره باشد (۲ تا ۶۴ نویسه)",
                "id must start with lowercase letters/digits and contain only a-z, 0-9, hyphens (2-64 chars)");
        if (!string.IsNullOrWhiteSpace(p.ProfileVersion) && !ProfileVersionRx.IsMatch(p.ProfileVersion))
            Add(list, pid, "profileVersion", "نسخه‌ی پروفایل باید به شکل x.y.z باشد", "profileVersion must look like x.y.z");
        CheckBilingual(list, pid, "label", p.Label, required: true);
        CheckBilingual(list, pid, "notes", p.Notes, required: false);

        // ── ۲) فناوری دسترسی ──
        if (p.Technology == null || !Technologies.Contains(p.Technology))
            Add(list, pid, "technology", $"فناوری باید یکی از {string.Join("/", Technologies)} باشد",
                $"technology must be one of {string.Join("/", Technologies)}");

        // ── ۳) اتصال و سازگاری transport/style/tls (بند ۴.۱۱) ──
        var conn = p.Connection;
        if (conn == null)
        {
            Add(list, pid, "connection", "بلوک connection اجباری است", "connection block is required");
        }
        else
        {
            if (conn.Transport == null || !Transports.Contains(conn.Transport))
                Add(list, pid, "connection.transport", $"حمل باید یکی از {string.Join("/", Transports)} باشد",
                    $"transport must be one of {string.Join("/", Transports)}");
            if (conn.Style != null)
            {
                if (!Styles.Contains(conn.Style))
                    Add(list, pid, "connection.style", $"سبک باید یکی از {string.Join("/", Styles)} باشد",
                        $"style must be one of {string.Join("/", Styles)}");
                else if (conn.Transport != "http")
                    Add(list, pid, "connection.style", "style فقط برای حمل http معنا دارد", "style is only meaningful for the http transport");
            }
            if (conn.Tls != null && conn.Transport != "http")
                Add(list, pid, "connection.tls", "تنظیمات tls فقط برای حمل http معنا دارد", "tls settings are only meaningful for the http transport");
            if (conn.Tls?.Mode != null && conn.Tls.Mode is not ("off" or "prefer" or "require"))
                Add(list, pid, "connection.tls.mode", "حالت tls باید off/prefer/require باشد", "tls.mode must be off/prefer/require");
            if (conn.DefaultPort is int port)
            {
                if (port < 1 || port > 65535)
                    Add(list, pid, "connection.defaultPort", "پورت باید بین ۱ و ۶۵۵۳۵ باشد", "port must be between 1 and 65535");
                else if (!ModemTargetPolicy.IsAllowedPort(port))
                    Add(list, pid, "connection.defaultPort",
                        $"پورت {port} در فهرست پورت‌های مجاز مدیریت مودم نیست ({string.Join("، ", ModemTargetPolicy.AllowedPorts)} — بند ۳.۲)",
                        $"port {port} is not in the allowed modem management ports ({string.Join(", ", ModemTargetPolicy.AllowedPorts)})");
            }
            if (conn.DefaultHosts != null)
            {
                var seenHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var h in conn.DefaultHosts)
                    if (!seenHosts.Add(h ?? ""))
                        Add(list, pid, "connection.defaultHosts", $"میزبان «{h}» تکراری است", $"duplicate default host '{h}'", warning: true);
            }
            if (conn.TimeoutMs is int t && (t < 500 || t > 30000))
                Add(list, pid, "connection.timeoutMs", "timeoutMs باید بین ۵۰۰ و ۳۰۰۰۰ باشد", "timeoutMs must be between 500 and 30000");
            if (conn.Transport == "snmp" && conn.SnmpVersion is not ("2c" or "3"))
                Add(list, pid, "connection.snmpVersion", "برای حمل snmp، snmpVersion باید 2c یا 3 باشد", "for the snmp transport, snmpVersion must be 2c or 3");
            if (conn.Transport is "ssh" or "telnet" && !string.IsNullOrEmpty(conn.PromptRegex))
                CheckRegex(list, pid, "connection.promptRegex", conn.PromptRegex);
            if (conn.DefaultHeaders != null)
                foreach (var kv in conn.DefaultHeaders)
                {
                    if (!Regex.IsMatch(kv.Key, "^[A-Za-z0-9_-]{1,64}$"))
                        Add(list, pid, $"connection.defaultHeaders.{kv.Key}", "نام هدر نامعتبر است", "invalid header name");
                    if (HasCrLf(kv.Value))
                        Add(list, pid, $"connection.defaultHeaders.{kv.Key}", "مقدار هدر نباید CR/LF داشته باشد (Header Injection)",
                            "header value must not contain CR/LF (header injection)");
                    if (kv.Value?.Contains("://", StringComparison.Ordinal) == true)
                        Add(list, pid, $"connection.defaultHeaders.{kv.Key}", "آدرس مطلق در هدر پیش‌فرض مجاز نیست",
                            "absolute URLs are not allowed in default headers");
                }
            if (conn.DefaultHosts != null)
                for (int i = 0; i < conn.DefaultHosts.Count; i++)
                {
                    string h = conn.DefaultHosts[i] ?? "";
                    if (!ModemTargetPolicy.IsAllowedHostString(h))
                        Add(list, pid, $"connection.defaultHosts[{i}]",
                            $"میزبان «{h}» مجاز نیست — فقط نشانی خصوصی/لینک‌لوکال یا نام محلی تک‌بخشی (سیاست مقصد شبکه، بند ۳.۲)",
                            $"host '{h}' is not allowed — private/link-local addresses or single-label local names only (network destination policy)");
                }
        }

        // ── ۴) بلوک match (تشخیص خودکار) ──
        if (p.Match != null)
        {
            if (p.Match.Priority is < 0 or > 100)
                Add(list, pid, "match.priority", "اولویت باید بین ۰ و ۱۰۰ باشد", "priority must be between 0 and 100");
            if (p.Match.Probes != null)
                for (int i = 0; i < p.Match.Probes.Count; i++)
                    CheckProbe(list, pid, $"match.probes[{i}]", p.Match.Probes[i]);
            if (p.Match.ExcludeIf != null)
                for (int i = 0; i < p.Match.ExcludeIf.Count; i++)
                {
                    if (p.Match.ExcludeIf[i]?.Http == null)
                        Add(list, pid, $"match.excludeIf[{i}]", "هر excludeIf باید http داشته باشد", "each excludeIf entry must have an http probe");
                    else
                        CheckHttpProbe(list, pid, $"match.excludeIf[{i}].http", p.Match.ExcludeIf[i]!.Http!);
                }
        }

        // ── ۵) ورود و نشست (بندهای ۳.۱، ۳.۳، ۳.۴) ──
        var auth = p.Auth;
        if (auth == null)
        {
            Add(list, pid, "auth", "بلوک auth اجباری است (method: none هم معتبر است)", "auth block is required (method: none is valid)");
        }
        else
        {
            if (auth.Method == null || !AuthMethods.Contains(auth.Method))
                Add(list, pid, "auth.method", $"روش ورود باید یکی از {string.Join("/", AuthMethods)} باشد",
                    $"auth.method must be one of {string.Join("/", AuthMethods)}");
            bool needsLogin = auth.Method is "form-session" or "token-header";
            if (needsLogin && (auth.Login?.Steps == null || auth.Login.Steps.Count == 0))
                Add(list, pid, "auth.login", $"برای روش {auth.Method} بلوک login با مراحل اجباری است",
                    $"auth.login with steps is required for method {auth.Method}");
            if (auth.SensitiveVars != null)
            {
                var seenSv = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < auth.SensitiveVars.Count; i++)
                {
                    string sv = auth.SensitiveVars[i] ?? "";
                    if (!StepIdRx.IsMatch(sv))
                        Add(list, pid, $"auth.sensitiveVars[{i}]", "نام متغیر حساس نامعتبر است", "invalid sensitive variable name");
                    else if (!seenSv.Add(sv))
                        Add(list, pid, $"auth.sensitiveVars[{i}]", $"نام «{sv}» تکراری است", $"duplicate sensitive variable name '{sv}'");
                }
            }
            if (auth.Credentials?.Transform is string tr && tr is not ("none" or "base64" or "sha256-base64"))
                Add(list, pid, "auth.credentials.transform", "تبدیل رمز باید none/base64/sha256-base64 باشد",
                    "credentials.transform must be none/base64/sha256-base64");
            CheckBilingual(list, pid, "auth.credentials.usernameHint", auth.Credentials?.UsernameHint, required: false);
            CheckBilingual(list, pid, "auth.credentials.passwordHint", auth.Credentials?.PasswordHint, required: false);
            if (auth.Lockout != null)
            {
                if (auth.Lockout.MaxFailures is < 1 or > 10)
                    Add(list, pid, "auth.lockout.maxFailures", "maxFailures باید ۱ تا ۱۰ باشد", "maxFailures must be 1-10");
                if (auth.Lockout.LockMinutes is < 1 or > 60)
                    Add(list, pid, "auth.lockout.lockMinutes", "lockMinutes باید ۱ تا ۶۰ باشد", "lockMinutes must be 1-60");
                CheckBilingual(list, pid, "auth.lockout.note", auth.Lockout.Note, required: false);
            }
            if (auth.Session != null)
            {
                if (auth.Session.Type is string st && st is not ("none" or "cookie" or "header" or "cookie+header"))
                    Add(list, pid, "auth.session.type", "نوع نشست باید none/cookie/header/cookie+header باشد",
                        "session.type must be none/cookie/header/cookie+header");
                if (auth.Session.TtlMinutes is int ttl && (ttl < 1 || ttl > 120))
                    Add(list, pid, "auth.session.ttlMinutes", "ttlMinutes باید ۱ تا ۱۲۰ باشد", "ttlMinutes must be 1-120");
                if (auth.Session.Headers != null)
                    foreach (var kv in auth.Session.Headers)
                        if (HasCrLf(kv.Value))
                            Add(list, pid, $"auth.session.headers.{kv.Key}", "مقدار هدر نشست نباید CR/LF داشته باشد",
                                "session header value must not contain CR/LF");
            }
            if (auth.Login != null)
                CheckLogin(list, pid, auth.Login);
        }

        // ── ۶) سازگاری قابلیت‌ها و فرمان‌ها (بند ۳.۵) ──
        var cmds = p.Commands ?? new Dictionary<string, CommandSpec>();
        foreach (var name in cmds.Keys)
            if (!CanonicalCommands.Contains(name))
                Add(list, pid, $"commands.{name}",
                    $"فرمان «{name}» در نسخه‌ی ۱ استاندارد تعریف نشده است (فقط {string.Join("/", CanonicalCommands)})",
                    $"command '{name}' is not defined in version 1 of the standard (only {string.Join("/", CanonicalCommands)})");
        if (p.Capabilities != null)
        {
            foreach (var kv in p.Capabilities)
            {
                if (!CapabilityKeys.Contains(kv.Key))
                {
                    Add(list, pid, $"capabilities.{kv.Key}",
                        $"قابلیت «{kv.Key}» ناشناخته است (فقط {string.Join("/", CapabilityKeys)})",
                        $"unknown capability '{kv.Key}' (only {string.Join("/", CapabilityKeys)})", warning: true);
                    continue;
                }
                string needed = CapabilityCommandMap[kv.Key];
                bool commandExists = cmds.ContainsKey(needed);
                if (kv.Value && !commandExists)
                    Add(list, pid, $"capabilities.{kv.Key}",
                        $"قابلیت «{kv.Key}» فعال است ولی فرمان «{needed}» تعریف نشده است — قابلیت بدون فرمان معتبر نمی‌تواند فعال باشد",
                        $"capability '{kv.Key}' is enabled but command '{needed}' is missing — an enabled capability requires its command");
                if (!kv.Value && commandExists)
                    Add(list, pid, $"commands.{needed}",
                        $"فرمان «{needed}» تعریف شده ولی قابلیت «{kv.Key}» غیرفعال است — در رابط کاربری فعال نمایش داده نمی‌شود",
                        $"command '{needed}' is defined but capability '{kv.Key}' is disabled — it will not be shown as an active capability",
                        warning: true);
            }
        }

        // ── ۷) بررسی تک‌تک فرمان‌ها + سیاست فرمان خطرناک (بندهای ۴.۶، ۵) ──
        bool rebootPresent = cmds.ContainsKey("reboot");
        foreach (var kv in cmds)
            CheckCommand(list, pid, $"commands.{kv.Key}", kv.Key, kv.Value, conn?.Transport ?? "http");

        if (rebootPresent)
        {
            var rb = cmds["reboot"];
            if (rb == null)
            {
                Add(list, pid, "commands.reboot", "فرمان reboot خالی است", "reboot command is empty");
                return list;
            }
            // فرمان reboot ذاتاً خطرناک است — حتی اگر dangerous قید نشده باشد (بند ۵ گزارش)
            if (!rb.Dangerous)
                Add(list, pid, "commands.reboot.dangerous", "فرمان reboot باید dangerous: true داشته باشد",
                    "the reboot command must declare dangerous: true");
            var policy = p.Safety?.CommandPolicy;
            if (policy == null || !policy.TryGetValue("reboot", out var rbPolicy) || rbPolicy == null || !rbPolicy.RequireConfirm)
                Add(list, pid, "safety.commandPolicy.reboot",
                    "برای فرمان خطرناک reboot سیاست امنیتی با requireConfirm: true اجباری است — فرمان خطرناک بدون سیاست معتبر قابل اجرا نیست",
                    "dangerous command reboot requires a safety policy with requireConfirm: true — a dangerous command without a valid policy must not run");
            if (p.Safety?.ForbiddenRequestPatterns == null || p.Safety.ForbiddenRequestPatterns.Count == 0 ||
                !p.Safety.ForbiddenRequestPatterns.Any(x =>
                    x.Contains("restore", StringComparison.OrdinalIgnoreCase) || x.Contains("factory", StringComparison.OrdinalIgnoreCase)))
                Add(list, pid, "safety.forbiddenRequestPatterns",
                    "وقتی فرمان reboot تعریف شده، فهرست ممنوعه باید دست‌کم یک الگوی بازنشانی کارخانه (RestoreDefault/FactoryReset) داشته باشد",
                    "when a reboot command is defined, the forbidden list must contain at least one factory-reset pattern (RestoreDefault/FactoryReset)");
            else
                foreach (var pattern in p.Safety.ForbiddenRequestPatterns)
                {
                    if (string.IsNullOrWhiteSpace(pattern) || pattern.Length > 64)
                    {
                        Add(list, pid, "safety.forbiddenRequestPatterns", "الگوی ممنوعه باید غیرخالی و حداکثر ۶۴ نویسه باشد",
                            "forbidden pattern must be non-empty and at most 64 chars");
                        continue;
                    }
                    // الگوی ممنوعه نباید داخل درخواست هیچ فرمانی باشد (پروفایل نمی‌تواند فرمان ممنوعه را قاچاق کند)
                    foreach (var ckvc in cmds)
                        if (RequestContains(ckvc.Value, pattern))
                            Add(list, pid, $"commands.{ckvc.Key}.request",
                                $"درخواست فرمان «{ckvc.Key}» شامل الگوی ممنوعه «{pattern}» است — هرگز ارسال نمی‌شود",
                                $"command '{ckvc.Key}' request contains the forbidden pattern '{pattern}' — it must never be sent");
                }
        }

        // ── ۸) متریک‌ها (بند ۳.۶) ──
        if (p.Metrics != null)
            foreach (var kv in p.Metrics)
                CheckMetric(list, pid, $"metrics.{kv.Key}", kv.Key, kv.Value);

        // ── ۹) خطاها و رابط (بندهای ۴ و ۳.۹) ──
        if (p.Errors != null)
            foreach (var kv in p.Errors)
            {
                if (!ErrorKeyRx.IsMatch(kv.Key))
                    Add(list, pid, $"errors.{kv.Key}", "کلید خطا نامعتبر است", "invalid error key");
                CheckBilingual(list, pid, $"errors.{kv.Key}", kv.Value, required: true);
            }
        if (p.Ui != null)
        {
            CheckBilingual(list, pid, "ui.notes", p.Ui.Notes, required: false);
            if (p.Ui.SettingsFields != null)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < p.Ui.SettingsFields.Count; i++)
                {
                    var f = p.Ui.SettingsFields[i];
                    string path = $"ui.settingsFields[{i}]";
                    if (f == null) { Add(list, pid, path, "فیلد خالی است", "empty field"); continue; }
                    if (f.Key == null || !FieldKeyRx.IsMatch(f.Key))
                        Add(list, pid, path + ".key", "کلید فیلد نامعتبر است", "invalid field key");
                    else if (!seen.Add(f.Key))
                        Add(list, pid, path + ".key", $"کلید «{f.Key}» تکراری است", $"duplicate field key '{f.Key}'");
                    if (f.Type is not ("text" or "number" or "bool"))
                        Add(list, pid, path + ".type", "نوع فیلد باید text/number/bool باشد", "field type must be text/number/bool");
                    CheckBilingual(list, pid, path + ".label", f.Label, required: true);
                    CheckBilingual(list, pid, path + ".hint", f.Hint, required: false);
                }
            }
        }
        return list;
    }

    // ───────────── کمکی‌ها ─────────────

    private static void Add(List<ProfileValidationError> list, string pid, string path, string fa, string en, bool warning = false) =>
        list.Add(new ProfileValidationError { ProfileId = pid, Path = path, Fa = fa, En = en, IsWarning = warning });

    private static bool HasCrLf(string? s) => s != null && (s.Contains('\r') || s.Contains('\n'));

    private static void CheckBilingual(List<ProfileValidationError> list, string pid, string path, BilingualText? t, bool required)
    {
        if (t == null)
        {
            if (required) Add(list, pid, path, "متن دوزبانه (fa/en) اجباری است", "bilingual text (fa/en) is required");
            return;
        }
        bool faEmpty = string.IsNullOrWhiteSpace(t.Fa);
        bool enEmpty = string.IsNullOrWhiteSpace(t.En);
        if (required && (faEmpty || enEmpty))
            Add(list, pid, path, "هر دو متن fa و en باید غیرخالی باشند", "both fa and en texts must be non-empty");
        if (t.Fa is { Length: > 600 } || t.En is { Length: > 600 })
            Add(list, pid, path, "متن دوزبانه حداکثر ۶۰۰ نویسه است", "bilingual text is limited to 600 characters");
    }

    private static void CheckRegex(List<ProfileValidationError> list, string pid, string path, string pattern)
    {
        if (pattern.Length > 200)
        {
            Add(list, pid, path, "الگو حداکثر ۲۰۰ نویسه است", "pattern is limited to 200 characters");
            return;
        }
        try { _ = new Regex(pattern, RegexOptions.None, TimeSpan.FromMilliseconds(100)); }
        catch (ArgumentException) { Add(list, pid, path, "الگوی regex نامعتبر است", "invalid regex pattern"); }
    }

    private static void CheckProbe(List<ProfileValidationError> list, string pid, string path, ProbeSpec? probe)
    {
        if (probe == null) { Add(list, pid, path, "پروب خالی است", "empty probe"); return; }
        if (probe.Confidence is not ("strong" or "medium" or "weak"))
            Add(list, pid, path + ".confidence", "درجه‌ی اطمینان باید strong/medium/weak باشد", "confidence must be strong/medium/weak");
        int kinds = (probe.Http != null ? 1 : 0) + (probe.Upnp != null ? 1 : 0) + (probe.Snmp != null ? 1 : 0) +
                    (probe.GatewayHint is { Count: > 0 } ? 1 : 0);
        if (kinds == 0)
            Add(list, pid, path, "پروب باید دست‌کم یک اثرانگشت (http/upnp/snmp/gatewayHint) داشته باشد",
                "probe must have at least one fingerprint (http/upnp/snmp/gatewayHint)");
        if (probe.Http != null) CheckHttpProbe(list, pid, path + ".http", probe.Http);
        if (probe.Upnp != null && probe.Upnp.DeviceTypeContains == null && probe.Upnp.ManufacturerContains == null &&
            probe.Upnp.ModelNameContains == null)
            Add(list, pid, path + ".upnp", "پروب upnp باید دست‌کم یک فیلد تطبیق داشته باشد", "upnp probe needs at least one match field");
        if (probe.Snmp != null)
        {
            if (string.IsNullOrWhiteSpace(probe.Snmp.SysObjectIDPrefix) || !Regex.IsMatch(probe.Snmp.SysObjectIDPrefix, "^\\.?[0-9.]+$"))
                Add(list, pid, path + ".snmp.sysObjectIDPrefix", "پیشوند sysObjectID نامعتبر است", "invalid sysObjectID prefix");
        }
        if (probe.GatewayHint != null)
            for (int i = 0; i < probe.GatewayHint.Count; i++)
                if (!ModemTargetPolicy.IsAllowedHostString(probe.GatewayHint[i] ?? ""))
                    Add(list, pid, $"{path}.gatewayHint[{i}]",
                        "نشانی راهنمای گیت‌وی باید خصوصی/لینک‌لوکال باشد", "gateway hint must be a private/link-local address");
    }

    private static void CheckHttpProbe(List<ProfileValidationError> list, string pid, string path, HttpProbeSpec probe)
    {
        if (string.IsNullOrEmpty(probe.Path) || !probe.Path.StartsWith('/'))
            Add(list, pid, path + ".path", "مسیر پروب باید با / شروع شود", "probe path must start with /");
        if (probe.Method != null && probe.Method is not ("GET" or "HEAD" or "POST"))
            Add(list, pid, path + ".method", "روش پروب باید GET/HEAD/POST باشد", "probe method must be GET/HEAD/POST");
        if (probe.Expect != null)
        {
            if (probe.Expect.BodyRegex != null) CheckRegex(list, pid, path + ".expect.bodyRegex", probe.Expect.BodyRegex);
            if (probe.Expect.Status is int st && (st < 100 || st > 599))
                Add(list, pid, path + ".expect.status", "کد وضعیت باید ۱۰۰ تا ۵۹۹ باشد", "status must be 100-599");
        }
    }

    // ───────────── ورود (بندهای ۳.۱، ۳.۳، ۳.۴) ─────────────

    private static void CheckLogin(List<ProfileValidationError> list, string pid, LoginSpec login)
    {
        if (login.TotalTimeoutMs is int total && (total < 1000 || total > 120000))
            Add(list, pid, "auth.login.totalTimeoutMs", "totalTimeoutMs باید ۱۰۰۰ تا ۱۲۰۰۰۰ باشد",
                "totalTimeoutMs must be between 1000 and 120000");
        var steps = login.Steps ?? new List<LoginStep>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var reservedVars = new HashSet<string>(StringComparer.Ordinal) { "username", "password", "base", "host", "port" };
        var extractedSoFar = new HashSet<string>(reservedVars, StringComparer.Ordinal);
        var definedExtracts = new HashSet<string>(StringComparer.Ordinal);   // ۳.۷: برای تشخیص بازتعریف
        for (int i = 0; i < steps.Count; i++)
        {
            var s = steps[i];
            string path = $"auth.login.steps[{i}]";
            if (s == null) { Add(list, pid, path, "مرحله‌ی خالی", "empty step"); continue; }
            if (s.Id == null || !StepIdRx.IsMatch(s.Id))
                Add(list, pid, path + ".id", "شناسه‌ی مرحله نامعتبر است", "invalid step id");
            else if (!ids.Add(s.Id))
                Add(list, pid, path + ".id", $"شناسه‌ی مرحله «{s.Id}» تکراری است — شناسه‌ها باید یکتا باشند (بند ۳.۴)",
                    $"duplicate step id '{s.Id}' — step ids must be unique");
            if (s.TimeoutMs is int t && (t < 100 || t > 15000))
                Add(list, pid, path + ".timeoutMs", "timeoutMs مرحله باید ۱۰۰ تا ۱۵۰۰۰ باشد", "step timeoutMs must be 100-15000");
            if (s.Request == null)
                Add(list, pid, path + ".request", "مرحله باید درخواست داشته باشد", "step must have a request");
            else
                CheckStepRequest(list, pid, path + ".request", s.Request, extractedSoFar);

            // استخراج‌ها — ساختار دقیق هر روش (بند ۳.۳)
            if (s.Extract != null)
            {
                foreach (var kv in s.Extract)
                {
                    string ep = $"{path}.extract.{kv.Key}";
                    if (!StepIdRx.IsMatch(kv.Key))
                        Add(list, pid, ep, "نام متغیر استخراج‌شده نامعتبر است", "invalid extracted variable name");
                    else if (reservedVars.Contains(kv.Key))
                        Add(list, pid, ep,
                            $"نام «{kv.Key}» رزروشده است (username/password/base/host/port) — استخراج روی آن رفتار را مبهم می‌کند (گزارش ۳.۷)",
                            $"'{kv.Key}' is reserved (username/password/base/host/port) — extracting into it is ambiguous");
                    else if (!definedExtracts.Add(kv.Key))
                        Add(list, pid, ep,
                            $"متغیر «{kv.Key}» پیش‌تر استخراج شده است — بازتعریف متغیر استخراج‌شده ممنوع (رفتار بازتعریف باید روشن باشد؛ گزارش ۳.۷)",
                            $"variable '{kv.Key}' was already extracted — redefining an extracted variable is forbidden (explicit redefinition rule)");
                    CheckExtract(list, pid, ep, kv.Value);
                }
            }
            // شاخه‌ها — ارجاع‌ها معتبر، retry سقف‌دار (بند ۳.۴)
            if (s.Branches != null)
                for (int b = 0; b < s.Branches.Count; b++)
                {
                    var br = s.Branches[b];
                    string bp = $"{path}.branches[{b}]";
                    if (br?.When == null || string.IsNullOrWhiteSpace(br.When.Var))
                        Add(list, pid, bp + ".when.var", "شرط شاخه باید متغیر داشته باشد", "branch condition must reference a variable");
                    else if (!extractedSoFar.Contains(br.When.Var) && !(s.Extract?.ContainsKey(br.When.Var) ?? false))
                        Add(list, pid, bp + ".when.var",
                            $"متغیر «{br.When.Var}» پیش از استفاده تعریف/استخراج نشده است (بند ۳.۴)",
                            $"variable '{br.When.Var}' is used before being defined/extracted");
                    if (br == null) continue;
                    if (br.DelayMs is int d && (d < 0 || d > 10000))
                        Add(list, pid, bp + ".delayMs", "delayMs باید ۰ تا ۱۰۰۰۰ باشد", "delayMs must be 0-10000");
                    if (br.Fail != null && !ErrorKeyRx.IsMatch(br.Fail))
                        Add(list, pid, bp + ".fail", "کلید خطای شاخه نامعتبر است", "invalid branch fail key");
                }
            // متغیرهای این مرحله پس از خودش قابل استفاده‌اند
            if (s.Extract != null)
                foreach (var key in s.Extract.Keys) extractedSoFar.Add(key);
        }

        // ارجاع‌های then/retry باید به مراحل موجود باشد؛ retry بدون سقف ممنوع؛ گراف then نباید چرخه بسازد
        var idSet = ids;
        var thenEdges = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        for (int i = 0; i < steps.Count; i++)
        {
            var s = steps[i];
            if (s?.Branches == null || s.Id == null) continue;
            foreach (var br in s.Branches)
            {
                if (br == null) continue;
                if (br.Then != null)
                {
                    if (!idSet.Contains(br.Then))
                        Add(list, pid, $"auth.login.steps[{i}]",
                            $"مقصد then «{br.Then}» وجود ندارد", $"then target '{br.Then}' does not exist");
                    else if (br.Then == s.Id)
                        Add(list, pid, $"auth.login.steps[{i}]",
                            "then نمی‌تواند به خود همان مرحله برگردد — برای تکرار از retry با maxRetries استفاده کنید",
                            "then must not point to the same step — use retry with maxRetries for repetition");
                    else
                    {
                        if (!thenEdges.TryGetValue(s.Id, out var tos)) thenEdges[s.Id] = tos = new List<string>();
                        tos.Add(br.Then);
                    }
                }
                if (br.Retry != null)
                {
                    if (!idSet.Contains(br.Retry))
                        Add(list, pid, $"auth.login.steps[{i}]",
                            $"مقصد retry «{br.Retry}» وجود ندارد", $"retry target '{br.Retry}' does not exist");
                    if (br.MaxRetries is not (>= 1 and <= 5))
                        Add(list, pid, $"auth.login.steps[{i}]",
                            "retry باید maxRetries بین ۱ تا ۵ داشته باشد — تکرار بدون سقف ممنوع است (بند ۳.۴)",
                            "retry must declare maxRetries between 1 and 5 — unbounded repetition is forbidden");
                }
            }
        }
        // تشخیص چرخه در گراف then (DFS سه‌رنگی)
        var color = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var start in thenEdges.Keys)
            if (HasCycle(start, thenEdges, color))
            {
                Add(list, pid, "auth.login.steps",
                    "گراف then بین مراحل ورود چرخه می‌سازد — چرخه‌ی بی‌نهایت ممنوع است (بند ۳.۴)",
                    "the then-graph between login steps contains a cycle — infinite loops are forbidden");
                break;
            }
    }

    private static bool HasCycle(string node, Dictionary<string, List<string>> edges, Dictionary<string, int> color)
    {
        color.TryGetValue(node, out int c);
        if (c == 1) return true;
        if (c == 2) return false;
        color[node] = 1;
        if (edges.TryGetValue(node, out var tos))
            foreach (var next in tos)
                if (HasCycle(next, edges, color)) return true;
        color[node] = 2;
        return false;
    }

    private static void CheckStepRequest(List<ProfileValidationError> list, string pid, string path, StepRequest req, HashSet<string> availableVars)
    {
        bool hasHttp = req.Path != null || req.Method != null || req.Body != null || req.Query != null || req.Headers != null;
        if (hasHttp)
        {
            if (string.IsNullOrEmpty(req.Path) || !req.Path.StartsWith('/'))
                Add(list, pid, path + ".path", "مسیر درخواست باید با / شروع شود", "request path must start with /");
            if (req.Method != null && req.Method is not ("GET" or "POST" or "PUT"))
                Add(list, pid, path + ".method", "روش درخواست باید GET/POST/PUT باشد", "request method must be GET/POST/PUT");
            if (req.Path != null && req.Path.Contains("://", StringComparison.Ordinal))
                Add(list, pid, path + ".path", "مسیر نباید آدرس مطلق باشد (دستکاری مقصد ممنوع — بند ۳.۱/۳.۲)",
                    "path must not be an absolute URL (destination manipulation is forbidden)");
        }
        else if (string.IsNullOrEmpty(req.Cli))
        {
            Add(list, pid, path, "درخواست باید path (http) یا cli داشته باشد", "request must have a path (http) or cli");
        }
        if (req.Headers != null)
            foreach (var kv in req.Headers)
            {
                if (HasCrLf(kv.Value))
                    Add(list, pid, $"{path}.headers.{kv.Key}", "مقدار هدر نباید CR/LF داشته باشد (Header Injection — بند ۳.۱)",
                        "header value must not contain CR/LF (header injection)");
                if (kv.Value?.Contains("://", StringComparison.Ordinal) == true)
                    Add(list, pid, $"{path}.headers.{kv.Key}", "آدرس مطلق در هدر درخواست مجاز نیست — از {base} استفاده کنید",
                        "absolute URLs are not allowed in request headers — use {base}");
            }
        if (req.Query != null)
            foreach (var kv in req.Query)
                if (HasCrLf(kv.Value) || kv.Value.Contains("://", StringComparison.Ordinal))
                    Add(list, pid, $"{path}.query.{kv.Key}", "مقدار query نامعتبر است (CR/LF یا آدرس مطلق — بند ۳.۱)",
                        "invalid query value (CR/LF or absolute URL)");
        if (HasCrLf(req.Body) || HasCrLf(req.Cli))
            Add(list, pid, path, "بدنه/فرمان نباید CR/LF داشته باشد", "body/cli must not contain CR/LF");
        CheckPlaceholders(list, pid, path, req.Path, availableVars);
        CheckPlaceholders(list, pid, path, req.Body, availableVars);
        CheckPlaceholders(list, pid, path, req.Cli, availableVars);
        if (req.Headers != null)
            foreach (var kv in req.Headers) CheckPlaceholders(list, pid, $"{path}.headers.{kv.Key}", kv.Value, availableVars);
        if (req.Query != null)
            foreach (var kv in req.Query) CheckPlaceholders(list, pid, $"{path}.query.{kv.Key}", kv.Value, availableVars);
    }

    private static void CheckPlaceholders(List<ProfileValidationError> list, string pid, string path, string? template, HashSet<string> availableVars)
    {
        if (string.IsNullOrEmpty(template)) return;
        foreach (var name in VariableResolver.ExtractPlaceholders(template))
        {
            if (!StepIdRx.IsMatch(name))
                Add(list, pid, path, $"جانگهدار «{{{name}}}» نامعتبر است", $"invalid placeholder '{{{name}}}'");
            else if (!availableVars.Contains(name))
                Add(list, pid, path,
                    $"متغیر «{{{name}}}» تعریف نشده یا پیش از استخراج استفاده شده است — متغیرهای مجاز: {string.Join("، ", availableVars)} (بند ۳.۱)",
                    $"variable '{{{name}}}' is undefined or used before extraction — allowed: {string.Join(", ", availableVars)}");
        }
    }

    private static void CheckExtract(List<ProfileValidationError> list, string pid, string path, ExtractSpec? spec)
    {
        if (spec == null) { Add(list, pid, path, "استخراج خالی است", "empty extract"); return; }
        switch (spec.From)
        {
            case "body":
                int methods = (spec.XmlTag != null ? 1 : 0) + (spec.JsonPath != null ? 1 : 0) + (spec.Regex != null ? 1 : 0);
                if (methods != 1)
                    Add(list, pid, path,
                        "برای from: body دقیقاً یکی از xmlTag/jsonPath/regex لازم است — تعریف هم‌زمان چند روش مبهم است (بند ۳.۳)",
                        "from: body requires exactly one of xmlTag/jsonPath/regex — combining methods is ambiguous");
                if (spec.Regex != null) CheckRegex(list, pid, path + ".regex", spec.Regex);
                break;
            case "header":
                if (string.IsNullOrWhiteSpace(spec.HeaderName))
                    Add(list, pid, path, "برای from: header، نام هدر (headerName) اجباری است (بند ۳.۳)",
                        "from: header requires headerName");
                if (spec.Regex != null) CheckRegex(list, pid, path + ".regex", spec.Regex);
                break;
            case "cookie":
                if (string.IsNullOrWhiteSpace(spec.CookieName))
                    Add(list, pid, path, "برای from: cookie، نام کوکی (cookieName) اجباری است (بند ۳.۳)",
                        "from: cookie requires cookieName");
                if (spec.Regex != null) CheckRegex(list, pid, path + ".regex", spec.Regex);
                break;
            case "status":
                break;
            default:
                Add(list, pid, path, "from باید body/header/cookie/status باشد", "from must be body/header/cookie/status");
                break;
        }
    }

    // ───────────── فرمان‌ها (بندهای ۴.۶ و ۵) ─────────────

    private static void CheckCommand(List<ProfileValidationError> list, string pid, string path, string name, CommandSpec? cmd, string transport)
    {
        if (cmd == null) { Add(list, pid, path, "فرمان خالی است", "empty command"); return; }
        bool hasHttpReq = cmd.Request?.Path != null;
        bool hasCliReq = !string.IsNullOrEmpty(cmd.Request?.Cli);
        bool hasSnmpReq = cmd.Request?.Snmp != null && (cmd.Request.Snmp.Get is { Count: > 0 } || cmd.Request.Snmp.Set != null);
        bool hasVariants = cmd.Variants is { Count: > 0 };
        if (!hasHttpReq && !hasCliReq && !hasSnmpReq && !hasVariants)
            Add(list, pid, path, "فرمان باید درخواست (request) یا variants داشته باشد", "command must have a request or variants");
        if (transport is "ssh" or "telnet" && hasHttpReq)
            Add(list, pid, path + ".request", $"برای حمل {transport} باید از cli استفاده شود نه path (ناسازگاری transport — بند ۴.۱۱)",
                $"the {transport} transport requires cli, not path");
        if (transport == "http" && hasCliReq)
            Add(list, pid, path + ".request", "برای حمل http باید از path استفاده شود نه cli (ناسازگاری transport — بند ۴.۱۱)",
                "the http transport requires path, not cli");
        if (transport == "snmp" && !hasSnmpReq && cmd.Request != null)
            Add(list, pid, path + ".request", "برای حمل snmp باید عملیات snmp (get/set) تعریف شود", "the snmp transport requires an snmp (get/set) operation");
        if (cmd.Request != null)
        {
            if (hasHttpReq && !cmd.Request.Path!.StartsWith('/'))
                Add(list, pid, path + ".request.path", "مسیر باید با / شروع شود", "path must start with /");
            if (cmd.Request.Path != null && cmd.Request.Path.Contains("://", StringComparison.Ordinal))
                Add(list, pid, path + ".request.path", "مسیر نباید آدرس مطلق باشد", "path must not be an absolute URL");
            if (cmd.Request.Method != null && cmd.Request.Method is not ("GET" or "POST" or "PUT"))
                Add(list, pid, path + ".request.method", "روش درخواست باید GET/POST/PUT باشد", "method must be GET/POST/PUT");
            if (cmd.Request.Headers != null)
                foreach (var kv in cmd.Request.Headers)
                {
                    if (HasCrLf(kv.Value))
                        Add(list, pid, $"{path}.request.headers.{kv.Key}", "مقدار هدر نباید CR/LF داشته باشد", "header value must not contain CR/LF");
                    if (kv.Value?.Contains("://", StringComparison.Ordinal) == true)
                        Add(list, pid, $"{path}.request.headers.{kv.Key}", "آدرس مطلق در هدر مجاز نیست — از {base} استفاده کنید",
                            "absolute URLs are not allowed in headers — use {base}");
                }
            if (HasCrLf(cmd.Request.Body) || HasCrLf(cmd.Request.Cli))
                Add(list, pid, path + ".request", "بدنه/فرمان نباید CR/LF داشته باشد", "body/cli must not contain CR/LF");
            if (cmd.Request.Query != null)
                foreach (var kv in cmd.Request.Query)
                    if (HasCrLf(kv.Value))
                        Add(list, pid, $"{path}.request.query.{kv.Key}", "مقدار query نباید CR/LF داشته باشد", "query value must not contain CR/LF");
        }
        if (cmd.MinIntervalSec is int mi && (mi < 0 || mi > 86400))
            Add(list, pid, path + ".minIntervalSec", "minIntervalSec باید ۰ تا ۸۶۴۰۰ باشد", "minIntervalSec must be 0-86400");
        if (cmd.PendingTimeoutSec is int pt && (pt < 60 || pt > 3600))
            Add(list, pid, path + ".pendingTimeoutSec", "pendingTimeoutSec باید ۶۰ تا ۳۶۰۰ باشد", "pendingTimeoutSec must be 60-3600");
        if (cmd.VerifyMode != null && cmd.VerifyMode is not ("any" or "all"))
            Add(list, pid, path + ".verifyMode", "verifyMode باید any/all باشد", "verifyMode must be any/all");
        if (cmd.Parse?.Type is string ptype && ptype is not ("xml" or "json" or "regex" or "kv" or "html-table"))
            Add(list, pid, path + ".parse.type", "نوع پارس باید xml/json/regex/kv/html-table باشد", "parse.type must be xml/json/regex/kv/html-table");
        if (cmd.Map != null)
            foreach (var kv in cmd.Map)
                if (string.IsNullOrWhiteSpace(kv.Value?.From))
                    Add(list, pid, $"{path}.map.{kv.Key}.from", "نگاشت باید from داشته باشد", "map entry requires 'from'");

        bool dangerous = cmd.Dangerous || name == "reboot";
        if (dangerous)
        {
            // بند ۵ گزارش: نتیجه‌ی سه‌حالته + منع ارسال مجدد کور + تأیید غیرمستقیم — نه صرفاً HTTP 200
            var confirm = cmd.Confirm;
            if (confirm == null)
            {
                Add(list, pid, path + ".confirm", "فرمان خطرناک باید بلوک confirm با نتیجه‌های succeeded/rejected/indeterminate داشته باشد",
                    "dangerous command requires a confirm block with succeeded/rejected/indeterminate outcomes");
            }
            else
            {
                if (confirm.IndeterminateWhen == null || confirm.IndeterminateWhen.Count == 0)
                    Add(list, pid, path + ".confirm.indeterminateWhen",
                        "شرط «نتیجه نامشخص» (indeterminateWhen) برای فرمان خطرناک اجباری است — قطع ارتباط هنگام ارسال نباید «ناموفق قطعی» حساب شود",
                        "indeterminateWhen is mandatory for dangerous commands — a dropped connection must not be treated as a definite failure");
                if (confirm.SucceededWhen == null || confirm.SucceededWhen.Count == 0)
                    Add(list, pid, path + ".confirm.succeededWhen", "شرط موفقیت (succeededWhen) اجباری است", "succeededWhen is mandatory");
                else if (confirm.SucceededWhen.All(c => c != null && c.HttpStatusIn is { Count: > 0 } && c.TransportError != true &&
                                                       c.BodyContains == null && c.StdoutContains == null && c.BodyLooksLikeLoginPage != true))
                    Add(list, pid, path + ".confirm.succeededWhen",
                        "تأیید فرمان خطرناک صرفاً با کد HTTP کافی نیست — شرط دیگری هم لازم است (بند ۵)",
                        "confirming a dangerous command by HTTP status alone is not enough — add another condition", warning: true);
            }
            if (cmd.Verify == null || cmd.Verify.Count == 0)
                Add(list, pid, path + ".verify",
                    "فرمان خطرناک باید تأیید غیرمستقیم (verify) داشته باشد — بررسی وضعیت مودم پس از فرمان اجباری است (بند ۵)",
                    "dangerous command requires indirect verification (verify) — checking the modem state after the command is mandatory");
            else
                for (int i = 0; i < cmd.Verify.Count; i++)
                {
                    var v = cmd.Verify[i];
                    string vp = $"{path}.verify[{i}]";
                    if (v == null) { Add(list, pid, vp, "verify خالی", "empty verify"); continue; }
                    if (v.Strategy is not ("gateway-cycle" or "uptime-drop" or "internet-recovery" or "poll"))
                        Add(list, pid, vp + ".strategy", "استراتژی verify نامعتبر است", "invalid verify strategy");
                    if (v.TimeoutSec is int vt && (vt < 10 || vt > 900))
                        Add(list, pid, vp + ".timeoutSec", "timeoutSec باید ۱۰ تا ۹۰۰ باشد", "timeoutSec must be 10-900");
                    if (v.Strategy == "poll")
                    {
                        if (string.IsNullOrEmpty(v.Command))
                            Add(list, pid, vp + ".command", "استراتژی poll نام فرمان می‌خواهد", "poll strategy requires a command name");
                        if (v.EverySec is not (>= 2 and <= 120))
                            Add(list, pid, vp + ".everySec", "برای poll، everySec باید ۲ تا ۱۲۰ باشد", "poll requires everySec between 2 and 120");
                        if (v.Until == null || string.IsNullOrEmpty(v.Until.Var))
                            Add(list, pid, vp + ".until.var", "برای poll، شرط until با var اجباری است", "poll requires an until condition with var");
                    }
                }
            if (cmd.OnIndeterminate != "block-resend-until-resolved")
                Add(list, pid, path + ".onIndeterminate",
                    "برای فرمان خطرناک، onIndeterminate باید block-resend-until-resolved باشد — در حالت نامشخص ارسال مجدد کور ممنوع (بند ۵)",
                    "for dangerous commands, onIndeterminate must be block-resend-until-resolved — never resend blindly when the outcome is unknown");
            if (name == "reboot" && cmd.MinIntervalSec is not (>= 60 and <= 86400))
                Add(list, pid, path + ".minIntervalSec",
                    "برای reboot، minIntervalSec باید ۶۰ تا ۸۶۴۰۰ باشد — محدودیت فاصله‌ی زمانی اجرای مجدد اجباری است (بند ۵)",
                    "reboot requires minIntervalSec between 60 and 86400 — a resend interval limit is mandatory");
        }
    }

    private static bool RequestContains(CommandSpec? cmd, string pattern)
    {
        if (cmd == null) return false;
        bool Req(RequestSpec? r) =>
            r != null && ((r.Path?.Contains(pattern, StringComparison.OrdinalIgnoreCase) ?? false) ||
                          (r.Body?.Contains(pattern, StringComparison.OrdinalIgnoreCase) ?? false) ||
                          (r.Cli?.Contains(pattern, StringComparison.OrdinalIgnoreCase) ?? false));
        if (Req(cmd.Request)) return true;
        if (cmd.Variants != null)
            foreach (var v in cmd.Variants)
                if (Req(v?.Request)) return true;
        return false;
    }

    // ───────────── متریک‌ها (بند ۳.۶) ─────────────

    private static void CheckMetric(List<ProfileValidationError> list, string pid, string path, string name, MetricSpec? m)
    {
        if (m == null) { Add(list, pid, path, "متریک خالی است", "empty metric"); return; }
        if (!MetricNames.Contains(name))
        {
            Add(list, pid, path,
                $"متریک «{name}» در واژگان کانونی نیست (بند ۳.۶) — فقط: {string.Join("/", MetricNames)}",
                $"metric '{name}' is not in the canonical vocabulary — only: {string.Join("/", MetricNames)}");
            return;
        }
        if (m.Type != "number")
            Add(list, pid, path + ".type", "در نسخه‌ی ۱ فقط type: number مجاز است", "only type: number is allowed in version 1");
        if (string.IsNullOrWhiteSpace(m.Unit) || m.Unit.Length > 20)
            Add(list, pid, path + ".unit", "واحد اندازه‌گیری اجباری است (حداکثر ۲۰ نویسه)", "unit is required (max 20 chars)");
        bool higher = m.Direction == "higher-is-better";
        if (m.Direction is not ("higher-is-better" or "lower-is-better"))
            Add(list, pid, path + ".direction", "جهت بهتر بودن باید higher-is-better یا lower-is-better باشد",
                "direction must be higher-is-better or lower-is-better");
        if (m.NullBehavior != "unknown")
            Add(list, pid, path + ".nullBehavior",
                "رفتار مقدار نامعتبر/خالی باید صریحاً unknown باشد (مقدار ناموجود نباید صفر تفسیر شود)",
                "nullBehavior must be explicitly 'unknown' — a missing value must never be read as zero");
        if (m.Technologies == null || m.Technologies.Count == 0 || m.Technologies.Any(t => !Technologies.Contains(t)))
            Add(list, pid, path + ".technologies", "فناوری‌های مرتبط باید فهرستی غیرخالی از مقادیر مجاز باشد",
                "technologies must be a non-empty list of allowed values");
        if (m.MinValid is double mn && m.MaxValid is double mx && mn >= mx)
            Add(list, pid, path, "minValid باید کمتر از maxValid باشد", "minValid must be less than maxValid");
        if (m.Quality != null)
        {
            var q = m.Quality;
            int count = (q.Excellent != null ? 1 : 0) + (q.Good != null ? 1 : 0) + (q.Fair != null ? 1 : 0);
            if (count < 2)
                Add(list, pid, path + ".quality",
                    "بازه‌های کیفیت باید مرز عددی دقیق داشته باشند (دست‌کم دو مقدار از excellent/good/fair) — برچسب مبهم بدون عدد ممنوع (بند ۳.۶)",
                    "quality ranges need precise numeric bounds (at least two of excellent/good/fair) — vague labels without numbers are forbidden");
            // ترتیب باید با جهت بخواند
            double? prev = null;
            foreach (double? val in new[] { q.Excellent, q.Good, q.Fair })
            {
                if (val == null) continue;
                if (prev != null)
                {
                    bool ok = higher ? val <= prev : val >= prev;
                    if (!ok)
                        Add(list, pid, path + ".quality",
                            higher ? "برای higher-is-better باید excellent ≥ good ≥ fair باشد"
                                   : "برای lower-is-better باید excellent ≤ good ≤ fair باشد",
                            higher ? "for higher-is-better, excellent ≥ good ≥ fair is required"
                                   : "for lower-is-better, excellent ≤ good ≤ fair is required");
                    break;
                }
                prev = val;
            }
            foreach (double? val in new[] { q.Excellent, q.Good, q.Fair })
            {
                if (val == null) continue;
                if (m.MinValid is double lo && val < lo)
                    Add(list, pid, path + ".quality", "مرز کیفیت نباید از minValid کمتر باشد", "quality bound must not be below minValid");
                if (m.MaxValid is double hi && val > hi)
                    Add(list, pid, path + ".quality", "مرز کیفیت نباید از maxValid بیشتر باشد", "quality bound must not be above maxValid");
            }
        }
    }
}
