# NetSanj - standalone MCI modem reboot tester (HA6400 / LT643)
# This tool is NOT part of the app. It only finds and tests the REAL reboot command
# on the modem's own web interface.
#
# Step 1 (default): login + discover the reboot endpoint from the modem's pages/JS. Nothing is sent.
# Step 2 (-Send):   send the discovered reboot command.
# Step 3 (-Watch):  wait for the modem to go down and come back, then confirm via uptime reset.
#
# Usage (in PowerShell, in the same folder as this file):
#   powershell -ExecutionPolicy Bypass -File .\reboot-test.ps1 -Pass "panel-password"
#   powershell -ExecutionPolicy Bypass -File .\reboot-test.ps1 -Pass "panel-password" -Send
#   powershell -ExecutionPolicy Bypass -File .\reboot-test.ps1 -Pass "panel-password" -Send -Watch
#
# Optional: -Https (if the panel is served over https), -ModemHost 192.168.1.1, -User admin
#
# Evidence (pages, JS, API map, reboot hints) is saved to .\netsanj-reboot-debug
# Send that folder + the console output back so the verified command can go into the app.
#
# NOTE: this file is intentionally pure ASCII with CRLF line endings so that no
# editor/transfer/encoding step can break PowerShell parsing.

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
# The modem's https certificate is self-signed - accept it for this local connection only
[Net.ServicePointManager]::ServerCertificateValidationCallback = { $true }

$Scheme = 'http'
if ($Https) { $Scheme = 'https' }
$Base = "$($Scheme)://$($ModemHost):$($Port)"
$UA = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:130.0) Gecko/20100101 Firefox/130.0'
$DebugDir = Join-Path (Get-Location) 'netsanj-reboot-debug'
if (-not (Test-Path $DebugDir)) { New-Item -ItemType Directory -Path $DebugDir | Out-Null }

function OK([string]$m)      { Write-Host ("  [OK] " + $m) -ForegroundColor Green }
function BAD([string]$m)     { Write-Host ("  [!!] " + $m) -ForegroundColor Yellow }
function INFO([string]$m)    { Write-Host ("  --  " + $m) -ForegroundColor Gray }
function SECTION([string]$m) { Write-Host ""; Write-Host $m -ForegroundColor Cyan }

# The login page of this firmware has no form; its markers are getLoginStok + rand_PWD
function IsLogin([string]$Html) {
    return ($Html -match 'getLoginStok') -and ($Html -match 'rand_PWD')
}

# Read one tag value from the modem's XML responses (also decodes HTML entities)
function Tag([string]$Xml, [string]$Name) {
    if ([string]::IsNullOrEmpty($Xml)) { return '' }
    $m = [regex]::Match($Xml, "<$Name(?:\s[^>]*)?>\s*([^<]*?)\s*</$Name>", 'IgnoreCase')
    if ($m.Success) { return [Net.WebUtility]::HtmlDecode($m.Groups[1].Value.Trim()) }
    return ''
}

# Uptime string ("5 hours, 35 mins, 44 secs") -> seconds
function UpSec([string]$u) {
    # some firmwares use "2d 03:14:09"
    if ($u -match '(\d+)\s*d\s+(\d+):(\d+):(\d+)') {
        return ([int]$Matches[1] * 86400 + [int]$Matches[2] * 3600 + [int]$Matches[3] * 60 + [int]$Matches[4])
    }
    # HA6400 style: "5 hours, 35 mins, 44 secs"
    $d = 0; $h = 0; $m = 0; $s = 0
    if ($u -match '(\d+)\s*day')  { $d = [int]$Matches[1] }
    if ($u -match '(\d+)\s*hour') { $h = [int]$Matches[1] }
    if ($u -match '(\d+)\s*min')  { $m = [int]$Matches[1] }
    if ($u -match '(\d+)\s*sec')  { $s = [int]$Matches[1] }
    return ($d * 86400 + $h * 3600 + $m * 60 + $s)
}

function UrlEnc([string]$s) { return [Net.WebUtility]::UrlEncode($s) }

