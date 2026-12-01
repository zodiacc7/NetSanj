# راهنمای ادامه کار در چت جدید (Context Handoff)

این فایل برای این است که اگر در چت جدید (مثلاً با کانکت بودن GitHub) روی این پروژه ادامه دادیم، سریع بدانیم کجا هستیم.

## وضعیت فعلی

- **نسخه:** 1.2 — اصلاح باگ‌های شبکه + قابلیت‌های جدید (فهرست پایین).
- **ساخت:** `NetSanj/NetSanj.csproj` — `net8.0-windows` + WPF + WinForms (NotifyIcon) + فونت جاسازی‌شده. در این سندباکس .NET SDK نصب نیست؛ **کامپایل در CI ویندوز** انجام و تست می‌شود.
- **CI:** `.github/workflows/ci.yml` → build WPF + اجرای `tests/NetSanj.Tests` روی `windows-latest`.
- **انتشار:** `.github/workflows/release.yml` → با تگ `vX.Y.Z` هر دو EXE (Portable/Light) + `SHA256SUMS.txt` در GitHub Releases.
- **رابط گرافیکی روی ویندوز واقعی هنوز تست دستی نشده.**

## کارهای نسخه ۱.۲

### باگ‌های شبکه (Net.cs / Proxy.cs)
1. **آلودگی keep-alive:** پاسخ بدنه‌دار یا `Connection: close` دیگر اتصال را خراب نمی‌کند؛ بدنه تخلیه/اتصال بازنشسته می‌شود (`DrainBodyAsync`, `Retire`, `DropConn`).
2. **مسابقه روی اتصال مشترک:** هر اتصال `SemaphoreSlim Lock` دارد و اتصالِ در حال ساخت قبل از بازگشت در استخر ثبت می‌شود (دو بررسی هم‌زمان روی یک سوکت نمی‌نویسند).
3. **اتصال کهنه:** اتصال‌های بی‌استفاده بعد از ۲ دقیقه یا `Connection: close` بازنشسته می‌شوند.
4. **تست سرعت:** بررسی هدر تا ۳۲KB (قبلاً با سرعت‌های بالا نادرست بود)، سقف Content-Length، progress با حداکثر ۴ بار در ثانیه (قبلاً هزاران Dispatcher invoke در ثانیه).
5. **GEO مقاوم:** فالبک ipwho.is + کش منقضی + backoff در برابر 429 + سازگاری با هر دو حالت پاسخ (`Content-Length` و close).
6. **метерed واقعی:** `Windows.Networking.Connectivity` با `#if WINDOWS10_0_19041_OR_GREATER` (قبلاً `dynamic` روی type که وجود نداشت).
7. **لغو بررسی:** بررسیِ لغوشده (Stop/CheckNow دوباره) دیگر «قطعی» ثبت نمی‌کند (`Snapshot.Cancelled`).

### قابلیت‌های جدید
- **احراز هویت پروکسی** (SOCKS5 RFC 1929 + HTTP Basic) — `AppSettings.ProxyUser/ProxyPass` + فیلدهای رابط + پیام‌های خطای روشن (407 / رمز غلط / ...).
- **آلارم ضدلرزش:** قطعی/هشدار فقط پس از ۲ نمونه پیوسته؛ بهبودی فوری (`NetMonitor.DebounceLevel`).
- **رویداد فیلترشکن:** تغییر وضعیت پروکسی (فعال ↔ وصل نیست) رویداد تاریخچه + آلارم + آیکون دارد (`TransitionKind.VpnUp/VpnDown`, `ProxyTransition`).
- **آیکون سینی جدید:** `TrayIcon.cs` — حلقه رنگی وضعیت + میله سیگنال / مربع توقف؛ فقط با تغییر وضعیت بازترسیم می‌شود و آیکون قدیمی Dispose می‌شود.
- **فونت وزیرمتن جاسازی‌شده** (`pack://application:,,,/Fonts/#Vazirmatn`) — نیازی به نصب فونت نیست.
- **تست آلارم** + **خلاصه ۲۴ ساعته** در تب آلارم + تاریخ در CSV (`تاریخ;زمان;رویداد;مدت`؛ قالب قدیمی هم خوانده می‌شود).
- **تست پروکسی ایزوله:** دکمه تست از یک `NetMonitor` موقت با کپی تنظیمات استفاده می‌کند و دیگر بررسی زنده را Cancel نمی‌کند.
- **تست سرعت قابل توقف** با دکمه Stop.
- **`App.xaml.cs`:** ثبت خطا در `%AppData%\NetSanj\error.log` و `DispatcherUnhandledException` با `Handled=true` — برنامه با یک خطای رابط نمی‌بندد.
- **بازگردانی تنظیمات پیش‌فرض** + نمایش مسیر داده در تب تنظیمات.
- **تست‌ها:** `tests/NetSanj.Tests` (بدون NuGet؛ سرورهای محلی HTTP/پروکسی داخل خود تست) — ۲۱ تست.
- **`tests/proxy_servers.py`:** پورت‌های ۱۰۸۰۸/۱۰۸۰۹/۱۰۸۱۰/۱۰۸۱۱ (دو تای آخر با auth، user/pass = test/test).

## کارهای باز/احتمالی برای قدم بعد

- [ ] **تست رابط روی ویندوز واقعی** و رفع ریزه‌کاری‌های ظاهری (اولین اولویت).
- [ ] نمودار تاریخچه پینگ (mini sparkline) در تب آلارم.
- [ ] خروجی CSV/JSON گزارش‌گیری از خلاصه ۲۴ ساعته.
- [ ] تست چند مقصد داخلی از طریق پروکسی.
- [ ] امضای دیجیتال EXE برای جلوگیری از هشدار SmartScreen (نیاز به گواهی خریداری‌شده).
- [ ] اگر کاربر خواست: نسخه Android (Kotlin) یا Linux (Avalonia).

## نکات فنی مهم

- `net8.0-windows` + `UseWPF` + `UseWindowsForms` (برای NotifyIcon).
- در `MainWindow.xaml.cs` علی‌الاسم‌ها (using alias) برای رفع ambiguity بین WinForms و WPF لازم است — به همین شکل نگه دارید.
- `Lang.cs` تمام رشته‌ها را نگه می‌دارد؛ هر متن جدید باید از `Lang` بیاید و در `ApplyLang()` به UI بسته شود. (توجه: خطاهای لایه پروکسی فارسی تولید می‌شوند و `Lang.ProxyError` به انگلیسی ترجمه می‌کند.)
- `NetCore/Monitor.cs` منطق پایش تطبیقی + `Evaluate()` (امتیازدهی و VpnCase) + `DebounceLevel()`/`ProxyTransition()` را دارد؛ تست‌ها روی همین تمرکز دارند.
- `NetCore/Net.cs`: `HeaderEndIndex` به‌جای Span.IndexOf در متدهای async (محدودیت کامپایلر C# با ref struct در async).
- تنظیمات و تاریخچه در `%AppData%\NetSanj\` ذخیره می‌شوند (settings.json و history.csv و error.log).
- تست‌ها `Net.TimeoutMs` را تغییر می‌دهند ولی `Net.ResetPool()` در پایان هر تست فراخوانی می‌شود.
- در سندباکس Linux، کامپایل C# ممکن نیست (`api.nuget.org` و `dotnetcli` بسته‌اند)؛ از پیمایش نحوی tree-sitter C# (`/tmp/tscheck`) برای چک سریع استفاده شد — منبعِ حقیقت همان CI است.
