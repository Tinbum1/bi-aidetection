<#
  AITool: size report for every camera and object
  -----------------------------------------------
  Reads AITool's settings and shows, for each ticked object
  in each camera's main relevant objects list:

    Times: the object's time range ("all day", or e.g. 06:00-17:59)
    ThisMonth: how many detections were recorded this month (how much data the row rests on)
    SeenMin: smallest size seen, as % of the picture
    MinSeenOn: when that smallest one was seen
    SeenAvg: average size of recent ones
    SeenMax: largest size seen
    MaxSeenOn: when that largest one was seen
    NowMin: your current Min % limit
    NowMax: your current Max % limit
    Advice: only where a limit blocks sizes that have actually been seen, with the
            picture it was seen in (needs AITool patch 28), which it offers to open
    (Sizes go back to when the object was added, or to the last "Reset Size Stats".)

  Run it in PowerShell with:
      powershell -ExecutionPolicy Bypass -File "$HOME\Downloads\AITool-size-limits.ps1"

  Optional:
      -Camera "Gate-Night"  (only that camera)
      -OnlyAdvice  (only rows that have advice)
      -Settings "path"  (if your settings file is somewhere else)
      -NoAdjust  (just the report: don't offer to adjust Max % or Min %)
      -NoOpen  (don't offer to open the pictures behind the advice)
      -NoMaximise  (don't maximise this PowerShell window)
      -MinDetections 20  (only offer objects with at least this many detections this month)

  After the report it asks whether to adjust Max % (largest size seen + a margin in
  percentage points) and then Min % (smallest size seen minus a margin, as a % of that
  size). Each margin is asked for, defaulting to the one used last time (5 at first).
  Nothing is changed unless you say yes, AITool is closed, and a dated backup of the
  settings file has been made.
#>
param(
    [string]$Camera = "",
    [switch]$OnlyAdvice,
    [string]$Settings = "C:\AI Tool\_Settings\AITool.Settings.JSON",
    [switch]$NoAdjust,
    [switch]$NoOpen,
    [switch]$NoMaximise,
    [int]$MinDetections = 20
)

# Asks until one of the letters is typed (e.g. "AON"), and returns it in capitals
function Ask-Letter([string]$prompt, [string]$letters) {
    $list = @($letters.ToUpper().ToCharArray() | ForEach-Object { "$_" })
    $say = if ($list.Count -gt 1) { ($list[0..($list.Count - 2)] -join ", ") + " or " + $list[-1] } else { $list[0] }
    while ($true) {
        $a = "$(Read-Host $prompt)".Trim()
        if ($a.Length -gt 0 -and $list -contains $a.Substring(0, 1).ToUpper()) { return $a.Substring(0, 1).ToUpper() }
        Write-Host "  Please type $say." -ForegroundColor Yellow
    }
}

# Installed with AITool (in its Scripts folder): use that AITool's settings, unless -Settings was given
if (-not $PSBoundParameters.ContainsKey('Settings') -and $PSScriptRoot) {
    $nextTo = Join-Path (Split-Path $PSScriptRoot -Parent) "_Settings\AITool.Settings.JSON"
    if (Test-Path -LiteralPath $nextTo) { $Settings = $nextTo }
}

# Maximise this PowerShell window: the table is wide
if (-not $NoMaximise) {
    try {
        Add-Type -Namespace AIToolReport -Name Win -MemberDefinition '[DllImport("kernel32.dll")] public static extern IntPtr GetConsoleWindow(); [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);' -ErrorAction Stop
        $hwnd = [AIToolReport.Win]::GetConsoleWindow()
        if ($hwnd -ne [IntPtr]::Zero) { [void][AIToolReport.Win]::ShowWindow($hwnd, 3) }   # 3 = maximised
    } catch { }
}

if (-not (Test-Path -LiteralPath $Settings)) {
    Write-Host "Settings file not found: $Settings" -ForegroundColor Red
    exit 1
}

Write-Host "Reading settings (can take up to 30 seconds)..."
$s = Get-Content -LiteralPath $Settings -Raw | ConvertFrom-Json

# AITool saves lists as { "$type": ..., "$values": [ ... ] } and some numbers as { "Value": ... }
function Get-List($x)  { if ($null -ne $x -and $x.PSObject.Properties['$values']) { $x.'$values' } else { $x } }
function Get-Value($x) { if ($x -is [psobject] -and $x.PSObject.Properties['Value']) { $x.Value } else { $x } }
function Num($x)       { try { [double](Get-Value $x) } catch { 0 } }
function Round2($n)    { [math]::Round([double]$n, 2) }

# AITool saves these times as one big number (.NET DateTime.ToBinary), e.g. -8584043615875612746
# The picture that set a largest / smallest size (AITool patch 28 saves its name). If Blue Iris has
# deleted it, AITool keeps a copy in _Settings\SizeRecords.
$sizeRecords = Join-Path (Split-Path $Settings -Parent) "SizeRecords"
function Find-Picture($name) {
    if ([string]::IsNullOrWhiteSpace($name)) { return "" }
    $name = [string]$name
    if (Test-Path -LiteralPath $name) { return $name }
    $kept = Join-Path $sizeRecords (Split-Path $name -Leaf)
    if (Test-Path -LiteralPath $kept) { return $kept }
    return "(gone: $(Split-Path $name -Leaf))"
}

# Draws the boxes of the objects found onto a copy of the picture (AITool keeps them in SizeRecords next to the
# picture: .predictions.json = everything found, .record.json = the record object only). The object behind the
# advice is in yellow, anything else in light blue. Returns the copy, or the picture itself if there are no boxes.
function Get-BoxedPicture($p) {
    try {
        $base = [IO.Path]::GetFileNameWithoutExtension($p.Picture)
        $json = Join-Path $sizeRecords "$base.predictions.json"
        if (-not (Test-Path -LiteralPath $json)) { $json = Join-Path $sizeRecords "$base.record.json" }
        if (-not (Test-Path -LiteralPath $json)) { return $p.Picture }
        $j = Get-Content -LiteralPath $json -Raw | ConvertFrom-Json
        $preds = @(Get-List $j)
        if ($preds.Count -eq 0) { return $p.Picture }

        Add-Type -AssemblyName System.Drawing
        $ms = New-Object IO.MemoryStream (, [IO.File]::ReadAllBytes($p.Picture))   # don't lock the picture
        $src = [Drawing.Image]::FromStream($ms)
        $bmp = New-Object Drawing.Bitmap $src
        $src.Dispose(); $ms.Dispose()
        $g = [Drawing.Graphics]::FromImage($bmp)
        $area = [double]$bmp.Width * $bmp.Height

        # the object behind the advice: same name, size closest to the one reported
        $best = $null; $bestDiff = [double]::MaxValue
        foreach ($pr in $preds) {
            if ([string]$pr.Label -ne $p.Object) { continue }
            $pct = ([double]$pr.XMax - [double]$pr.XMin) * ([double]$pr.YMax - [double]$pr.YMin) / $area * 100
            $d = [math]::Abs($pct - [double]$p.Size)
            if ($d -lt $bestDiff) { $best = $pr; $bestDiff = $d }
        }

        $thick = [math]::Max(3, $bmp.Width / 300)
        $font = New-Object Drawing.Font("Segoe UI", [float][math]::Max(12, $bmp.Width / 60), [Drawing.FontStyle]::Bold)
        $back = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(180, 0, 0, 0))
        foreach ($pr in ($preds | Sort-Object { if ($_ -eq $best) { 1 } else { 0 } })) {   # the yellow one last, on top
            $isBest = ($pr -eq $best)
            $colour = if ($isBest) { [Drawing.Color]::Yellow } else { [Drawing.Color]::DeepSkyBlue }
            $x = [float]$pr.XMin; $y = [float]$pr.YMin; $w = [float]([double]$pr.XMax - [double]$pr.XMin); $h = [float]([double]$pr.YMax - [double]$pr.YMin)
            $pen = New-Object Drawing.Pen($colour, [float]($(if ($isBest) { $thick * 1.5 } else { $thick })))
            $g.DrawRectangle($pen, $x, $y, $w, $h)
            $pct = [math]::Round($w * $h / $area * 100, 2)
            $text = "$($pr.Label) $([math]::Round([double]$pr.Confidence))%  $pct% of picture" + $(if ($isBest) { "  ($($p.What))" } else { "" })
            $sz = $g.MeasureString($text, $font)
            $ty = [math]::Max(0, $y - $sz.Height)
            $g.FillRectangle($back, $x, [float]$ty, $sz.Width, $sz.Height)
            $brush = New-Object Drawing.SolidBrush $colour
            $g.DrawString($text, $font, $brush, $x, [float]$ty)
            $pen.Dispose(); $brush.Dispose()
        }
        $g.Dispose()

        $outDir = Join-Path $env:TEMP "AITool size report"
        if (-not (Test-Path -LiteralPath $outDir)) { New-Item -ItemType Directory -Path $outDir | Out-Null }
        $out = Join-Path $outDir "$base boxes.jpg"
        $bmp.Save($out, [Drawing.Imaging.ImageFormat]::Jpeg)
        $bmp.Dispose()
        return $out
    } catch {
        return $p.Picture
    }
}

# Time range as shown in the report: "all day", or e.g. "06:00-17:59"
function Short-Times($t) {
    $t = [string]$t
    if ([string]::IsNullOrWhiteSpace($t) -or ($t -replace '\s', '') -match '^00:00(:00)?-23:59(:59)?$') { return "all day" }
    return ($t -replace '(\d{1,2}:\d\d):\d\d', '$1' -replace '\s', '')
}

function Get-SeenTime($t) {
    try {
        $dt = $null
        if ($null -ne $t -and $t.PSObject.Properties['_value']) { $t = $t._value }
        if ($t -is [long] -or $t -is [int] -or $t -is [double] -or $t -is [decimal]) {
            $dt = [datetime]::FromBinary([long]$t)
        } elseif ($t -is [string] -and $t -match '^-?\d+$') {
            $dt = [datetime]::FromBinary([long]$t)
        } elseif ($t) {
            $dt = [datetime]$t
        }
        if ($dt -and $dt.Year -gt 2000) { return $dt.ToString("dd/MM/yyyy HH:mm") }
    } catch { }
    return ""
}

$rows = foreach ($c in (Get-List $s.CameraList)) {
    if ($Camera -and $c.Name -ne $Camera) { continue }

    foreach ($o in (Get-List $c.defaultTriggeringObjects.objectList)) {
        if (-not $o.Enabled) { continue }

        $st = $o.PercentSizeStats
        if ($null -eq $st) { continue }

        $seenMin = Num $st.Min
        $seenMax = Num $st.Max
        if ($seenMax -le 0) { continue }   # nothing recorded yet

        $nowMin  = Num $o.PredSizeMinPercentOfImage
        $nowMax  = Num $o.PredSizeMaxPercentOfImage
        $month   = [int](Num $st.CountMonth)

        $maxOn = Get-SeenTime $st.LastMaxTime
        $minOn = Get-SeenTime $st.LastMinTime   # needs AITool patch 22; blank until a new smallest is seen

        $maxPic = Find-Picture $st.MaxFile
        $minPic = Find-Picture $st.MinFile

        $advice = @()
        $items = @()   # each piece of advice with the picture behind it
        if ($nowMin -gt 0 -and $nowMin -gt $seenMin) {
            $t = "Min $nowMin% blocks some sizes seen (smallest $(Round2 $seenMin)%) - fine if those were false alerts"
            $advice += $t
            $items += [pscustomobject]@{ Text = $t; Picture = $minPic; When = $minOn; What = "smallest"; Size = $seenMin }
        }
        if ($nowMax -lt $seenMax) {
            if ($seenMax -ge 90) {
                $t = "Max $nowMax% blocks the largest seen ($(Round2 $seenMax)%). Over 90% is often a false 'whole picture' detection - check it in History first. Raise Max only if a real one can fill the view"
            } else {
                $t = "Max $nowMax% blocks sizes seen (largest $(Round2 $seenMax)%) - if those were real, raise Max to about $([math]::Min(100, [math]::Ceiling($seenMax * 1.15)))%"
            }
            $advice += $t
            $items += [pscustomobject]@{ Text = $t; Picture = $maxPic; When = $maxOn; What = "largest"; Size = $seenMax }
        }

        [pscustomobject]@{
            Camera    = $c.Name
            Object    = $o.Name
            Times     = $o.ActiveTimeRange
            TimesShort = Short-Times $o.ActiveTimeRange
            ThisMonth = $month
            SeenMin   = Round2 $seenMin
            MinSeenOn = $minOn
            SeenAvg   = Round2 (Num $st.Average)
            SeenMax   = Round2 $seenMax
            MaxSeenOn = $maxOn
            NowMin    = $nowMin
            NowMax    = $nowMax
            Advice    = ($advice -join ' | ')
            MinPicture = $minPic
            MaxPicture = $maxPic
            Items     = $items
        }
    }
}

$rows = @($rows | Sort-Object Camera, Object)
# An object with more than one entry on a camera (e.g. day and night ranges) is shown with its times
foreach ($row in $rows) {
    $same = @($rows | Where-Object { $_.Camera -eq $row.Camera -and $_.Object -eq $row.Object })
    $row | Add-Member -NotePropertyName Shown -NotePropertyValue $(if ($same.Count -gt 1) { "$($row.Object) ($($row.TimesShort))" } else { $row.Object }) -Force
}

if ($OnlyAdvice) { $rows = @($rows | Where-Object { $_.Advice }) }

if ($rows.Count -eq 0) {
    Write-Host "Nothing to show." -ForegroundColor Yellow
    if ($Camera) { Write-Host "Check the camera name '$Camera' is spelled exactly as in AITool." }
    exit 0
}

$rows | Format-Table Camera, Object, @{ n = 'Times'; e = { $_.TimesShort } }, ThisMonth, SeenMin, MinSeenOn, SeenAvg, SeenMax, MaxSeenOn, NowMin, NowMax -AutoSize

$withAdvice = @($rows | Where-Object { $_.Advice })
if ($withAdvice.Count -gt 0) {
    Write-Host ""
    Write-Host "Advice ($($withAdvice.Count)):" -ForegroundColor Cyan
    $toOpen = @()
    foreach ($r in $withAdvice) {
        foreach ($it in $r.Items) {
            Write-Host ("  {0} / {1}: " -f $r.Camera, $r.Shown) -NoNewline -ForegroundColor White
            Write-Host $it.Text
            if ([string]::IsNullOrEmpty($it.Picture)) {
                Write-Host "      Picture: not known (seen before AITool patch 28)" -ForegroundColor DarkGray
            } elseif ($it.Picture -like "(gone:*") {
                Write-Host "      Picture: $($it.Picture) - no longer kept" -ForegroundColor DarkGray
            } else {
                $n = $toOpen.Count + 1
                Write-Host "      Picture [$n]: $($it.Picture)" -ForegroundColor Gray
                Write-Host "      In AITool: History > camera $($r.Camera), $($it.When), sort by Size" -ForegroundColor DarkGray
                $toOpen += [pscustomobject]@{ N = $n; Label = "$($r.Camera) / $($r.Shown) ($($it.What))"; Picture = $it.Picture; Object = $r.Object; Size = $it.Size; What = $it.What }
            }
        }
    }

    # Offer to open the pictures behind the advice, in the normal picture viewer
    if (-not $NoOpen -and $toOpen.Count -gt 0) {
        Write-Host ""
        $a = Ask-Letter "Open these pictures to check them? [A]ll / [O]ne by one / [N]o" "AON"
        foreach ($p in $toOpen) {
            if ($a -eq "O") {
                $q = Ask-Letter ("  Open [{0}] {1}? [Y]es / [N]o / [Q]uit" -f $p.N, $p.Label) "YNQ"
                if ($q -eq "Q") { break }
                if ($q -ne "Y") { continue }
            } elseif ($a -ne "A") { break }
            $show = Get-BoxedPicture $p
            try { Start-Process -FilePath $show -ErrorAction Stop }
            catch { Start-Process explorer.exe -ArgumentList "/select,`"$show`"" }   # no picture viewer set: show it in File Explorer
        }
    }
} else {
    Write-Host "No limits are blocking sizes that have been seen." -ForegroundColor Green
}

$desktop = [Environment]::GetFolderPath('Desktop')
$csv = Join-Path $desktop "AITool size limits.csv"
$rows | Select-Object Camera, Object, @{ n = 'Times'; e = { $_.TimesShort } }, ThisMonth, SeenMin, MinSeenOn, MinPicture, SeenAvg, SeenMax, MaxSeenOn, MaxPicture, NowMin, NowMax, Advice | Export-Csv -LiteralPath $csv -NoTypeInformation
Write-Host ""
Write-Host "Rows: $($rows.Count)   Saved: $csv"
Write-Host "Sizes are % of the picture. Min and Max go back to when each object was added, or to the last 'Reset Size Stats'."

# =====================================================================================
# Offer to set Max % = largest size seen + margin
# =====================================================================================
if ($NoAdjust) { exit 0 }

# Margins are asked for every run; the default offered is the one used last time (5 at first),
# remembered in the user's profile so a newer copy of this script keeps it.
$prefFolder = Join-Path $env:APPDATA "AITool size report"
$prefFile   = Join-Path $prefFolder "settings.json"
$pref = @{ MaxMargin = 5.0; MinMargin = 5.0 }
if (Test-Path -LiteralPath $prefFile) {
    try {
        $j = Get-Content -LiteralPath $prefFile -Raw | ConvertFrom-Json
        if ($null -ne $j.MaxMargin) { $pref.MaxMargin = [double]$j.MaxMargin }
        elseif ($null -ne $j.Margin) { $pref.MaxMargin = [double]$j.Margin }   # older version of this script
        if ($null -ne $j.MinMargin) { $pref.MinMargin = [double]$j.MinMargin }
    } catch { }
}
function Save-Pref {
    try {
        if (-not (Test-Path -LiteralPath $prefFolder)) { New-Item -ItemType Directory -Path $prefFolder | Out-Null }
        $pref | ConvertTo-Json | Set-Content -LiteralPath $prefFile -Encoding UTF8
    } catch { }
}
function Ask-YesNo([string]$question) {
    while ($true) {
        $a = Read-Host "$question (Y/N)"
        if ($a -match '^\s*[Yy]') { return $true }
        if ($a -match '^\s*[Nn]') { return $false }
        Write-Host "  Please type Y or N." -ForegroundColor Yellow
    }
}
function Ask-Margin([string]$prompt, [double]$default) {
    while ($true) {
        $a = Read-Host "$prompt (just press Enter for $default)"
        if ([string]::IsNullOrWhiteSpace($a)) { return $default }
        $num = 0.0
        if ([double]::TryParse($a.Trim().TrimEnd('%'), [ref]$num) -and $num -ge 0 -and $num -le 50) { return $num }
        Write-Host "  Please type a number from 0 to 50, or just press Enter for $default." -ForegroundColor Yellow
    }
}
# Objects with fewer than -MinDetections this month are left out at first: say which, and offer to include them
function Add-FewDetections($list, $few, [string]$what) {
    if ($few.Count -eq 0) { return ,@($list) }
    Write-Host ""
    Write-Host "These limits block a size that's been seen, but have fewer than $MinDetections detections this month," -ForegroundColor Yellow
    Write-Host "so they were left out (a limit set from only a few sightings may not suit later ones):" -ForegroundColor Yellow
    foreach ($c in $few) {
        Write-Host ("  {0} / {1}: {2} {3}% -> {4}% ({5}), from {6} detection(s)" -f $c.Camera, $c.Shown, $what, $c.Now, $c.New, $c.Change, $c.Count) -ForegroundColor Yellow
    }
    if (Ask-YesNo "Include these too?") { return ,@(@($list) + @($few)) }
    return ,@($list)
}

# shows the list, asks All / One by one / No, returns the chosen ones
function Choose-Changes($list, [string]$what) {
    $answer = Ask-Letter "Change them? [A]ll / [O]ne by one / [N]o" "AON"
    $picked = @()
    if ($answer -eq "A") { $picked = @($list) }
    elseif ($answer -eq "O") {
        foreach ($c in $list) {
            $q = Ask-Letter ("  {0} / {1}: {2} {3}% -> {4}% ({5})? [Y]es / [N]o / [Q]uit" -f $c.Camera, $c.Shown, $what, $c.Now, $c.New, $c.Change) "YNQ"
            if ($q -eq "Q") { break }
            if ($q -eq "Y") { $picked += $c }
        }
    }
    return ,$picked
}

$chosen = @()

# ---------------- Max % ----------------
Write-Host ""
if (Ask-YesNo "Would you like to adjust Max % (largest size seen + a margin)?") {
    Write-Host "The margin is added in percentage points: 5 turns a largest-seen of 61.2% into a Max of 67%."
    $pref.MaxMargin = Ask-Margin "Margin to add" $pref.MaxMargin
    Save-Pref

    $maxAll = @(foreach ($row in $rows) {
        $new = [math]::Min(100, [math]::Ceiling([double]$row.SeenMax + $pref.MaxMargin))
        if ($new -le [double]$row.NowMin -or $new -eq [double]$row.NowMax) { continue }
        $dir = "raise"; if ($new -lt [double]$row.NowMax) { $dir = "LOWER" }
        [pscustomobject]@{ Camera = $row.Camera; Object = $row.Object; Shown = $row.Shown; Times = $row.Times; Prop = '^predSizeMaxPercentOfImage$'; What = "Max"; Seen = $row.SeenMax; Now = $row.NowMax; New = $new; Change = $dir; Warn = ($dir -eq "LOWER"); Count = $row.ThisMonth }
    })
    $maxList = Add-FewDetections @($maxAll | Where-Object { $_.Count -ge $MinDetections }) @($maxAll | Where-Object { $_.Count -lt $MinDetections -and [double]$_.Now -lt [double]$_.Seen }) "Max"   # few: only where Max blocks a size seen

    if ($maxList.Count -eq 0) {
        Write-Host "No Max % changes to offer." -ForegroundColor Green
    } else {
        Write-Host ""
        Write-Host "Max % = largest seen + $($pref.MaxMargin), for these $($maxList.Count) object(s):" -ForegroundColor Cyan
        foreach ($c in $maxList) {
            $colour = "White"; if ($c.Warn) { $colour = "Yellow" }
            Write-Host ("  {0} / {1}: largest seen {2}%, Max {3}% -> {4}% ({5})" -f $c.Camera, $c.Shown, $c.Seen, $c.Now, $c.New, $c.Change) -ForegroundColor $colour
        }
        if (@($maxList | Where-Object Warn).Count -gt 0) {
            Write-Host "LOWER means anything BIGGER than seen so far will no longer alert, e.g. a real person" -ForegroundColor Yellow
            Write-Host "walking right up to the camera. Only lower it if you're sure nothing bigger is real." -ForegroundColor Yellow
        }
        $chosen += Choose-Changes $maxList "Max"
    }
}

# ---------------- Min % ----------------
Write-Host ""
if (Ask-YesNo "Would you like to adjust Min % (smallest size seen minus a margin)?") {
    Write-Host "The margin is a percentage OF the smallest size: 5 turns a smallest-seen of 1.49% into a Min of 1.41%."
    $pref.MinMargin = Ask-Margin "Margin to take off" $pref.MinMargin
    Save-Pref

    $minAll = @(foreach ($row in $rows) {
        $new = [math]::Floor([double]$row.SeenMin * (1 - $pref.MinMargin / 100) * 100) / 100   # rounded down to 0.01
        $max = [double]$row.NowMax
        $mx = $chosen | Where-Object { $_.What -eq "Max" -and $_.Camera -eq $row.Camera -and $_.Object -eq $row.Object -and $_.Times -eq $row.Times } | Select-Object -First 1
        if ($mx) { $max = [double]$mx.New }
        if ($new -lt 0 -or $new -ge $max -or $new -eq [double]$row.NowMin) { continue }
        $dir = "RAISE"; if ($new -lt [double]$row.NowMin) { $dir = "lower" }
        [pscustomobject]@{ Camera = $row.Camera; Object = $row.Object; Shown = $row.Shown; Times = $row.Times; Prop = '^predSizeMinPercentOfImage$'; What = "Min"; Seen = $row.SeenMin; Now = $row.NowMin; New = $new; Change = $dir; Warn = ($dir -eq "RAISE"); Count = $row.ThisMonth }
    })
    $minList = Add-FewDetections @($minAll | Where-Object { $_.Count -ge $MinDetections }) @($minAll | Where-Object { $_.Count -lt $MinDetections -and [double]$_.Now -gt [double]$_.Seen }) "Min"   # few: only where Min blocks a size seen

    if ($minList.Count -eq 0) {
        Write-Host "No Min % changes to offer." -ForegroundColor Green
    } else {
        Write-Host ""
        Write-Host "Min % = smallest seen minus $($pref.MinMargin)% of it, for these $($minList.Count) object(s):" -ForegroundColor Cyan
        foreach ($c in $minList) {
            $colour = "White"; if ($c.Warn) { $colour = "Yellow" }
            Write-Host ("  {0} / {1}: smallest seen {2}%, Min {3}% -> {4}% ({5})" -f $c.Camera, $c.Shown, $c.Seen, $c.Now, $c.New, $c.Change) -ForegroundColor $colour
        }
        if (@($minList | Where-Object Warn).Count -gt 0) {
            Write-Host "RAISE means anything SMALLER than seen so far will no longer alert, e.g. a person further" -ForegroundColor Yellow
            Write-Host "away than usual. It's good for stopping specks and leaves; check the smallest ones were real." -ForegroundColor Yellow
        }
        $chosen += Choose-Changes $minList "Min"
    }
}

if ($chosen.Count -eq 0) {
    Write-Host ""
    Write-Host "Nothing changed."
    exit 0
}

# AITool must be closed, or it would overwrite the change on its next save
while ($true) {
    $running = Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -like "AITool*" }
    if (-not $running) { break }
    Write-Host ""
    Write-Host "AITool is running. Close it completely (the X on its window, or Exit on its tray icon; and stop the AITool service" -ForegroundColor Yellow
    Write-Host "if you use one), then press Enter. Or type N and press Enter to cancel." -ForegroundColor Yellow
    if ((Read-Host) -match '^\s*[Nn]') { Write-Host "Nothing changed."; exit 0 }
}

# Use AITool's own JSON library, so the file is read and written the way AITool does it
$aitoolFolder = Split-Path (Split-Path $Settings -Parent) -Parent
$jsonDll = Join-Path $aitoolFolder "Newtonsoft.Json.dll"
if (-not (Test-Path -LiteralPath $jsonDll)) {
    Write-Host "Can't find AITool's JSON library: $jsonDll - nothing changed." -ForegroundColor Red
    exit 1
}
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

$text = [System.IO.File]::ReadAllText($Settings)
$sr = New-Object System.IO.StringReader($text)
$jr = New-Object Newtonsoft.Json.JsonTextReader($sr)
$jr.DateParseHandling  = [Newtonsoft.Json.DateParseHandling]::None     # keep dates exactly as written
$jr.FloatParseHandling = [Newtonsoft.Json.FloatParseHandling]::Decimal # keep numbers exactly as written
$root = [Newtonsoft.Json.Linq.JObject]::Load($jr)
$jr.Close()

function Get-JProp($obj, [string]$pattern) {
    if ($null -eq $obj -or $obj -isnot [Newtonsoft.Json.Linq.JObject]) { return $null }
    foreach ($p in $obj.Properties()) { if ($p.Name -match $pattern) { return ,$p } }   # comma: return the property whole
    return $null
}
function Get-JItems($token) {
    if ($null -eq $token) { return @() }
    if ($token -is [Newtonsoft.Json.Linq.JArray]) { return @($token) }
    $v = Get-JProp $token '^\$values$'
    if ($v -and $v.Value -is [Newtonsoft.Json.Linq.JArray]) { return @($v.Value) }
    return @()
}
function NormT($t) { if ($null -eq $t) { "" } else { ([string]$t -replace '\s', '').ToLower() } }

Write-Host ""
$done = 0
foreach ($c in $chosen) {
    $camProp = Get-JProp $root '^cameraList$'
    $cam = Get-JItems $camProp.Value | Where-Object { [string](Get-JProp $_ '^name$').Value -eq $c.Camera } | Select-Object -First 1
    if (-not $cam) { Write-Host "  Not found: $($c.Camera)" -ForegroundColor Red; continue }
    $rom = (Get-JProp $cam '^defaultTriggeringObjects$').Value
    $objs = Get-JItems (Get-JProp $rom '^objectList$').Value
    $o = $objs | Where-Object { [string](Get-JProp $_ '^name$').Value -eq $c.Object -and (NormT (Get-JProp $_ '^activeTimeRange$').Value) -eq (NormT $c.Times) } | Select-Object -First 1
    if (-not $o) { $o = $objs | Where-Object { [string](Get-JProp $_ '^name$').Value -eq $c.Object } | Select-Object -First 1 }
    $prop = Get-JProp $o $c.Prop
    if (-not $prop) { Write-Host "  Not found: $($c.Camera) / $($c.Object)" -ForegroundColor Red; continue }
    $prop.Value = New-Object Newtonsoft.Json.Linq.JValue([double]$c.New)
    Write-Host ("  {0} / {1}: {2} -> {3}%" -f $c.Camera, $c.Shown, $c.What, $c.New)
    $done++
}

if ($done -eq 0) { Write-Host "Nothing changed."; exit 0 }

$backup = "$Settings.before-size-limits-$(Get-Date -Format 'yyyy-MM-dd_HHmm').bak"
Copy-Item -LiteralPath $Settings -Destination $backup
[System.IO.File]::WriteAllText($Settings, $root.ToString([Newtonsoft.Json.Formatting]::Indented), (New-Object System.Text.UTF8Encoding($false)))

Write-Host ""
Write-Host "$done limit(s) changed. Backup saved: $backup" -ForegroundColor Green
Write-Host "Start AITool again. To undo: close AITool and copy the backup back over AITool.Settings.JSON."
