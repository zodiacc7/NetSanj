<#
NetSanj — ابزار مستقل تست ریبوت مودم MCI (HA6400 / LT643)
===========================================================
این اسکریپت بخشی از برنامه نیست؛ فقط برای پیدا کردن و تست «فرمان واقعی ریبوت» است.

مرحلهٔ ۱ (پیش‌فرض): فقط ورود + کشف endpoint ریبوت از صفحات/JS خود مودم — هیچ فرمانی ارسال نمی‌شود.
مرحلهٔ ۲ (-Send):   فرمان ریبوت کشف‌شده را می‌فرستد.
مرحلهٔ ۳ (-Watch):  بعد از ارسال، انتظار برای پایین/برگشت مودم و تأیید با ریست شدن آپ‌تایم.

نمونه اجرا (در PowerShell، در همان پوشهٔ فایل):
  powershell -ExecutionPolicy Bypass -File .\reboot-test.ps1 -Pass "رمزپنل"
  powershell -ExecutionPolicy Bypass -File .\reboot-test.ps1 -Pass "رمزپنل" -Send
  powershell -ExecutionPolicy Bypass -File .\reboot-test.ps1 -Pass "رمزپنل" -Send -Watch

شواهد (صفحات، JS، نقشهٔ API، سرنخ‌های ریبوت) در پوشهٔ netsanj-reboot-debug ذخیره می‌شوند —
برای ادامهٔ کار، همان پوشه را (یا خروجی کنسول را) بفرستید.
#>
param(
    [string]$ModemHost = "192.168.1.1",
    [int]$Port = 80,
    [string]$User = "admin",
    [Parameter(Mandatory = $true)][string]$Pass,
    [switch]$Https,
    [switch]$Send,
    [switch]$Watch,
    [int]$WatchMinutes = 6
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
# گواهی HTTPS مودم self-signed است — فقط برای همین اتصال محلی می‌پذیریم
[Net.ServicePointManager]::ServerCertificateValidationCallback = { $true }

$Scheme = 'http'
if ($Https) { $Scheme = 'https' }
$Base = "$($Scheme)://$($ModemHost):$($Port)"
$UA = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:130.0) Gecko/20100101 Firefox/130.0'
$DebugDir = Join-Path (Get-Location) 'netsanj-reboot-debug'
if (-not (Test-Path $DebugDir)) { New-Item -ItemType Directory -Path $DebugDir | Out-Null }

function OK([string]$m)   { Write-Host ("  ✓ " + $m) -ForegroundColor Green }
function BAD([string]$m)  { Write-Host ("  ✗ " + $m) -ForegroundColor Yellow }
function INFO([string]$m) { Write-Host ("  · " + $m) -ForegroundColor Gray }
function SECTION([string]$m) { Write-Host ""; Write-Host $m -ForegroundColor Cyan }

# صفحهٔ ورود این فریم‌ور: فرم ندارد؛ نشانه‌ها getLoginStok + rand_PWD هستند
function IsLogin([string]$Html) {
    return ($Html -match 'getLoginStok') -and ($Html -match 'rand_PWD')
}

# مقدار یک تگ از پاسخ‌های XML مودم (&#45; و… هم decode می‌شود)
function Tag([string]$Xml, [string]$Name) {
    if ([string]::IsNullOrEmpty($Xml)) { return '' }
    $m = [regex]::Match($Xml, "<$Name(?:\s[^>]*)?>\s*([^<]*?)\s*</$Name>", 'IgnoreCase')
    if ($m.Success) { return [Net.WebUtility]::HtmlDecode($m.Groups[1].Value.Trim()) }
    return ''
}

