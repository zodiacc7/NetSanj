# راهنمای ادامه کار در چت جدید (Context Handoff)

این فایل برای این است که اگر در یک چت جدید (مثلاً با کانکت بودن GitHub) روی این پروژه ادامه دادیم، سریع بدانیم کجا هستیم.

## وضعیت فعلی

- **نسخه:** 1.1 — همه اصلاحات گزارش‌شده اعمال شده است.
- **آخرین خروجی‌ها:** `release/NetSanj-Portable/NetSanj.exe` (self-contained، ~66MB) و `release/NetSanj-Light/NetSanj.exe` (~300KB، نیازمند .NET 8 Desktop Runtime).
- **محیط ساخت:** Linux + .NET SDK 8.0.404 با `EnableWindowsTargeting=true` — کامپایل WPF cross-target موفق، اما **رابط گرافیکی روی ویندوز واقعی هنوز تست نشده**.
- **تست‌های انجام‌شده:** هارنس کنسولی (`tests/harness`) با پروکسی محلی SOCKS5/HTTP هوست‌شده در همین سندباکس (`tests/proxy_servers.py`) — همه سناریوها پاس: فعال / خاموش / وصل نیست / همان IP / تست سرعت / امتیازدهی.

## اصلاحات نسخه ۱.۱ (بازخورد کاربر)

1. تیک چک‌باکس‌ها در RTL برعکس بود → Path تیک با `FlowDirection=LeftToRight` ثابت شد.
2. منوهای کشویی باریک بود → ComboBox پهن‌تر + انتخاب‌های مهم به دکمه‌های segmented تبدیل شدند.
3. فوتر درهم بود → جداسازی جهت عدد/متن + TextTrimming.
4. «احتمالاً فعال» در فیلترشکن → دودویی شد: Active / Inactive / NotWorking (به‌همراه VpnCase برای دلیل).
5. تاریخچه نام کلاس چاپ می‌کرد → ListView+GridView با ListBox+DataTemplate جایگزین شد.
6. اسکرول تودرتو → اسکرول‌بار سبک (SlimThumb) + حذف ScrollViewerهای اضافه.
7. دوزبانه فارسی/انگلیسی → `Lang.cs` با سوییچ لحظه‌ای و ذخیره در `settings.json`.

## کارهای باز/احتمالی برای قدم بعد

- [ ] تست رابط روی ویندوز واقعی و رفع ریزه‌کاری‌های ظاهری.
- [ ] فونت Vazirmatn جاسازی‌شده (برای تایپوگرافی فارسی بهتر) — فعلاً Tahoma.
- [ ] پشتیبانی از پروکسی با احراز هویت کاربر/رمز (SOCKS5 username/password + HTTP Proxy-Authorization).
- [ ] تست چند مقصد داخلی از طریق پروکسی (بررسی «فیلترشکن روی سایت‌های داخلی اثر گذاشته یا نه»).
- [ ] نمودار تاریخچه پینگ (mini sparkline) در تب آلارم.
- [ ] خروجی CSV/JSON برای گزارش‌گیری.
- [ ] امضای دیجیتال EXE برای جلوگیری از هشدار SmartScreen (نیاز به گواهی خریداری‌شده).
- [ ] اگر کاربر خواست: نسخه Android (Kotlin) یا Linux (Avalonia).

## نکات فنی مهم

- `net8.0-windows` + `UseWPF` + `UseWindowsForms` (برای NotifyIcon).
- در `MainWindow.xaml.cs` علی‌الاسم‌ها (using alias) برای رفع ambiguity بین WinForms و WPF لازم است — به همین شکل نگه دارید.
- `Lang.cs` تمام رشته‌ها را نگه می‌دارد؛ هر متن جدید باید از `Lang` بیاید و در `ApplyLang()` به UI بسته شود.
- `NetCore/Monitor.cs` منطق پایش تطبیقی + `Evaluate()` (امتیازدهی و VpnCase) را دارد؛ تست‌های هارنس روی همین تمرکز دارند.
- `NetCore/Net.cs`: `HeaderEndIndex` به‌جای Span.IndexOf در متدهای async (محدودیت کامپایلر C# با ref struct در async).
- تنظیمات و تاریخچه در `%AppData%\NetSanj\` ذخیره می‌شوند (settings.json و history.csv).