# HTTP request with the shared session - same headers the modem panel itself sends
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
        # only POST carries a body; a body on GET makes PS 5.1 fail with
        # "Cannot send a content-body with this verb-type"
        if (-not [string]::IsNullOrEmpty($Body)) { $p.Body = $Body; $p.ContentType = 'application/x-www-form-urlencoded' }
        $r = Invoke-WebRequest @p
        return @{ Ok = $true; Code = [int]$r.StatusCode; Body = [string]$r.Content; Err = '' }
    } catch {
        $code = 0
        try { $code = [int]$_.Exception.Response.StatusCode } catch { }
        return @{ Ok = $false; Code = $code; Body = ''; Err = $_.Exception.Message }
    }
}

# Full login flow - exactly what the panel's JS does
function Login-Modem {
    $ref = "$Base/Login.html"
    $null = Req GET '/cgi-bin/login.cgi?Command=getLoginInit' -Referer $ref -Xhr
    $stokRes = Req GET '/cgi-bin/login.cgi?Command=getLoginStok' -Referer $ref -Xhr
    $stok = Tag $stokRes.Body 'login_stok'
    if ($stok.Length -eq 0) {
        BAD ("Login token missing (HTTP $($stokRes.Code)) - " +
            $(if ($stokRes.Body -and (IsLogin $stokRes.Body)) { 'the modem answered with the login page' } else { $stokRes.Err }))
        return $false
    }
    OK 'Login token received'

    $body = "Command=setUserCheck&input_URN=$(UrlEnc $User)&rand_PWD=$(UrlEnc $Pass)"
    $chk = Req POST '/cgi-bin/login.cgi' $body $ref -Xhr -Stok $stok
    $state = Tag $chk.Body 'state'
    if ($state -eq '2') {
        INFO 'Another user is logged in - sending logoutAllusers (like the panel Yes button)'
        $null = Req POST '/cgi-bin/login.cgi' "Command=logoutAllusers&input_URN=$(UrlEnc $User)&rand_PWD=$(UrlEnc $Pass)" $ref -Xhr -Stok $stok
        Start-Sleep -Milliseconds 1300
        $chk = Req POST '/cgi-bin/login.cgi' $body $ref -Xhr -Stok $stok
        $state = Tag $chk.Body 'state'
    }
    if ($state -ne '1') {
        BAD "Login refused (state=$state) - check the password; after 3 wrong tries the modem locks for 3 minutes"
        return $false
    }
    $null = Req POST '/cgi-bin/login.cgi' "Command=setLOGINvalue&input_URN=$(UrlEnc $User)&rand_PWD=$(UrlEnc $Pass)" $ref -Xhr -Stok $stok
    OK 'Login accepted (session_id cookie)'
    return $true
}

# Model / firmware / uptime from systeminfo
function Read-SysInfo {
    $si = (Req GET '/cgi-bin/systeminfo.cgi?Command=GetSetting' -Referer "$Base/overview.html").Body
    return @{
        Model  = Tag $si 'product_model'
        Fw     = Tag $si 'fw_ver'
        Uptime = Tag $si 'uptime'
        Sec    = (UpSec (Tag $si 'uptime'))
    }
}

