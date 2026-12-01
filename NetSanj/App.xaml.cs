using System.IO;
using System.Windows;
using WinForms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace NetSanj;

public partial class App : System.Windows.Application
{
    private static Mutex? _mutex;
    public static bool StartedMinimized { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        // تک‌نمونه‌ای
        _mutex = new Mutex(true, "NetSanj_SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            System.Windows.MessageBox.Show("نت‌سنج از قبل در حال اجراست. آیکون آن کنار ساعت ویندوز است.",
                "نت‌سنج", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
            Shutdown();
            return;
        }

        StartedMinimized = e.Args.Any(a => a.Equals("--tray", StringComparison.OrdinalIgnoreCase));

        System.Windows.Forms.Application.EnableVisualStyles();
        base.OnStartup(e);

        var win = new MainWindow();
        MainWindow = win;
        if (StartedMinimized) win.Hide();
        else win.Show();
        win.BeginMonitoring();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _mutex?.ReleaseMutex(); } catch { }
        base.OnExit(e);
    }
}
