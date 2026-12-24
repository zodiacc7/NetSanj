using System.Collections.ObjectModel;
using System.IO;
using System.Media;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using ComboBoxItem = System.Windows.Controls.ComboBoxItem;
using Border = System.Windows.Controls.Border;
using FontFamily = System.Windows.Media.FontFamily;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;
using WinForms = System.Windows.Forms;
using Drawing = System.Drawing;
using Color = System.Windows.Media.Color;
using Brush = System.Windows.Media.Brush;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace NetSanj;

public partial class MainWindow : Window
{
    private readonly AppSettings _settings;
    private readonly NetMonitor _monitor;
    private WinForms.NotifyIcon? _tray;
    private Drawing.Icon? _trayIcon;
    private bool _exiting;
    private bool _monitoring = true;
    private Snapshot? _last;
    private CancellationTokenSource? _manualCts;
    private string _lastTransitionKey = "";
    private DateTime _lastTransitionAt = DateTime.MinValue;
    private DateTime _outageStart = DateTime.MinValue;
    private int _speedMb = 1;
    private string _proxyType = "SOCKS5";
    private CancellationTokenSource? _speedCts;
    private bool _speedRunning;
    private System.Windows.Threading.DispatcherTimer? _summaryTimer;
    private readonly List<(DateTime t, int toLevel)> _outageLog = new();   // برای خلاصه ۲۴ ساعته

    private readonly ObservableCollection<HistoryRow> _history = new();

    // ── پروفایل‌های مودم (بندهای ۱–۳): فقط فهرست از گیتهاب؛ دانلود تکی هنگام نیاز ──
    private List<ProfileIndexEntry>? _modemIndex;                       // فهرست دریافت‌شده از گیتهاب (فقط فهرست، بدون پروفایل)
    private bool _populatingModemTypes;                               // محافظ: بازسازی فهرست نباید دانلود دستی را فعال کند
    private readonly HashSet<string> _profileDownloadsTried = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _profileDownloadCooldown = DateTime.MinValue;

    public MainWindow()
    {
        InitializeComponent();
        _settings = SettingsStore.Load();
        Lang.Set(_settings.Language);

        _monitor = new NetMonitor(_settings);
        _monitor.SnapshotReady += OnSnapshot;
        _monitor.TransitionOccurred += OnTransition;
        _monitor.Log += msg => Dispatcher.Invoke(() => FooterText.Text = msg);

        HistoryList.ItemsSource = _history;
        LoadSettingsIntoUi();
        ApplyLang();
        // رویدادهای کلید پایش مودم پس از مقداردهی اولیه وصل می‌شوند تا میانه‌ی ساخت پنجره اجرا نشوند
        LocalCheck.Checked += LocalToggle_Changed;
        LocalCheck.Unchecked += LocalToggle_Changed;
        LoadHistory();
        InitTray();

        Loaded += (_, _) =>
        {
            StyleBtn(BtnLangFa, Lang.IsFa);
            StyleBtn(BtnLangEn, !Lang.IsFa);
            StyleSpeedSize();
            StyleProxyType();
            DataPathBox.Text = SettingsStore.Dir;
            if (!_started) BeginMonitoring();
            _ = RefreshModemTypesFromGitHubAsync();     // فقط فهرست مودم‌ها (بند ۳) — بدون دانلود پروفایل
        };

        // خلاصه ۲۴ ساعته هر ۳۰ ثانیه تازه می‌شود (بدون هیچ درخواست شبکه)
        _summaryTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _summaryTimer.Tick += (_, _) => UpdateSummary();
        _summaryTimer.Start();
    }

    private bool _started;
    public void BeginMonitoring()
    {
        if (_started) return;
        _started = true;
        ApplySettingsFromUi();
        _monitor.Start();
        FooterText.Text = Lang.MonitoringStarting;
        UpdateTray();
    }

    // ═══════════════════ زبان ═══════════════════

    private void BtnLangFa_Click(object sender, RoutedEventArgs e) => SwitchLang("fa");
    private void BtnLangEn_Click(object sender, RoutedEventArgs e) => SwitchLang("en");

    private void SwitchLang(string lang)
    {
        if ((_settings.Language == lang)) return;
        _settings.Language = lang;
        Lang.Set(lang);
        SettingsStore.Save(_settings);
        ApplyLang();
        if (_last != null) Render(_last);
    }

    private void ApplyLang()
    {
        bool fa = Lang.IsFa;
        FlowDirection = fa ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight;
        FontFamily = new FontFamily(fa ? "Tahoma, Segoe UI" : "Segoe UI, Tahoma");

        // زبان‌ها سرجای خود هستند؛ از نظر ظاهری فقط برجسته می‌شود
        StyleBtn(BtnLangFa, fa);
        StyleBtn(BtnLangEn, !fa);

        Title = $"{Lang.AppName} — {(fa ? "پایش کیفیت اینترنت" : "Internet quality monitor")}";
        AppTitle.Text = Lang.AppName;
        AppTagline.Text = Lang.AppTagline;
        BtnToggleMonitor.Content = _monitoring ? Lang.StopMonitor : Lang.StartMonitor;
        BtnCheckNow.Content = Lang.CheckNow;

        // تب‌ها
        TabIntlItem.Header = Lang.TabIntl;
        TabLocalItem.Header = Lang.TabLocal;
        TabDomesticItem.Header = Lang.TabDomestic;
        TabVpnItem.Header = Lang.TabVpn;
        TabAlarmItem.Header = Lang.TabAlarm;
        TabSettingsItem.Header = Lang.TabSettings;

        Of100Text.Text = Lang.Of100;
        MeteredText.Text = Lang.MeteredBadge;

        // بین‌الملل
        LblAvgPing.Text = Lang.AvgPing;
        LblJitter.Text = Lang.Jitter;
        LblLoss.Text = Lang.PacketLoss;
        LblCf.Text = Lang.CloudflareIntl;
        LblGoogle.Text = Lang.GoogleIntl;
        LblAlt.Text = Lang.FirefoxIntl;
        LblSpeedTest.Text = Lang.SpeedTest;
        SpeedSizeLight.Content = Lang.SpeedLight;
        SpeedSizeStd.Content = Lang.SpeedStandard;
        SpeedSizeFull.Content = Lang.SpeedFull;
        LblDownload.Text = Lang.Download;
        LblUpload.Text = Lang.Upload;
        BtnSpeed.Content = Lang.StartSpeed;
        SpeedHint.Text = Lang.SpeedHint;
        if (_last == null)
        {
            CfMs.Text = "—";
            GoogleMs.Text = "—";
            AltMs.Text = "—";
        }

        // داخلی
        LblDomStatus.Text = Lang.StatusLbl;
        LblDomCount.Text = Lang.SitesAnswered;
        LblDomAvg.Text = Lang.AvgPing;
        DomHint.Text = Lang.DomesticIntro;

        // مودم و خانه
        LocalIntroText.Text = Lang.LocalIntro;
        LblCause.Text = Lang.CauseTitle;
        LblGateway.Text = Lang.LblGateway;
        LblSignal.Text = Lang.LblSignal;
        LblIsp.Text = Lang.LblIsp;
        LblLocalHint.Text = Lang.CauseTitle;
        LocalHintText.Text = Lang.LocalIntro;
        LblSignalDetail.Text = Lang.LblSignalDetail;
        LblSignalTrend.Text = Lang.LblSignalTrend;
        LblModemUser.Text = Lang.LblModemUser;
        LblModemPass.Text = Lang.LblModemPass;
        LblSignalPath.Text = Lang.LblSignalPath;
        LblBand.Text = Lang.LblBandNet;                 // بند ۷: در انگلیسی فارسی نماند
        LblModemInfo.Text = Lang.LblModemInfo;          // بند ۸: جدول سایر اطلاعات
        LblManualReboot.Text = Lang.ManualRebootBtn;    // بند ۵
        BtnManualReboot.Content = Lang.ManualRebootBtn;
        ManualRebootHint.Text = Lang.ManualRebootHint;
        AlignModemValues();                             // بند ۶: اعداد زیر برچسب خودشان
        UpdateManualRebootState();
        SignalHistoryCheck.Content = Lang.SigHistory;
        ModemHttpsCheck.Content = Lang.SigHttps;
        if (_last != null) RenderLocal(_last);

        // فیلترشکن
        ProxyEnable.Content = Lang.ProxyEnableLbl;
        LblProxyType.Text = Lang.ProxyTypeLbl;
        LblProxyHost.Text = Lang.ProxyHostLbl;
        LblProxyPort.Text = Lang.ProxyPortLbl;
        ProxyHelpText.Text = Lang.ProxyHelp;
        LblProxyUser.Text = Lang.ProxyUserLbl;
        LblProxyPass.Text = Lang.ProxyPassLbl;
        ProxyAuthHint.Text = Lang.ProxyAuthHint;
        LblDirectIp.Text = Lang.DirectExitIp;
        LblProxyIp.Text = Lang.ProxyExitIp;
        if (_last?.Proxy == null) VpnResultTitle.Text = Lang.VpnStatusLbl;

        // آلارم
        LblInterval.Text = Lang.IntervalHealthy;
        LblFastInterval.Text = Lang.IntervalFast;
        SoundCheck.Content = Lang.SoundAlarm;
        NotifyCheck.Content = Lang.WinNotif;
        ColHdrTime.Text = Lang.ColTime;
        ColHdrEvent.Text = Lang.ColEvent;
        ColHdrDuration.Text = Lang.ColDuration;
        BtnClearHistory.Content = Lang.ClearHistory;
        BtnOpenFolder.Content = Lang.OpenDataFolder;
        LblSummary.Text = Lang.SummaryTitle;
        EmptyHistoryText.Text = Lang.NoHistory;

        var items = IntervalBox.Items.Cast<ComboBoxItem>().ToArray();
        if (items.Length == 4)
        {
            items[0].Content = Lang.Sec15; items[1].Content = Lang.Sec30;
            items[2].Content = Lang.Sec60; items[3].Content = Lang.Sec120;
        }
        var fits = FastIntervalBox.Items.Cast<ComboBoxItem>().ToArray();
        if (fits.Length == 3)
        {
            fits[0].Content = Lang.Sec5; fits[1].Content = Lang.Sec10; fits[2].Content = Lang.Sec15;
        }

        // تنظیمات — پایش مودم (کلید اصلی + نوع مودم + زیرمجموعه‌ها)
        LblStartupSection.Text = Lang.StartWithWin;
        LblLocalSection.Text = Lang.ModemMonitorSection;
        LocalCheck.Content = Lang.ModemMonitorEnableLbl;
        LblModemType.Text = Lang.ModemTypeLbl;
        ModemTypeHint.Text = Lang.ModemTypeHint;
        BtnProfilesOpen.Content = Lang.ProfilesOpenBtn;
        PopulateModemTypes();
        UpdateModemUiState();
        LblGatewayOverride.Text = Lang.GatewayOverrideLbl;
        LblModemPort.Text = Lang.GatewayHttpPortLbl;
        GatewayHint.Text = Lang.GatewayOverrideHint;
        GatewayPingCheck.Content = Lang.GatewayPingLbl;
        GatewayHttpCheck.Content = Lang.GatewayHttpLbl;
        StartupCheck.Content = Lang.StartupLbl;
        TrayCheck.Content = Lang.TrayLbl;
        LblDomesticSection.Text = Lang.DomesticSitesLbl;
        DomesticHint.Text = Lang.DomesticSitesHint;
        BtnSaveSettings.Content = Lang.SaveSettings;
        BtnResetSettings.Content = Lang.ResetSettings;
        LblDataSection.Text = Lang.AboutData;
        DataNote.Text = Lang.DataNote;
        LblDataPath.Text = Lang.DataPathLbl;
        LblAutoRebootSection.Text = Lang.AutoRebootSection;
        AutoRebootCheck.Content = Lang.AutoRebootEnableLbl;
        LblAutoRebootMinutes.Text = Lang.AutoRebootMinutesLbl;
        LblAutoRebootGap.Text = Lang.AutoRebootGapLbl;
        LblAutoRebootDaily.Text = Lang.AutoRebootDailyLbl;
        AutoRebootDryRunCheck.Content = Lang.AutoRebootDryRunLbl;
        AutoRebootNote.Text = Lang.AutoRebootNote;
        LblAutoRebootStatusTitle.Text = Lang.AutoRebootStatusTitle;
        UpdateAutoRebootStatus();
        FooterVersion.Text = "NetSanj " + Lang.AppVersion;

        UpdateTrayMenu();
        EmptyHistoryText.Visibility = _history.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (_last != null) Render(_last);
    }

