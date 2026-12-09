# راهنمای ادامه کار در چت جدید (Context Handoff)

این فایل برای این است که اگر در چت جدید (مثلاً با کانکت بودن GitHub) روی این پروژه ادامه دادیم، سریع بدانیم کجا هستیم.

## وضعیت فعلی

- **نسخه:** 1.2 — اصلاح باگ‌های شبکه + قابلیت‌های جدید (فهرست پایین).
- **ساخت:** `NetSanj/NetSanj.csproj` — `net8.0-windows` + WPF + WinForms (NotifyIcon) + فونت جاسازی‌شده. در این سندباکس .NET SDK نصب نیست؛ **کامپایل در CI ویندوز** انجام و تست می‌شود.
- **CI:** `.github/workflows/ci.yml` → build WPF + اجرای `tests/NetSanj.Tests` روی `windows-latest` (آخرین اجرا: **سبز**، ۲۲ تست).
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
- **تست‌ها:** `tests/NetSanj.Tests` (بدون NuGet؛ سرورهای محلی HTTP/پروکسی داخل خود تست) — ۲۲ تست. نتیجه به‌صورت `test-results.json` آپلود می‌شود و در صورت شکست، جزئیات به‌صورت کامنت روی PR نوشته می‌شود (لاگ Actions در این محیط در دسترس نیست).
- **دو باگ واقعی که CI پیدا کرد و رفع شد:** (۱) ترتیب بایت‌های احراز هویت SOCKS5 طبق RFC 1929 اشتباه بود (PLEN جای دیگری می‌آمد) — احراز هویت روی پروکسی واقعی شکست می‌خورد؛ (۲) `DebounceLevel` مقدار `FromLevel` را از سطح خامِ نمونه‌ی قبلی می‌گرفت، پس قطعی ۱→۳ به‌صورت `PartialDown`/«۳→۳» ثبت می‌شد.
- **`tests/proxy_servers.py`:** پورت‌های ۱۰۸۰۸/۱۰۸۰۹/۱۰۸۱۰/۱۰۸۱۱ (دو تای آخر با auth، user/pass = test/test).

## نسخه ۱.۳ — تشخیص «خانه یا بیرون»

- `NetCore/LocalNet.cs`: کشف آداپتور/گیت‌وی (ترتیب اولویت وای‌فای → اترنت)، پینگ ICMP (`Ping.SendPingAsync`)،
  خواندن صفحهٔ مودم با `SocketsHttpHandler` (**`UseProxy=false` تا از فیلترشکن رد نشود** و `AllowAutoRedirect=false` تا 401/302 هم «زنده» حساب شود)،
  سیگنال وای‌فای از `netsh wlan show interfaces`، و پارس صفحهٔ مودم TD-LTE (RSRP/درصد/اپراتور).
- `NetMonitor.ClassifyFault`: پنج حالت `AllGood/Wifi/Modem/Operator/Internet`. **ترتیب مهم است:** اول «به مودم نمی‌رسیم» → مودم؛
  بعد مودم سالم ولی بیرون قطع → اپراتور؛ داخلی سالم و بین‌الملل قطع → فیلترینگ.
- `CheckLocalAsync`: در حالت سالم هر ۳۰ ثانیه، ولی **در حالت قطع هر بررسی (۵ ثانیه)** تا لحظهٔ برگشت مودم دقیق ثبت شود.
- تب جدید «مودم و خانه» + بخش تنظیمات (آدرس/پورت مودم، ICMP/HTTP). آلارم قطع بودن حالا **علت** را هم می‌گوید
  (`Lang.EvBalloonCause`) و ردیف تاریخچه هم برچسب علت می‌گیرد.
- ۵ تست جدید (جمعاً ۲۷): سناریوهای تشخیص، وای‌فای ضعیف، تبدیل درصد↔dBm، پارس صفحهٔ LTE، و 401 به‌عنوان «مودم زنده».

## نسخه ۱.۴ — کیفیت سیگنال مودم (RSRP/RSRQ/SINR)

