using System.Text.Json;

namespace NetSanj;

// ───────────────────────────── استاندارد NMP-1: نمایه‌ی مودم — مدل داده ─────────────────────────────
// این فایل فقط «مدل» است؛ اعتبارسنجی معنایی در ModemProfileValidator و بارگذاری/دریافت از گیتهاب در
// ModemProfileStore است. هیچ وابستگی به WPF/Lang ندارد تا در پروژه‌ی تست هم کامپایل شود.

/// <summary>متن دوزبانه‌ی fa/en — طبق قرارداد دوزبانگی پروژه در خود پروفایل</summary>
public sealed class BilingualText
{
    public string? Fa { get; set; }
    public string? En { get; set; }

    /// <summary>متن زبان خواسته‌شده، با برگشت به زبان دیگر اگر خالی بود</summary>
    public string Get(bool fa)
    {
        string? first = fa ? Fa : En;
        string? second = fa ? En : Fa;
        return !string.IsNullOrWhiteSpace(first) ? first! : second ?? "";
    }
}

public sealed class ModemProfile
{
    public string? Format { get; set; }
    public int FormatVersion { get; set; }
    public string? Id { get; set; }
    public string? ProfileVersion { get; set; }
    public BilingualText? Label { get; set; }
    public string? Vendor { get; set; }
    public string? Model { get; set; }
    public BilingualText? Notes { get; set; }
    public string? Technology { get; set; }
    public Dictionary<string, JsonElement>? TechnologyDetail { get; set; }
    public MatchSpec? Match { get; set; }
    public ConnectionSpec? Connection { get; set; }
    public AuthSpec? Auth { get; set; }
    public Dictionary<string, bool>? Capabilities { get; set; }
    public Dictionary<string, CommandSpec>? Commands { get; set; }
    public Dictionary<string, MetricSpec>? Metrics { get; set; }
    public SafetySpec? Safety { get; set; }
    public Dictionary<string, BilingualText>? Errors { get; set; }
    public UiSpec? Ui { get; set; }

    /// <summary>برچسب نمایشی بر اساس زبان جاری</summary>
    public string LabelText(bool fa) => Label?.Get(fa) ?? Id ?? "";
}

public sealed class MatchSpec
{
    public int Priority { get; set; } = 10;
    public List<ProbeSpec>? Probes { get; set; }
    public List<ExcludeSpec>? ExcludeIf { get; set; }
}

public sealed class ProbeSpec
{
    public string? Confidence { get; set; }
    public HttpProbeSpec? Http { get; set; }
    public UpnpProbeSpec? Upnp { get; set; }
    public SnmpProbeSpec? Snmp { get; set; }
    public List<string>? GatewayHint { get; set; }
}

public sealed class HttpProbeSpec
{
    public string? Method { get; set; }
    public string? Path { get; set; }
    public ExpectSpec? Expect { get; set; }
}

public sealed class ExpectSpec
{
    public int? Status { get; set; }
    public string? BodyContains { get; set; }
    public string? BodyRegex { get; set; }
    public string? HeaderContains { get; set; }
    public string? TitleContains { get; set; }
}

public sealed class UpnpProbeSpec
{
    public string? DeviceTypeContains { get; set; }
    public string? ManufacturerContains { get; set; }
    public string? ModelNameContains { get; set; }
}

public sealed class SnmpProbeSpec
{
    public string? SysObjectIDPrefix { get; set; }
}

public sealed class ExcludeSpec
{
    public HttpProbeSpec? Http { get; set; }
}

public sealed class ConnectionSpec
{
    public string? Transport { get; set; }
    public string? Style { get; set; }
    public List<string>? DefaultHosts { get; set; }
    public int? DefaultPort { get; set; }
    public TlsSpec? Tls { get; set; }
    public int? TimeoutMs { get; set; }
    public Dictionary<string, string>? DefaultHeaders { get; set; }
    public string? PromptRegex { get; set; }
    public string? SnmpVersion { get; set; }
}

public sealed class TlsSpec
{
    public string? Mode { get; set; }
    public bool AcceptSelfSigned { get; set; }
}

public sealed class AuthSpec
{
    public string? Method { get; set; }
    public CredentialsSpec? Credentials { get; set; }
    /// <summary>نام متغیرهایی که صریحاً «حساس» اعلام می‌شوند و باید در لاگ ردکت شوند (گزارش بازبینی ۳.۶ — اختیاری)</summary>
    public List<string>? SensitiveVars { get; set; }
    public LoginSpec? Login { get; set; }
    public SessionSpec? Session { get; set; }
    public LockoutSpec? Lockout { get; set; }
}

public sealed class CredentialsSpec
{
    public bool Required { get; set; }
    public string? Transform { get; set; }
    public BilingualText? UsernameHint { get; set; }
    public BilingualText? PasswordHint { get; set; }
}

public sealed class LoginSpec
{
    public int? TotalTimeoutMs { get; set; }
    public List<LoginStep>? Steps { get; set; }
}

public sealed class LoginStep
{
    public string? Id { get; set; }
    public bool Optional { get; set; }
    public int? TimeoutMs { get; set; }
    public StepRequest? Request { get; set; }
    public Dictionary<string, ExtractSpec>? Extract { get; set; }
    public List<BranchSpec>? Branches { get; set; }
}

public sealed class StepRequest
{
    public string? Method { get; set; }
    public string? Path { get; set; }
    public Dictionary<string, string>? Query { get; set; }
    public Dictionary<string, string>? Headers { get; set; }
    public string? Body { get; set; }
    public string? ContentType { get; set; }
    public string? Cli { get; set; }
}