# رشتهٔ آپ‌تایم ("5 hours, 35 mins, 44 secs") → ثانیه
function UpSec([string]$u) {
    # فرمت "2d 03:14:09" (بعضی فریم‌ورها)
    if ($u -match '(\d+)\s*d\s+(\d+):(\d+):(\d+)') {
        return ([int]$Matches[1] * 86400 + [int]$Matches[2] * 3600 + [int]$Matches[3] * 60 + [int]$Matches[4])
    }
    # فرمت "5 hours, 35 mins, 44 secs" (HA6400)
    $d = 0; $h = 0; $m = 0; $s = 0
    if ($u -match '(\d+)\s*day')  { $d = [int]$Matches[1] }
    if ($u -match '(\d+)\s*hour') { $h = [int]$Matches[1] }
    if ($u -match '(\d+)\s*min')  { $m = [int]$Matches[1] }
    if ($u -match '(\d+)\s*sec')  { $s = [int]$Matches[1] }
    return ($d * 86400 + $h * 3600 + $m * 60 + $s)
}

function UrlEnc([string]$s) { return [Net.WebUtility]::UrlEncode($s) }

# درخواست HTTP با نشست مشترک — مثل هدرهای خود پنل مودم
function Req {
    param([string]$Method, [string]$Path, [string]$Body = '',
          [string]$Referer = '', [switch]$Xhr, [string]$Stok = '', [int]$TimeoutSec = 10)
    try {
        $p = @{
            Uri = "$Base$Path"; Method = $Method; TimeoutSec = $TimeoutSec
            UseBasicParsing = $true; UserAgent = $UA; WebSession = $Sess
            ErrorAction = 'Stop'
        }
        $h = @{}
        if ($Referer)      { $h['Referer'] = $Referer }
        if ($Xhr)          { $h['X-Requested-With'] = 'XMLHttpRequest' }
        if ($Stok)         { $h['X-Stok'] = $Stok }
        if ($h.Count -gt 0) { $p.Headers = $h }
        # فقط POST بدنه می‌گیرد؛ GET با بدنه در PS 5.1 خطای "content-body with this verb-type" می‌دهد
        if (-not [string]::IsNullOrEmpty($Body)) { $p.Body = $Body; $p.ContentType = 'application/x-www-form-urlencoded' }
        $r = Invoke-WebRequest @p
        return @{ Ok = $true; Code = [int]$r.StatusCode; Body = [string]$r.Content; Err = '' }
    } catch {
        $code = 0
        try { $code = [int]$_.Exception.Response.StatusCode } catch { }
        return @{ Ok = $false; Code = $code; Body = ''; Err = $_.Exception.Message }
    }
}

# جریان کامل لاگین — همان کاری که مرورگر پنل می‌کند
function Login-Modem {
    $ref = "$Base/Login.html"
    $null = Req GET '/cgi-bin/login.cgi?Command=getLoginInit' -Referer $ref -Xhr
    $stokRes = Req GET '/cgi-bin/login.cgi?Command=getLoginStok' -Referer $ref -Xhr
    $stok = Tag $stokRes.Body 'login_stok'
    if ($stok.Length -eq 0) {
        BAD ("توکن لاگین نیامد (HTTP $($stokRes.Code)) — " +
            $(if ($stokRes.Body -and (IsLogin $stokRes.Body)) { 'پاسخ = صفحهٔ ورود؛ مودم درخواست را نشناخت' } else { $stokRes.Err }))
        return $false
    }
    OK 'توکن لاگین گرفته شد'

    $body = "Command=setUserCheck&input_URN=$(UrlEnc $User)&rand_PWD=$(UrlEnc $Pass)"
    $chk = Req POST '/cgi-bin/login.cgi' $body $ref -Xhr -Stok $stok
    $state = Tag $chk.Body 'state'
    if ($state -eq '2') {
        INFO 'کاربر دیگری وارد است — logoutAllusers (مثل دکمهٔ Yes پنل)'
        $null = Req POST '/cgi-bin/login.cgi' "Command=logoutAllusers&input_URN=$(UrlEnc $User)&rand_PWD=$(UrlEnc $Pass)" $ref -Xhr -Stok $stok
        Start-Sleep -Milliseconds 1300
        $chk = Req POST '/cgi-bin/login.cgi' $body $ref -Xhr
        $state = Tag $chk.Body 'state'
    }
    if ($state -ne '1') {
        BAD "ورود رد شد (state=$state) — رمز را چک کنید؛ بعد از ۳ خطا مودم ۳ دقیقه قفل می‌شود"
        return $false
    }
    $null = Req POST '/cgi-bin/login.cgi' "Command=setLOGINvalue&input_URN=$(UrlEnc $User)&rand_PWD=$(UrlEnc $Pass)" $ref -Xhr -Stok $stok
    OK 'لاگین پذیرفته شد (کوکی session_id)'
    return $true
}