- `LinkSignal` حالا معیارهای رادیویی LTE را دارد: `Rsrp/Rsrq/Sinr/Band/NetworkType/Operator/Bars/Source`
  (همه با مقدار نامعلوم = `NaN`/`-1` تا از «۰ واقعی» قابل تفکیک باشد).
- `LocalNet.ReadModemAsync(ip, port, user, pass, customPath, timeoutMs, ct)` → `(LinkSignal, ModemStats)`؛
  ترتیب تلاش: مسیر سفارشی کاربر → `/api/device/signal` (Huawei) → `goform/goform_get_cmd_process?cmd=Z5g_*` (ZTE)
  → `/cgi-bin/luci/api/modem/status` → صفحه‌های HTML → و در آخر «صفحه رمز دارد».
  ورود با **Basic auth** (`ProbePageAsync(..., user, pass)`).
- `LocalNet.ParseRadioText` / `ParseModemInfoText` / `QualityOf` / `RsrpToPercent` / `BandLabel` — همه خالص و تست‌پذیر.
- `QualityOf`: اول RSRP (≥−۸۰ عالی، ≥−۹۰ خوب، ≥−۱۰۰ متوسط، ≥−۱۱۰ ضعیف، بقیه بسیار ضعیف)، اگر نبود درصد.
- `NetMonitor`: سیگنال Wi-Fi و LTE **جدا** نگه داشته می‌شوند (`_lastWifi` / `_lastLte`) و در
  `Snapshot.WifiSignal/LteSignal/Modem/SignalHistory` می‌آیند؛ بازهٔ بررسی سالم از ۳۰ به **۱۵ ثانیه** کم شد تا نمودار روند زنده باشد.
  تاریخچه: حداکثر ۲۴۰ نمونه (≈۱ ساعت)، فقط وقتی `SignalHistoryEnabled`.
- UI: کارت «کیفیت سیگنال مودم» در تب «مودم و خانه» — ۵ نوار LTE و ۵ نوار Wi-Fi، RSRP/RSRQ/SINR، باند + نوع شبکه،
  اپراتور، حکم کیفیت، خط روند (StreamGeometry روی Canvas، بدون کتابخانه)، و اطلاعات مودم (مدل/فرم‌ور/آپ‌تایم/WAN/تعداد دستگاه).
  تنظیمات: نام کاربری/رمز مودم، مسیر API سیگنال، کلید «ثبت روند سیگنال».
- تست‌ها: ۳۰ تست — پارس Huawei/ZTE/MIFI، جدول کیفیت (۵ حالت + درصد)، درصد از RSRP، اطلاعات مودم در دو قالب
  (`Label: value` و جدول `<td>`)، و `ReadModemAsync` سرتاسری روی یک سرور HTTP محلی (مودم شبیه‌سازی‌شده).
- نکتهٔ CI: تست اول انتظار «خوب» برای RSRP −۹۲ داشت که غلط بود (طبق جدول «متوسط» است) و پارس جدول HTML
  با الگوی `Label:` کار نمی‌کرد؛ هر دو اصلاح شدند.

## نسخه ۱.۵ — درایور اختصاصی مودم MCI LT643

داده‌ی این بخش از یک دامپ فریم‌ور واقعی (`dump_fw.zip` → `rootfs2.bin` با `ubi_reader`) آمده، نه از حدس:

- **دستگاه:** MCI LT643 / کد محصول `EG3013TW` / چیپست `GDM7243QT` (GCT) / فریم‌ور `B7243QT 3.1.4` / lighttpd / LAN `192.168.0.1`.
- **معماری API:** `GET|POST /cgi-bin/<name>.cgi` با `Command=` و پاسخ XML ریشه‌ی `<xml>`؛ **REST/JSON ندارد**.
- **جریان ورود:** `login.cgi?Command=getLoginStok` → `setUserCheck` → `setLOGINvalue` → `maintenance.cgi?Command=getSessinStok`;
  POSTها هدر `X-Stok` می‌خواهند و نشست با کوکی است. `state` در `setUserCheck`: ۱=OK، ۲=کاربر دیگر، ۳=ادمین، ۴=رمز غلط.
