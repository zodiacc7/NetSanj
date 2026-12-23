using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NetSanj;

// ───────────────────────────── استاندارد NMP-1: فروشگاه پروفایل‌های مودم ─────────────────────────────
// پروفایل‌ها از دو جا خوانده می‌شوند: نسخه‌ی داخلی کنار برنامه (modems/) و پوشه‌ی کاربر
// (%AppData%\NetSanj\modems\) که با «دریافت از گیتهاب» پر می‌شود و بر نسخه‌ی داخلی مقدم است.
// دریافت از پوشه‌ی رسمی گیتهاب: profiles/modems/ در مخزن — با بررسی sha256 و اعتبارسنجی معنایی
// پیش از ذخیره. هیچ متدی استثنا پرتاب نمی‌کند؛ در بدترین حالت پروفایل‌های داخلی پا برجا می‌مانند.

public sealed class ProfileLoadError
{
    public string File { get; set; } = "";
    public string Fa { get; set; } = "";
    public string En { get; set; } = "";
}

public sealed class ProfileUpdateResult
{
    public bool Ok { get; set; }
    public string MessageFa { get; set; } = "";
    public string MessageEn { get; set; } = "";
    public int Added { get; set; }
    public int Updated { get; set; }
    public List<string> FailedFiles { get; set; } = new();
}

/// <summary>یک مدخل فهرست رسمی index.json</summary>
public sealed class ProfileIndexEntry
{
    public string Id { get; set; } = "";
    public string File { get; set; } = "";
    public string ProfileVersion { get; set; } = "";
    public string Sha256 { get; set; } = "";
}

public static class ModemProfileStore
{
    /// <summary>پوشه‌ی معین پروفایل‌ها در گیتهاب — برنامه از همین‌جا می‌خواند</summary>
    public const string GitHubBase = "https://raw.githubusercontent.com/zodiacc7/NetSanj/main/profiles/modems/";
    public static string IndexUrl => GitHubBase + "index.json";

    /// <summary>پوشه‌ی کاربر — پروفایل‌های دریافت‌شده اینجا ذخیره می‌شوند (قابل باز کردن با یک دکمه)</summary>
    public static string UserDir => Path.Combine(SettingsStore.Dir, "modems");

    /// <summary>پوشه‌ی نسخه‌ی داخلی — کنار فایل اجرایی برنامه (در csproj کپی می‌شود)</summary>
    public static string BuiltInDir => Path.Combine(AppContext.BaseDirectory, "modems");

    private static readonly object _lock = new();
    private static List<ModemProfile> _profiles = new();
    private static List<ProfileLoadError> _loadErrors = new();

    private static readonly Regex FileNameRx = new("^[A-Za-z0-9._-]+\\.json$", RegexOptions.Compiled);
    private static readonly Regex IdRx = new("^[a-z0-9][a-z0-9-]{1,63}$", RegexOptions.Compiled);
    private const int MaxProfileBytes = 256 * 1024;
    private const int MaxIndexProfiles = 32;

    public static IReadOnlyList<ModemProfile> Profiles
    {
        get { lock (_lock) return _profiles.ToList(); }
    }

    public static IReadOnlyList<ProfileLoadError> LoadErrors
    {
        get { lock (_lock) return _loadErrors.ToList(); }
    }