# ------------------------- 1) login -------------------------
SECTION "Step 1) Login to the modem at $Base"
try {
    $r0 = Invoke-WebRequest -Uri "$Base/" -Method GET -TimeoutSec 10 -UseBasicParsing `
            -UserAgent $UA -SessionVariable Sess -ErrorAction Stop
    INFO ("Login page: HTTP " + [int]$r0.StatusCode + " - " + ([string]$r0.Content).Length + " bytes")
} catch {
    BAD ("Login page unreachable: " + $_.Exception.Message + " - are you connected to this modem's WiFi/cable?")
    exit 1
}
if (-not (IsLogin ([string]$r0.Content))) { INFO 'First page has no JS login markers - continuing anyway' }
if (-not (Login-Modem)) { exit 1 }

$si = Read-SysInfo
if ($si.Model.Length -gt 0) { OK ("Model: $($si.Model) - firmware: $($si.Fw)") }
else { BAD 'systeminfo.cgi returned no model' }
INFO ("Current modem uptime: $($si.Uptime)")

# ---------------- 2) discover the reboot endpoint from the modem's own pages and JS ----------------
SECTION "Step 2) Discover the reboot command - read only, nothing is sent"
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
        INFO ("$pg -> saved ($($res.Body.Length) bytes)")
        foreach ($mm in [regex]::Matches($res.Body, '(?:src|href)="([^"]+\.js[^"]*)"', 'IgnoreCase')) {
            $jsRefs.Add($mm.Groups[1].Value)
        }
    }
}

# The modem's API scripts (cpe_api.js and friends) hold the full command map
foreach ($j in ($jsRefs | Sort-Object -Unique | Select-Object -First 12)) {
    $jp = '/' + ($j -replace '^/', '')
    $res = Req GET $jp -Referer "$Base/overview.html"
    if ($res.Ok -and $res.Body.Length -gt 20 -and -not (IsLogin $res.Body)) {
        $found[$jp] = $res.Body
        $name = ($jp.Trim('/')) -replace '[/\\]', '_'
        [IO.File]::WriteAllText((Join-Path $DebugDir $name), $res.Body)
        INFO ("$jp -> saved ($($res.Body.Length) bytes)")
    }
}

if ($found.Count -eq 0) {
    BAD 'No page could be read after login - the session may have been refused; send the console output'
}

# API map: every .cgi and every Command= seen in pages and JS
$allText = (($found.Values) -join "`n")
[IO.File]::WriteAllText((Join-Path $DebugDir 'all-fetched.txt'), $allText)

$cgiNames = [regex]::Matches($allText, '([A-Za-z0-9_\-]+\.cgi)') |
    ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique
$commands = [regex]::Matches($allText, 'Command=([A-Za-z0-9_]+)') |
    ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique
($cgiNames | ForEach-Object { "CGI: $_" }) + ($commands | ForEach-Object { "CMD: $_" }) |
    Out-File (Join-Path $DebugDir 'api-map.txt') -Encoding UTF8
if ($commands.Count -gt 0) { INFO ("Commands seen: " + ($commands -join ', ')) }

# Reboot hints: the text around every reboot/restart/reset word
$hints = [regex]::Matches($allText, '(?is).{0,70}(reboot|restart|reset).{0,90}') |
    ForEach-Object { ($_.Value -replace '\s+', ' ').Trim() } |
    Sort-Object -Unique | Select-Object -First 40
$hints | Out-File (Join-Path $DebugDir 'reboot-hints.txt') -Encoding UTF8

# Line-based candidates: every line mentioning reboot + the .cgi name + Command= (with neighbor-line fallback)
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
    # if only one of the two was found, check the previous/next line (JS is sometimes split over lines)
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
    OK ("Likely reboot commands found in the modem's own pages/JS:")
    foreach ($c in ($cands | Select-Object -First 8)) {
        Write-Host ("    * POST /cgi-bin/$($c.Cgi)  Command=$($c.Cmd)") -ForegroundColor White
        Write-Host ("        from: " + $c.Hint.Substring(0, [Math]::Min(120, $c.Hint.Length))) -ForegroundColor DarkGray
    }
} else {
    INFO 'Nothing about reboot found in pages/JS - fallback: systemreboot.cgi / Command=Reset'
}

# Session stok for POSTs - CONFIRMED from the modem's own JS (ajaxbasic.js):
#   * every page embeds <meta name="stok" content="...">;
#   * the token ROTATES: every AJAX response may carry a fresh <sess_stok> and
#     the panel replaces its local token with it (RefreshCsrfStok);
#   * the panel sends the CURRENT token as the X-Stok header on POSTs
#     ("When stok exists, send it for preventing csrf").
# A token captured minutes earlier comes back refused (login page). So the
# token is fetched fresh immediately before sending, like the panel does.
function Get-MetaStok {
    # load system_reboot.html like the panel navigation does; its meta holds the current token
    $r = Req GET '/system_reboot.html' -Referer "$Base/overview.html"
    if ($r.Ok) {
        [IO.File]::WriteAllText((Join-Path $DebugDir 'system_reboot-fresh.html'), $r.Body)
        $m = [regex]::Match($r.Body, '<meta\s+name="stok"\s+content="([0-9A-Fa-f]{16,})"', 'IgnoreCase')
        if ($m.Success) { return $m.Groups[1].Value }
    }
    return ''
}

function Get-ApiStok {
    # the panel's RefreshCsrfStok source: returns the current <sess_stok>
    $r = Req GET '/cgi-bin/maintenance.cgi?Command=getSessinStok' -Referer "$Base/system_reboot.html" -Xhr
    if ($r.Ok) {
        [IO.File]::WriteAllText((Join-Path $DebugDir 'sessstok-response.txt'), $r.Body)
        return (Tag $r.Body 'sess_stok')
    }
    return ''
}

