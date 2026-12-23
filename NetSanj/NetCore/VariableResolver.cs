using System.Text.RegularExpressions;

namespace NetSanj;

// ───────────────────────────── استاندارد NMP-1: جایگذاری امن متغیرها (بند ۳.۱ گزارش بازبینی) ─────────────────────────────
// جانگهدارها فقط {نام} هستند؛ هر مقدار با توجه به «زمینه»ی استفاده رمزگذاری می‌شود:
//   Query/Form  → EscapeDataString   (جلوی تزریق پارامتر)
//   Path        → رد / \ .. و نویسه‌ی کنترلی   (جلوی Path Traversal / دستکاری مقصد)
//   Header      → رد CR/LF   (جلوی Header Injection)
//   Literal     → رد نویسه‌ی کنترلی
// سقف طول خروجی ۱۰۲۴؛ رازها هرگز در پیام خطا/لاگ درج نمی‌شوند (RedactSecrets).

public enum VariableContext { Path, Query, Form, Header, Literal }

public sealed class ResolveResult
{
    public bool Ok { get; set; }
    public string Value { get; set; } = "";
    public string ErrorFa { get; set; } = "";
    public string ErrorEn { get; set; } = "";
    /// <summary>نام متغیر ناشناخته — فقط «نام»، هرگز مقدار</summary>
    public string UnknownVariable { get; set; } = "";
}

public static class VariableResolver
{
    public const int MaxOutputLength = 1024;
    private static readonly Regex PlaceholderRx = new("\\{([A-Za-z][A-Za-z0-9]{0,31})\\}", RegexOptions.Compiled);

    /// <summary>نام جانگهدارهای یک قالب — برای اعتبارسنجی «تعریف پیش از استفاده»</summary>
    public static List<string> ExtractPlaceholders(string? template)
    {
        var list = new List<string>();
        if (string.IsNullOrEmpty(template)) return list;
        foreach (Match m in PlaceholderRx.Matches(template))
            if (!list.Contains(m.Groups[1].Value)) list.Add(m.Groups[1].Value);
        return list;
    }

    /// <summary>جایگذاری امن — در هر خطا Ok=false و متن خطا بدون هیچ رازی</summary>
    public static ResolveResult Resolve(string? template, IDictionary<string, string?> vars, VariableContext context)
    {
        var res = new ResolveResult();
        if (template == null) { res.Ok = true; return res; }
        var rx = new ResolveResult { Ok = true };
        string output;
        try
        {
            output = PlaceholderRx.Replace(template, m =>
            {
                string name = m.Groups[1].Value;
                if (!vars.TryGetValue(name, out string? v) || v == null)
                {
                    rx.Ok = false;
                    rx.UnknownVariable = name;
                    rx.ErrorFa = $"متغیر «{name}» تعریف نشده است";
                    rx.ErrorEn = $"variable '{name}' is not defined";
                    return "";
                }
                return EncodeForContext(v, context, name, rx);
            });
        }
        catch (Exception)
        {
            return Fail(res, "خطای غیرمنتظره در جایگذاری متغیرها", "unexpected error during variable substitution");
        }
        if (!rx.Ok) return rx;
        if (output.Length > MaxOutputLength)
            return Fail(res, "طول خروجی جایگذاری بیش از حد مجاز است", "substituted output exceeds the length limit");
        // پس از جایگذاری، خروجی نهایی هر زمینه بازبینی می‌شود — خودِ قالب هم باید پاک باشد
        // (پروفایل ممکن است از گیتهاب آمده باشد؛ قالب آلوده هم باید رد شود — بند ۳.۱/۳.۲)
        bool ctl = output.Any(char.IsControl);
        switch (context)
        {
            case VariableContext.Path:
                if (output.Contains("..") || output.Contains('\\') || ctl)
                    return Fail(res, "مسیر نهایی نامعتبر است (.. یا نویسه‌ی کنترلی — Path Traversal)",
                        "final path is invalid (.. or control characters — path traversal)");
                break;
            case VariableContext.Header:
                if (output.Contains('\r') || output.Contains('\n') || output.Contains('\0'))
                    return Fail(res, "مقدار هدر پس از جایگذاری نامعتبر است (CR/LF)", "header value is invalid after substitution (CR/LF)");
                break;
            case VariableContext.Query:
            case VariableContext.Form:
                if (output.Contains('\r') || output.Contains('\n') || output.Contains('\0'))
                    return Fail(res, "مقدار query/form پس از جایگذاری نامعتبر است (CR/LF)", "query/form value is invalid after substitution (CR/LF)");
                break;
            default:
                if (ctl)
                    return Fail(res, "خروجی نهایی نویسه‌ی کنترلی دارد", "final output contains control characters");
                break;
        }
        res.Ok = true;
        res.Value = output;
        return res;
    }