    public static ModemProfile? Get(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        lock (_lock)
            return _profiles.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>بارگذاری دوباره — اول داخلی، بعد پوشه‌ی کاربر (هم‌شناسه → کاربر مقدم).
    /// فایل نامعتبر رد و در LoadErrors گزارش می‌شود؛ هرگز استثنا پرتاب نمی‌کند.</summary>
    public static void Reload()
    {
        var profiles = new List<ModemProfile>();
        var errors = new List<ProfileLoadError>();
        try
        {
            LoadDir(BuiltInDir, profiles, errors);
            LoadDir(UserDir, profiles, errors);
        }
        catch (Exception ex)
        {
            errors.Add(new ProfileLoadError
            {
                File = "(store)",
                Fa = $"خطای غیرمنتظره در بارگذاری پروفایل‌ها: {ex.Message}",
                En = $"Unexpected error while loading profiles: {ex.Message}"
            });
        }
        lock (_lock)
        {
            _profiles = profiles.OrderBy(p => p.LabelText(true), StringComparer.Ordinal).ToList();
            _loadErrors = errors;
        }
    }

    private static void LoadDir(string dir, List<ModemProfile> profiles, List<ProfileLoadError> errors)
    {
        try
        {
            if (!Directory.Exists(dir)) return;
            foreach (var file in Directory.GetFiles(dir, "*.json").OrderBy(f => f, StringComparer.Ordinal))
            {
                string name = Path.GetFileName(file);
                if (name.Equals("index.json", StringComparison.OrdinalIgnoreCase)) continue; // فهرست، پروفایل نیست
                try
                {
                    var info = new FileInfo(file);
                    if (info.Length > MaxProfileBytes)
                    {
                        errors.Add(new ProfileLoadError { File = name, Fa = "حجم فایل بیش از حد مجاز است", En = "File is larger than allowed" });
                        continue;
                    }
                    var p = ModemProfileJson.Parse(File.ReadAllText(file, Encoding.UTF8));
                    if (p == null)
                    {
                        errors.Add(new ProfileLoadError { File = name, Fa = "JSON نامعتبر است", En = "Invalid JSON" });
                        continue;
                    }
                    var problems = ModemProfileValidator.Validate(p);
                    if (ModemProfileValidator.HasErrors(problems))
                    {
                        var first = problems.First(e => !e.IsWarning);
                        errors.Add(new ProfileLoadError
                        {
                            File = name,
                            Fa = $"رد شد — {first.Path}: {first.Fa}",
                            En = $"Rejected — {first.Path}: {first.En}"
                        });
                        continue;
                    }
                    // هم‌شناسه: نسخه‌ی جدیدتر (پوشه‌ی کاربر) جایگزین می‌شود
                    int existing = profiles.FindIndex(x => string.Equals(x.Id, p.Id, StringComparison.OrdinalIgnoreCase));
                    if (existing >= 0) profiles[existing] = p;
                    else profiles.Add(p);
                }
                catch (Exception ex)
                {
                    errors.Add(new ProfileLoadError { File = name, Fa = $"خواندن نشد: {ex.Message}", En = $"Could not be read: {ex.Message}" });
                }
            }
        }
        catch { }
    }

    /// <summary>نگاشت برچسب‌های قدیمی «نوع مودم» به شناسه‌ی پروفایل — تنظیمات کاربران قبلی نشکند</summary>
    public static string NormalizeLegacyType(string? t)
    {
        string v = (t ?? "").Trim();
        return v switch
        {
            "" => "",
            "auto" => "auto",
            "mci-lt643" => "mci-lt643",
            "mci-ha6400" => "mci-ha6400",
            "huawei" => "huawei-lte",
            "zte" => "zte-lte",
            "generic" => "generic",
            _ => v
        };
    }

    /// <summary>پارس فهرست رسمی — ساختار نامعتبر → null (برای پیام دقیق‌تر TryParseIndex)</summary>
    public static List<ProfileIndexEntry>? ParseIndex(string? json) => TryParseIndex(json, out _, out _);

    /// <summary>
    /// پارس فهرست با پیام خطای دوزبانه (گزارش بازبینی ۳.۸): شناسه‌های تکراری، نام فایل تکراری،
    /// مسیر خارج از محدوده و نسخه‌ی قالب ناشناخته همگی با پیام روشن رد می‌شوند.
    /// نکته‌ی امنیتی (۳.۸): SHA256 داخل Index فقط یکپارچگی نسبت به «همان Index» را نشان می‌دهد،
    /// نه امضای دیجیتال ناشر — برای همین اعتبارسنجی معنایی هم پیش از ذخیره انجام می‌شود.
    /// </summary>
    public static List<ProfileIndexEntry>? TryParseIndex(string? json, out string errorFa, out string errorEn)
    {
        string efFa = "", efEn = "";
        List<ProfileIndexEntry>? result = null;
        void Fail(string fa, string en) { efFa = fa; efEn = en; }
        if (string.IsNullOrWhiteSpace(json))
        {
            Fail("فهرست پروفایل خالی است", "profile index is empty");
        }
        else
        {
            try
            {
                using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    Fail("ساختار فهرست پروفایل معتبر نیست", "profile index structure is invalid");
                }
                else if (!root.TryGetProperty("format", out var fmt) || fmt.GetString() != "netsanj.modem-profile-index")
                {
                    Fail("قالب فهرست پروفایل شناخته نشد (باید netsanj.modem-profile-index باشد)",
                         "unrecognized index format (must be netsanj.modem-profile-index)");
                }
                else if (!root.TryGetProperty("formatVersion", out var fv) || fv.ValueKind != JsonValueKind.Number)
                {
                    Fail("نسخه‌ی قالب فهرست تعیین نشده است", "index formatVersion is missing");
                }
                else if (fv.GetInt32() != 1)
                {
                    Fail($"نسخه‌ی قالب فهرست {fv.GetInt32()} پشتیبانی نمی‌شود (نسخه‌ی ۱)",
                         $"index formatVersion {fv.GetInt32()} is not supported (version 1)");
                }
                else if (!root.TryGetProperty("profiles", out var arr) || arr.ValueKind != JsonValueKind.Array)
                {
                    Fail("فهرست پروفایل‌ها (profiles) پیدا نشد", "profiles array is missing");
                }
                else
                {
                    var list = new List<ProfileIndexEntry>();
                    var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    bool ok = true;
                    foreach (var item in arr.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object)
                        {
                            Fail("یک مدخل فهرست ساختار درست ندارد", "an index entry has an invalid structure");
                            ok = false; break;
                        }
                        string id = item.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
                        string file = item.TryGetProperty("file", out var fileEl) ? fileEl.GetString() ?? "" : "";
                        string ver = item.TryGetProperty("profileVersion", out var verEl) ? verEl.GetString() ?? "" : "";
                        string sha = item.TryGetProperty("sha256", out var shaEl) ? shaEl.GetString() ?? "" : "";
                        if (!IdRx.IsMatch(id))
                        {
                            Fail($"شناسه‌ی «{id}» در فهرست نامعتبر است", $"invalid profile id '{id}' in the index");
                            ok = false; break;
                        }
                        if (!FileNameRx.IsMatch(file) || file.Equals("index.json", StringComparison.OrdinalIgnoreCase) ||
                            !string.Equals(Path.GetFileName(file), file, StringComparison.Ordinal))
                        {
                            Fail($"نام فایل «{file}» مجاز نیست — فقط نام ساده‌ی داخل همین پوشه (بدون مسیر)",
                                 $"file name '{file}' is not allowed — plain names inside this folder only (no paths)");
                            ok = false; break;
                        }
                        if (sha.Length != 64 || !sha.All(Uri.IsHexDigit))
                        {
                            Fail($"sha256 فایل «{file}» نامعتبر است", $"invalid sha256 for file '{file}'");
                            ok = false; break;
                        }
                        if (!seenIds.Add(id))
                        {
                            Fail($"شناسه‌ی «{id}» در فهرست تکراری است — کل فهرست رد شد", $"duplicate profile id '{id}' in the index — whole index rejected");
                            ok = false; break;
                        }
                        if (!seenFiles.Add(file))
                        {
                            Fail($"نام فایل «{file}» در فهرست تکراری است — کل فهرست رد شد", $"duplicate file name '{file}' in the index — whole index rejected");
                            ok = false; break;
                        }
                        list.Add(new ProfileIndexEntry { Id = id, File = file, ProfileVersion = ver, Sha256 = sha.ToLowerInvariant() });
                        if (list.Count > MaxIndexProfiles)
                        {
                            Fail("تعداد پروفایل‌های فهرست بیش از حد مجاز است", "too many profiles in the index");
                            ok = false; break;
                        }
                    }
                    if (ok) result = list;
                }
            }
            catch (Exception)
            {
                Fail("JSON فهرست پروفایل معتبر نیست", "profile index JSON is invalid");
            }
        }
        errorFa = efFa;
        errorEn = efEn;
        return result;
    }

    /// <summary>کدام پروفایل‌ها باید دریافت/به‌روز شوند؟ (تابع خالص — بدون شبکه، قابل تست)</summary>
    public static List<ProfileIndexEntry> ProfilesToUpdate(List<ProfileIndexEntry>? entries, Func<string, string?> currentVersionOf)
    {
        var result = new List<ProfileIndexEntry>();
        if (entries == null) return result;
        foreach (var e in entries)
        {
            string? current = currentVersionOf(e.Id);
            if (current == null || !string.Equals(current, e.ProfileVersion, StringComparison.Ordinal))
                result.Add(e);
        }
        return result;
    }

    /// <summary>دریافت پروفایل‌ها از پوشه‌ی رسمی گیتهاب — با sha256 و اعتبارسنجی پیش از ذخیره‌ی اتمیک.
    /// هرگز استثنا پرتاب نمی‌کند؛ خطای شبکه یعنی پروفایل‌های فعلی دست‌نخورده می‌مانند.</summary>
    public static async Task<ProfileUpdateResult> UpdateFromGitHubAsync(AppSettings? settings = null, CancellationToken ct = default, string? baseUrlOverride = null)
    {
        var res = new ProfileUpdateResult();
        string baseUrl = string.IsNullOrWhiteSpace(baseUrlOverride) ? GitHubBase : baseUrlOverride!;
        string indexUrl = baseUrl + "index.json";
        try
        {
            using var http = NewGitHubClient(settings);
            string indexJson;
            try
            {
                indexJson = await http.GetStringAsync(indexUrl, ct);
            }
            catch (Exception ex)
            {
                res.Ok = false;
                res.MessageFa = $"دریافت فهرست از گیتهاب ممکن نشد ({Short(ex)}) — پروفایل‌های فعلی دست‌نخورده ماندند";
                res.MessageEn = $"Could not fetch the index from GitHub ({Short(ex)}) — existing profiles were kept unchanged";
                return res;
            }
            var entries = TryParseIndex(indexJson, out string idxErrFa, out string idxErrEn);
            if (entries == null || entries.Count == 0)
            {
                res.Ok = false;
                res.MessageFa = (idxErrFa.Length > 0 ? idxErrFa : "فهرست پروفایل‌های گیتهاب معتبر نبود") +
                                " — پروفایل‌های فعلی دست‌نخورده ماندند";
                res.MessageEn = (idxErrEn.Length > 0 ? idxErrEn : "The GitHub profile index was invalid") +
                                " — existing profiles were kept unchanged";
                return res;
            }

            Directory.CreateDirectory(UserDir);
            var currentVersions = Profiles.ToDictionary(p => p.Id ?? "", p => p.ProfileVersion, StringComparer.OrdinalIgnoreCase);
            var toFetch = ProfilesToUpdate(entries, id => currentVersions.TryGetValue(id, out var v) ? v : null);

            foreach (var e in toFetch)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    byte[] bytes = await http.GetByteArrayAsync(baseUrl + e.File, ct);
                    if (bytes.Length == 0 || bytes.Length > MaxProfileBytes)
                    {
                        res.FailedFiles.Add(e.File);
                        continue;
                    }
                    string sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
                    if (!string.Equals(sha, e.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        res.FailedFiles.Add(e.File); // سلامت فایل تأیید نشد — ذخیره نمی‌شود
                        continue;
                    }
                    string text = Encoding.UTF8.GetString(bytes);
                    var p = ModemProfileJson.Parse(text);
                    var problems = p == null ? null : ModemProfileValidator.Validate(p);
                    if (p == null || problems == null || ModemProfileValidator.HasErrors(problems))
                    {
                        res.FailedFiles.Add(e.File); // اعتبارسنجی معنایی رد شد — ذخیره نمی‌شود
                        continue;
                    }
                    string dest = Path.Combine(UserDir, e.File);
                    bool existed = File.Exists(dest);
                    string tmp = dest + ".tmp";
                    File.WriteAllBytes(tmp, bytes);
                    File.Move(tmp, dest, overwrite: true); // ذخیره‌ی اتمیک
                    if (existed) res.Updated++; else res.Added++;
                }
                catch (OperationCanceledException) { throw; }
                catch { res.FailedFiles.Add(e.File); }
            }

            Reload();
            res.Ok = res.FailedFiles.Count == 0;
            res.MessageFa = res.FailedFiles.Count == 0
                ? $"پروفایل‌ها از گیتهاب به‌روز شد — {res.Added} جدید، {res.Updated} به‌روزرسانی‌شده (از {entries.Count} پروفایل در فهرست)"
                : $"به‌روزرسانی ناقص بود — {res.Added} جدید، {res.Updated} به‌روز، {res.FailedFiles.Count} فایل نامعتبر رد شد";
            res.MessageEn = res.FailedFiles.Count == 0
                ? $"Profiles updated from GitHub — {res.Added} new, {res.Updated} updated (of {entries.Count} in the index)"
                : $"Update was partial — {res.Added} new, {res.Updated} updated, {res.FailedFiles.Count} invalid file(s) rejected";
            return res;
        }
        catch (OperationCanceledException)
        {
            res.Ok = false;
            res.MessageFa = "به‌روزرسانی لغو شد";
            res.MessageEn = "Update was cancelled";
            return res;
        }
        catch (Exception ex)
        {
            res.Ok = false;
            res.MessageFa = $"خطای غیرمنتظره در به‌روزرسانی: {Short(ex)} — پروفایل‌های فعلی دست‌نخورده ماندند";
            res.MessageEn = $"Unexpected update error: {Short(ex)} — existing profiles were kept unchanged";
            return res;
        }
    }

    /// <summary>کلاینت گیتهاب — مهلت ۱۲ ثانیه؛ فقط اگر کاربر پروکسی HTTP فعال کرده باشد از آن می‌رود
    /// (پروکسی SOCKS5 در HttpClient پشتیبانی نمی‌شود → اتصال مستقیم). تابع ایمن در هر شرایط.</summary>
    private static HttpClient NewGitHubClient(AppSettings? settings)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = true,
            ConnectTimeout = TimeSpan.FromSeconds(6),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        };
        try
        {
            if (settings is { ProxyEnabled: true } &&
                settings.ProxyType.Equals("HTTP", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(settings.ProxyHost))
            {
                var proxy = new WebProxy(settings.ProxyHost, settings.ProxyPort);
                if (!string.IsNullOrEmpty(settings.ProxyUser))
                    proxy.Credentials = new NetworkCredential(settings.ProxyUser, settings.ProxyPass);
                handler.Proxy = proxy;
                handler.UseProxy = true;
            }
        }
        catch { handler.UseProxy = false; }
        var http = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = TimeSpan.FromSeconds(12)
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("NetSanj-ProfileStore/1.0");
        return http;
    }

    private static string Short(Exception ex)
    {
        string m = ex.Message;
        return m.Length > 90 ? m[..90] + "…" : m;
    }
}
