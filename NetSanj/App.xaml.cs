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
        // ── هیچ خطای پیش‌بینی‌نشده‌ای نباید برنامه را بی‌صدا ببندد ──
        AppDomain.CurrentDomain.UnhandledException += (_, ev) => LogCrash(ev.ExceptionObject as Exception);
        DispatcherUnhandledException += (_, ev) =>
        {
            LogCrash(ev.Exception);
            ev.Handled = true;   // پایشگر نباید به‌خاطر یک خطای رابط بسته شود
            try
            {
                System.Windows.MessageBox.Show(Lang.ErrorBody(ev.Exception.Message), Lang.ErrorTitle,
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            }
            catch { }
        };
        TaskScheduler.UnobservedTaskException += (_, ev) => { LogCrash(ev.Exception); ev.SetObserved(); };

        // تک‌نمونه‌ای
        _mutex = new Mutex(true, "NetSanj_SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            string msg = Lang.AlreadyRunning;
            System.Windows.MessageBox.Show(msg, Lang.AlreadyRunningTitle,
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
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

    /// <summary>ثبت خطا در %AppData%\NetSanj\error.log — بی‌صدا و بدون شکستن جریان</summary>
    public static void LogCrash(Exception? ex)
    {
        if (ex == null) return;
        try
        {
            Directory.CreateDirectory(SettingsStore.Dir);
            File.AppendAllText(Path.Combine(SettingsStore.Dir, "error.log"),
                $"==== {DateTime.Now:yyyy-MM-dd HH:mm:ss} ===={Environment.NewLine}{ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch { }
    }
}