- **نکته‌ی امنیتی:** در `js/enc.js` تابع `RSA.encryptByDefaultKey` هویت است → رمز **plaintext** می‌رود. `js/rsa.js` هست ولی لود نمی‌شود.
  پس `ModemHttpsFirst` پیش‌فرض روشن است و هشدار در `ModemStats.SecurityNote` نمایش داده می‌شود.
- **قفل:** ۳ تلاش ناموفق → ۳ دقیقه قفل. `LockoutCooldown = ۵ دقیقه` تا خودِ برنامه باعث قفل نشود.
- `NetCore/LocalNet.Mci.cs` (partial class): `MciContext` کش‌شده ۸ دقیقه‌ای، `ReadMciAsync` (تشخیص با `topicons.cgi`،
  سپس لاگین و خواندن موازی `wirelessstatus` + `systeminfo` + `throughput` + `net_statistics`).
- پارس‌های خالص و تست‌پذیر: `ParseMciWireless`، `ParseMciTopIcons`، `ParseMciSysInfo`، `ParseMciThroughput`،
  `ParseMciNetStat`، `ParseMciPdn` + کمکی‌ها `MciValue`/`MciNum`/`MciOperator`/`MciBandFromFrequency`.
- **`NONE` → `NaN`** (نه صفر): مقدار ناموجود نباید ۰٪ سیگنال تفسیر شود. منفیِ یونیکد (`U+2212`) هم پاک می‌شود.
- **بدون رمز** هم سطح سیگنال ۰..۷ از `topicons` خوانده می‌شود (نگاشت خطی ۷→۵ نوار).
- **باقیمانده بستهٔ اپراتور** در این فریم‌ور API ندارد (نه USSD نه استعلام شارژ) — در README هم صریح گفته شده.
- ۴ تست جدید (جمعاً ۳۴) با XML واقعی: پارس رادیویی، NONE/PLMN/فرکانس، آمار و مصرف، تشخیص و مقاومت در برابر XML خراب.

## نسخه ۱.۵.۱ — رفع «هیچ اتفاقی نیفتاد»

- **باگ ریشه‌ای:** `ReadMciAsync` وقتی `topicons.cgi` پاسخ MCI نمی‌داد `null` برمی‌گرداند،
  مسیر عمومی هم شکست می‌خورد و نتیجه یک کارت خالی **بدون هیچ پیامی** بود. کاربر درست تشخیص داد
  که «هیچ اتفاقی نیفتاد».
- **اصلاح:** `ReadMciCoreAsync` هرگز سکوت نمی‌کند؛ `ModemDiagnostic` هر تلاش را با آدرس، کد HTTP،
  نوع پاسخ و نتیجهٔ لاگین ثبت می‌کند. دلیل شکست در `ModemStats.Note`/`Snapshot` هم می‌آید.
- **دکمهٔ «تست کن»** در تنظیمات: `LocalNet.TestModemAsync(host, port, user, pass, httpsFirst, timeout)`
  با مقادیر **همان فرم** (کش را دور می‌زند) و لاگ را در `ModemTestLog` نشان می‌دهد.
- لایهٔ محلی خاموش → پیام صریح «تست مودم خاموش است» به‌جای کارت خالی.
- استثنای لایهٔ محلی دیگر بلعیده نمی‌شود (`catch` قبلی خالی بود).
- ۳۵ تست: «شکست هرگز بی‌صدا نیست» (پورت بسته، آدرس خالی، صفحهٔ غیر MCI).
- درس CI: `ModemDiagnostic.Add(bool, string, string)` باید overload جدا داشته باشد
  (overload `(string, string, string)` باعث CS1503 می‌شد) و روی nullable tuple نمی‌توان deconstruct کرد.

## نسخه ۱.۵.۲ — آدرس اشتباه / دستگاه دیگر روی همان IP