    private static string EncodeForContext(string value, VariableContext context, string name, ResolveResult rx)
    {
        switch (context)
        {
            case VariableContext.Query:
            case VariableContext.Form:
                // رمزگذاری کامل — & = / + فاصله و … بی‌خطر می‌شوند
                return Uri.EscapeDataString(value);
            case VariableContext.Path:
                if (value.IndexOfAny(new[] { '/', '\\', '\r', '\n', '\0' }) >= 0 || value.Contains(".."))
                {
                    rx.Ok = false;
                    rx.ErrorFa = $"مقدار متغیر «{name}» برای مسیر URL مجاز نیست (/, \\, .. یا نویسه‌ی کنترلی — بند ۳.۱)";
                    rx.ErrorEn = $"value of variable '{name}' is not allowed in a URL path (/, \\, .. or control characters)";
                    return "";
                }
                return Uri.EscapeDataString(value);
            case VariableContext.Header:
                if (value.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
                {
                    rx.Ok = false;
                    rx.ErrorFa = $"مقدار متغیر «{name}» برای هدر مجاز نیست (CR/LF — Header Injection)";
                    rx.ErrorEn = $"value of variable '{name}' is not allowed in a header (CR/LF — header injection)";
                    return "";
                }
                return value;
            default: // Literal
                if (value.Any(char.IsControl))
                {
                    rx.Ok = false;
                    rx.ErrorFa = $"مقدار متغیر «{name}» نویسه‌ی کنترلی دارد";
                    rx.ErrorEn = $"value of variable '{name}' contains control characters";
                    return "";
                }
                return value;
        }
    }

    /// <summary>حذف رازها از متن لاگ — مقادیر username/password/هر متغیر حساس با *** جایگزین می‌شوند</summary>
    public static string RedactSecrets(string? text, IDictionary<string, string?>? vars)
    {
        if (string.IsNullOrEmpty(text) || vars == null) return text ?? "";
        string output = text;
        foreach (var kv in vars)
        {
            bool sensitive = kv.Key.Equals("password", StringComparison.OrdinalIgnoreCase) ||
                             kv.Key.Contains("pwd", StringComparison.OrdinalIgnoreCase) ||
                             kv.Key.Contains("pass", StringComparison.OrdinalIgnoreCase) ||
                             kv.Key.Contains("token", StringComparison.OrdinalIgnoreCase) ||
                             kv.Key.Contains("stok", StringComparison.OrdinalIgnoreCase) ||
                             kv.Key.Contains("ses", StringComparison.OrdinalIgnoreCase);
            if (sensitive && !string.IsNullOrEmpty(kv.Value) && kv.Value!.Length >= 3)
                output = output.Replace(kv.Value!, "***", StringComparison.Ordinal);
        }
        return output;
    }

    private static ResolveResult Fail(ResolveResult res, string fa, string en)
    {
        res.Ok = false; res.ErrorFa = fa; res.ErrorEn = en;
        return res;
    }
}