    /// <summary>کپی تنظیمات فعلی رابط برای تست — بدون ذخیره روی دیسک و بدون اعمال روی پایشگر در حال اجرا</summary>
    private AppSettings BackupForUi()
    {
        var c = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(
            System.Text.Json.JsonSerializer.Serialize(_settings)) ?? new AppSettings();
        c.ProxyEnabled = ProxyEnable.IsChecked == true;
        c.ProxyType = _proxyType;
        c.ProxyHost = ProxyHostBox.Text.Trim();
        c.ProxyPort = int.TryParse(ProxyPortBox.Text.Trim(), out int p) ? p : 10808;
        c.ProxyUser = ProxyUserBox.Text.Trim();
        c.ProxyPass = ProxyPassBox.Text;
        return c;
    }

    private static void StyleBtn(Button b, bool active)
    {
        b.ApplyTemplate();
        if (b.Template?.FindName("lb", b) is Border lb) lb.Background = new SolidColorBrush(active ? Color.FromRgb(0x1E, 0x2A, 0x3A) : Colors.Transparent);
        if (b.Template?.FindName("lb2", b) is Border lb2) lb2.Background = new SolidColorBrush(active ? Color.FromRgb(0x1E, 0x2A, 0x3A) : Colors.Transparent);
        b.Foreground = new SolidColorBrush(active ? Color.FromRgb(0xE8, 0xED, 0xF5) : Color.FromRgb(0x93, 0xA0, 0xB4));
    }

    // ═══════════════════ تنظیمات ═══════════════════

    private void LoadSettingsIntoUi()
    {
        ProxyEnable.IsChecked = _settings.ProxyEnabled;
        ProxyHostBox.Text = _settings.ProxyHost;
        ProxyPortBox.Text = _settings.ProxyPort.ToString();
        ProxyUserBox.Text = _settings.ProxyUser;
        ProxyPassBox.Text = _settings.ProxyPass;
        _proxyType = _settings.ProxyType == "HTTP" ? "HTTP" : "SOCKS5";
        StyleProxyType();

        LocalCheck.IsChecked = _settings.LocalEnabled;
        GatewayBox.Text = _settings.GatewayOverride;
        ModemPortBox.Text = _settings.GatewayHttpPort.ToString();
        GatewayPingCheck.IsChecked = _settings.GatewayPingEnabled;
        GatewayHttpCheck.IsChecked = _settings.GatewayHttpEnabled;
        SignalHistoryCheck.IsChecked = _settings.SignalHistoryEnabled;
        ModemHttpsCheck.IsChecked = _settings.ModemHttpsFirst;
        ModemUserBox.Text = _settings.ModemLoginUser;
        ModemPassBox.Text = _settings.ModemLoginPass;
        SignalPathBox.Text = _settings.ModemSignalPath;
        AutoRebootCheck.IsChecked = _settings.AutoRebootEnabled;
        AutoRebootMinutesBox.Text = _settings.AutoRebootOutageMinutes.ToString();
        AutoRebootGapBox.Text = _settings.AutoRebootMinGapHours.ToString();
        AutoRebootDailyBox.Text = _settings.AutoRebootDailyMax.ToString();
        AutoRebootDryRunCheck.IsChecked = _settings.AutoRebootDryRun;

        SoundCheck.IsChecked = _settings.SoundEnabled;
        NotifyCheck.IsChecked = _settings.NotifyEnabled;
        TrayCheck.IsChecked = _settings.MinimizeToTray;
        StartupCheck.IsChecked = _settings.StartWithWindows;
        DomesticBox.Text = string.Join(Environment.NewLine, _settings.DomesticSites);

        SetComboByTag(IntervalBox, _settings.CheckIntervalSec);
        SetComboByTag(FastIntervalBox, _settings.FastIntervalSec);
        _speedMb = _settings.SpeedMb;
        StyleSpeedSize();
    }

    private static void SetComboByTag(ComboBox cb, int value)
    {
        foreach (var item in cb.Items.OfType<ComboBoxItem>())
        {
            if (item.Tag?.ToString() == value.ToString()) { cb.SelectedItem = item; return; }
        }
        cb.SelectedIndex = 0;
    }

    private static int GetComboTag(ComboBox cb, int fallback) =>
        cb.SelectedItem is ComboBoxItem it && int.TryParse(it.Tag?.ToString(), out int v) ? v : fallback;

    private void ApplySettingsFromUi()
    {
        _settings.Language = Lang.IsFa ? "fa" : "en";
        _settings.ProxyEnabled = ProxyEnable.IsChecked == true;
        _settings.ProxyHost = ProxyHostBox.Text.Trim();
        _settings.ProxyPort = int.TryParse(ProxyPortBox.Text.Trim(), out int p) ? p : 10808;
        _settings.ProxyType = _proxyType;
        _settings.ProxyUser = ProxyUserBox.Text.Trim();
        _settings.ProxyPass = ProxyPassBox.Text;
        _settings.LocalEnabled = LocalCheck.IsChecked == true;
        _settings.GatewayOverride = GatewayBox.Text.Trim();
        _settings.GatewayHttpPort = int.TryParse(ModemPortBox.Text.Trim(), out int gp) && gp > 0 ? gp : 80;
        _settings.GatewayPingEnabled = GatewayPingCheck.IsChecked == true;
        _settings.GatewayHttpEnabled = GatewayHttpCheck.IsChecked == true;
        _settings.SignalHistoryEnabled = SignalHistoryCheck.IsChecked == true;
        bool httpsWas = _settings.ModemHttpsFirst;
        _settings.ModemHttpsFirst = ModemHttpsCheck.IsChecked == true;
        if (httpsWas != _settings.ModemHttpsFirst) LocalNet.ResetMci();
        _settings.ModemLoginUser = ModemUserBox.Text.Trim();
        _settings.ModemLoginPass = ModemPassBox.Text;
        _settings.ModemSignalPath = SignalPathBox.Text.Trim();
        _settings.AutoRebootEnabled = AutoRebootCheck.IsChecked == true;
        _settings.AutoRebootOutageMinutes = int.TryParse(AutoRebootMinutesBox.Text.Trim(), out int rebootMinutes) ? Math.Clamp(rebootMinutes, 1, 60) : 5;
        AutoRebootMinutesBox.Text = _settings.AutoRebootOutageMinutes.ToString();
        _settings.AutoRebootMinGapHours = int.TryParse(AutoRebootGapBox.Text.Trim(), out int rebootGap) ? Math.Clamp(rebootGap, 1, 24) : 3;
        AutoRebootGapBox.Text = _settings.AutoRebootMinGapHours.ToString();
        _settings.AutoRebootDailyMax = int.TryParse(AutoRebootDailyBox.Text.Trim(), out int rebootDaily) ? Math.Clamp(rebootDaily, 0, 10) : 0;
        AutoRebootDailyBox.Text = _settings.AutoRebootDailyMax.ToString();
        _settings.AutoRebootDryRun = AutoRebootDryRunCheck.IsChecked == true;

        _settings.ModemType = SelectedModemTypeTag();

        _settings.SoundEnabled = SoundCheck.IsChecked == true;
        _settings.NotifyEnabled = NotifyCheck.IsChecked == true;
        _settings.MinimizeToTray = TrayCheck.IsChecked == true;
        _settings.StartWithWindows = StartupCheck.IsChecked == true;

        _settings.CheckIntervalSec = GetComboTag(IntervalBox, 60);
        _settings.FastIntervalSec = GetComboTag(FastIntervalBox, 5);
        _settings.SpeedMb = _speedMb;

        var sites = DomesticBox.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(x => x.Length > 3).Distinct().Take(10).ToArray();
        if (sites.Length > 0) _settings.DomesticSites = sites;

        SettingsStore.Save(_settings);
        ApplyStartup(_settings.StartWithWindows);
        UpdateAutoRebootStatus();
    }

    private void BtnSaveSettings_Click(object sender, RoutedEventArgs e)
    {
        ApplySettingsFromUi();
        FooterText.Text = Lang.SettingsSaved + " — " + DateTime.Now.ToString("HH:mm:ss");
    }

    private static void ApplyStartup(bool enable)
    {
        try
        {
            string exe = Environment.ProcessPath ?? System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName ?? "";
            if (string.IsNullOrEmpty(exe)) return;
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (key == null) return;
            if (enable) key.SetValue("NetSanj", $"\"{exe}\" --tray");
            else if (key.GetValue("NetSanj") != null) key.DeleteValue("NetSanj");
        }
        catch { }
    }

    // ═══════════════════ انتخاب‌گرها ═══════════════════