# مدل/فرم‌ور/آپ‌تایم از systeminfo
function Read-SysInfo {
    $si = (Req GET '/cgi-bin/systeminfo.cgi?Command=GetSetting' -Referer "$Base/overview.html").Body
    return @{
        Model  = Tag $si 'product_model'
        Fw     = Tag $si 'fw_ver'
        Uptime = Tag $si 'uptime'
        Sec    = (UpSec (Tag $si 'uptime'))
    }
}

# ─────────────────────────── ۱) ورود ───────────────────────────
SECTION "۱) ورود به مودم $Base"
try {
    $r0 = Invoke-WebRequest -Uri "$Base/" -Method GET -TimeoutSec 10 -UseBasicParsing `
            -UserAgent $UA -SessionVariable Sess -ErrorAction Stop
    INFO ("صفحهٔ ورود: HTTP " + [int]$r0.StatusCode + " · " + ([string]$r0.Content).Length + " بایت")
} catch {
    BAD ("صفحهٔ ورود باز نشد: " + $_.Exception.Message + " — به وای‌فای/کابل همان مودم وصل هستید؟")
    exit 1
}
if (-not (IsLogin ([string]$r0.Content))) { INFO 'صفحهٔ اول نشانهٔ ورود JS نداشت — ادامه می‌دهیم' }
if (-not (Login-Modem)) { exit 1 }

$si = Read-SysInfo
if ($si.Model.Length -gt 0) { OK ("مدل: $($si.Model) · فرم‌ور: $($si.Fw)") }
else { BAD 'systeminfo.cgi پاسخ مدل نداد' }
INFO ("آپ‌تایم فعلی مودم: $($si.Uptime)")

# ─────────────── ۲) کشف endpoint ریبوت از صفحات و JS خود مودم ───────────────
SECTION "۲) کشف فرمان ریبوت — فقط خواندن، هیچ فرمانی ارسال نمی‌شود"
$pageList = '/system_reboot.html', '/reboot.html', '/html/reboot.html', '/system.html',
            '/maintenance.html', '/index.html', '/overview.html', '/status.html'
$found = @{}
$jsRefs = New-Object System.Collections.Generic.List[string]

foreach ($pg in $pageList) {
    $res = Req GET $pg -Referer "$Base/overview.html"
    if ($res.Ok -and $res.Body.Length -gt 100 -and -not (IsLogin $res.Body)) {
        $found[$pg] = $res.Body
        $name = $pg.Trim('/').Replace('/', '_')
        [IO.File]::WriteAllText((Join-Path $DebugDir ($name + '.html')), $res.Body)
        INFO ("$pg → ذخیره شد ($($res.Body.Length) بایت)")
        foreach ($mm in [regex]::Matches($res.Body, '(?:src|href)="([^"]+\.js[^"]*)"', 'IgnoreCase')) {
            $jsRefs.Add($mm.Groups[1].Value)
        }
    }
}

# اسکریپت‌های API مودم (cpe_api.js و…) — نقشهٔ کامل فرمان‌ها اینجاست
foreach ($j in ($jsRefs | Sort-Object -Unique | Select-Object -First 12)) {
    $jp = '/' + ($j -replace '^/', '')
    $res = Req GET $jp -Referer "$Base/overview.html"
    if ($res.Ok -and $res.Body.Length -gt 20 -and -not (IsLogin $res.Body)) {
        $found[$jp] = $res.Body
        $name = ($jp.Trim('/')) -replace '[/\\]', '_'
        [IO.File]::WriteAllText((Join-Path $DebugDir $name), $res.Body)
        INFO ("$jp → ذخیره شد ($($res.Body.Length) بایت)")
    }
}

if ($found.Count -eq 0) {
    BAD 'هیچ صفحه‌ای بعد از لاگین خوانده نشد — نشست شاید رد شد؛ خروجی کنسول را بفرستید'
}

# نقشهٔ API: همهٔ .cgiها و همهٔ Command=ها در صفحات و JS
$allText = (($found.Values) -join "`n")
[IO.File]::WriteAllText((Join-Path $DebugDir 'all-fetched.txt'), $allText)

$cgiNames = [regex]::Matches($allText, '([A-Za-z0-9_\-]+\.cgi)') |
    ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique
$commands = [regex]::Matches($allText, 'Command=([A-Za-z0-9_]+)') |
    ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique
($cgiNames | ForEach-Object { "CGI: $_" }) + ($commands | ForEach-Object { "CMD: $_" }) |
    Out-File (Join-Path $DebugDir 'api-map.txt') -Encoding UTF8
if ($commands.Count -gt 0) { INFO ("فرمان‌های دیده‌شده: " + ($commands -join ', ')) }

# سرنخ‌های ریبوت: متن اطراف هر کلمهٔ reboot/restart/reset
$hints = [regex]::Matches($allText, '(?is).{0,70}(reboot|restart|reset).{0,90}') |
    ForEach-Object { ($_.Value -replace '\s+', ' ').Trim() } |
    Sort-Object -Unique | Select-Object -First 40
$hints | Out-File (Join-Path $DebugDir 'reboot-hints.txt') -Encoding UTF8

# کاندیداها خط‌به‌خط: هر خطی که واژهٔ ریبوت دارد + نام .cgi + Command= (با کمک خط همسایه)
$cands = New-Object System.Collections.Generic.List[object]
$seenKeys = New-Object System.Collections.Generic.List[string]
$lines = $allText -split "`n"
for ($i = 0; $i -lt $lines.Count; $i++) {
    $L = $lines[$i]
    if ($L -notmatch '(?i)reboot|restart|reset') { continue }
    $cm = [regex]::Match($L, '([A-Za-z0-9_\-]+\.cgi)')
    $km = [regex]::Match($L, 'Command=([A-Za-z0-9_]+)')
    $cgi = ''
    if ($cm.Success) { $cgi = $cm.Groups[1].Value }
    $cmdName = ''
    if ($km.Success) { $cmdName = $km.Groups[1].Value }
    # اگر فقط یکی بود، خط قبلی/بعدی را هم ببین (JS گاهی دو خطی است)
    if ($cgi.Length -eq 0 -and $i -gt 0) {
        $cm2 = [regex]::Match($lines[$i - 1], '([A-Za-z0-9_\-]+\.cgi)')
        if ($cm2.Success) { $cgi = $cm2.Groups[1].Value }
    }
    if ($cmdName.Length -eq 0 -and ($i + 1) -lt $lines.Count) {
        $km2 = [regex]::Match($lines[$i + 1], 'Command=([A-Za-z0-9_]+)')
        if ($km2.Success) { $cmdName = $km2.Groups[1].Value }
    }
    if ($cgi.Length -eq 0) { continue }
    $key = "$cgi|$cmdName"
    if (-not $seenKeys.Contains($key)) {
        $seenKeys.Add($key)
        $trim = ($L -replace '\s+', ' ').Trim()
        if ($trim.Length -gt 140) { $trim = $trim.Substring(0, 140) }
        $cands.Add([pscustomobject]@{ Cgi = $cgi; Cmd = $cmdName; Hint = $trim })
    }
}

if ($cands.Count -gt 0) {
    OK ("فرمان‌های محتمل ریبوت که در خود مودم پیدا شد:")
    foreach ($c in ($cands | Select-Object -First 8)) {
        Write-Host ("    • POST /cgi-bin/$($c.Cgi)  Command=$($c.Cmd)") -ForegroundColor White
        Write-Host ("        از: " + $c.Hint.Substring(0, [Math]::Min(120, $c.Hint.Length))) -ForegroundColor DarkGray
    }
} else {
    INFO 'در صفحات/JS چیزی دربارهٔ ریبوت پیدا نشد — fallback: systemreboot.cgi / Command=Reset'
}

# ─────────────── ۳) ارسال فرمان (فقط با -Send) ───────────────
$sentCgi = ''
$sentCmd = ''
if ($Send) {
    SECTION "۳) ارسال فرمان ریبوت"
    # ⚠️ ایمنی: فرمان‌های بازنشانی کارخانه/محو تنظیمات هرگز انتخاب نمی‌شوند؛ login.cgi هم هرگز
    $safe = $cands |
        Where-Object {
            ($_.Cgi -match 'reboot|restart|reset' -or $_.Cmd -match 'reboot|restart|reset') -and
            $_.Cgi -notmatch 'login' -and
            $_.Cmd -notmatch '(?i)factory|restore|wipe|default|cfg|config|backup'
        }
    # انتخاب (فقط از کاندیداهای امن) — login.cgi و فرمان‌های بازنشانی کارخانه هرگز
    $sel = $null
    if ($safe.Count -gt 0) {
        # انتخاب: اول cgi با نام reboot/restart، بعد فرمان reboot، بعد reset
        $sel = $safe |
            Sort-Object -Property @{Expression = {
                if ($_.Cgi -match 'reboot|restart') { 0 }
                elseif ($_.Cmd -match 'reboot|restart') { 1 }
                elseif ($_.Cgi -match 'reset') { 2 }
                else { 3 }
            }} | Select-Object -First 1
    }
    if ($null -ne $sel -and $sel.Cmd -match '(?i)factory|restore|wipe|default') {
        BAD 'فرمان انتخابی شبیه بازنشانی کارخانه است — ارسال نمی‌شود'
        $sel = $null
    }
    if ($null -eq $sel) {
        if ($cands.Count -eq 0) {
            # هیچ کاندیدایی از کشف نیامد — fallback امن (همان سازوکار مستند LT643)
            $sel = [pscustomobject]@{ Cgi = 'systemreboot.cgi'; Cmd = 'Reset'; Hint = 'پیش‌فرض برنامه (سازوکار مستند LT643)' }
            INFO 'کاندیدای کشف‌شده نبود — از fallback استفاده می‌شود'
        } else {
            # کاندیدا بود ولی همگی رد شدند (مثلاً فقط FactoryReset) — عمداً چیزی نمی‌فرستیم
            BAD 'هیچ فرمان امن ریبوتی انتخاب نشد — ارسال انجام نمی‌شود؛ فایل‌های netsanj-reboot-debug را بفرستید'
            exit 1
        }
    }
    INFO ("ارسال: POST /cgi-bin/$($sel.Cgi)  Command=$($sel.Cmd)")
    INFO ("مبنا: " + $sel.Hint.Substring(0, [Math]::Min(140, $sel.Hint.Length)))

    $stok = ''
    if ($si.Model -match 'EG3013|LT643') {
        # LT643: POSTها توکن نشست می‌خواهند
        $stok = Tag ((Req GET '/cgi-bin/maintenance.cgi?Command=getSessinStok' -Referer "$Base/overview.html").Body) 'sess_stok'
        if ($stok.Length -gt 0) { INFO 'توکن X-Stok برای LT643 گرفته شد' }
    }

    $cmdBody = 'Command=' + $sel.Cmd
    if ($sel.Cmd.Length -eq 0) { $cmdBody = 'Command=Reset' }
    $res = Req POST "/cgi-bin/$($sel.Cgi)" $cmdBody "$Base/system_reboot.html" -Xhr -Stok $stok -TimeoutSec 15

    if (-not $res.Ok) {
        BAD ("بدون پاسخ (" + $res.Err + ") — اگر اتصال هنگام ارسال قطع شد، فرمان احتمالاً رفته و مودم در حال ریبوت است")
    } elseif (IsLogin $res.Body) {
        BAD "پاسخ = صفحهٔ ورود — نشست رد شد؛ فرمان احتمالاً اجرا نشد"
    } else {
        $snip = ($res.Body -replace '\s+', ' ').Trim()
        if ($snip.Length -gt 180) { $snip = $snip.Substring(0, 180) }
        OK ("HTTP $($res.Code) — پاسخ: $snip")
    }
    $sentCgi = $sel.Cgi
    $sentCmd = $cmdBody
}
else {
    SECTION "۳) حالت Dry Run — فرمانی ارسال نشد"
    INFO ('برای ارسال واقعی: powershell -ExecutionPolicy Bypass -File .\reboot-test.ps1 -Pass "…" -Send')
}

# ─────────────── ۴) تأیید با پایین/برگشت مودم و آپ‌تایم ───────────────
if ($Send -and $Watch) {
    SECTION "۴) انتظار برای ریبوت مودم (حداکثر $WatchMinutes دقیقه)"
    $deadline = (Get-Date).AddMinutes($WatchMinutes)
    $start = Get-Date
    $firstDown = $null
    $cameBack = $null
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Seconds 5
        $r = Req GET '/' -TimeoutSec 3
        if (-not $r.Ok) {
            if ($null -eq $firstDown) { $firstDown = Get-Date; INFO 'مودم پایین رفت… (در حال ریبوت)' }
        } elseif ($null -ne $firstDown) {
            $cameBack = Get-Date
            OK ("مودم بعد از " + [int](($cameBack - $firstDown).TotalSeconds) + " ثانیه برگشت — این خودش تأیید ریبوت است")
            break
        } elseif (((Get-Date) - $start).TotalSeconds -gt 90) {
            BAD 'بعد از ۹۰ ثانیه مودم پایین نرفت — فرمان احتمالاً اجرا نشده'
            break
        }
    }

    if ($null -ne $cameBack) {
        INFO 'بررسی نهایی: لاگین دوباره و آپ‌تایم تازه'
        if (Login-Modem) {
            $si2 = Read-SysInfo
            INFO ("آپ‌تایم بعد از ریبوت: $($si2.Uptime)")
            if ($si2.Sec -lt $si.Sec) {
                OK "ریبوت ۱۰۰٪ تأیید شد — آپ‌تایم ریست شده ($($si.Sec)s → $($si2.Sec)s)"
            } else {
                INFO 'آپ‌تایم تازه کوچک‌تر نشد — ولی پایین/برگشت مودم خودش نشانهٔ ریبوت است'
            }
        }
    } elseif ($null -eq $firstDown) {
        BAD ('مودم پایین نرفت. فرمان ارسالی جواب نداد: ' + $sentCgi + ' / ' + $sentCmd)
        INFO 'پوشهٔ netsanj-reboot-debug را بفرستید — endpoint درست را از روی سرنخ‌ها پیدا می‌کنیم'
    } else {
        BAD 'مودم پایین رفت ولی تا پایان مهلت برنگشت — چند دقیقه بعد خودتان چک کنید (ریبوت معمولاً ۱-۳ دقیقه است)'
    }
}

# ─────────────── جمع‌بندی ───────────────
SECTION "جمع‌بندی"
INFO ("مدل: $($si.Model) · فرم‌ور: $($si.Fw)")
if ($sentCgi.Length -gt 0) { INFO ("فرمان تست‌شده: POST /cgi-bin/$sentCgi · $sentCmd") }
INFO ("فایل‌های شواهد: " + $DebugDir)
INFO 'برای ادامه: همین خروجی کنسول + پوشهٔ netsanj-reboot-debug را بفرستید (api-map.txt و reboot-hints.txt مهم‌ترین‌اند)'