از لاگ واقعی کاربر: `192.168.1.1:80` → HTTP 200 با HTML ۱۱KB (MCI نیست)، `:443` → ۳۰۳.
یعنی آن IP دستگاه دیگری است؛ آدرس پیش‌فرض MCI LT643 در فریم‌ور `192.168.0.1` است.

- `LooksLikeHtmlLogin` + `IsLoginPath` + `VendorHint`: صفحهٔ ورود (فرم رمز، `rand_PWD`، ۳۰۳ به `/login`)
  دیگر «پاسخ MCI نبود» حساب نمی‌شود و ورود ادامه می‌یابد (`SendAsync` حالا `redirectTo` هم برمی‌گرداند).
- `IdentifyAsync`: وقتی MCI تشخیص نشد، عنوان/سازندهٔ صفحه خوانده می‌شود و آدرس‌های
  `192.168.0.1`, `192.168.1.1`, گیت‌وی واقعی, `{subnet}1`, `{subnet}254`, `192.168.8.1`, `192.168.100.1`
  پویش می‌شوند؛ اگر MCI پیدا شد همان آدرس پیشنهاد می‌شود.
- پیام راهنما صریح: «آدرس پیش‌فرض MCI ۱۹۲.۱۶۸.۰.۱ است (نه .۱.۱)».
- ۳۶ تست.

## نسخه ۱.۵.۳ — کاوش endpoint برای فریم‌ور غیرمعمول

لاگ دوم کاربر: `192.168.1.1` جواب می‌دهد، عنوان صفحه **«4G LTE WiFi Router»**، و نشانهٔ MCI دارد →
احتمالاً خودِ مودم است ولی فریم‌ورش API استاندارد MCI را ندارد. و گزارش دقیقاً بعد از
«سراغ login.cgi می‌رویم» تمام می‌شد — چون مسیر شکست `getLoginStok` **هیچ خطی نمی‌نوشت**.

- `diag.Add` در شکست `getLoginStok` با کد HTTP + `Describe()` (نوع/حجم/عنوان)
- `ProbeEndpointsAsync`: ۲۰ مسیر شناخته‌شده با GET، علامت ★ برای مسیرهای دارای دادهٔ سیگنال،
  بی‌پاسخ‌ها حذف می‌شوند تا لاگ کوتاه بماند. هیچ درخواست تغییردهنده‌ای (POST/ریست) ندارد.
- دکمهٔ **«کاوش مودم»** کنار «تست کن».
- `MciHasSignalData` + `Describe` تست‌شده‌اند (۳۷ تست).
- پیام‌ها حالا واقعیت را می‌گویند: «خودِ مودم ۴G/LTE است ولی API MCI را ندارد → کاوش کن».

## نسخه ۱.۵.۴ — وب‌سرور catch-all: کاوش باید بعد از لاگین باشد

لاگ سوم کاربر: **هر ۲۰ مسیر** دقیقاً `HTTP 200 · HTML/11142 بایت · عنوان: 4G LTE WiFi Router · صفحهٔ ورود`
برگرداندند. نتیجه: این وب‌سرور **catch-all** است — تا نشست لاگین نباشد، هر آدرس همان صفحهٔ ورود است.
پس کاوشِ بدون ورود کاملاً بی‌معنی بود و گزارش «۲۰ مسیر پاسخ داد» گمراه‌کننده.

- `HtmlLoginAsync`: فرم صفحهٔ ورود را می‌خواند (`action`/`method`/`<input>`ها) و همان را POST می‌کند؛
  موفقیت = «پاسخ دیگر صفحهٔ ورود نیست». (اگر ورود با JS/هش باشد، صریح می‌گوید فیلد رمز/فرم پیدا نشد.)
- `ProbeEndpointsAsync(..., user, pass)`: **اول لاگین**، بعد ۲۰ مسیر؛ و تشخیص catch-all:
  اگر همهٔ پاسخ‌ها همان صفحهٔ ورود بودند می‌گوید «کاوش بدون نشست بی‌معنی است».
