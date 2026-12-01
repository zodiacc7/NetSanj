// ───────────────────────────── دوال کمکی تست — بدون وابستگی خارجی ─────────────────────────────
// این فایل با tests/NetSanj.Tests/Program.cs کامپایل می‌شود.
// هر تست یک رکورد نتیجه تولید می‌کند که در پایان به results.json نوشته می‌شود؛
// CI آن را به‌عنوان artifact آپلود می‌کند تا خروجی در جاهایی که لاگ در دسترس نیست هم خوانده شود.

using System.Text.Json;

namespace NetSanj.Tests;

public static class TestKit
{
    public sealed class TestResult
    {
        public string Name { get; set; } = "";
        public string Status { get; set; } = "pass";      // pass | fail | skip
        public long Ms { get; set; }
        public string? Error { get; set; }
        public string? Detail { get; set; }
    }

    public sealed class Report
    {
        public string StartedAt { get; set; } = DateTime.UtcNow.ToString("o");
        public string FinishedAt { get; set; } = "";
        public string Runtime { get; set; } = "";
        public string Os { get; set; } = "";
        public List<TestResult> Results { get; set; } = new();
        public int Passed => Results.Count(r => r.Status == "pass");
        public int Failed => Results.Count(r => r.Status == "fail");
        public int Skipped => Results.Count(r => r.Status == "skip");
        public bool Ok => Failed == 0;
    }

    /// <summary>مسیر فایل گزارش؛ CI آن را به artifact تبدیل می‌کند</summary>
    public static string ReportPath =>
        Environment.GetEnvironmentVariable("NETSANJ_TEST_REPORT")
        ?? Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP") ?? Path.GetTempPath(), "test-results.json");

    public static void WriteReport(Report r)
    {
        r.FinishedAt = DateTime.UtcNow.ToString("o");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ReportPath)!);
            File.WriteAllText(ReportPath, JsonSerializer.Serialize(r, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            Console.WriteLine("could not write report: " + ex.Message);
        }
    }
}