function Send-RebootPost([string]$Cgi, [string]$Body, [string]$Stok) {
    # exactly the panel's XHRPost_reboot: urlencoded body + X-Stok + session
    # cookie + Referer - NO X-Requested-With (the panel's native XHR adds none)
    $h = @{}
    if ($Stok.Length -gt 0) { $h['X-Stok'] = $Stok }
    $h['Referer'] = "$Base/system_reboot.html"
    try {
        $r = Invoke-WebRequest -Uri "$Base/cgi-bin/$Cgi" -Method POST -Body $Body `
              -ContentType 'application/x-www-form-urlencoded' -Headers $h `
              -UserAgent $UA -WebSession $Sess -UseBasicParsing -TimeoutSec 15 -ErrorAction Stop
        return @{ Ok = $true; Code = [int]$r.StatusCode; Body = [string]$r.Content; Err = '' }
    } catch {
        return @{ Ok = $false; Code = 0; Body = ''; Err = $_.Exception.Message }
    }
}

# ---------------- 3) send the command (only with -Send) ----------------
$sentCgi = ''
$sentCmd = ''
if ($Send) {
    SECTION "Step 3) Send the reboot command"
    # safety: factory-reset/restore-style commands are never selected; login.cgi is never selected
    $safe = $cands |
        Where-Object {
            ($_.Cgi -match 'reboot|restart|reset' -or $_.Cmd -match 'reboot|restart|reset') -and
            $_.Cgi -notmatch 'login' -and
            $_.Cmd -notmatch '(?i)factory|restore|wipe|default|cfg|config|backup'
        }
    # pick (only from safe candidates)
    $sel = $null
    if ($safe.Count -gt 0) {
        $sel = $safe |
            Sort-Object -Property @{Expression = {
                if ($_.Cgi -match 'reboot|restart') { 0 }
                elseif ($_.Cmd -match 'reboot|restart') { 1 }
                elseif ($_.Cgi -match 'reset') { 2 }
                else { 3 }
            }} | Select-Object -First 1
    }
    if ($null -ne $sel -and $sel.Cmd -match '(?i)factory|restore|wipe|default') {
        BAD 'The picked command looks like a factory reset - refusing to send it'
        $sel = $null
    }
    if ($null -eq $sel) {
        if ($cands.Count -eq 0) {
            # nothing discovered at all - safe fallback (the documented LT643 mechanism)
            $sel = [pscustomobject]@{ Cgi = 'systemreboot.cgi'; Cmd = 'Reset'; Hint = 'app default (documented LT643 mechanism)' }
            INFO 'No candidates discovered - using the safe fallback'
        } else {
            BAD 'No safe reboot command could be picked - sending NOTHING; send the netsanj-reboot-debug folder back'
            exit 1
        }
    }
    INFO ("Sending: POST /cgi-bin/$($sel.Cgi)  Command=$($sel.Cmd)")
    INFO ("Basis: " + $sel.Hint.Substring(0, [Math]::Min(140, $sel.Hint.Length)))

    $cmdBody = 'Command=' + $sel.Cmd
    if ($sel.Cmd.Length -eq 0) { $cmdBody = 'Command=Reset' }

    # fetch fresh tokens back-to-back with nothing in between - any other
    # request would rotate the token again; the LAST-fetched one is current
    $stokPage = Get-MetaStok
    $stokApi = Get-ApiStok
    $attempts = @()
    if ($stokApi.Length -gt 0)  { $attempts += ,@('RefreshCsrfStok token (getSessinStok)', $stokApi) }
    if ($stokPage.Length -gt 0) { $attempts += ,@('fresh page meta token (system_reboot.html)', $stokPage) }
    $attempts += ,@('no token', '')

    $res = $null
    foreach ($a in $attempts) {
        $sk = $a[1]
        $short = if ($sk.Length -gt 0) { $sk.Substring(0, [Math]::Min(12, $sk.Length)) + '...' } else { '(none)' }
        INFO ("Attempt with " + $a[0] + ": " + $short)
        $res = Send-RebootPost $sel.Cgi $cmdBody $sk
        if ($res.Body.Length -gt 0) {
            [IO.File]::WriteAllText((Join-Path $DebugDir 'reboot-post-response.txt'), $res.Body)
        }
        if (-not $res.Ok) {
            BAD ("No response (" + $res.Err + ") - if the connection dropped while sending, the command likely went through and the modem is rebooting")
            break
        }
        if (IsLogin $res.Body) {
            BAD 'Refused - the modem answered with the login page (stale/missing token); trying the next token source'
            continue
        }
        OK ("HTTP $($res.Code) - request accepted")
        break
    }

    if ($res -and $res.Ok -and -not (IsLogin $res.Body)) {
        $errTag = Tag $res.Body 'Error'
        $lanIp = Tag $res.Body 'lan_ip'
        $httpPort = Tag $res.Body 'http_port'
        if ($errTag.Length -gt 0) {
            BAD ("The modem answered with an Error tag: $errTag")
        } elseif ($lanIp.Length -gt 0 -or $httpPort.Length -gt 0) {
            OK ("The modem ACCEPTED the reboot command (lan_ip=$lanIp http_port=$httpPort) - it should go down in a moment")
        } else {
            $snip = ($res.Body -replace '\s+', ' ').Trim()
            if ($snip.Length -gt 180) { $snip = $snip.Substring(0, 180) }
            OK ("HTTP $($res.Code) - response: $snip")
        }
    } elseif ($res -and $res.Ok -and (IsLogin $res.Body)) {
        BAD 'Every token source was refused - send the netsanj-reboot-debug folder back; the token logic needs this evidence'
    }
    $sentCgi = $sel.Cgi
    $sentCmd = $cmdBody
}
else {
    SECTION "Step 3) Dry run - nothing was sent"
    INFO 'To send for real: powershell -ExecutionPolicy Bypass -File .\reboot-test.ps1 -Pass "..." -Send'
}