- `ProbeModemAsync` رمز را از فرم تنظیمات می‌گیرد.
- `SaveLoginPageAsync`: صفحهٔ ورود را در `%AppData%\NetSanj\modem-login.html` (+`.txt` با خلاصه:
  action، فیلدها، اسکریپت‌ها، نشانه‌های rsa/md5/login.cgi/goform) ذخیره می‌کند — **بدون رمز**.
  راه‌حل نهایی برای فریم‌ورهایی که ورودشان JS/هش است: کاربر همان فایل را می‌فرستد.
- ۳۸ تست.

## نسخه ۱.۶ — درایور مودم MCI HA6400 («4G LTE WiFi Router»)

کاربر مودم MCI دیگری داشت (LAN `192.168.1.1`، عنوان صفحهٔ ورود «4G LTE WiFi Router»، فرم‌ور `3.1.4`،
lte_fw `0.3.4.1`، مدل از `systeminfo` = **HA6400**) و کاوش ۱.۵.۴ روی آن شکست خورد:
`HtmlLoginAsync` گفت «فیلد رمز در فرم پیدا نشد» — درست، چون صفحهٔ ورود این فریم‌ور **فرم HTML ندارد**؛
ورود با JS است (`input_URN`/`input_PWD` → `getLoginStok` → `setUserCheck` → `setLOGINvalue`).
دو شاهد از کاربر آمد و همه‌چیز از روی آن‌ها پیاده شد (نه حدس): **HTML صفحهٔ ورود** و **HAR یک نشست لاگین‌شده**
(۱۷۳ رکورد: ۱۱ endpoint متمایز؛ منبع اصلی سیگنال `wirelessstatus.cgi?Command=GetWireless`).

- **انگشت‌نگاری خانواده:** `LocalNet.LooksLikeMciFamilyLogin(html)` — `getLoginStok` + `rand_PWD`
  (+ عنوان «4G LTE WiFi Router» یا `cpe_api`/`enc.js`/`input_URN`). درایور، شناساننده و کاوش همه از آن استفاده می‌کنند.
- **لاگین مثل مرورگر** (`AcquireAsync`): GET صفحهٔ ورود (کوکی اولیه) → `getLoginInit` (اگر `lock_state=1` →
  «مودم قفل است» و تلاش نمی‌کنیم) → `getLoginStok` → `setUserCheck` → اگر `state=2`:
  `logoutAllusers` + ~۱.۲s مکث (مثل دکمهٔ Yes پنل) و دوباره `setUserCheck` → `setLOGINvalue` → کوکی `session_id`.
  درخواست‌های CGI حالا **`Referer`** دارند (دلیل احتمالی این‌که کاوش قبلی حتی stok نگرفت: بدون Referer همه‌چیز
  صفحهٔ ورود برمی‌گشت) و در مراحل لاگین **`X-Requested-With: XMLHttpRequest`**.
- **خواندن‌ها:** + `pdn_info.cgi?Command=getPDNInfo` (WAN/DNS) و `dhcpcliinfo.cgi?Command=getDhcpList`
  (تعداد دستگاه‌ها = شمارش `<clilist>`)؛ `net_statistics` حالا واقعاً **پارس** می‌شد (قبلاً گرفته می‌شد و پارس نشد!)؛
  همهٔ خواندن‌ها Referer `overview.html` دارند؛ پاسخِ صفحهٔ ورود به‌جای «XML نبود» حالا می‌گوید «نشست منقضی شد».
- **پارس HA6400:** مقادیر اسلش‌دار چهارآنتنه (`interrsrp = "-82.6 / -85.1 / …"`) با `MciNum` → اولین عدد؛
  entityهای HTML (`&#45;`=`-`، `&#47;`=`/`) را XDocument خودش باز می‌کند؛ **پهنای‌باند کیلوهرتزی** (20000 → 20 MHz)
  با `while (bw > 100) bw /= 1000;`؛ RadioExtra حالا PCI/EARFCN/رومینگ هم دارد. `PLMN 43235` = MTN Irancell
  (بررسی شد: GSMA TADIG IRNMI) — برند روی جعبه MCI است ولی سیم‌کارت ۴۳۲-۳۵ است؛ نگاشت همان ماند.
