using System.Runtime.InteropServices;
using Drawing = System.Drawing;

namespace NetSanj;

/// <summary>
/// آیکون سینی که دورش «حلقه»ی وضعیت می‌کشد — آیکون کلاسیک است.
/// رنگ حلقه = سالم (سبز) / هشدار (زرد) / قطع (قرمز) / نامشخص (خاکستری).
/// حالت تازه‌سازی فقط زمانی که رنگ/حالت عوض شود دوباره ترسیم می‌شود.
/// </summary>
public static class TrayIcon
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public static Drawing.Color ColorOf(int level) => level switch
    {
        1 => Drawing.Color.FromArgb(0x35, 0xD0, 0x7F),
        2 => Drawing.Color.FromArgb(0xF5, 0xB9, 0x4A),
        3 => Drawing.Color.FromArgb(0xFF, 0x5E, 0x5E),
        _ => Drawing.Color.FromArgb(0x93, 0xA0, 0xB4),
    };

    /// <summary>آیکون ۱۶×۱۶ با حلقه رنگی. ارتفاع میله‌ها نشانه شدت مشکل است.</summary>
    public static Drawing.Icon Create(int level, bool monitoring = true)
    {
        var c = ColorOf(level);
        using var bmp = new Drawing.Bitmap(16, 16);
        using (var g = Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Drawing.Color.Transparent);

            // حلقه‌ی وضعیت
            using (var ring = new Drawing.Pen(c, 1.6f))
                g.DrawEllipse(ring, 0.8f, 0.8f, 14.4f, 14.4f);

            if (monitoring)
            {
                // میله‌های سیگنال
                using var bar = new Drawing.SolidBrush(c);
                g.FillRectangle(bar, 4.0f, 9.0f, 2.0f, 4.0f);
                g.FillRectangle(bar, 7.0f, 6.5f, 2.0f, 6.5f);
                g.FillRectangle(bar, 10.0f, 4.0f, 2.0f, 9.0f);
            }
            else
            {
                // پایش متوقف: مربع توقف
                using var stop = new Drawing.SolidBrush(c);
                g.FillRectangle(stop, 5.0f, 5.0f, 6.0f, 6.0f);
            }
        }

        IntPtr h = bmp.GetHicon();
        try { return (Drawing.Icon)Drawing.Icon.FromHandle(h).Clone(); }
        finally { DestroyIcon(h); }
    }
}
