# NMP-1 — استاندارد «نمایه‌ی مودم» نت‌سنج (NetSanj Modem Profile)

> نسخه‌ی قالب: **1** · وضعیت: **فاز ۱ و ۲ گزارش بازبینی اعمال شد** (استاندارد اصلاح‌شده + اعتبارسنج‌ها + پوشه‌ی گیتهاب) · تاریخ: 2026-12-23
>
> هدف: افزودن یا به‌روزرسانی هر مودم، فقط با **یک فایل JSON** — بدون تغییر کد برنامه.
>
> پوشه‌ی رسمی پروفایل‌ها در گیتهاب: **[`profiles/modems/`](../../tree/main/profiles/modems)** ·
> گزارش اعمال بازبینی: [REVIEW-RESPONSE.md](REVIEW-RESPONSE.md) ·
> تفکیک «پیاده‌سازی‌شده / تعریف‌شده» در بخش ۹ به‌روز شده است.

---

## ۱. مسئله و هدف

«نوع مودم» در نت‌سنج تا دیروز یک کمبوی ثابت با ۷ گزینه‌ی ازپیش‌نوشته‌ش بود (auto / mci-lt643 /
mci-ha6400 / huawei / zte / generic / بدون مودم). از این نسخه، **برچسب‌های کمبو از پروفایل‌های همین
پوشه خوانده می‌شوند** و افزودن هر مودم جدید یعنی افزودن یک فایل — استاندارد NMP-1 همین را
می‌خواهد (موتور اجرای کامل پروفایل‌ها در فاز بعدی فعال می‌شود — بخش ۹):

