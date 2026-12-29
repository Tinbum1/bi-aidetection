<#
  AITool: set the minimum confidence of every object in every camera's
  Telegram, MQTT and Pushover lists (default 25%).

  Run it in PowerShell with AITool CLOSED:
      powershell -ExecutionPolicy Bypass -File "$HOME\Downloads\AITool-set-alert-confidence.ps1"
  That only SHOWS what would change. To make the change, add  -Apply

  Optional:
      -Confidence 30  (a different minimum, 0 to 100)
      -Apply  (actually change the settings file; a dated backup is made first)
      -AIToolFolder "D:\AITool"  (if AITool isn't in C:\AI Tool)

  Note: each time AITool loads, it raises any alert-list minimum that's below
  the camera's MAIN list minimum up to the main list's figure. So objects whose
  main minimum is higher than this setting will end up following the main list.
#>
param(
    [double]$Confidence = 25,
    [switch]$Apply,
    [string]$AIToolFolder = "C:\AI Tool"
)

# Installed with AITool (in its Scripts folder): use that AITool, unless -AIToolFolder was given
if (-not $PSBoundParameters.ContainsKey('AIToolFolder') -and $PSScriptRoot) {
    $parent = Split-Path $PSScriptRoot -Parent
    if (Test-Path -LiteralPath (Join-Path $parent "_Settings\AITool.Settings.JSON")) { $AIToolFolder = $parent }
}

$settingsFile = Join-Path $AIToolFolder "_Settings\AITool.Settings.JSON"
$jsonDll      = Join-Path $AIToolFolder "Newtonsoft.Json.dll"

if ($Confidence -lt 0 -or $Confidence -gt 100) {
    Write-Host "Confidence must be between 0 and 100." -ForegroundColor Red; exit 1
}
if (-not (Test-Path -LiteralPath $settingsFile)) {
    Write-Host "Settings file not found: $settingsFile" -ForegroundColor Red
    Write-Host "If AITool is somewhere else, add  -AIToolFolder ""your folder""" ; exit 1
}
if (-not (Test-Path -LiteralPath $jsonDll)) {
    Write-Host "Can't find AITool's JSON library: $jsonDll" -ForegroundColor Red; exit 1
}

if ($Apply) {
    $running = Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -like "AITool*" }
    if ($running) {
        Write-Host "AITool is still running. Close it completely first (tray icon > Exit," -ForegroundColor Red
        Write-Host "and stop the AITool service if you use one), then run this again." -ForegroundColor Red
        exit 1
    }
}

# Use AITool's own JSON library, so the file is read and written the way AITool does it
# Load a temporary copy of AITool's JSON library, not the file itself, so this window never
# locks C:\AI Tool\Newtonsoft.Json.dll (which would stop a new AITool build being copied in).
if (-not ('Newtonsoft.Json.Linq.JObject' -as [type])) {
    $tmpDir = Join-Path $env:TEMP "AITool scripts"
    if (-not (Test-Path -LiteralPath $tmpDir)) { New-Item -ItemType Directory -Path $tmpDir | Out-Null }
    Get-ChildItem -LiteralPath $tmpDir -Filter "Newtonsoft.Json.*.dll" -ErrorAction SilentlyContinue | Remove-Item -ErrorAction SilentlyContinue   # old copies; ones still in use are skipped
    $tmpDll = Join-Path $tmpDir "Newtonsoft.Json.$PID.dll"
    Copy-Item -LiteralPath $jsonDll -Destination $tmpDll -Force
    Add-Type -LiteralPath $tmpDll
}

Write-Host "Reading settings..."
$text = [System.IO.File]::ReadAllText($settingsFile)
# keep dates and numbers exactly as written (no reformatting or rounding)
$sr = New-Object System.IO.StringReader($text)
$jr = New-Object Newtonsoft.Json.JsonTextReader($sr)
$jr.DateParseHandling  = [Newtonsoft.Json.DateParseHandling]::None
$jr.FloatParseHandling = [Newtonsoft.Json.FloatParseHandling]::Decimal
$root = [Newtonsoft.Json.Linq.JObject]::Load($jr)
$jr.Close()

function Get-Prop($obj, [string]$pattern) {
    # property names are matched without caring about capitals
    if ($null -eq $obj -or $obj -isnot [Newtonsoft.Json.Linq.JObject]) { return $null }
    # the comma stops PowerShell from taking a returned JSON object apart
    foreach ($p in $obj.Properties()) { if ($p.Name -match $pattern) { return ,$p.Value } }
    return $null
}
function Get-Items($token) {
    if ($null -eq $token) { return @() }
    if ($token -is [Newtonsoft.Json.Linq.JArray]) { return @($token) }
    $v = Get-Prop $token '^\$values$'
    if ($v -is [Newtonsoft.Json.Linq.JArray]) { return @($v) }
    return @()
}

$changes = 0
$lists = @(
    @{ Name = "Telegram"; Pattern = '^telegramTriggeringObjects$' },
    @{ Name = "MQTT";     Pattern = '^mqttTriggeringObjects$' },
    @{ Name = "Pushover"; Pattern = '^pushoverTriggeringObjects$' }
)

foreach ($cam in (Get-Items (Get-Prop $root '^cameraList$'))) {
    $camName = [string](Get-Prop $cam '^name$')
    foreach ($l in $lists) {
        $rom = Get-Prop $cam $l.Pattern
        if ($null -eq $rom) { continue }
        foreach ($o in (Get-Items (Get-Prop $rom '^objectList$'))) {
            $prop = $null
            foreach ($p in $o.Properties()) { if ($p.Name -match '^threshold_lower$') { $prop = $p; break } }
            if ($null -eq $prop) { continue }
            $old = [double]$prop.Value
            if ($old -ne $Confidence) {
                $objName = [string](Get-Prop $o '^name$')
                Write-Host ("  {0} / {1} / {2}: {3}% -> {4}%" -f $camName, $l.Name, $objName, $old, $Confidence)
                $prop.Value = New-Object Newtonsoft.Json.Linq.JValue([double]$Confidence)
                $changes++
            }
        }
    }
}

Write-Host ""
if ($changes -eq 0) {
    Write-Host "Nothing to change: every Telegram, MQTT and Pushover object is already at $Confidence%." -ForegroundColor Green
    exit 0
}

if (-not $Apply) {
    Write-Host "$changes object(s) would change. Nothing has been changed yet." -ForegroundColor Yellow
    Write-Host "To make the change: close AITool completely, then run the same line again with  -Apply  at the end."
    exit 0
}

$backup = "$settingsFile.before-alert-confidence-$(Get-Date -Format 'yyyy-MM-dd_HHmm').bak"
Copy-Item -LiteralPath $settingsFile -Destination $backup
Write-Host "Backup saved: $backup"

$out = $root.ToString([Newtonsoft.Json.Formatting]::Indented)
[System.IO.File]::WriteAllText($settingsFile, $out, (New-Object System.Text.UTF8Encoding($false)))

Write-Host "$changes object(s) changed to $Confidence%. Start AITool again." -ForegroundColor Green
Write-Host "To undo: close AITool, then copy the backup above back over AITool.Settings.JSON."