# ---------------- 4) confirm via modem down/up and uptime ----------------
if ($Send -and $Watch) {
    SECTION "Step 4) Waiting for the modem to reboot (up to $WatchMinutes minutes)"
    $deadline = (Get-Date).AddMinutes($WatchMinutes)
    $start = Get-Date
    $firstDown = $null
    $cameBack = $null
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Seconds 5
        $r = Req GET '/' -TimeoutSec 3
        if (-not $r.Ok) {
            if ($null -eq $firstDown) { $firstDown = Get-Date; INFO 'Modem went down... (rebooting)' }
        } elseif ($null -ne $firstDown) {
            $cameBack = Get-Date
            OK ("Modem came back after " + [int](($cameBack - $firstDown).TotalSeconds) + " seconds - that alone confirms the reboot")
            break
        } elseif (((Get-Date) - $start).TotalSeconds -gt 90) {
            BAD 'The modem did not go down within 90 seconds - the command probably did not run'
            break
        }
    }

    if ($null -ne $cameBack) {
        INFO 'Final check: login again and compare uptime'
        if (Login-Modem) {
            $si2 = Read-SysInfo
            INFO ("Uptime after reboot: $($si2.Uptime)")
            if ($si2.Sec -lt $si.Sec) {
                OK "Reboot 100% confirmed - uptime was reset ($($si.Sec)s -> $($si2.Sec)s)"
            } else {
                INFO 'Fresh uptime is not smaller - but the down/up cycle itself already proves the reboot'
            }
        }
    } elseif ($null -eq $firstDown) {
        BAD ('The modem never went down. The sent command did not work: ' + $sentCgi + ' / ' + $sentCmd)
        INFO 'Send the netsanj-reboot-debug folder - we will find the right endpoint from the hints'
    } else {
        BAD 'The modem went down but did not come back before the deadline - check again in a few minutes (a reboot usually takes 1-3 minutes)'
    }
}

# ---------------- summary ----------------
SECTION "Summary"
INFO ("Model: $($si.Model) - firmware: $($si.Fw)")
if ($sentCgi.Length -gt 0) { INFO ("Tested command: POST /cgi-bin/$sentCgi - $sentCmd") }
INFO ("Evidence files: " + $DebugDir)
INFO 'Next step: send this console output + the netsanj-reboot-debug folder (api-map.txt and reboot-hints.txt matter most)'