    private void SpeedSize_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && int.TryParse(b.Tag?.ToString(), out int mb))
        {
            _speedMb = mb;
            StyleSpeedSize();
            _settings.SpeedMb = mb;
            SettingsStore.Save(_settings);
        }
    }

    private void StyleSpeedSize()
    {
        StyleSegBtn(SpeedSizeLight, _speedMb == 1);
        StyleSegBtn(SpeedSizeStd, _speedMb == 5);
        StyleSegBtn(SpeedSizeFull, _speedMb == 25);
    }

    private static void StyleSegBtn(Button b, bool active)
    {
        b.ApplyTemplate();
        var key = b.Name switch { "SpeedSizeLight" => "sb", "SpeedSizeStd" => "sb2", _ => "sb3" };
        if (b.Template?.FindName(key, b) is Border br)
            br.Background = new SolidColorBrush(active ? Color.FromRgb(0x24, 0x3A, 0x55) : Color.FromRgb(0x1C, 0x24, 0x31));
    }

    private void ProxyType_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is string t)
        {
            _proxyType = t;
            StyleProxyType();
        }
    }

    private void StyleProxyType()
    {
        ProxyTypeSocks.ApplyTemplate(); ProxyTypeHttp.ApplyTemplate();
        if (ProxyTypeSocks.Template?.FindName("tb", ProxyTypeSocks) is Border b1)
            b1.Background = new SolidColorBrush(_proxyType == "SOCKS5" ? Color.FromRgb(0x24, 0x3A, 0x55) : Color.FromRgb(0x1C, 0x24, 0x31));
        if (ProxyTypeHttp.Template?.FindName("tb2", ProxyTypeHttp) is Border b2)
            b2.Background = new SolidColorBrush(_proxyType == "HTTP" ? Color.FromRgb(0x24, 0x3A, 0x55) : Color.FromRgb(0x1C, 0x24, 0x31));
    }

    private void ProxyPort_PreviewTextInput(object sender, System.Windows.Input.TextCompositionEventArgs e)
    {
        e.Handled = !Regex.IsMatch(e.Text, "^[0-9]+$");
    }

    // ═══════════════════ دریافت نتایج ═══════════════════

    private void OnSnapshot(Snapshot s) => Dispatcher.BeginInvoke(() => Render(s));

    private void OnTransition(Transition t)
    {
        // فیلترشکن رویداد جداگانه‌ای است و نباید با ضدلرزش سطح قاطی شود
        if (t.Kind is TransitionKind.VpnUp or TransitionKind.VpnDown)
        {
            Dispatcher.BeginInvoke(() => HandleVpnTransition(t));
            return;
        }

        string key = t.FromLevel + ">" + t.ToLevel;
        if (key == _lastTransitionKey && (DateTime.Now - _lastTransitionAt).TotalSeconds < 3) return;
        _lastTransitionKey = key; _lastTransitionAt = DateTime.Now;

        Dispatcher.BeginInvoke(() =>
        {
            string duration = "";
            if (t.ToLevel == 3) _outageStart = DateTime.Now;
            if (_outageStart != DateTime.MinValue && t.ToLevel <= 1)
            {
                duration = Lang.Duration(DateTime.Now - _outageStart);
                _outageStart = DateTime.MinValue;
            }

            AddHistoryRow(t, duration);
            if (t.ToLevel == 3) _outageLog.Add((t.Time, 3));

            if (t.ToLevel == 3)
            {
                if (_settings.SoundEnabled) SystemSounds.Hand.Play();
                if (_settings.NotifyEnabled)
                    TrayBalloon(Lang.EvBalloonDownTitle,
                        t.Snapshot != null && t.Snapshot.Cause != FaultCause.Unknown
                            ? Lang.EvBalloonCause(t.Snapshot.Cause)
                            : Lang.NextCheckSoon);
            }
            else if (t.ToLevel == 1)
            {
                if (_settings.SoundEnabled) SystemSounds.Asterisk.Play();
                if (_settings.NotifyEnabled) TrayBalloon(Lang.EvBalloonUpTitle, t.Snapshot != null ? ScoreSub(t.Snapshot) : "");
            }
            else if (t.ToLevel == 2)
            {
                if (_settings.SoundEnabled) SystemSounds.Exclamation.Play();
                if (_settings.NotifyEnabled) TrayBalloon(Lang.EvBalloonUnstableTitle, Lang.EvText(t.Kind));
            }

            UpdateTray();
            UpdateSummary();
        });
    }

    private void HandleVpnTransition(Transition t)
    {
        AddHistoryRow(t, "");
        if (t.Kind == TransitionKind.VpnUp)
        {
            if (_settings.SoundEnabled) SystemSounds.Asterisk.Play();
            if (_settings.NotifyEnabled) TrayBalloon(Lang.EvBalloonVpnUpTitle, Lang.EvText(t.Kind));
        }
        else
        {
            if (_settings.SoundEnabled) SystemSounds.Exclamation.Play();
            if (_settings.NotifyEnabled) TrayBalloon(Lang.EvBalloonVpnDownTitle, Lang.EvText(t.Kind));
        }
        UpdateTray();
        UpdateSummary();
    }

    private void AddHistoryRow(Transition t, string duration)
    {
        var row = new HistoryRow
        {
            Time = t.Time.ToString("HH:mm:ss"),
            Date = t.Time.ToString("yyyy-MM-dd"),
            Event = Lang.EvText(t.Kind) +
                    (t.Snapshot != null && t.ToLevel >= 2 && t.Snapshot.Cause != FaultCause.Unknown
                        ? " · " + Lang.CauseShort(t.Snapshot.Cause) : ""),
            Duration = duration,
            IsBad = t.ToLevel == 3 || t.Kind is TransitionKind.VpnDown or TransitionKind.Down or TransitionKind.PartialDown,
            IsWarn = t.ToLevel == 2 && t.Kind is not TransitionKind.VpnDown,
        };
        if (t.Kind is TransitionKind.VpnUp or TransitionKind.VpnDown) { row.IsBad = t.Kind == TransitionKind.VpnDown; row.IsWarn = false; }

        _history.Insert(0, row);
        while (_history.Count > 300) _history.RemoveAt(_history.Count - 1);
        EmptyHistoryText.Visibility = Visibility.Collapsed;
        AppendHistoryCsv(row);
    }

    private string ScoreSub(Snapshot s) => $"{Lang.QualityLabel}: {s.Score} — {Lang.Quality(s.Score)}";

    private void UpdateSummary()
    {
        try
        {
            var (healthy, warn, down, total) = _monitor.RecentStats(TimeSpan.FromHours(24));
            // مدت قطعی‌ها: از زمان شروع تا پایان هر قطعی (تعیین‌شده از تاریخچه‌ی محلی)
            var downEvents = _outageLog.Where(o => o.t >= DateTime.Now.AddHours(-24)).ToList();
            int downCount = down > 0 ? Math.Max(downEvents.Count, 1) : 0;
            var downFor = down > 0 && _outageStart != DateTime.MinValue
                ? Lang.Duration(DateTime.Now - _outageStart)
                : Lang.Duration(TimeSpan.Zero);
            int pct = total == 0 ? 0 : (int)Math.Round(100.0 * healthy / total);
            SummaryText.Text = Lang.SummaryLine(total, pct, downCount, downFor);
        }
        catch { }
    }

    /// <summary>
    /// وضعیت ریبوت خودکار: آخرین تلاش، نتیجه، تأیید، تعداد در بازه، علت جلوگیری و زودترین ریبوت بعدی (گزارش ۶.۳)
    /// </summary>
    private void UpdateAutoRebootStatus()
    {
        var st = _monitor.RebootStatus;
        if (st.LastTryAt == null)
        {
            AutoRebootStatus.Text = Lang.AutoRebootNever;
            return;
        }

        var parts = new List<string>
        {
            Lang.AutoRebootLastTry(st.LastTryAt.Value) + " — " + Lang.RebootOutcomeText(st.LastOutcome ?? RebootOutcome.NotSent)
        };
        string verify = Lang.RebootVerifyText(st.Verify);
        if (verify.Length > 0) parts.Add(verify);
        parts.Add(Lang.AutoRebootAttempts(st.AttemptsInWindow));
        if (_settings.AutoRebootDryRun) parts.Add(Lang.AutoRebootDryRunActive);
        if (st.OutageMinutes >= 0)
            parts.Add(Lang.AutoRebootOutage(st.OutageMinutes, st.ThresholdMinutes));

        string block = Lang.RebootBlockText(st.LastBlock);
        if (block.Length > 0 &&
            st.LastBlock is RebootBlockReason.PendingVerification or RebootBlockReason.DnsOnlyFailure
                or RebootBlockReason.IpPathAvailable
                or RebootBlockReason.RateLimited or RebootBlockReason.CooldownActive
                or RebootBlockReason.DailyLimitReached or RebootBlockReason.DryRun
                or RebootBlockReason.BelowThreshold or RebootBlockReason.MissingCredentials
                or RebootBlockReason.ModemNotReady or RebootBlockReason.GatewayDown)
            parts.Add(block);

        if (st.NextAllowedAt is DateTime next)
        {
            var span = next - DateTime.Now;
            if (span < TimeSpan.Zero) span = TimeSpan.Zero;
            if (st.Pending || st.LastBlock is RebootBlockReason.CooldownActive or RebootBlockReason.RateLimited or RebootBlockReason.PendingVerification)
                parts.Add(Lang.AutoRebootNext(span));
        }

        AutoRebootStatus.Text = string.Join(Environment.NewLine, parts);
    }

    // ═══════════════════ پایش مودم — کلید اصلی و زیرمجموعه‌ها ═══════════════════

    /// <summary>گزینه‌های نوع مودم — اگر فهرست گیتهاب رسیده باشد از همان ساخته می‌شود (فقط فهرست، بدون دانلود)؛
    /// وگرنه فهرست داخلیِ ثابت به کار می‌رود. برچسب‌ها دوزبانه‌اند و با تغییر زبان دوباره ساخته می‌شوند.</summary>
    private void PopulateModemTypes()
    {
        string current = (_settings.ModemType ?? "").Trim();
        _populatingModemTypes = true;
        try
        {
        ModemProfileStore.Reload();   // فقط پوشه‌ی کاربر — هیچ پروفایلی داخل برنامه نیست
        ModemTypeBox.Items.Clear();
        void Add(string tag, string label) =>
            ModemTypeBox.Items.Add(new ComboBoxItem { Content = label, Tag = tag });
        // برچسب از پروفایلِ دانلودشده (اگر هست)، سپس برچسب فهرست گیتهاب، سپس متن ثابت
        string LabelOf(string profileId, string fallback)
        {
            string l = ModemProfileStore.Get(profileId)?.LabelText(Lang.IsFa) ?? "";
            if (l.Length > 0) return l;
            var entry = _modemIndex?.FirstOrDefault(e => string.Equals(e.Id, profileId, StringComparison.OrdinalIgnoreCase));
            if (entry != null)
            {
                l = entry.Label(Lang.IsFa);
                if (l.Length > 0) return l;
            }
            return fallback;
        }
        Add("", Lang.ModemTypeNone);
        Add("auto", Lang.ModemTypeAuto);
        if (_modemIndex is { Count: > 0 })
        {
            // فهرست رسمی گیتهاب (index.json) — «برنامه فقط لیست مودم‌ها را از گیتهاب بگیره» (بند ۳)
            bool hasGeneric = false;
            foreach (var e in _modemIndex)
            {
                Add(e.Id, LabelOf(e.Id, e.Label(Lang.IsFa)));
                if (string.Equals(e.Id, "generic", StringComparison.OrdinalIgnoreCase)) hasGeneric = true;
            }
            if (!hasGeneric) Add("generic", LabelOf("generic", Lang.ModemTypeGeneric));
        }
        else
        {
            // فهرست داخلی — فقط وقتی فهرست گیتهاب هنوز نرسیده (آفلاین)
            Add("mci-lt643", LabelOf("mci-lt643", Lang.ModemTypeLt643));
            Add("mci-ha6400", LabelOf("mci-ha6400", Lang.ModemTypeHa6400));
            Add("huawei", LabelOf("huawei-lte", Lang.ModemTypeHuawei));
            Add("zte", LabelOf("zte-lte", Lang.ModemTypeZte));
            Add("generic", LabelOf("generic", Lang.ModemTypeGeneric));
        }
        ModemTypeBox.SelectedIndex = 1; // auto — پیش‌فرضِ ایمن برای مقادیر ناشناخته
        foreach (ComboBoxItem it in ModemTypeBox.Items)
            if ((it.Tag?.ToString() ?? "") == current) { ModemTypeBox.SelectedItem = it; break; }
        UpdateProfilesStatusText();
        }
        finally { _populatingModemTypes = false; }
    }

    /// <summary>دریافت «فقط فهرست» مودم‌ها از گیتهاب (بند ۳) — هیچ پروفایلی دانلود نمی‌شود؛ خطا = فهرست داخلی می‌ماند</summary>
    private async Task RefreshModemTypesFromGitHubAsync()
    {
        try
        {
            var (entries, errFa, errEn) = await Task.Run(() => ModemProfileStore.FetchIndexAsync(_settings)).ConfigureAwait(true);
            if (entries != null)
            {
                _modemIndex = entries;
                PopulateModemTypes();   // بازسازی از فهرست تازه + حفظ انتخاب فعلی
                ApplyModemSettingsVisibility();
            }
            else
            {
                ProfilesStatus.Text = Lang.ProfilesListFailed;
            }
        }
        catch { ProfilesStatus.Text = Lang.ProfilesListFailed; }
    }

    /// <summary>وضعیت بارگذاری پروفایل‌ها (استاندارد NMP-1) — تعداد + خطاهای احتمالی</summary>
    private void UpdateProfilesStatusText()
    {
        try
        {
            ProfilesStatus.Text = Lang.ProfilesStatusText(
                ModemProfileStore.Profiles.Count, ModemProfileStore.LoadErrors.Count);
        }
        catch { }
    }

    /// <summary>دانلود «فقط همان یک پروفایل» انتخاب‌شده‌ی دستی (بند ۲) — در پس‌زمینه؛ نتیجه در وضعیت پروفایل‌ها</summary>
    private async Task DownloadManualProfileAsync(string typeTag)
    {
        string profileId = ModemProfileStore.NormalizeLegacyType(typeTag);
        if (profileId.Length == 0 || profileId == "auto") return;
        ProfilesStatus.Text = Lang.ProfilesListFetching;
        try
        {
            var res = await Task.Run(() => ModemProfileStore.EnsureProfileAsync(profileId, _settings)).ConfigureAwait(true);
            ProfilesStatus.Text = res.Ok && (res.Added > 0 || res.Updated > 0)
                ? Lang.ProfileManualDownloaded(ModemProfileStore.Get(profileId)?.LabelText(Lang.IsFa) ?? profileId)
                : (Lang.IsFa ? res.MessageFa : res.MessageEn);
            PopulateModemTypes();   // برچسب تازه از پروفایل دانلودشده
            ApplyModemSettingsVisibility();
        }
        catch { ProfilesStatus.Text = Lang.ProfilesListFailed; }
    }

    /// <summary>تشخیص خودکار (بند ۱): مدل/برند مودم شناسایی‌شده → دانلود «فقط همان یک پروفایل» — یک بار در هر نشست</summary>
    private void MaybeAutoDownloadDetectedProfile(Snapshot s)
    {
        try
        {
            if (!_settings.ModemMonitoringActive) return;
            string typeTag = SelectedModemTypeTag();
            if (typeTag != "auto") return;                       // انتخاب دستی → فقط همان (بند ۲)
            string id = ModemProfileStore.ProfileIdFor(s.Modem?.Model, s.Modem?.Vendor);
            if (id.Length == 0) return;                          // ناشناخته → هیچ دانلودی
            if (DateTime.Now < _profileDownloadCooldown) return;
            if (!_profileDownloadsTried.Add(id)) return;         // در همین نشست قبلاً تلاش شده
            _ = AutoDownloadDetectedProfileAsync(id);
        }
        catch { }
    }

    private async Task AutoDownloadDetectedProfileAsync(string profileId)
    {
        try
        {
            var res = await Task.Run(() => ModemProfileStore.EnsureProfileAsync(profileId, _settings)).ConfigureAwait(true);
            if (res.Ok && (res.Added > 0 || res.Updated > 0))
            {
                ProfilesStatus.Text = Lang.ProfileAutoDownloaded(ModemProfileStore.Get(profileId)?.LabelText(Lang.IsFa) ?? profileId);
                PopulateModemTypes();
                ApplyModemSettingsVisibility();
            }
            else if (res.Ok)
            {
                // چیزی دانلود نشد (به‌روز بود یا نسخه‌ی محلی حفظ شد) — پیام واقعیِ دوزبانه‌ی Store
                ProfilesStatus.Text = Lang.IsFa ? res.MessageFa : res.MessageEn;
            }
            else
            {
                // شبکه/فهرست نبود — چند دقیقه بعد دوباره اجازه‌ی تلاش بده
                _profileDownloadsTried.Remove(profileId);
                _profileDownloadCooldown = DateTime.Now.AddMinutes(5);
                ProfilesStatus.Text = Lang.ProfileAutoDownloadFailed;
            }
        }
        catch
        {
            _profileDownloadsTried.Remove(profileId);
            _profileDownloadCooldown = DateTime.Now.AddMinutes(5);
        }
    }

    private void BtnProfilesOpen_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(ModemProfileStore.UserDir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = ModemProfileStore.UserDir,
                UseShellExecute = true
            });
        }
        catch { }
    }

    private string SelectedModemTypeTag() =>
        ModemTypeBox.SelectedItem is ComboBoxItem it ? it.Tag?.ToString() ?? "" : "";

    /// <summary>تب «مودم و خانه» فقط وقتی دیده می‌شود که پایش مودم فعال و نوع مودم انتخاب شده باشد؛ سایر تنظیمات زیرمجموعه‌ی آن‌اند</summary>
    private void UpdateModemUiState()
    {
        bool monitoring = LocalCheck.IsChecked == true;
        bool typeSelected = SelectedModemTypeTag().Length > 0;
        ModemSettingsPanel.IsEnabled = monitoring;                 // زیرمجموعه‌ها با خاموشی پایش، غیرفعال می‌شوند
        bool showTab = monitoring && typeSelected;                 // تب فقط با فعال بودن + انتخاب نوع
        TabLocalItem.Visibility = showTab ? Visibility.Visible : Visibility.Collapsed;
        if (!showTab && TabLocalItem.IsSelected) Tabs.SelectedIndex = 0;   // تب پنهان نباید انتخاب‌شده بماند
        ApplyModemSettingsVisibility();                            // بند ۴: تنظیمات زیرین با نوع مودم عوض می‌شوند
    }

    /// <summary>بند ۴: نمایش/عدم نمایش تنظیمات زیرین پایش مودم بر اساس نوع مودم انتخاب‌شده (و مدل شناسایی‌شده)</summary>
    private void ApplyModemSettingsVisibility()
    {
        string tag = SelectedModemTypeTag();
        bool mci = tag is "mci-lt643" or "mci-ha6400";
        bool auto = tag == "auto";
        // مسیر API سیگنال برای MCI لازم نیست — درایور اختصاصی خودش سیگنال را می‌خواند
        bool mciDetected = _last?.Modem?.MciDetected == true;
        SignalPathPanel.Visibility = mci || (auto && mciDetected) ? Visibility.Collapsed : Visibility.Visible;
        // ریبوت خودکار مخصوص مودم‌های MCI است — برای Huawei/ZTE/عمومی نمایش داده نمی‌شود
        AutoRebootPanel.Visibility = (mci || auto) ? Visibility.Visible : Visibility.Collapsed;
        UpdateManualRebootState();
    }

    private void LocalToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_settings == null) return;
        _settings.LocalEnabled = LocalCheck.IsChecked == true;
        UpdateModemUiState();
    }

    private void ModemType_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_settings == null) return;
        if (ModemTypeBox.SelectedItem is ComboBoxItem it)
        {
            string tag = it.Tag?.ToString() ?? "";
            _settings.ModemType = tag;
            UpdateModemUiState();
            // بند ۲: در انتخاب دستی فقط «همان یک پروفایل» دانلود می‌شود (auto → تشخیص خودکار هنگام پایش)
            if (!_populatingModemTypes && tag.Length > 0 && tag != "auto")
                _ = DownloadManualProfileAsync(tag);
        }
    }

    private void Render(Snapshot s)
    {
        _last = s;
        UpdateAutoRebootStatus();

        var color = s.Level switch
        {
            1 => Color.FromRgb(0x35, 0xD0, 0x7F),
            2 => Color.FromRgb(0xF5, 0xB9, 0x4A),
            3 => Color.FromRgb(0xFF, 0x5E, 0x5E),
            _ => Color.FromRgb(0x93, 0xA0, 0xB4)
        };
        StatusLamp.Fill = new SolidColorBrush(color);
        HaloRing.Fill = new SolidColorBrush(Color.FromArgb(0x60, color.R, color.G, color.B));
        StatusTitle.Text = StatusTextOf(s);
        StatusSub.Text = s.Level == 0 ? "" : ScoreSub(s);
        FooterText.Text = Lang.LastCheck(s.Time, _settings.CheckIntervalSec, _settings.FastIntervalSec) +
            (s.Metered ? " · " : "");

        StatusGlyph.Data = s.Level switch
        {
            1 => Geometry.Parse("M 8 15 L 13 20 L 25 8"),
            2 => Geometry.Parse("M 16 5 L 16 17 M 16 22 L 16 24"),
            3 => Geometry.Parse("M 9 9 L 23 23 M 23 9 L 9 23"),
            _ => Geometry.Parse("M 8 16 L 24 16")
        };

        ScoreBig.Text = s.Level == 0 ? "—" : s.Score.ToString();
        ScoreBadge.Background = new SolidColorBrush(Color.FromArgb(0x40, color.R, color.G, color.B));
        ScoreText.Foreground = new SolidColorBrush(color);
        ScoreText.Text = s.Level == 0 ? "—" : $"{Lang.Quality(s.Score)} — {s.Score}/100";
        DrawScoreArc(s.Score, color);

        MeteredBadge.Visibility = s.Metered ? Visibility.Visible : Visibility.Collapsed;

        var (vtext, vcolor) = s.Vpn switch
        {
            VpnStatus.Active => (Lang.VpnBadgeOn, Color.FromRgb(0x35, 0xD0, 0x7F)),
            VpnStatus.Inactive => (Lang.VpnBadgeOff, Color.FromRgb(0x93, 0xA0, 0xB4)),
            VpnStatus.NotWorking => (Lang.VpnBadgeDead, Color.FromRgb(0xFF, 0x5E, 0x5E)),
            _ => (Lang.VpnBadgeUnknown, Color.FromRgb(0x93, 0xA0, 0xB4))
        };
        VpnBadgeText.Text = vtext;
        VpnBadgeText.Foreground = new SolidColorBrush(vcolor);
        VpnBadge.Background = new SolidColorBrush(Color.FromArgb(0x30, vcolor.R, vcolor.G, vcolor.B));

        // بین‌الملل
        IntlAvg.Text = s.Intl.Ok ? ((int)s.Intl.AvgMs).ToString() : "—";
        IntlJitter.Text = s.Intl.Ok ? ((int)s.Intl.JitterMs).ToString() : "—";
        IntlLoss.Text = s.Intl.PacketLossPct.ToString("0.#");
        CfDot.Fill = DotBrush(s.Intl.CfOk);
        GoogleDot.Fill = DotBrush(s.Intl.GoogleOk);
        AltDot.Fill = DotBrush(s.Intl.AltOk);
        CfMs.Text = s.Intl.CfOk ? $"{s.Intl.CfMs} ms" : Lang.NoAnswer;
        GoogleMs.Text = s.Intl.GoogleOk ? $"{s.Intl.GoogleMs} ms" : Lang.NoAnswer;
        AltMs.Text = s.Intl.AltOk ? $"{s.Intl.AltMs} ms" : Lang.NoAnswer;

        // داخلی
        int domOk = s.Domestic.Sites.Count(x => x.Ok);
        int domAll = s.Domestic.Sites.Count;
        DomStatus.Text = domAll == 0 ? "—" : domOk == domAll ? Lang.Healthy : domOk == 0 ? Lang.Down : Lang.Partial;
        DomStatus.Foreground = new SolidColorBrush(domAll > 0 && domOk == domAll
            ? Color.FromRgb(0x35, 0xD0, 0x7F)
            : domOk == 0 ? Color.FromRgb(0xFF, 0x5E, 0x5E) : Color.FromRgb(0xF5, 0xB9, 0x4A));
        DomCount.Text = $"{domOk} / {domAll}";
        DomAvg.Text = domOk > 0 ? ((int)s.Domestic.AvgMs).ToString() : "—";

        DomList.Children.Clear();
        foreach (var site in s.Domestic.Sites)
        {
            var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var dot = new Ellipse { Width = 9, Height = 9, Fill = DotBrush(site.Ok), VerticalAlignment = VerticalAlignment.Center };
            var name = new TextBlock
            {
                Text = site.Host, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis, FlowDirection = System.Windows.FlowDirection.LeftToRight
            };
            // برچسب سرعت: سریع / متوسط / کند
            string lat = site.Ok
                ? (site.Ms < 350 ? Lang.LatFast : site.Ms < 1200 ? Lang.LatMid : Lang.LatSlow)
                : Lang.SiteError(site.Error);
            var ms = new TextBlock
            {
                Text = site.Ok ? $"{site.Ms} ms · {lat}" : lat,
                FontSize = 12,
                Foreground = new SolidColorBrush(site.Ok
                    ? (site.Ms < 350 ? Color.FromRgb(0x35, 0xD0, 0x7F) : site.Ms < 1200 ? Color.FromRgb(0x93, 0xA0, 0xB4) : Color.FromRgb(0xF5, 0xB9, 0x4A))
                    : Color.FromRgb(0xFF, 0x7B, 0x7B)),
                VerticalAlignment = VerticalAlignment.Center,
                FlowDirection = System.Windows.FlowDirection.LeftToRight,
                Margin = new Thickness(10, 0, 0, 0)
            };
            Grid.SetColumn(dot, 0); Grid.SetColumn(name, 1); Grid.SetColumn(ms, 2);
            row.Children.Add(dot); row.Children.Add(name); row.Children.Add(ms);
            DomList.Children.Add(row);
        }
        DomHint.Text = s.Domestic.Ok ? Lang.DomesticHintOk : Lang.DomesticHintFail;
        if (s.DomesticWarn > 0) DomHint.Text += " · " + Lang.SlowSites(s.DomesticWarn);

        RenderLocal(s);

        // فیلترشکن
        DirectIpText.Text = s.DirectGeo == null ? "—" : $"{s.DirectGeo.Ip}  ({s.DirectGeo.Country})";
        if (s.DirectGeo != null && s.GeoAgeSec > 120)
            DirectIpText.Text += "  ·  " + (Lang.IsFa ? $"{s.GeoAgeSec / 60} دقیقه پیش" : $"{s.GeoAgeSec / 60} min old");
        ProxyIpText.Text = s.Proxy?.ExitGeo == null ? "—" : $"{s.Proxy.ExitGeo.Ip}  ({s.Proxy.ExitGeo.Country})";
        VpnResultTitle.Text = s.Vpn switch
        {
            VpnStatus.Active => Lang.VpnOn,
            VpnStatus.Inactive => Lang.VpnOff,
            VpnStatus.NotWorking => Lang.VpnDead,
            _ => Lang.VpnUnknown
        };
        VpnResultDetail.Text = Lang.VpnDetail(s);
        if (s.VpnCase is VpnCase.ProxyUnreachable && s.Proxy != null && s.Proxy.Error.Length > 0)
            VpnResultDetail.Text += "\n" + Lang.ProxyError(s.Proxy.Error);
        VpnResultBox.BorderBrush = new SolidColorBrush(Color.FromArgb(0x50, vcolor.R, vcolor.G, vcolor.B));

        UpdateTray();
    }

    /// <summary>سه لایه‌ی «مودم → سیگنال → بیرون» را با رنگ و متن وضعیت پر می‌کند</summary>
    private void RenderLocal(Snapshot s)
    {
        var local = s.Local;
        var sig = s.Signal;

        // ── لایه ۱: مودم ──
        bool? modemOk = local == null || !local.Enabled ? null : local.ModemReachable;
        GatewayIpText.Text = local == null || local.GatewayIp.Length == 0 ? Lang.LocalNone : local.GatewayIp;
        GatewayStateText.Text = modemOk switch
        {
            true => Lang.LocalReachable,
            false => Lang.LocalUnreachable,
            _ => Lang.LocalUnknown
        };
        GatewayDot.Fill = StatusDot(modemOk);
        GatewayPingText.Text = local != null && local.GatewayMs >= 0
            ? $"{local.GatewayMs:0} ms" + (local.GatewayLossPct > 0 ? $"  ·  {local.GatewayLossPct}%" : "")
            : Lang.LocalNone;
        ModemPageText.Text = local switch
        {
            null => "",
            { Enabled: false, Error.Length: > 0 } => Lang.ModemNote(local.Error),
            { ModemPageReachable: false, ModemReachable: true } => local.ModemPageNote.Length > 0 ? Lang.ModemNote(local.ModemPageNote) : Lang.LocalModemNoPage,
            { ModemPageReachable: false, ModemReachable: false } when local.GatewayIp.Length > 0 => local.Error.Length > 0 ? Lang.ModemNote(local.Error) : Lang.LocalNoAdapter,
            { Error: "گیت‌وی/آداپتور فعال پیدا نشد" } => Lang.LocalNoAdapter,
            _ => local.InterfaceName
        };
        if (local != null && local.Error.Length > 0 && !local.ModemReachable && local.GatewayIp.Length > 0)
            ModemPageText.Text = Lang.ModemNote(local.Error);

        // ── لایه ۲: سیگنال ──
        if (sig == null || !sig.Enabled)
        {
            SignalKindText.Text = Lang.LocalNone;
            SignalDetailText.Text = "";
            SignalBar.Width = 0;
        }
        else
        {
            SignalKindText.Text = sig.Kind == "WiFi" ? Lang.LocalWifiSignal(sig.SignalPct)
                : sig.Kind == "Lte" ? Lang.LocalLte
                : sig.Kind == "Ethernet" ? Lang.LocalCable
                : (sig.Kind.Length > 0 ? sig.Kind : Lang.LocalNone);

            if (sig.SignalPct >= 0)
            {
                SignalDetailText.Text = $"{sig.SignalPct}% · {SignalQuality(sig.SignalPct)}" +
                    (!double.IsNaN(sig.RssiDbm) && sig.RssiDbm < 0 ? $" · {sig.RssiDbm:0} dBm" : "") +
                    (sig.LinkMbps > 0 ? $" · {sig.LinkMbps} Mbps" : "") +
                    (sig.Ssid.Length > 0 ? $" · {sig.Ssid}" : "");
                SignalBar.Width = Math.Max(2, 170 * sig.SignalPct / 100.0);
                SignalBar.Background = new SolidColorBrush(sig.SignalPct switch
                {
                    >= 65 => Color.FromRgb(0x35, 0xD0, 0x7F),
                    >= 40 => Color.FromRgb(0xF5, 0xB9, 0x4A),
                    _ => Color.FromRgb(0xFF, 0x5E, 0x5E)
                });
            }
            else
            {
                SignalBar.Width = 0;
                SignalDetailText.Text = sig.Note.Length > 0 ? Lang.ModemNote(sig.Note) : Lang.LocalNone;
            }
        }

        // ── لایه ۳: بیرون ──
        bool? uplinkOk = s.Level switch { 0 => null, _ => s.Intl.Ok };
        UplinkText.Text = s.DirectGeo != null && s.DirectGeo.Isp.Length > 0 ? s.DirectGeo.Isp
            : s.DirectGeo != null && s.DirectGeo.Country.Length > 0 ? s.DirectGeo.Country
            : Lang.LocalNone;
        UplinkStateText.Text = uplinkOk switch
        {
            true => Lang.LocalReachable,
            false => Lang.LocalUnreachable,
            _ => Lang.LocalUnknown
        };
        UplinkDot.Fill = StatusDot(uplinkOk);
        UplinkDetailText.Text = s.Level == 0 ? "" :
            s.Intl.Ok
                ? $"{(int)s.Intl.AvgMs} ms" + (s.DirectGeo != null ? $" · {s.DirectGeo.Country}" : "")
                : s.Domestic.Ok ? Lang.Cause(FaultCause.Internet) : Lang.Cause(FaultCause.Operator);

        // ── تشخیص ──
        CauseText.Text = Lang.Cause(s.Cause);
        var causeColor = s.Cause switch
        {
            FaultCause.AllGood => Color.FromRgb(0x35, 0xD0, 0x7F),
            FaultCause.Wifi => Color.FromRgb(0xF5, 0xB9, 0x4A),
            FaultCause.Modem or FaultCause.Operator => Color.FromRgb(0xFF, 0x5E, 0x5E),
            FaultCause.Internet => Color.FromRgb(0xF5, 0xB9, 0x4A),
            _ => Color.FromRgb(0x93, 0xA0, 0xB4)
        };
        CauseBox.BorderBrush = new SolidColorBrush(Color.FromArgb(0x60, causeColor.R, causeColor.G, causeColor.B));
        CauseText.Foreground = new SolidColorBrush(causeColor);

        RenderSignalCard(s);
        UpdateManualRebootState();                       // بند ۵: فعال بودن دکمه‌ی ریبوت دستی
        MaybeAutoDownloadDetectedProfile(s);              // بند ۱: تشخیص خودکار → دانلود همان یک پروفایل
        ApplyModemSettingsVisibility();                   // بند ۴: auto + MCI شناسایی‌شده
    }

    /// <summary>کارت «کیفیت سیگنال»: نوارها، RSRP/RSRQ/SINR، باند، تشخیص کیفیت و نمودار روند</summary>
    private void RenderSignalCard(Snapshot s)
    {
        var lte = s.LteSignal ?? (s.Signal is { Kind: "Lte" } ? s.Signal : null);
        var wifi = s.WifiSignal ?? (s.Signal is { Kind: "WiFi" } ? s.Signal : null);
        bool hasLte = lte != null && (lte.SignalPct >= 0 || !double.IsNaN(lte.Rsrp));

        // ── نوارهای LTE ──
        int lteBars = 0;
        if (hasLte)
        {
            lteBars = lte!.Bars >= 0 ? lte.Bars
                : lte.SignalPct >= 0 ? Math.Clamp((int)Math.Round(lte.SignalPct / 20.0), 0, 5)
                : 0;
            if (lteBars == 0 && lte.SignalPct > 0) lteBars = 1;
        }
        FillBars(new[] { LteBar1, LteBar2, LteBar3, LteBar4, LteBar5 }, lteBars, QualityColor(LocalNet.QualityOf(lte ?? new LinkSignal())));

        // ── نوارهای Wi-Fi ──
        int wifiBars = wifi is { SignalPct: >= 0 } ? Math.Clamp((int)Math.Round(wifi.SignalPct / 20.0), 0, 5) : 0;
        if (wifiBars == 0 && wifi is { SignalPct: > 0 }) wifiBars = 1;
        FillBars(new[] { WifiBar1, WifiBar2, WifiBar3, WifiBar4, WifiBar5 }, wifiBars,
                 QualityColor(wifi is { SignalPct: >= 0 } ? LocalNet.QualityOf(wifi) : LocalNet.RadioQuality.Unknown));

        // ── معیارهای LTE ──
        RsrpText.Text = FmtDbm(lte?.Rsrp);
        RsrqText.Text = FmtDb(lte?.Rsrq);
        SinrText.Text = lte != null && !double.IsNaN(lte.Sinr) ? $"{lte.Sinr:0.#} dB" : EM_DASH;
        string band = lte != null && lte.Band > 0 ? LocalNet.BandLabel(lte.Band) : "";
        string net = lte?.NetworkType ?? "";
        BandText.Text = band.Length > 0 && net.Length > 0 ? $"{band} · {net}"
            : band.Length > 0 ? band
            : net.Length > 0 ? net
            : EM_DASH;

        // ── منبع داده ── (با پیشوند فارسی، جدا از عنوان کارت تا روی هم نیفتند)
        string srcLabel = lte?.Source.Length > 0 ? lte.Source
            : s.Modem is { LoginRequired: true } ? "login required"
            : wifi != null ? "netsh" : "";
        SignalSourceText.Text = srcLabel.Length > 0 ? Lang.SigSourceNote(srcLabel) : "";

        // هشدار امنیتی درایور MCI (رمز روی HTTP)
        if (!string.IsNullOrEmpty(s.Modem?.SecurityNote))
            SignalSourceText.Text = (SignalSourceText.Text + "  ⚠").Trim();
        SignalSourceText.ToolTip = s.Modem?.SecurityNote.Length > 0 ? Lang.ModemNote(s.Modem.SecurityNote) : null;

        // ── حکم کیفیت ──
        double sinr = lte?.Sinr ?? double.NaN;
        if (hasLte)
        {
            var q = LocalNet.QualityOf(lte!);
            SignalQualityText.Text = Lang.SigVerdict(Lang.Quality(q), lte!.SignalPct, lte.Rsrp, sinr)
                + (lte.Operator.Length > 0 ? "  ·  " + lte.Operator : "");
            SignalQualityText.Foreground = new SolidColorBrush(QualityColor(q));
        }
        else if (s.Modem is { LoginRequired: true })
        {
            SignalQualityText.Text = Lang.SigLoginNeeded;
            SignalQualityText.Foreground = new SolidColorBrush(Color.FromRgb(0xF5, 0xB9, 0x4A));
        }
        else if (wifi is { SignalPct: >= 0 })
        {
            string label = SignalQuality(wifi.SignalPct);
            SignalQualityText.Text = Lang.SigWifiOnly(wifi.SignalPct, label);
            SignalQualityText.Foreground = new SolidColorBrush(QualityColor(LocalNet.QualityOf(wifi)));
        }
        else
        {
            string why = s.Local?.Error.Length > 0 == true ? Lang.ModemNote(s.Local!.Error)
                : s.Local == null || !s.Local.Enabled ? Lang.ModemTestOff
                : Lang.SigNoData;
            SignalQualityText.Text = why;
            SignalQualityText.Foreground = new SolidColorBrush(Color.FromRgb(0x93, 0xA0, 0xB4));
        }

        // ── سایر اطلاعات مودم — جدول شکیل (بند ۸) ──
        BuildModemInfoTable(s, lte);

        DrawSignalTrend(s.SignalHistory);
    }

    /// <summary>بند ۸: جدول دوشتونیِ «سایر اطلاعات مودم» — ردیف‌های خالی حذف می‌شوند و برچسب‌ها دوزبانه‌اند (بند ۷)</summary>
    private void BuildModemInfoTable(Snapshot s, LinkSignal? lte)
    {
        ModemInfoRows.Children.Clear();
        var rows = new List<(string Label, string Value)>();
        var m = s.Modem;
        if (m != null)
        {
            if (!string.IsNullOrWhiteSpace(m.Model)) rows.Add((Lang.InfoModel, m.Model));
            if (!string.IsNullOrWhiteSpace(m.Firmware)) rows.Add((Lang.InfoFirmware, m.Firmware));
            if (!string.IsNullOrWhiteSpace(m.LteFirmware)) rows.Add((Lang.InfoLteFirmware, m.LteFirmware));
            if (!string.IsNullOrWhiteSpace(m.Uptime)) rows.Add((Lang.InfoUptime, m.Uptime));
            if (!string.IsNullOrWhiteSpace(m.LteUptime)) rows.Add((Lang.InfoLteUptime, m.LteUptime));
            if (!string.IsNullOrWhiteSpace(m.WanIp)) rows.Add((Lang.InfoWanIp, m.WanIp));
            if (!string.IsNullOrWhiteSpace(m.Dns)) rows.Add((Lang.InfoDns, m.Dns));
            if (m.ConnectedDevices >= 0) rows.Add((Lang.InfoDevices, m.ConnectedDevices.ToString()));
            if (!string.IsNullOrWhiteSpace(m.Plmn)) rows.Add((Lang.InfoPlmn, m.Plmn));
            if (!string.IsNullOrWhiteSpace(m.UeState)) rows.Add((Lang.InfoUeState, m.UeState));
            if (!string.IsNullOrWhiteSpace(m.SupportedBands)) rows.Add((Lang.InfoBands, m.SupportedBands));
            if (!string.IsNullOrWhiteSpace(m.Scc)) rows.Add((Lang.InfoCa, m.Scc));
            if (!string.IsNullOrWhiteSpace(m.RadioExtra)) rows.Add((Lang.InfoRadio, m.RadioExtra));
            if (m.MonthGb >= 0 && !double.IsNaN(m.MonthGb)) rows.Add((Lang.InfoMonthUse, $"{m.MonthGb:0.##} GB"));
            if (m.DlRate >= 0 && !double.IsNaN(m.DlRate) && m.DlRate > 0)
                rows.Add((Lang.InfoNowRate, $"↓ {FmtRate(m.DlRate)}  ·  ↑ {FmtRate(m.UlRate)}"));
        }
        if (lte is { SignalPct: >= 0 }) rows.Add((Lang.InfoSignalPower, $"{lte.SignalPct}%"));

        ModemInfoCard.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (rows.Count == 0) return;

        bool fa = Lang.IsFa;
        var valAlign = fa ? TextAlignment.Right : TextAlignment.Left;
        for (int i = 0; i < rows.Count; i++)
        {
            var (label, value) = rows[i];
            var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            if (i % 2 == 1)
            {
                row.Background = new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
                row.Margin = new Thickness(0, 1, 0, 1);
            }
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });

            var lbl = new TextBlock
            {
                Text = label,
                Style = (Style)FindResource("Muted"),
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 8, 0),
                TextAlignment = fa ? TextAlignment.Right : TextAlignment.Left,
            };
            var val = new TextBlock
            {
                Text = value,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                FlowDirection = System.Windows.FlowDirection.LeftToRight,
                TextAlignment = valAlign,   // بند ۶: مقادیر لاتین زیر برچسب خودشان می‌مانند
                ToolTip = value,
            };
            Grid.SetColumn(lbl, 0);
            Grid.SetColumn(val, 1);
            row.Children.Add(lbl);
            row.Children.Add(val);
            ModemInfoRows.Children.Add(row);
        }
    }

    private static void FillBars(Border[] bars, int on, Color color)
    {
        for (int i = 0; i < bars.Length; i++)
            bars[i].Background = new SolidColorBrush(i < on ? color : Color.FromRgb(0x23, 0x2C, 0x39));
    }

    private static Color QualityColor(LocalNet.RadioQuality q) => q switch
    {
        LocalNet.RadioQuality.Excellent => Color.FromRgb(0x35, 0xD0, 0x7F),
        LocalNet.RadioQuality.Good => Color.FromRgb(0x8F, 0xD0, 0x35),
        LocalNet.RadioQuality.Fair => Color.FromRgb(0xF5, 0xB9, 0x4A),
        LocalNet.RadioQuality.Poor => Color.FromRgb(0xFF, 0x8A, 0x3D),
        LocalNet.RadioQuality.Bad => Color.FromRgb(0xFF, 0x5E, 0x5E),
        _ => Color.FromRgb(0x93, 0xA0, 0xB4)
    };

    private const string EM_DASH = "—";

    private static string FmtRate(double bytesPerSec)
    {
        if (double.IsNaN(bytesPerSec) || bytesPerSec < 0) return EM_DASH;
        if (bytesPerSec >= 1_048_576) return $"{bytesPerSec / 1_048_576:0.##} MB/s";
        if (bytesPerSec >= 1024) return $"{bytesPerSec / 1024:0.#} KB/s";
        return $"{bytesPerSec:0} B/s";
    }

    private static Color PctColor(int pct) => QualityColor(LocalNet.QualityOf(new LinkSignal { SignalPct = pct }));

    private static string FmtDbm(double? v) => v is double d && !double.IsNaN(d) && d < 0 ? $"{d:0} dBm" : EM_DASH;
    private static string FmtDb(double? v) => v is double d && !double.IsNaN(d) && d < 0 ? $"{d:0.#} dB" : EM_DASH;

    /// <summary>نمودار ساده‌ی خطی از تاریخچه‌ی سیگنال (بدون کتابخانه)</summary>
    private void DrawSignalTrend(IReadOnlyList<SignalSample> pts)
    {
        var canvas = SignalTrendCanvas;
        canvas.Children.Clear();
        double w = canvas.ActualWidth, h = canvas.ActualHeight;
        if (double.IsNaN(w) || w < 10) w = 520;
        if (double.IsNaN(h) || h < 10) h = 46;

        // خطوط راهنما ۲۰/۴۰/۶۰/۸۰
        for (int i = 1; i < 5; i++)
        {
            double y = h - h * i / 5.0;
            canvas.Children.Add(new Line
            {
                X1 = 0, X2 = w, Y1 = y, Y2 = y,
                Stroke = new SolidColorBrush(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF)),
                StrokeThickness = 1
            });
        }

        if (pts.Count < 2)
        {
            var tb = new TextBlock
            {
                Text = Lang.SigTrendCollecting,
                FontSize = 10.5,
                Foreground = new SolidColorBrush(Color.FromRgb(0x93, 0xA0, 0xB4))
            };
            Canvas.SetLeft(tb, 4); Canvas.SetTop(tb, h / 2 - 8);
            canvas.Children.Add(tb);
            return;
        }

        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            for (int i = 0; i < pts.Count; i++)
            {
                double x = pts.Count == 1 ? 0 : w * i / (pts.Count - 1);
                double y = h - Math.Clamp(pts[i].Pct, 0, 100) / 100.0 * h;
                if (i == 0) ctx.BeginFigure(new Point(x, y), false, false);
                else ctx.LineTo(new Point(x, y), true, false);
            }
        }
        geo.Freeze();
        canvas.Children.Add(new System.Windows.Shapes.Path
        {
            Data = geo,
            Stroke = new SolidColorBrush(PctColor(pts[^1].Pct)),
            StrokeThickness = 1.8,
            StrokeLineJoin = PenLineJoin.Round
        });

        // آخرین نقطه
        double lx = w, ly = h - Math.Clamp(pts[^1].Pct, 0, 100) / 100.0 * h;
        var dot = new Ellipse { Width = 6, Height = 6, Fill = new SolidColorBrush(PctColor(pts[^1].Pct)) };
        Canvas.SetLeft(dot, lx - 3); Canvas.SetTop(dot, ly - 3);
        canvas.Children.Add(dot);
    }

    private static Brush StatusDot(bool? ok) => new SolidColorBrush(ok switch
    {
        true => Color.FromRgb(0x35, 0xD0, 0x7F),
        false => Color.FromRgb(0xFF, 0x5E, 0x5E),
        _ => Color.FromRgb(0x3A, 0x46, 0x55)
    });

    private static string SignalQuality(int pct) => pct switch
    {
        >= 80 => Lang.LocalSignalExcellent,
        >= 60 => Lang.LocalSignalGood,
        >= 35 => Lang.LocalSignalFair,
        _ => Lang.LocalSignalBad
    };

    /// <summary>بند ۶: در فارسی (راست‌به‌چپ) مقادیر باید زیر برچسب خودشان بایستند؛ در انگلیسی چپ‌چین</summary>
    private void AlignModemValues()
    {
        var a = Lang.IsFa ? TextAlignment.Right : TextAlignment.Left;
        foreach (var tb in new[] { RsrpText, RsrqText, SinrText, BandText, GatewayIpText, GatewayPingText, ModemPageText, UplinkText, UplinkDetailText })
            tb.TextAlignment = a;
    }

    // ═══════════════════ ریبوت دستی مودم (بند ۵) ═══════════════════

    /// <summary>ریبوت دستی فقط وقتی ممکن است که پایش مودم فعال، مودم MCI (انتخابی یا شناسایی‌شده) و اطلاعات ورود تنظیم شده باشد</summary>
    private bool ManualRebootAvailable()
    {
        try
        {
            if (!_settings.ModemMonitoringActive) return false;
            string tag = SelectedModemTypeTag();
            bool mciType = tag is "mci-lt643" or "mci-ha6400";
            bool mciDetected = _last?.Modem?.MciDetected == true;
            if (!(mciType || (tag == "auto" && mciDetected))) return false;
            return !string.IsNullOrWhiteSpace(_settings.ModemLoginUser) && !string.IsNullOrEmpty(_settings.ModemLoginPass);
        }
        catch { return false; }
    }

    private void UpdateManualRebootState()
    {
        bool can = ManualRebootAvailable();
        BtnManualReboot.IsEnabled = can;
        BtnManualReboot.ToolTip = can ? null : Lang.ManualRebootUnavailable;
        ManualRebootHint.Text = can ? Lang.ManualRebootHint : Lang.ManualRebootUnavailable;
    }

    private async void BtnManualReboot_Click(object sender, RoutedEventArgs e)
    {
        if (!ManualRebootAvailable())
        {
            FooterText.Text = Lang.ManualRebootUnavailable;
            return;
        }
        string host = !string.IsNullOrWhiteSpace(_settings.GatewayOverride)
            ? _settings.GatewayOverride.Trim()
            : _last?.Local?.GatewayIp ?? "";
        if (string.IsNullOrWhiteSpace(host))
        {
            FooterText.Text = Lang.ManualRebootNoHost;
            return;
        }
        // نیاز به تأیید (بند ۵) — پیش‌فرض روی «انصراف» است
        var confirm = System.Windows.MessageBox.Show(Lang.ManualRebootConfirmBody, Lang.ManualRebootConfirmTitle,
            MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
        if (confirm != MessageBoxResult.OK) return;

        BtnManualReboot.IsEnabled = false;
        FooterText.Text = Lang.ManualRebootRunning;
        try
        {
            var (outcome, note) = await Task.Run(() => LocalNet.RebootMciAsync(
                host, _settings.GatewayHttpPort, _settings.ModemLoginUser, _settings.ModemLoginPass,
                Math.Max(2500, _settings.TimeoutMs), _settings.ModemHttpsFirst));
            AddManualRebootHistory(outcome);   // ثبت در گزارش/تاریخچه (بند ۵)
            FooterText.Text = Lang.ManualRebootEvent(Lang.RebootOutcomeText(outcome)) +
                              (note.Length > 0 ? " — " + Lang.ModemNote(note) : "");
            UpdateAutoRebootStatus();
        }
        catch (Exception ex)
        {
            FooterText.Text = Lang.ErrorTitle + ": " + ex.GetType().Name;
        }
        finally
        {
            UpdateManualRebootState();
        }
    }

    /// <summary>ثبت ریبوت دستی در گزارش — هم فهرست تاریخچه و هم فایل history.csv</summary>
    private void AddManualRebootHistory(RebootOutcome outcome)
    {
        var now = DateTime.Now;
        var row = new HistoryRow
        {
            Date = now.ToString("yyyy-MM-dd"),
            Time = now.ToString("HH:mm:ss"),
            Event = Lang.ManualRebootEvent(Lang.RebootOutcomeText(outcome)),
            Duration = "",
            IsBad = outcome is RebootOutcome.Rejected or RebootOutcome.NotSent,
            IsWarn = outcome == RebootOutcome.Indeterminate,
        };
        _history.Insert(0, row);
        while (_history.Count > 300) _history.RemoveAt(_history.Count - 1);
        EmptyHistoryText.Visibility = Visibility.Collapsed;
        AppendHistoryCsv(row);
    }

    private string StatusTextOf(Snapshot s)
    {
        if (s.Level == 0) return Lang.StChecking;
        if (s.Level == 1) return Lang.StHealthy;
        if (s.Level == 3) return Lang.StDown;
        if (!s.Intl.Ok && s.Domestic.Ok) return Lang.StIntlOnly;
        if (s.Intl.Ok && !s.Domestic.Ok) return Lang.StDomOnly;
        return Lang.StUnstable;
    }

    private void DrawScoreArc(int score, Color color)
    {
        double pct = Math.Clamp(score / 100.0, 0, 1);
        double r = 28;
        var center = new Point(37, 37);
        double angle = 360 * pct - 90;
        double rad = angle * Math.PI / 180;
        var end = new Point(center.X + r * Math.Cos(rad), center.Y + r * Math.Sin(rad));

        var start = new Point(center.X, center.Y - r);
        var fig = new PathFigure { StartPoint = start };
        if (pct > 0.001)
            fig.Segments.Add(new ArcSegment(end, new Size(r, r), 0, pct > 0.5, SweepDirection.Clockwise, true));
        ScoreArc.Data = new PathGeometry(new[] { fig });
        ScoreArc.Stroke = new SolidColorBrush(color);
    }

    private static Brush DotBrush(bool ok) => new SolidColorBrush(ok
        ? Color.FromRgb(0x35, 0xD0, 0x7F)
        : Color.FromRgb(0xFF, 0x5E, 0x5E));

    // ═══════════════════ دکمه‌ها ═══════════════════

    private async void BtnCheckNow_Click(object sender, RoutedEventArgs e)
    {
        BtnCheckNow.IsEnabled = false;
        FooterText.Text = Lang.Checking;
        try
        {
            _manualCts?.Cancel();
            _manualCts = new CancellationTokenSource();
            var prev = _last;
            var snap = await _monitor.CheckOnceAsync(_manualCts.Token, fetchGeo: true);
            Render(snap);
            if (prev != null && prev.Level != snap.Level)
                OnTransition(new Transition
                {
                    Time = snap.Time, FromLevel = prev.Level, ToLevel = snap.Level,
                    Kind = Transition.KindOf(prev.Level, snap.Level), Snapshot = snap
                });
        }
        catch (OperationCanceledException) { }
        finally
        {
            BtnCheckNow.IsEnabled = true;
        }
    }

    private void BtnToggleMonitor_Click(object sender, RoutedEventArgs e)
    {
        _monitoring = !_monitoring;
        if (_monitoring)
        {
            _monitor.Start();
            BtnToggleMonitor.Content = Lang.StopMonitor;
            FooterText.Text = Lang.MonitorResumed;
        }
        else
        {
            _monitor.Stop();
            BtnToggleMonitor.Content = Lang.StartMonitor;
            FooterText.Text = Lang.MonitorStopped;
        }
        FooterDot.Fill = new SolidColorBrush(_monitoring ? Color.FromRgb(0x35, 0xD0, 0x7F) : Color.FromRgb(0x5A, 0x66, 0x78));
        UpdateTray();
        UpdateSummary();
    }

    // ── بازگردانی تنظیمات ──

    private void BtnResetSettings_Click(object sender, RoutedEventArgs e)
    {
        var r = System.Windows.MessageBox.Show(Lang.ResetSettingsBody, Lang.ResetSettingsTitle,
            MessageBoxButton.OKCancel, MessageBoxImage.Question,
            MessageBoxResult.Cancel);
        if (r != MessageBoxResult.OK) return;

        var def = new AppSettings { Language = _settings.Language };
        _settings.ProxyEnabled = def.ProxyEnabled;
        _settings.ProxyType = def.ProxyType;
        _settings.ProxyHost = def.ProxyHost;
        _settings.ProxyPort = def.ProxyPort;
        _settings.ProxyUser = "";
        _settings.ProxyPass = "";
        _settings.CheckIntervalSec = def.CheckIntervalSec;
        _settings.FastIntervalSec = def.FastIntervalSec;
        _settings.TimeoutMs = def.TimeoutMs;
        _settings.SpeedMb = def.SpeedMb;
        _settings.SoundEnabled = def.SoundEnabled;
        _settings.NotifyEnabled = def.NotifyEnabled;
        _settings.MinimizeToTray = def.MinimizeToTray;
        _settings.DomesticSites = def.DomesticSites;

        _speedMb = def.SpeedMb;
        _proxyType = def.ProxyType;
        LoadSettingsIntoUi();
        StyleSpeedSize();
        StyleProxyType();
        SettingsStore.Save(_settings);
        FooterText.Text = Lang.ResetDone;
    }

    private async void BtnSpeed_Click(object sender, RoutedEventArgs e)
    {
        if (_speedRunning)   // دکمه در حین اجرا = توقف
        {
            try { _speedCts?.Cancel(); } catch { }
            return;
        }

        _speedRunning = true;
        _speedCts = new CancellationTokenSource();
        var ct = _speedCts.Token;
        BtnSpeed.Content = Lang.SpeedStop;
        SpeedBar.Value = 0;
        DownSpeed.Text = "…";
        UpSpeed.Text = "…";
        int mb = _speedMb;
        SpeedHint.Text = Lang.SpeedRunning(mb);

        var downProg = new Progress<double>(v => { if (!ct.IsCancellationRequested) DownSpeed.Text = (v * 8 / 1e6).ToString("0.0"); });
        var upProg = new Progress<double>(v => { if (!ct.IsCancellationRequested) UpSpeed.Text = (v * 8 / 1e6).ToString("0.0"); });

        try
        {
            double downBps = 0, upBps = 0;
            if (!ct.IsCancellationRequested)
            {
                downBps = await Net.SpeedDownAsync(mb, ct, downProg);
                SpeedBar.Value = 50;
            }
            if (!ct.IsCancellationRequested)
            {
                upBps = await Net.SpeedUpAsync(mb, ct, upProg);
                SpeedBar.Value = 100;
            }

            if (ct.IsCancellationRequested)
            {
                SpeedHint.Text = Lang.SpeedCancelled;
                return;
            }

            DownSpeed.Text = (downBps * 8 / 1e6).ToString("0.0");
            UpSpeed.Text = (upBps * 8 / 1e6).ToString("0.0");
            SpeedHint.Text = Lang.IsFa
                ? $"دانلود {downBps * 8 / 1e6:0.0} و آپلود {upBps * 8 / 1e6:0.0} مگابیت بر ثانیه — مصرف {mb * 2} مگابایت"
                : $"Download {downBps * 8 / 1e6:0.0} and upload {upBps * 8 / 1e6:0.0} Mbps — used {mb * 2} MB";
        }
        catch (OperationCanceledException)
        {
            SpeedHint.Text = Lang.SpeedCancelled;
        }
        catch (Exception ex)
        {
            SpeedHint.Text = (Lang.IsFa ? "تست سرعت ناموفق: " : "Speed test failed: ") + ex.Message;
        }
        finally
        {
            _speedRunning = false;
            _speedCts?.Dispose();
            _speedCts = null;
            BtnSpeed.Content = Lang.StartSpeed;
        }
    }

    /// <summary>فقط بخش فیلترشکن را در رابط به‌روزرسانی می‌کند (بدون تغییر کارت وضعیت کلی)</summary>
    private void RenderProxyOnly(Snapshot s)
    {
        NetMonitor.Evaluate(s);
        DirectIpText.Text = s.DirectGeo == null ? "—" : $"{s.DirectGeo.Ip}  ({s.DirectGeo.Country})";
        ProxyIpText.Text = s.Proxy?.ExitGeo == null ? "—" : $"{s.Proxy.ExitGeo.Ip}  ({s.Proxy.ExitGeo.Country})";
        VpnResultTitle.Text = s.Vpn switch
        {
            VpnStatus.Active => Lang.VpnOn,
            VpnStatus.Inactive => Lang.VpnOff,
            VpnStatus.NotWorking => Lang.VpnDead,
            _ => Lang.VpnUnknown
        };
        VpnResultDetail.Text = Lang.VpnDetail(s);
        var c = s.Vpn switch
        {
            VpnStatus.Active => Color.FromRgb(0x35, 0xD0, 0x7F),
            VpnStatus.NotWorking => Color.FromRgb(0xFF, 0x5E, 0x5E),
            _ => Color.FromRgb(0x93, 0xA0, 0xB4)
        };
        VpnResultBox.BorderBrush = new SolidColorBrush(Color.FromArgb(0x50, c.R, c.G, c.B));
        VpnBadgeText.Text = s.Vpn switch
        {
            VpnStatus.Active => Lang.VpnBadgeOn,
            VpnStatus.Inactive => Lang.VpnBadgeOff,
            VpnStatus.NotWorking => Lang.VpnBadgeDead,
            _ => Lang.VpnBadgeUnknown
        };
        VpnBadgeText.Foreground = new SolidColorBrush(c);
        VpnBadge.Background = new SolidColorBrush(Color.FromArgb(0x30, c.R, c.G, c.B));
        if (s.Proxy != null && s.Proxy.Reachable)
            FooterText.Text = Lang.ProxyOk(s.Proxy.Type, s.Proxy.Host, s.Proxy.Port, s.Proxy.AvgMs);
        else if (s.Proxy != null)
            FooterText.Text = Lang.ProxyError(s.Proxy.Error);
    }

    // ═══════════════════ تاریخچه ═══════════════════

    private void LoadHistory()
    {
        try
        {
            if (File.Exists(SettingsStore.HistoryPath))
            {
                var lines = File.ReadAllLines(SettingsStore.HistoryPath, Encoding.UTF8);
                foreach (var line in lines.Reverse().Take(300))
                {
                    var parts = line.Split(';');
                    if (parts.Length < 3) continue;
                    HistoryRow row;
                    if (parts.Length >= 4)
                    {
                        row = new HistoryRow { Date = parts[0], Time = parts[1], Event = parts[2], Duration = parts[3] };
                    }
                    else
                    {
                        row = new HistoryRow { Date = "", Time = parts[0], Event = parts[1], Duration = parts[2] };
                    }
                    string ev = row.Event;
                    row.IsBad = ev.Contains("قطع شد") || ev.Contains("Connection lost") || ev.Contains("فیلترشکن قطع") || ev.Contains("VPN went off");
                    row.IsWarn = !row.IsBad && (ev.Contains("ناپایدار") || ev.Contains("unstable"));
                    _history.Add(row);
                }
            }
        }
        catch { }
        EmptyHistoryText.Visibility = _history.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_history.Count > 0) LastEventText.Text = Lang.HistoryHint;
        UpdateSummary();
    }

    private static void AppendHistoryCsv(HistoryRow row)
    {
        try
        {
            Directory.CreateDirectory(SettingsStore.Dir);
            // قالب جدید: تاریخ;زمان;رویداد;مدت  — خواندنِ قالب قدیمی (زمان;رویداد;مدت) هم پشتیبانی می‌شود
            File.AppendAllText(SettingsStore.HistoryPath,
                $"{row.Date};{row.Time};{row.Event.Replace(';', ',')};{row.Duration.Replace(';', ',')}{Environment.NewLine}",
                new UTF8Encoding(true));
        }
        catch { }
    }

    private void BtnClearHistory_Click(object sender, RoutedEventArgs e)
    {
        _history.Clear();
        try { File.Delete(SettingsStore.HistoryPath); } catch { }
        _outageLog.Clear();
        _outageStart = DateTime.MinValue;
        EmptyHistoryText.Visibility = Visibility.Visible;
        LastEventText.Text = Lang.HistoryCleared;
        UpdateSummary();
    }

    private void BtnOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(SettingsStore.Dir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = SettingsStore.Dir,
                UseShellExecute = true
            });
        }
        catch { }
    }

    // ═══════════════════ سینی ═══════════════════

    private void InitTray()
    {
        try
        {
            _trayIcon = TrayIcon.Create(0, true);
            _tray = new WinForms.NotifyIcon
            {
                Icon = _trayIcon,
                Text = "NetSanj",
                Visible = true
            };
            _tray.DoubleClick += (_, _) => Dispatcher.Invoke(ShowFromTray);
        }
        catch { }
        UpdateTrayMenu();
    }

    private void UpdateTrayMenu()
    {
        if (_tray == null) return;
        try
        {
            var menu = new WinForms.ContextMenuStrip();
            menu.Items.Add(Lang.TrayShow, null, (_, _) => Dispatcher.Invoke(ShowFromTray));
            menu.Items.Add(Lang.TrayCheckNow, null, (_, _) => Dispatcher.Invoke(async () => await QuickCheck()));
            menu.Items.Add(_monitoring ? Lang.StopMonitor : Lang.StartMonitor, null,
                (_, _) => Dispatcher.Invoke(() => BtnToggleMonitor_Click(this, new RoutedEventArgs())));
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add(Lang.TrayExit, null, (_, _) => Dispatcher.Invoke(ExitApp));
            _tray.ContextMenuStrip = menu;
        }
        catch { }
    }

    private int _lastTrayLevel = -99;
    private bool _lastTrayMonitoring;

    private void UpdateTray()
    {
        if (_tray == null) return;
        int level = _last?.Level ?? 0;
        bool monitoring = _monitoring;
        try
        {
            if (level != _lastTrayLevel || monitoring != _lastTrayMonitoring)
            {
                var old = _trayIcon;
                _trayIcon = TrayIcon.Create(level, monitoring);
                _tray.Icon = _trayIcon;
                try { old?.Dispose(); } catch { }
                _lastTrayLevel = level;
                _lastTrayMonitoring = monitoring;
            }
            string tip = _last == null
                ? Lang.AppName
                : $"{Lang.AppName} — {(monitoring ? StatusTextOf(_last) : Lang.MonitorStoppedShort)}";
            if (tip.Length > 63) tip = tip[..63];
            _tray.Text = tip;
        }
        catch { }
    }

    private void TrayBalloon(string title, string text)
    {
        try
        {
            _tray!.BalloonTipTitle = title;
            _tray.BalloonTipText = text;
            _tray.BalloonTipIcon = WinForms.ToolTipIcon.Info;
            _tray.ShowBalloonTip(4000);
        }
        catch { }
    }

    private async Task QuickCheck()
    {
        FooterText.Text = Lang.Checking;
        _manualCts?.Cancel();
        _manualCts = new CancellationTokenSource();
        var snap = await _monitor.CheckOnceAsync(_manualCts.Token);
        Render(snap);
    }

    private void ShowFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private void Window_StateChanged(object sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized && _settings.MinimizeToTray)
            Hide();
    }

    private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_exiting && _settings.MinimizeToTray)
        {
            e.Cancel = true;
            Hide();
            try { _tray?.ShowBalloonTip(2500, Lang.AppName, Lang.TrayInTray, WinForms.ToolTipIcon.Info); } catch { }
            return;
        }
        ExitApp();
    }

    private void ExitApp()
    {
        _exiting = true;
        _monitor.Stop();
        try { _tray?.Dispose(); } catch { }
        try { SettingsStore.Save(_settings); } catch { }
        System.Windows.Application.Current.Shutdown();
    }
}

public sealed class HistoryRow
{
    public string Date { get; set; } = "";
    public string Time { get; set; } = "";
    public string Event { get; set; } = "";
    public string Duration { get; set; } = "";
    public bool IsBad { get; set; }
    public bool IsWarn { get; set; }
    public string Full => Date.Length > 0 ? $"{Date}  {Time}" : Time;
}