public sealed class ExtractSpec
{
    public string? From { get; set; }
    public string? XmlTag { get; set; }
    public string? JsonPath { get; set; }
    public string? Regex { get; set; }
    public string? HeaderName { get; set; }
    public string? CookieName { get; set; }
}

public sealed class BranchSpec
{
    public WhenSpec? When { get; set; }
    public string? Then { get; set; }
    public string? Retry { get; set; }
    public int? DelayMs { get; set; }
    public int? MaxRetries { get; set; }
    public string? Fail { get; set; }
}

public sealed class WhenSpec
{
    public string? Var { get; set; }

    /// <summary>کلید JSON همان «equals» است؛ نام پراپرتی EqualsValue تا با object.Equals تداخل نکند (CS0108)</summary>
    [System.Text.Json.Serialization.JsonPropertyName("equals")]
    public string? EqualsValue { get; set; }
    public List<string>? In { get; set; }
    public List<string>? NotIn { get; set; }
    public string? Contains { get; set; }
    public bool? Exists { get; set; }
}

public sealed class SessionSpec
{
    public string? Type { get; set; }
    public List<string>? CookieNames { get; set; }
    public Dictionary<string, string>? Headers { get; set; }
    public int? TtlMinutes { get; set; }
    public ExpiredWhenSpec? ExpiredWhen { get; set; }
}

public sealed class ExpiredWhenSpec
{
    public bool BodyLooksLikeLoginPage { get; set; }
}

public sealed class LockoutSpec
{
    public int MaxFailures { get; set; }
    public int LockMinutes { get; set; }
    public BilingualText? Note { get; set; }
}

public sealed class CommandSpec
{
    public bool Dangerous { get; set; }
    public RequestSpec? Request { get; set; }
    public List<CommandSpec>? Variants { get; set; }
    public ParseSpec? Parse { get; set; }
    public Dictionary<string, MapSpec>? Map { get; set; }
    public ConfirmSpec? Confirm { get; set; }
    public List<VerifySpec>? Verify { get; set; }
    public string? VerifyMode { get; set; }
    public string? OnIndeterminate { get; set; }
    public int? PendingTimeoutSec { get; set; }
    public int? MinIntervalSec { get; set; }
}

public sealed class RequestSpec
{
    public string? Method { get; set; }
    public string? Path { get; set; }
    public Dictionary<string, string>? Query { get; set; }
    public Dictionary<string, string>? Headers { get; set; }
    public string? Body { get; set; }
    public string? ContentType { get; set; }
    public string? Cli { get; set; }
    public SnmpOp? Snmp { get; set; }
}

public sealed class SnmpOp
{
    public List<string>? Get { get; set; }
    public JsonElement? Set { get; set; }
}

public sealed class ParseSpec
{
    public string? Type { get; set; }
    public string? Root { get; set; }
}

public sealed class MapSpec
{
    public string? From { get; set; }
    public List<string>? Transform { get; set; }
    public Dictionary<string, string>? MapTable { get; set; }
}

public sealed class ConfirmSpec
{
    public List<ConfirmCond>? SucceededWhen { get; set; }
    public List<ConfirmCond>? RejectedWhen { get; set; }
    public List<ConfirmCond>? IndeterminateWhen { get; set; }
}

public sealed class ConfirmCond
{
    public bool? TransportError { get; set; }
    public bool? BodyLooksLikeLoginPage { get; set; }
    public List<int>? HttpStatusIn { get; set; }
    public List<int>? HttpStatusNotIn { get; set; }
    public string? BodyContains { get; set; }
    public string? StdoutContains { get; set; }
    public string? Reason { get; set; }
}

public sealed class VerifySpec
{
    public string? Strategy { get; set; }
    public int? TimeoutSec { get; set; }
    public bool? ExpectDrop { get; set; }
    public string? Command { get; set; }
    public int? EverySec { get; set; }
    public WhenSpec? Until { get; set; }
}

public sealed class MetricSpec
{
    public string? Type { get; set; }
    public string? Unit { get; set; }
    public string? Direction { get; set; }
    public string? NullBehavior { get; set; }
    public List<string>? Technologies { get; set; }
    public double? MinValid { get; set; }
    public double? MaxValid { get; set; }
    public QualitySpec? Quality { get; set; }
}

public sealed class QualitySpec
{
    public double? Excellent { get; set; }
    public double? Good { get; set; }
    public double? Fair { get; set; }
}

public sealed class SafetySpec
{
    public List<string>? ForbiddenRequestPatterns { get; set; }
    public Dictionary<string, CommandPolicySpec>? CommandPolicy { get; set; }
}

public sealed class CommandPolicySpec
{
    public bool RequireConfirm { get; set; }
    public bool DryRunSupported { get; set; }
    public int? MinIntervalSec { get; set; }
}

public sealed class UiSpec
{
    public List<SettingsFieldSpec>? SettingsFields { get; set; }
    public BilingualText? Notes { get; set; }
}

public sealed class SettingsFieldSpec
{
    public string? Key { get; set; }
    public BilingualText? Label { get; set; }
    public string? Type { get; set; }
    public JsonElement? Default { get; set; }
    public BilingualText? Hint { get; set; }
}

/// <summary>کمکی پارس JSON پروفایل — کلیدهای camelCase به خواص PascalCase نگاشت می‌شوند</summary>
public static class ModemProfileJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    /// <summary>پارس بدون پرتاب استثنا — خروجی null یعنی JSON نامعتبر</summary>
    public static ModemProfile? Parse(string json)
    {
        try { return JsonSerializer.Deserialize<ModemProfile>(json, Options); }
        catch { return null; }
    }
}
