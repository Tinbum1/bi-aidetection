<#
  AITool: which Telegram / MQTT / Pushover object settings actually restrict alerts
  ---------------------------------------------------------------------------------
  Reads AITool's settings (read only - changes nothing).

  For each camera, an alert is only sent by Telegram, MQTT or Pushover if the
  object passes the camera's MAIN relevant objects list AND that alert's own
  list. This script compares each alert list with the main list and shows
  only the settings that make a difference:

    - the alert is switched off for that camera
    - an object is missing or unticked in the alert list (never sent)
    - a stricter confidence, size or time setting (sent less often)
    - objects in the alert list that aren't in the main list (no effect)

  Run it in PowerShell with:
      powershell -ExecutionPolicy Bypass -File "$HOME\Downloads\AITool-alert-restrictions.ps1"

  Optional:
      -Camera "Gate-Night"  (only that camera)
      -ShowNoEffect  (also list the settings that make no difference)
      -NoOpen  (don't open the coloured report in your browser afterwards)
      -Settings "path"  (if your settings file is somewhere else)
#>
param(
    [string]$Camera = "",
    [switch]$ShowNoEffect,
    [switch]$NoOpen,
    [string]$Settings = "C:\AI Tool\_Settings\AITool.Settings.JSON"
)

# Installed with AITool (in its Scripts folder): use that AITool's settings, unless -Settings was given
if (-not $PSBoundParameters.ContainsKey('Settings') -and $PSScriptRoot) {
    $nextTo = Join-Path (Split-Path $PSScriptRoot -Parent) "_Settings\AITool.Settings.JSON"
    if (Test-Path -LiteralPath $nextTo) { $Settings = $nextTo }
}

if (-not (Test-Path -LiteralPath $Settings)) {
    Write-Host "Settings file not found: $Settings" -ForegroundColor Red
    exit 1
}

Write-Host "Reading settings (can take up to 30 seconds)..."
$s = Get-Content -LiteralPath $Settings -Raw | ConvertFrom-Json

function Get-List($x) { if ($null -ne $x -and $x.PSObject.Properties['$values']) { $x.'$values' } else { $x } }
function Num($x)      { try { [double]$x } catch { 0 } }
function Norm($t)     { if ($null -eq $t) { "" } else { ($t -replace '\s', '').ToLower() } }
function IsAllDay($t) { $n = Norm $t; return ($n -eq "" -or $n -eq "00:00:00-23:59:59" -or $n -eq "00:00-23:59") }

$alertLists = @(
    @{ Name = "Telegram"; List = "TelegramTriggeringObjects"; On = "telegram_enabled" },
    @{ Name = "MQTT";     List = "MQTTTriggeringObjects";     On = "Action_mqtt_enabled" },
    @{ Name = "Pushover"; List = "PushoverTriggeringObjects"; On = "Action_pushover_enabled" }
)

$rows = foreach ($c in (Get-List $s.CameraList)) {
    if ($Camera -and $c.Name -ne $Camera) { continue }

    # objects the MAIN list can alert on
    $main = @(Get-List $c.DefaultTriggeringObjects.objectList | Where-Object { $_ -and $_.Enabled -and $_.Trigger })
    if ($main.Count -eq 0) { continue }

    foreach ($al in $alertLists) {
        $isOn = [bool]$c.($al.On)
        if (-not $isOn) {
            [pscustomobject]@{ Camera = $c.Name; Alert = $al.Name; Object = "(all)"; Effect = "OFF"; Detail = "$($al.Name) is switched off for this camera, so nothing is sent" }
            continue
        }

        $alertObjs = @(Get-List $c.($al.List).objectList | Where-Object { $_ })
        $alertOn   = @($alertObjs | Where-Object { $_.Enabled })

        if ($alertOn.Count -eq 0) {
            if ($ShowNoEffect) {
                [pscustomobject]@{ Camera = $c.Name; Alert = $al.Name; Object = "(all)"; Effect = "no effect"; Detail = "No objects ticked in the $($al.Name) list, so it sends everything the main list allows" }
            }
            continue
        }

        foreach ($m in $main) {
            # the alert entry with the same name and times, else the first with the same name
            $sameName = @($alertObjs | Where-Object { $_.Name -eq $m.Name })
            $a = $sameName | Where-Object { (Norm $_.ActiveTimeRange) -eq (Norm $m.ActiveTimeRange) } | Select-Object -First 1
            if (-not $a) { $a = $sameName | Select-Object -First 1 }

            $obj = $m.Name
            if (-not (IsAllDay $m.ActiveTimeRange)) { $obj = "$($m.Name) ($($m.ActiveTimeRange))" }

            if (-not $a) {
                [pscustomobject]@{ Camera = $c.Name; Alert = $al.Name; Object = $obj; Effect = "NEVER SENT"; Detail = "Not in the $($al.Name) list" }
                continue
            }
            if (-not $a.Enabled -or -not $a.Trigger) {
                [pscustomobject]@{ Camera = $c.Name; Alert = $al.Name; Object = $obj; Effect = "NEVER SENT"; Detail = "Unticked in the $($al.Name) list" }
                continue
            }

            $why = @()
            $mLo = Num $m.Threshold_lower;  $aLo = Num $a.Threshold_lower
            $mHi = Num $m.Threshold_upper;  $aHi = Num $a.Threshold_upper
            $mMn = Num $m.PredSizeMinPercentOfImage; $aMn = Num $a.PredSizeMinPercentOfImage
            $mMx = Num $m.PredSizeMaxPercentOfImage; $aMx = Num $a.PredSizeMaxPercentOfImage

            if ($aLo -gt $mLo) { $why += "confidence at least $aLo% (main list: $mLo%)" }
            if ($aHi -lt $mHi) { $why += "confidence at most $aHi% (main list: $mHi%)" }
            if ($aMn -gt $mMn) { $why += "size at least $aMn% of the picture (main list: $mMn%)" }
            if ($aMx -lt $mMx) { $why += "size at most $aMx% of the picture (main list: $mMx%)" }
            if ((Norm $a.ActiveTimeRange) -ne (Norm $m.ActiveTimeRange) -and -not (IsAllDay $a.ActiveTimeRange)) {
                $why += "only during $($a.ActiveTimeRange) (main list: $($m.ActiveTimeRange))"
            }

            if ($why.Count -gt 0) {
                [pscustomobject]@{ Camera = $c.Name; Alert = $al.Name; Object = $obj; Effect = "RESTRICTED"; Detail = ($why -join '; ') }
            }
            elseif ($ShowNoEffect) {
                $loose = @()
                if ($aMn -lt $mMn) { $loose += "Min size $aMn% is looser than main $mMn%" }
                if ($aMx -gt $mMx) { $loose += "Max size $aMx% is looser than main $mMx%" }
                $d = "Same as the main list"
                if ($loose.Count -gt 0) { $d = ($loose -join '; ') + " (no effect)" }
                [pscustomobject]@{ Camera = $c.Name; Alert = $al.Name; Object = $obj; Effect = "no effect"; Detail = $d }
            }
        }

        # alert-list objects the main list never lets through
        foreach ($a in $alertOn) {
            if (-not ($main | Where-Object { $_.Name -eq $a.Name })) {
                if ($ShowNoEffect) {
                    [pscustomobject]@{ Camera = $c.Name; Alert = $al.Name; Object = $a.Name; Effect = "no effect"; Detail = "Ticked in the $($al.Name) list but not ticked in the main list, so it can never alert" }
                }
            }
        }
    }
}

$rows = @($rows | Sort-Object Camera, Alert, Object)

if ($rows.Count -eq 0) {
    if ($Camera) {
        Write-Host "Nothing found for '$Camera'. Check the name is spelled exactly as in AITool." -ForegroundColor Yellow
    } else {
        Write-Host "No alert list restricts anything: Telegram, MQTT and Pushover send everything the main lists allow." -ForegroundColor Green
    }
    exit 0
}

foreach ($grp in ($rows | Group-Object Camera)) {
    Write-Host ""
    Write-Host $grp.Name -ForegroundColor Cyan
    foreach ($r in $grp.Group) {
        $colour = "White"
        if ($r.Effect -eq "NEVER SENT") { $colour = "Yellow" }
        if ($r.Effect -eq "OFF")        { $colour = "DarkGray" }
        if ($r.Effect -eq "no effect")  { $colour = "DarkGray" }
        Write-Host ("  {0} / {1}: " -f $r.Alert, $r.Object) -NoNewline -ForegroundColor $colour
        Write-Host ("{0} - {1}" -f $r.Effect, $r.Detail) -ForegroundColor $colour
    }
}

$desktop = [Environment]::GetFolderPath('Desktop')
$csv = Join-Path $desktop "AITool alert restrictions.csv"
$rows | Export-Csv -LiteralPath $csv -NoTypeInformation

# ---- coloured report as a web page (opens in any browser) ----
function Enc($t) { [System.Net.WebUtility]::HtmlEncode([string]$t) }
$colours = @{ "NEVER SENT" = "#b8860b"; "RESTRICTED" = "#000000"; "OFF" = "#808080"; "no effect" = "#808080" }
$sb = New-Object System.Text.StringBuilder
[void]$sb.AppendLine('<!DOCTYPE html><html><head><meta charset="utf-8"><title>AITool alert restrictions</title>')
[void]$sb.AppendLine('<style>body{font-family:Segoe UI,Arial,sans-serif;margin:24px;color:#222}h1{font-size:20px}h2{font-size:16px;color:#0a6e8a;margin:20px 0 6px}')
[void]$sb.AppendLine('p.line{margin:2px 0 2px 16px}span.what{font-weight:600}.legend span{margin-right:18px}.small{color:#666;font-size:13px}</style></head><body>')
[void]$sb.AppendLine('<h1>AITool alert restrictions</h1>')
[void]$sb.AppendLine('<p class="small">Created ' + (Enc (Get-Date -Format "dd/MM/yyyy HH:mm")) + ' from ' + (Enc $Settings) + '</p>')
[void]$sb.AppendLine('<p class="legend"><span style="color:#b8860b">NEVER SENT: missing or unticked in that alert list</span><span style="color:#000000">RESTRICTED: sent less often than the main list allows</span><span style="color:#808080">OFF / no effect</span></p>')
foreach ($grp in ($rows | Group-Object Camera)) {
    [void]$sb.AppendLine('<h2>' + (Enc $grp.Name) + '</h2>')
    foreach ($r in $grp.Group) {
        $col = $colours[$r.Effect]; if (-not $col) { $col = "#000000" }
        [void]$sb.AppendLine('<p class="line" style="color:' + $col + '"><span class="what">' + (Enc $r.Alert) + ' / ' + (Enc $r.Object) + ':</span> ' + (Enc $r.Effect) + ' - ' + (Enc $r.Detail) + '</p>')
    }
}
[void]$sb.AppendLine('</body></html>')
$html = Join-Path $desktop "AITool alert restrictions.html"
[System.IO.File]::WriteAllText($html, $sb.ToString(), (New-Object System.Text.UTF8Encoding($false)))

Write-Host ""
Write-Host "Rows: $($rows.Count)"
Write-Host "Saved: $csv"
Write-Host "Saved: $html  (coloured, opens in your browser)"
if (-not $NoOpen) { Start-Process $html }