- **`sig.Source`** حالا مدل واقعی را می‌گوید: «MCI HA6400 API» (از `product_model`).
- **کاوش (`ProbeEndpointsAsync`):** اگر صفحهٔ ورود خانوادهٔ MCI بود و رمز در تنظیمات هست، خودش لاگین واقعی می‌کند
  (نه حدس فرم) و endpointها را با نشست می‌کاود → خطوط ★ واقعی. مسیرهای pdn/dhcp/throughput/common هم اضافه شدند.
  اگر scheme/پورت ناسازگار باشد (مثلاً https روی پورت ۸۰) پروتکل دیگر را امتحان می‌کند.
- **شناساننده (`IdentifyAsync`):** برای صفحهٔ خانوادهٔ MCI دیگر نمی‌گوید «فریم‌ور متفاوت»؛ می‌گوید «APIها پشت
  ورود هستند — رمز را بگذارید و تست اتصال بزنید».
- **`SaveLoginPageAsync`:** حالا `js/enc.js` و `js/ajaxbasic.js` و `js/cpe_api/cpe_api.js` را هم ذخیره می‌کند
  (`modem-enc.js` و…) — برای روزی که `RSA.encryptByDefaultKey` در یک بیلد، هویت نباشد (LT643 هویت بود).
- **رفتار بدون رمز روی HA6400:** چون همه‌چیز پشت لاگین است، دستگاه با انگشت‌نگاری صفحهٔ ورود «MciDetected» می‌شود
  و پیام «رمز را وارد کنید» می‌آید؛ مسیرهای عمومی دیگر هدر نمی‌روند.
- **نسخه/UA:** csproj `1.6.0`، UA همهٔ کلاینت‌ها `NetSanj/1.6`.
- **تست‌ها:** ۴۴ تست (+۶): پارس HAR واقعی (اسلش‌ها/entity/کیلوهرتز/dhcp=۵ دستگاه/pdn)، انگشت‌نگاری،
  **شبیه‌ساز وب‌سرور HA6400** (`MciSimServer`: catch-all + جریان لاگین با کوکی session_id + endpointهای داده فقط با
  نشست + بدون net_statistics) و چهار سناریوی سرتاسری روی آن: لاگین کامل، state=2→logoutAllusers، رمز غلط→state=4،
  کاوش با رمز → ★. پارس سینتکس با tree-sitter C# قبل از کامیت (در سندباکس dotnet نیست؛ منبعِ حقیقت CI ویندوز است).
  **CI نتیجهٔ واقعی:** اجرای اول ۴۳/۴۴ (تنها تستِ کاوش از سقف ۳۰ ثانیه‌ای رد شد چون `IdentifyAsync` تا ۷ آدرس
  با تایم‌اوت ۲.۲s می‌گردد → تست با تایم‌اوت ۵۰۰ms روی localhost اصلاح شد) → **سبز ۴۴/۴۴** (PR #9).

## کارهای باز/احتمالی برای قدم بعد

- [ ] **تست رابط روی ویندوز واقعی** و رفع ریزه‌کاری‌های ظاهری (اولین اولویت).
- [ ] تست میدانی روی مودم MCI LT643 واقعی (لاگین، `wirelessstatus`، و رفتار پس از ریبوت مودم).
- [ ] نمودار تاریخچه پینگ (mini sparkline) در تب آلارم (بر اساس همان الگوی Canvas کارت سیگنال).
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
- **دسترسی لاگ Actions در این سندباکس بسته است** (امضای blobهای Azure رد می‌شود). برای دیدن نتیجه‌ی تست از این راه‌ها استفاده کنید: کامنتِ خودکار روی PR (`actions/github-script`) یا آرتیفکت `test-results`. الگوی کار: CI را با commit "چاپ" کنید، نتیجه را از PR بخوانید.
- `git remote` به‌صورت موقت به `https://x-access-token:<token>@github.com/...` تنظیم شد تا `fetch` کار کند؛ توکن در `.git/config` است (از اسنپ‌شات مستثنی).