- هر مودم = **یک فایل JSON خودکفا** (مثل `LT643.json`) که همه‌چیز لازم برای ارتباط با مودم را دارد.
- کاربر فایل را در پوشه‌ی `%AppData%\NetSanj\modems\` می‌گذارد → مودم جدید در برنامه ظاهر می‌شود؛
  فایل هم‌نامِ پروفایل داخلی یعنی **به‌روزرسانی همان مودم** بدون نصب نسخه‌ی تازه.
- برنامه فقط یک «موتور عمومی» دارد که پروفایل‌ها را می‌خواند، اعتبارسنجی و اجرا می‌کند.

**معیار پذیرش استاندارد:** دو مودم واقعی فعلی — MCI LT643 (EG3013TW) و MCI HA6400 — باید **کامل**
با همین قالب قابل توصیف باشند (چون پیچیده‌ترین حالت واقعی را داریم: CGI+XML، نشست کوکی+توکن،
قفل ورود، پاسخ جعلی صفحه‌ی ورود). اگر قالب از پس این دو برآید، از پس اکثر مودم‌ها برمی‌آید.

---

## ۲. پیشینه — از استانداردهای موجود چه گرفتیم

| الگوی موجود | چه چیزی از آن گرفتیم |
|---|---|
| **Broadband Forum TR-181 / Device:2** (مدل داده‌ی TR-069/USP — [مخزن رسمی](https://github.com/BroadbandForum/device-data-model)، [مستند](https://device-data-model.broadband-forum.org/)) | جداسازی «فناوری دسترسی» از «رابط مدیریت»؛ مدل Cellular/FWA و 5G (از Amendment 19 بازطراحی شده) و DSL/Optical (PON) — مبنای فهرست `technology` و متریک‌های کانونی ما |
| **UPnP IGD — سرویس WANCommonInterfaceConfig** ([مشخصات](https://upnp.org/specs/gw/UPnP-gw-WANCommonInterfaceConfig-v1-Service.pdf)، [IGD](https://openconnectivity.org/wp-content/uploads/2015/11/UPnP-gw-InternetGatewayDevice-v1-Device.pdf)) | مقادیر استاندارد `WANAccessType`: ‏DSL / POTS / Cable / Ethernet — مبنای نام‌گذاری فناوری؛ و ایده‌ی «کشف دستگاه» از روی توضیحات خود دستگاه (مدل/سازنده) |
| **LibreNMS** — پشتیبانی هر دستگاه جدید فقط با دو فایل YAML: ‏`os_detection` (تطبیق با sysObjectID/sysDescr) + `os_discovery` ([راهنمای رسمی](https://docs.librenms.org/Developing/os/Initial-Detection/)، [Support-New-OS](https://docs.librenms.org/Developing/Support-New-OS/)) | «تعریف دستگاه = فایل داده»؛ بلوک `match` با اثرانگشت‌های چندگانه و امتیاز اطمینان (قوی/ضعیف) و اولویت |
| **Zabbix** — قالب‌های YAML با آیتم‌های HTTP agent و preprocessing (regex / JSONPath) ([Preprocessing](https://www.zabbix.com/documentation/current/en/manual/config/items/preprocessing)، [نمونه‌ی واقعی قالب](https://github.com/zabbix/zabbix/blob/master/templates/app/zabbix_agent/template_module_zabbix_agent.yaml)) | ایده‌ی «درخواست اعلامی + مراحل استخراج» برای بلوک‌های `request`/`extract`/`parse`، و نگاشت مقدار خام → متریک استاندارد |
| **usb_modeswitch / OpenWrt usb-mode.json** — هر دستگاه یک فایل پیکربندی جدا، حتی با فرمت JSON ([مخزن](https://github.com/NetworkManager/usb_modeswitch)) | اثبات عملی «یک فایل به‌ازای هر دستگاه» برای مودم‌ها؛ کاربر می‌تواند برای دستگاه ناشناخته فایل بسازد |
| **مستندات سیگنال ADSL/VDSL/Cable/Fiber** — [Keenetic: پارامترهای خط ADSL](https://help.keenetic.com/hc/en-us/articles/360002830880-ADSL-line-parameters)، [راهنمای سطوح سیگنال مودم](https://speedtesthq.com/guides/diagnostics/interpret-modem-signal-levels)، [TP-Link: SNR Margin/Attenuation](https://www.tp-link.com/us/support/faq/546/) | واژگان و بازه‌های سالم متریک‌های کانونی هر فناوری (جدول بخش ۵) |
| **Huawei HiLink API** — `GET /api/webserver/SesTokInfo` → ‏`SesInfo`+`TokInfo`، هدر `__RequestVerificationToken`، `GET /api/device/signal` ([شرح عملی](https://blog.idorobots.org/entries/hacking-huawei-e3372-hilink..html)، [نمونه‌ی دیگر](https://community.openhab.org/t/huawei-lte-router-statistic/95053)) | روش `token-header` و تبدیل رمز (هش) در بلوک `auth`؛ سبک `huawei-xml` |
| **MikroTik RouterOS CLI** — `/system reboot` و `/interface lte monitor` ([مستند LTE/5G](https://help.mikrotik.com/docs/spaces/ROS/pages/30146563/LTE+5G)) | اثبات اینکه حمل SSH/CLI هم با همین قالب بیان می‌شود (نمونه‌ی `RouterOS-SSH.json`) |

---

## ۳. اصول طراحی استاندارد

1. **یک فایل، خودکفا:** همه‌چیز لازم برای یک مودم در همان یک فایل است؛ نه ارث‌بری، نه include.
   (همان چیزی که کاربر خواست: «همه موارد مورد نیاز در یک فایل».)
2. **داده‌ی خالص، بدون کد:** هیچ اسکریپتی در پروفایل اجرا نمی‌شود؛ فقط درخواست‌های اعلامی و
   الگوهای استخراج. (امنیت — پروفایل آلوده نباید بتواند کد اجرا کند.)
3. **دو محور مستقل:** «فناوری دسترسی» (`technology`: مودم چه نوع اتصالی دارد) از «روش مدیریت»
   (`connection.transport`: برنامه چطور با آن حرف می‌زند) جداست. LTE بودن ربطی به WEB یا SSH بودن ندارد.
4. **واژگان کانونی:** نام فرمان‌ها (`reboot`, `usage`, …) و نام متریک‌ها (`rsrp`, `snrMargin`, …) را
   استاندارد تعیین می‌کند؛ رابط کاربری و `Lang` فقط یک‌بار برای همین واژگان نوشته می‌شوند و پروفایلِ هر
   مودم فقط می‌گوید «فیلد خام من در کدام متریک کانونی می‌نشیند».
5. **تأیید فرمان، بخش درجه‌یک است:** هر فرمانِ نوشتنی هم «تأیید فوری از روی پاسخ» (`confirm`) دارد و هم
   «تأیید غیرمستقیم» (`verify`) — مستقیماً از درس‌های بخش ۵.۱ گزارش فنی (نتیجه‌ی نامشخص ⇒ ارسال مجدد ممنوع).
6. **ایمنی در خود استاندارد:** الگوهای ممنوعه (هرگز `RestoreDefault`/بازنشانی کارخانه)، سیاست قفل
   ورود، و کمینه‌ی فاصله‌ی بین فرمان‌ها در قالب تعریف می‌شوند و **برنامه مستقل از پروفایل هم اعمالشان می‌کند**.
7. **دوزبانه:** هر برچسب/یادداشتِ قابل نمایش در خود پروفایل جفت `fa`/`en` دارد.
8. **تحمل ناشناخته‌ها:** کلیدهای ناشناخته نادیده گرفته می‌شوند (سازگاری رو به جلو)؛ تغییر ناسازگار فقط با
   افزایش `formatVersion` می‌آید.
9. **فقط میزبان محلی:** مسیرهای درخواست باید نسبی و میزبان خصوصی/لینک‌لوکال باشد؛ پروفایل نمی‌تواند
   ترافیک حاوی رمز را به اینترنت بفرستد (قاعده‌ی اعتبارسنجی اجباری سمت برنامه).
10. **اعتبارسنجی‌پذیری:** یک JSON Schema رسمی (`netsanj.modem-profile.schema.json`) همراه برنامه است؛
    پروفایل خراب با پیام دوزبانه گزارش می‌شود ولی برنامه را نمی‌شکند.

---

## ۴. ساختار فایل — فیلد به فیلد

نمای کلی یک پروفایل (نمونه‌ی کامل واقعی: [`profiles/modems/LT643.json`](../../blob/main/profiles/modems/LT643.json)):

```json
{
  "format": "netsanj.modem-profile",
  "formatVersion": 1,
  "id": "mci-lt643",
  "profileVersion": "1.0.0",
  "label": { "fa": "MCI LT643 (EG3013TW)", "en": "MCI LT643 (EG3013TW)" },
  "vendor": "MCI",
  "model": "LT643 / EG3013TW",
  "technology": "lte",
  "match":      { "…": "اثرانگشت‌های تشخیص خودکار" },
  "connection": { "…": "نوع API و نشانی" },
  "auth":       { "…": "روش ورود، مراحل نشست، سیاست قفل" },
  "capabilities": { "signal": true, "usage": true, "devices": true, "wan": true, "reboot": true },
  "commands":   { "…": "فرمان‌ها: درخواست + استخراج + نگاشت + تأیید" },
  "metrics":    { "…": "بازه‌های کیفیت (اختیاری)" },
  "safety":     { "…": "ممنوعه‌ها و سیاست‌ها" },
  "errors":     { "…": "نگاشت کد خطای دستگاه به پیام دوزبانه" },
  "ui":         { "…": "فیلدهای اضافی تنظیمات و یادداشت‌ها" }
}
```

در ادامه هر بلوک:

### ۴.۱. شناسه و برچسب‌ها

| فیلد | اجباری | توضیح |
|---|---|---|
| `format` | ✔ | همیشه `"netsanj.modem-profile"` |
| `formatVersion` | ✔ | عدد — نسخه‌ی قالب (فعلاً `1`) |
| `id` | ✔ | یکتا، فقط `[a-z0-9-]`، مثل `mci-lt643`. **نام فایل هرچه باشد، `id` ملاک است.** |
| `profileVersion` | – | نسخه‌ی خود پروفایل (برای به‌روزرسانی) |
| `label.fa` / `label.en` | ✔ | نامی که در کمبوی «نوع مودم» دیده می‌شود |
| `vendor`, `model` | – | سازنده/مدل واقعی دستگاه |
| `notes.fa` / `notes.en` | – | یادداشت نمایشی برای کاربر (مثلاً «رمز پیش‌فرض پشت دستگاه است») |

### ۴.۲. `technology` — فناوری دسترسی

مقادیر مجاز نسخه‌ی ۱:

| مقدار | معنی | متریک‌های کانونی متداول (بخش ۵.۱) |
|---|---|---|
| `adsl` | ADSL/ADSL2+ روی سیم مسی | snrMargin، attenuation، lineRate |
| `vdsl` | VDSL/VDSL2 | مانند adsl |
| `ftth` | فیبر نوری (ONT — GPON/EPON) | opticalRxPower، opticalTxPower، los |
| `cable` | کابل DOCSIS | downstreamPower (dBmV)، snrDown، errorCounts |
| `lte` | 4G/FWA سیم‌کارتی | rsrp، rsrq، sinr، band، operator |
| `5g` | 5G/FWA | مانند lte (+ nrrp/rsrpNR در صورت وجود) |
| `ethernet` | روتر با WAN اترنتی (مودم جدا) | linkStatus، linkRate |
| `other` | سایر | فقط info/reboot |

`technologyDetail` (اختیاری، آزاد): مثل `{"pon":"gpon"}` یا `{"lteCategory":"Cat6"}` — فقط اطلاعاتی.

### ۴.۳. `match` — تشخیص خودکار مودم

```json
"match": {
  "priority": 10,
  "probes": [
    { "confidence": "strong",
      "http": { "method": "GET", "path": "/cgi-bin/topicons.cgi?Command=getTopIcons",
                 "expect": { "status": 200, "bodyContains": "<xml" } } },
    { "confidence": "medium",
      "http": { "method": "GET", "path": "/",
                 "expect": { "bodyRegex": "EG3013TW|LT643" } } },
    { "confidence": "weak", "gatewayHint": ["192.168.0.1"] }
  ],
  "excludeIf": [ { "http": { "path": "/", "expect": { "bodyContains": "some-other-vendor" } } } ]
}
```

- `confidence`: ‏`strong` | `medium` | `weak` — برنامه قوی‌ترین تطبیق را انتخاب می‌کند؛ تساوی → `priority` بالاتر؛ باز هم تساوی → انتخاب با کاربر.
- انواع اثرانگشت در نسخه‌ی ۱: `http` (مسیر + انتظار status/bodyContains/bodyRegex/headerContains/title)،
  `upnp` (deviceType/manufacturer/modelName از توضیحات IGD)، `snmp` (پیشوند `sysObjectID`)،
  `gatewayHint` (آدرس‌های محتمل — همیشه ضعیف).
- `excludeIf`: اگر برقرار باشد این پروفایل کنار گذاشته می‌شود (جلوگیری از تشخیص اشتباه خانواده‌ها).
- این بلوک همان کاری است که امروز `IdentifyAsync`/انگشت‌نگاری صفحه‌ی ورود انجام می‌دهد — داده‌ای می‌شود.

### ۴.۴. `connection` — نوع API و نشانی

```json
"connection": {
  "transport": "http",
  "style": "cgi-xml",
  "defaultHosts": ["192.168.0.1", "192.168.1.1"],
  "defaultPort": 80,
  "tls": { "mode": "prefer", "acceptSelfSigned": true },
  "timeoutMs": 2500,
  "defaultHeaders": { "User-Agent": "NetSanj" }
}
```

- `transport`: ‏`http` | `ssh` | `telnet` | `snmp` | `upnp` — (در نسخه‌ی ۱ پیاده‌سازی مرجع: `http`؛
  بقیه در خود قالب تعریف شده‌اند تا بعداً بدون تغییر قالب اضافه شوند).
- `style` (فقط برای http، **توصیفی** است نه اجباری): `cgi-xml` | `huawei-xml` | `zte-goform` |
  `rest-json` | `form-html` | `html-scrape` — به موتور سرنخ می‌دهد ولی رفتار واقعی را بلوک‌های
  `auth`/`commands` تعیین می‌کنند.
- `tls.mode`: ‏`off` | `prefer` (اول https بعد http — مثل رفتار فعلی MCI) | `require`.
- برای `ssh`/`telnet`: `defaultPort` (22/23)، `promptRegex`، و در `commands` به‌جای `request.http`
  از `request.cli` (یک خط فرمان) استفاده می‌شود.
- برای `snmp`: `snmpVersion` (`2c`/`3`) و در `request.snmp` عملیات `get`/`set` با OID.

### ۴.۵. `auth` — ورود، نشست و قفل

```json
"auth": {
  "method": "form-session",
  "credentials": {
    "required": true,
    "transform": "none",
    "usernameHint": { "fa": "معمولاً admin", "en": "usually admin" },
    "passwordHint": { "fa": "پشت دستگاه", "en": "on the device label" }
  },
  "login": {
    "steps": [
      { "id": "loginStok",
        "request": { "method": "GET", "path": "/cgi-bin/login.cgi?Command=getLoginStok",
                      "headers": { "Referer": "{base}/Login.html", "X-Requested-With": "XMLHttpRequest" } },
        "extract": { "loginStok": { "from": "body", "xmlTag": "login_stok" } } },
      { "id": "check",
        "request": { "method": "POST", "path": "/cgi-bin/login.cgi",
                      "body": "Command=setUserCheck&input_URN={username}&rand_PWD={password}",
                      "headers": { "X-Stok": "{loginStok}" } },
        "extract": { "state": { "from": "body", "xmlTag": "state" } },
        "branches": [
          { "when": { "var": "state", "equals": "2" },
            "then": "logoutAllusers", "delayMs": 1200, "retry": "check" },
          { "when": { "var": "state", "equals": "4" }, "fail": "wrongPassword" },
          { "when": { "var": "state", "notIn": ["1","2","3"] }, "fail": "loginRejected" } ] },
      { "id": "finish", "request": { "…": "setLOGINvalue" } },
      { "id": "sessStok", "optional": true,
        "request": { "method": "GET", "path": "/cgi-bin/maintenance.cgi?Command=getSessinStok" },
        "extract": { "sessStok": { "from": "body", "xmlTag": "sess_stok" } } }
    ]
  },
  "session": {
    "type": "cookie+header",
    "cookieNames": ["session_id"],
    "headers": { "X-Stok": "{sessStok}" },
    "ttlMinutes": 8,
    "expiredWhen": { "bodyLooksLikeLoginPage": true }
  },
  "lockout": { "maxFailures": 3, "lockMinutes": 3,
               "note": { "fa": "مودم پس از ۳ تلاش ناموفق ۳ دقیقه قفل می‌شود", "en": "device locks 3 min after 3 failures" } }
}
```

- `method`: `none` | `basic` | `digest` | `form-session` | `token-header` | `ssh-password` | `snmp-community`.
- واژگان گام‌ها کوچک و بسته است: `request` (با جانگهدارهای `{username}` `{password}` `{base}` و
  متغیرهای استخراج‌شده)، `extract` (`from`: ‏body/header/cookie/status؛ با `xmlTag` | `jsonPath` | `regex`)،
  `branches` (شرط ساده روی متغیرها: equals/notIn/contains → then/retry/fail)، `delayMs`.
  همین واژگان، هم جریان واقعی LT643 (بالا) و هم جریان Huawei (SesTokInfo → کوکی SessionID + هدر
  `__RequestVerificationToken`) را بیان می‌کند.
- `credentials.transform`: `none` | `base64` | `sha256-base64` (هواوی‌های جدید: password_type=4).
- `lockout` به برنامه می‌گوید خودش زودتر از مودم دست نگه دارد (رفتار فعلی: ۵ دقیقه).
- شناسایی «صفحه‌ی ورود به‌جای پاسخ» (`bodyLooksLikeLoginPage`) همان رفتار catch-all فریم‌ور MCI است.

### ۴.۶. `commands` — فرمان‌های قابل استفاده

نام‌های کانونی نسخه‌ی ۱ (موتور و UI فقط همین‌ها را می‌شناسند):
`info` · `signal` · `usage` · `devices` · `wan` · `reboot`

```json
"commands": {
  "signal": {
    "request": { "method": "GET", "path": "/cgi-bin/wirelessstatus.cgi?Command=GetWireless",
                  "headers": { "Referer": "{base}/overview.html" } },
    "parse": { "type": "xml" },
    "map": {
      "rsrp":     { "from": "rsrp",  "transform": ["num", "stripUnit"] },
      "rsrq":     { "from": "rsrq",  "transform": ["num"] },
      "sinr":     { "from": "sinr",  "transform": ["num"] },
      "band":     { "from": "band",  "transform": ["bandLabel"] },
      "operator": { "from": "plmn",  "transform": ["plmnToOperator"] }
    }
  },
  "reboot": {
    "dangerous": true,
    "request": { "method": "POST", "path": "/cgi-bin/systemreboot.cgi",
                  "body": "Command=Reset",
                  "headers": { "Referer": "{base}/system_reboot.html", "X-Requested-With": "XMLHttpRequest" } },
    "confirm": {
      "indeterminateWhen": [ { "transportError": true } ],
      "rejectedWhen": [
        { "bodyLooksLikeLoginPage": true, "reason": "sessionExpired" },
        { "httpStatusNotIn": [200, 204, 302], "reason": "httpError" } ],
      "succeededWhen": [ { "httpStatusIn": [200, 204, 302] } ]
    },
    "verify": [
      { "strategy": "gateway-cycle", "timeoutSec": 180 },
      { "strategy": "uptime-drop" },
      { "strategy": "internet-recovery" }
    ],
    "onIndeterminate": "block-resend-until-resolved",
    "pendingTimeoutSec": 900,
    "minIntervalSec": 300
  }
}
```

- `request`: برای http ‏`method/path/query/headers/body` (مسیرها **نسبی** به میزبان مودم)؛ برای ssh/telnet
  فقط `cli` (یک خط فرمان)؛ برای snmp ‏`snmp: { get: [...oids] }` یا `{ set: {oid,type,value} }`.
- `variants`: وقتی یک فرمان چند شکل دارد (مثلاً LTE عمومی `/api/device/signal` و مسیر سفارشی کاربر) —
  آرایه‌ای از درخواست‌ها که به ترتیب امتحان می‌شوند.
- `parse.type`: ‏`xml` | `json` | `regex` | `kv` (خطوط «Label: value») | `html-table`.
- `map`: نگاشت فیلد خام → نام کانونی + زنجیره‌ی `transform` از فهرست بسته:
  `num`، `stripUnit` (کندن «dBm» چسبیده)، `firstNumber` (مقادیر اسلش‌دار HA6400)، `unitToBytes`،
  `plmnToOperator`، `bandLabel`، `mapTable` (جدول نگاشت دلخواه داخل پروفایل)، `noneToNull`.
- `confirm` همان چیزی است که امروز در `RebootMciAsync` سخت‌افزار شده: چهار نتیجه‌ی استاندارد
  **`succeeded` / `rejected` / `indeterminate` / `not_sent`** (این واژگان بخشی از استاندارد است).
- `verify` — استراتژی‌های تأیید غیرمستقیم (آرایه، همه باید/یکی کافی است — با `"mode": "any"|"all"`):
  - `gateway-cycle` — گیت‌وی قطع و وصل شود (`expectDrop`, `timeoutSec`)
  - `uptime-drop` — آپ‌تایم خوانده‌شده کم شده باشد
  - `internet-recovery` — پروب‌های خارجی برگردند
  - `poll` — فرمان دیگری را هر `everySec` تا `until` شرط تکرار کن (مثبان `wan` تا `wanIp` غیرخالی شود)
- `onIndeterminate`: فقط `block-resend-until-resolved` (پیش‌فرض و توصیه‌شده — قانون بحرانی ۵.۱).

### ۴.۷. `safety` — ایمنی

```json
"safety": {
  "forbiddenRequestPatterns": ["RestoreDefault", "FactoryReset", "factory-reset"],
  "commandPolicy": {
    "reboot": { "requireConfirm": true, "dryRunSupported": true, "minIntervalSec": 300 }
  }
}
```

- برنامه **صرف‌نظر از پروفایل** هم الگوهای ممنوعه را روی هر درخواستِ خروجی چک می‌کند
  (قانون دائمی پروژه: ریبوت فقط نرم‌افزاری؛ بازنشانی کارخانه هرگز).
- سقف‌ها/فاصله‌های پیش‌فرض ریبوت از تنظیمات کاربر خوانده می‌شوند؛ پروفایل فقط می‌تواند **سخت‌گیرانه‌تر** کند.

### ۴.۸. `errors` و `ui`

```json
"errors": {
  "wrongPassword": { "fa": "رمز مودم اشتباه است", "en": "Wrong modem password" },
  "userBusy":      { "fa": "کاربر دیگری وارد پنل مودم است", "en": "Another user is logged in" },
  "sessionExpired":{ "fa": "نشست مودم منقضی شد", "en": "Modem session expired" }
},
"ui": {
  "settingsFields": [
    { "key": "signalPath", "label": { "fa": "مسیر API سیگنال", "en": "Signal API path" },
      "type": "text", "default": "", "hint": { "fa": "خالی = پیش‌فرض پروفایل", "en": "empty = profile default" } }
  ]
}
```

کلیدهای خطای استاندارد را برنامه می‌شناسد (`wrongPassword`, `userBusy`, `adminBusy`, `sessionExpired`,
`lockedOut`, `unreachable`) و پروفایل می‌تواند متن دوزبانه‌ی خودش را بدهد؛ اگر نداد، متن عمومی `Lang`.

---

## ۵. واژگان استاندارد (قلب استاندارد)

### ۵.۱. متریک‌های کانونی هر فناوری

| فناوری | متریک‌ها (نام کانونی · واحد) | بازه‌ی سمر (برای رنگ/حکم کیفیت) |
|---|---|---|
| `lte` / `5g` | `rsrp` dBm · `rsrq` dB · `sinr` dB · `rssi` dBm · `band` · `cellId` · `earfcn` · `operator` · `networkType` | rsrp: ≥−۸۰ عالی، ≥−۹۰ خوب، ≥−۱۰۰ متوسط؛ sinr: ≥۱۳ خوب |
| `adsl` / `vdsl` | `snrMarginDown/Up` dB · `attenuationDown/Up` dB · `lineRateDown/Up` kbps · `lineStatus` | snrMargin ≥۶ (ترجیحاً ۹–۱۲)؛ attenuation <۴۵ |
| `ftth` | `opticalRxPower` dBm · `opticalTxPower` dBm · `los` · `ponState` | ‏Rx بین ‎−۸ تا ‎−۲۷ dBm ‏(GPON) |
| `cable` | `downstreamPower` dBmV · `upstreamPower` dBmV · `snrDown` dB · `correctedErrors` · `uncorrectedErrors` | توان دانلود −۸..+۸ dBmV؛ SNR ≥۳۰ |
| `ethernet` | `linkStatus` · `linkRateMbps` | — |

بازه‌ها در `Lang`/موتور برنامه یک‌بار تعریف می‌شوند؛ پروفایل فقط در صورت نیاز با بلوک `metrics` بازنویسی‌شان می‌کند.

### ۵.۲. فرمان‌های کانونی

| فرمان | معنی | خروجی کانونی |
|---|---|---|
| `info` | مدل/فرم‌ور/سریال/آپ‌تایم | `model`, `firmware`, `serial`, `uptimeSec` |
| `signal` | سیگنال/کیفیت لینک | متریک‌های ۵.۱ |
| `usage` | حجم مصرف (دوره‌ی ماهانه در صورت وجود) | `rxBytes`, `txBytes`, `period` |
| `devices` | دستگاه‌های متصل | `deviceCount` (+ فهرست در صورت وجود) |
| `wan` | وضعیت WAN | `wanIp`, `dns`, `connected` |
| `reboot` | راه‌اندازی مجدد نرم‌افزاری | چهار نتیجه‌ی استاندارد + `verify` |

افزودن فرمان کانونی جدید (مثلاً `sms`) = نسخه‌ی بعدی قالب یا افزودن واژه‌ی جدید به موتور — پروفایل‌های
ناشناخته‌فرمان در نسخه‌ی ۱ بارگذاری نمی‌شوند و پیام روشن می‌گیرند.

### ۵.۳. چهار نتیجه‌ی هر فرمان نوشتنی

`succeeded` (پاسخ موفق قطعی) · `rejected` (رد قطعی: HTTP خطا / صفحه‌ی ورود) ·
`indeterminate` (ارسال شد، جواب نیامد — ممکن است اجرا شده باشد) · `not_sent` (اصلاً ارسال نشد).

قاعده‌ی سراسری: در حالت `indeterminate` ارسال مجدد تا تعیین تکلیف ممنوع است.

---

## ۶. افزودن یا به‌روزرسانی پروفایل مودم

1. نزدیک‌ترین پروفایل موجود در [`profiles/modems/`](../../tree/main/profiles/modems) را کپی کن و `id` یکتا و `label` مناسب بده.
2. مشخصات `match`، `connection`، `auth` و `commands` را تکمیل و با Schema و اعتبارسنج معنایی بررسی کن.
3. فایل را در مخزن قرار بده و مدخل متناظر `index.json` را با `id`، نام فایل، `profileVersion` و SHA-256 به‌روز کن.

برنامه در زمان نیاز فقط همان پروفایل انتخاب‌شده/تشخیص‌داده‌شده را دریافت می‌کند و آن را در `%AppData%\NetSanj\modems\` نگه می‌دارد. هنگام استفاده‌ی بعدی، نسخه و SHA-256 فایل محلی با Index مقایسه می‌شود؛ اگر تغییر کرده باشد فقط همان پروفایل به‌روزرسانی می‌شود. در صورت قطع اینترنت، نسخه‌ی محلیِ معتبر حفظ می‌شود.

**محدودیت مهم:** در نسخه‌ی فعلی، Schema، اعتبارسنج، Index و دریافت/ذخیره‌ی پروفایل پیاده‌سازی شده‌اند؛ اما موتور اجرای عمومیِ Login/Commands/Parse هنوز فعال نیست. بنابراین افزودن یا دانلود یک پروفایل به‌تنهایی به معنی پشتیبانی عملیاتی از مودم جدید نیست و پایش فعلی همچنان از درایورهای قدیمی پشتیبانی‌شده استفاده می‌کند.

---

## ۷. اعتبارسنجی و زیرساخت امنیت (اعتبارسنجی پیاده‌سازی شده؛ اتصال به موتور NMP هنوز ناقص است)

1. **دو لایه:** JSON Schema (سخت‌گیرانه، `additionalProperties:false` + فضای توسعه‌ی `x-`) به‌علاوه‌ی
   **اعتبارسنج معناعی C#** (`ModemProfileValidator`) که منطق را می‌سنجد: یکتایی شناسه‌ها، ارجاع‌های
   معتبر، retry سقف‌دار، گراف بدون چرخه، منع متغیر تعریف‌نشده، سازگاری قابلیت↔فرمان، ترتیب بازه‌های
   متریک، سیاست فرمان خطرناک و تعریف‌های مبهم. هر خطا: **نام پروفایل + مسیر JSON + دلیل دوزبانه**. Regexهای پروفایل با timeout اعتبارسنجی می‌شوند.
2. **زیرساخت سیاست مقصد** (`ModemTargetPolicy` و `GuardedModemHttp`) — مقصد و پورت مجاز، DNS rebinding و Redirect را کنترل می‌کند؛ موتور اجرای NMP هنوز از این زیرساخت به‌عنوان مسیر عملیاتی استفاده نمی‌کند. فقط نشانی
   خصوصی/لینک‌لوکال (IPv4 و IPv6)، بررسی پس از DNS (ضد rebinding)، پورت‌های مجاز.
3. **جایگذاری امن متغیرها** (`VariableResolver`) — رمزگذاری زمینه‌ای Query/Form، رد Path Traversal و
   Header Injection، سقف طول، حذف رازها از لاگ؛ این زیرساخت هنوز به موتور اجرای عمومی متصل نشده است.
4. اعتبارسنج پروفایل، الگوهای `safety.forbiddenRequestPatterns` و سیاست فرمان خطرناک را بررسی می‌کند؛
   اعمال سراسری آن‌ها بر درخواست‌های موتور NMP پس از تکمیل موتور اجرا باید دوباره آزموده شود.
5. TLS در حمل قدیمی مودم و لایه‌ی Guarded فقط گواهی معتبر را می‌پذیرد، یا گواهی خودامضای واقعاً self-signed و معتبر از نظر زمانی را برای IP خصوصی تأییدشده تحمل می‌کند.
6. `formatVersion` ناشناخته ⇒ رد کامل با پیام (قالب ۱) در برابر `profileVersion` (نسخه‌ی محتوا).
7. رمزها فقط از تنظیمات کاربر می‌آیند؛ پروفایل هیچ‌گاه رمز پیش‌فرض داخل خودش ندارد (فقط `passwordHint`).
8. در CI: `tools/validate_profiles.py` خود Schema، همه‌ی پروفایل‌های رسمی + sha256 با `index.json`،
   و رد شدن نمونه‌های نامعتبر را پیش از build بررسی می‌کند. SHA-256 فقط تطابق فایل با Index همان مخزن را نشان می‌دهد و امضای دیجیتال ناشر نیست؛ compromise مخزن/حساب را پوشش نمی‌دهد.

---

## ۸. جای فایل‌ها — پوشه‌ی معین گیتهاب (درخواست کاربر)

- **مخزن گیتهاب (منبع رسمی):** [`profiles/modems/`](../../tree/main/profiles/modems) شامل پروفایل‌ها و `index.json` با شناسه، نام فایل، نسخه و SHA-256.
- **پوشه‌ی محلی کاربر:** `%AppData%\NetSanj\modems\*.json` — تنها محل نگهداری پروفایل‌های دریافت‌شده؛ هیچ پروفایلی داخل فایل اجرایی یا کنار آن بسته‌بندی نمی‌شود.
- برنامه فقط `index.json` را برای فهرست/برچسب‌ها می‌خواند و هنگام نیاز فقط فایل همان مودم را دانلود می‌کند؛ «دانلود همه‌ی پروفایل‌ها» وجود ندارد.
- پروفایل محلی با `profileVersion` و SHA-256 فهرست تطبیق داده می‌شود. جایگزینی پس از بررسی Hash و اعتبارسنجی معنایی انجام می‌شود؛ نسخه‌ی قبلی در صورت شکست دریافت حفظ می‌شود.
- دکمه‌ی «پوشه‌ی پروفایل‌ها» برای مشاهده/مدیریت دستی فایل‌های محلی است.

---

## ۹. نقشه‌ی راه و وضعیت — تفکیک «پیاده‌سازی‌شده» از «تعریف‌شده»

**انجام‌شده (فاز ۱ و ۲ گزارش بازبینی — 2026-12-23):**

- ✅ Schema نسخه‌ی ۱ اصلاح‌شده طبق گزارش (oneOf استخراج، متریک‌های استاندارد، نسخه‌گذاری دولایه،
  `additionalProperties:false` + فضای `x-`)
- ✅ اعتبارسنج معناعی + سیاست مقصد شبکه + جایگذاری امن متغیرها + حذف راز از لاگ + تست‌ها
- ✅ پوشه‌ی رسمی `profiles/modems/` در گیتهاب + `index.json` + دریافت با sha256 در برنامه
- ✅ نمایش داده‌محور برچسب‌ها + وضعیت بارگذاری در تنظیمات — **کد فعلی پایش مودم دست‌نخورده**

**تعریف‌شده ولی هنوز پیاده‌سازی‌نشده (عمداً — طبق گزارش بازبینی):**

- ⛔ **موتور اجرای پروفایل‌ها** (ورود/فرمان/پارس طبق پروفایل) — فاز ۳؛ معیار پذیرش فاز ۴: برابری
  خروجی LT643/HA6400 با کد فعلی روی مودم واقعی
- ⛔ تشخیص خودکار مبتنی بر `match` — فاز ۳/۴
- ⛔ حمل‌های ssh/telnet/snmp/upnp — فاز ۵ (پروفایل RouterOS-SSH فقط نمایش استاندارد است)

خارج از محدوده‌ی نسخه‌ی ۱ (عمداً): توپولوژی چند-دستگاهی (ONT + روتر پشت‌سرهم)، TR-069/USP،
فرمان‌های پیامک/وای‌فای، و پروفایل‌های امضاشده (برای مخزن عمومی پروفایل‌ها در آینده).

---

## ۱۰. تصمیم‌های گرفته‌شده (پاسخ پرسش‌های باز قبلی)

1. **قالب فایل:** JSON — تصویب شد و اعمال شد.
2. **محل پروفایل کاربر:** `%AppData%\NetSanj\modems\`؛ فایل اجرایی پروفایل داخلی ندارد.
3. **ترتیب کار:** ابتدا Schema/اعتبارسنج/سیاست امنیتی و Store؛ سپس موتور اجرا و آزمون برابری خروجی روی مودم واقعی؛ حمل‌های دیگر بعد از آن.
4. **گزینه‌ی «عمومی»:** پروفایل `Generic.json` در مخزن رسمی باقی می‌ماند.
5. **پوشه‌ی رسمی گیتهاب:** `profiles/modems/` با Index و Hash.
