Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Net.Http

[System.Windows.Forms.Application]::EnableVisualStyles()
[System.Net.ServicePointManager]::DefaultConnectionLimit = 10

# =========================================================
# Paths, Window Settings & Cache Cleanup
# =========================================================
$scriptDir = if ($PSScriptRoot) { $PSScriptRoot } else { Split-Path -Parent $MyInvocation.MyCommand.Path }
$favPath = Join-Path $scriptDir 'favorites.json'
$countriesPath = Join-Path $scriptDir 'countries.json'
$tagsPath = Join-Path $scriptDir 'tags.json'
$settingsPath = Join-Path $scriptDir 'settings.json'
$logPath = Join-Path $scriptDir 'radioBrowser.log'
$imgCacheDir = Join-Path $env:TEMP 'RadioBrowserCache'

if (-not (Test-Path $imgCacheDir)) {
    New-Item -ItemType Directory -Path $imgCacheDir | Out-Null
}
else {
    # Очистка кэша картинок старше 14 дней
    try {
        $cutoff = (Get-Date).AddDays(-14)
        Get-ChildItem -Path $imgCacheDir -Filter '*.bin' -File -ErrorAction SilentlyContinue |
        Where-Object { $_.LastWriteTime -lt $cutoff } |
        Remove-Item -Force -ErrorAction SilentlyContinue
    }
    catch { }
}

if (Test-Path $logPath) {
    try { if ((Get-Item $logPath).Length -gt 5MB) { Move-Item $logPath "$logPath.old" -Force } } catch { }
}

function Write-Log {
    param([string]$Message, [string]$Level = 'INFO')
    $ts = Get-Date -Format 'yyyy-MM-dd HH:mm:ss.fff'
    $line = "[$ts] [$Level] $Message"
    try {
        [System.IO.File]::AppendAllText($logPath, $line + [Environment]::NewLine,
            (New-Object System.Text.UTF8Encoding($false)))
    }
    catch { }
    $color = switch ($Level) {
        'FATAL' { 'Magenta' } 'ERROR' { 'Red' } 'WARN' { 'Yellow' }
        'DEBUG' { 'DarkGray' } default { 'Gray' }
    }
    Write-Host $line -ForegroundColor $color
}

Write-Log "=== RadioBrowser (Pure PS) started ==="

[System.Windows.Forms.Application]::add_ThreadException({
        param($sender, $e)
        Write-Log "ThreadException: $($e.Exception.Message)`n$($e.Exception.StackTrace)" 'FATAL'
    })
[System.AppDomain]::CurrentDomain.add_UnhandledException({
        param($sender, $e)
        Write-Log "UnhandledException: $($e.ExceptionObject.ToString())" 'FATAL'
    })

function Load-WindowSettings {
    if (Test-Path $settingsPath) {
        try { return (Get-Content $settingsPath -Raw -Encoding UTF8 | ConvertFrom-Json) } catch { }
    }
    return $null
}

function Save-WindowSettings {
    param([System.Windows.Forms.Form]$Form)
    try {
        $bounds = if ($Form.WindowState -eq 'Normal') { $Form.Bounds } else { $Form.RestoreBounds }
        [PSCustomObject]@{
            Left   = $bounds.Left
            Top    = $bounds.Top
            Width  = $bounds.Width
            Height = $bounds.Height
            Volume = $volumeSlider.Value
        } | ConvertTo-Json | Set-Content $settingsPath -Encoding UTF8
    }
    catch { }
}

# =========================================================
# State & Palette
# =========================================================
$script:allStations = New-Object System.Collections.ArrayList
$script:favStations = New-Object System.Collections.ArrayList
$script:currentStation = $null
$script:nowPlaying = $null
$script:imgCache = @{}
$script:flagCache = @{}
$script:selectedCard = $null

$script:CardWidth = 370
$script:CardHeight = 76
$script:CardGapX = 6
$script:CardGapY = 4

$script:searchLimit = 20
$script:searchOffset = 0
$script:searchQuery = ''
$script:searchHasMore = $true
$script:searchInFlight = $false
$script:asyncPending = $null

$script:icyPending = $null
$script:icyTickCounter = 0
$script:icyKickRestart = $false
$script:icyInitialDelay = 0
$script:icyInitialDue = $false

$script:searchCards = New-Object System.Collections.ArrayList
$script:favCards = New-Object System.Collections.ArrayList
$script:iconQueue = New-Object System.Collections.Queue

$handler = New-Object System.Net.Http.HttpClientHandler
$handler.AllowAutoRedirect = $true
$handler.MaxAutomaticRedirections = 5
$script:httpClient = New-Object System.Net.Http.HttpClient($handler)
$script:httpClient.Timeout = [TimeSpan]::FromSeconds(8)
try { $script:httpClient.DefaultRequestHeaders.UserAgent.ParseAdd('Mozilla/5.0 RadioBrowser/1.0') } catch { }

$script:ClrBg = [System.Drawing.Color]::FromArgb(32, 32, 32)
$script:ClrCardBg = [System.Drawing.Color]::FromArgb(43, 43, 43)
$script:ClrCardHover = [System.Drawing.Color]::FromArgb(56, 56, 56)
$script:ClrCardSel = [System.Drawing.Color]::FromArgb(0, 120, 212)
$script:ClrAccent = [System.Drawing.Color]::FromArgb(0, 120, 212)
$script:ClrAccentHov = [System.Drawing.Color]::FromArgb(0, 140, 232)
$script:ClrBorder = [System.Drawing.Color]::FromArgb(70, 70, 70)
$script:ClrText = [System.Drawing.Color]::FromArgb(240, 240, 240)
$script:ClrTextDim = [System.Drawing.Color]::FromArgb(180, 180, 180)
$script:ClrStar = [System.Drawing.Color]::FromArgb(255, 200, 60)

$script:FontTitle = New-Object System.Drawing.Font('Segoe UI', 10, [System.Drawing.FontStyle]::Bold)
$script:FontMeta = New-Object System.Drawing.Font('Segoe UI', 8.5)
$script:FontTags = New-Object System.Drawing.Font('Segoe UI', 8)
$script:FontTab = New-Object System.Drawing.Font('Segoe UI', 10)
$script:FontTabBold = New-Object System.Drawing.Font('Segoe UI', 10, [System.Drawing.FontStyle]::Bold)
$script:WMPS_PLAYING = 3

$wmp = New-Object -ComObject WMPlayer.OCX
$wmp.settings.volume = 50
$wmp.settings.autoStart = $true

# =========================================================
# Country Names (RegionInfo + Fallback)
# =========================================================
function Get-CountryName {
    param([string]$Code)
    if (-not $Code) { return '' }
    $c = $Code.ToUpper().Trim()
    if ($c.Length -eq 2) {
        try {
            $ri = New-Object System.Globalization.RegionInfo($c)
            return $ri.EnglishName
        }
        catch { }
    }
    return $c
}

# =========================================================
# HTTP & Image Helpers (Safe GDI+ & MD5 disposal)
# =========================================================
function Invoke-RadioApi {
    param([string]$Url)
    if (-not $Url -or $Url -notmatch '^https?://') { return $null }
    try {
        $json = $script:httpClient.GetStringAsync($Url).GetAwaiter().GetResult()
        return $json | ConvertFrom-Json
    }
    catch {
        Write-Log "API error for $Url : $($_.Exception.Message)" 'ERROR'
        return $null
    }
}

function Test-ImageBytes {
    param([byte[]]$Bytes)
    if (-not $Bytes -or $Bytes.Length -lt 8) { return $false }
    if ($Bytes[0] -eq 0x89 -and $Bytes[1] -eq 0x50 -and $Bytes[2] -eq 0x4E -and $Bytes[3] -eq 0x47) { return $true }
    if ($Bytes[0] -eq 0xFF -and $Bytes[1] -eq 0xD8 -and $Bytes[2] -eq 0xFF) { return $true }
    if ($Bytes[0] -eq 0x47 -and $Bytes[1] -eq 0x49 -and $Bytes[2] -eq 0x46 -and $Bytes[3] -eq 0x38) { return $true }
    if ($Bytes[0] -eq 0x42 -and $Bytes[1] -eq 0x4D) { return $true }
    return $false
}

function Get-CachedImage {
    param([string]$Url, [string]$CacheKey = $null)
    if (-not $Url -or $Url -notmatch '^https?://') { return $null }

    $key = if ($CacheKey) { $CacheKey } else { $Url }
    if ($script:imgCache.ContainsKey($key)) { return $script:imgCache[$key] }

    $md5 = [System.Security.Cryptography.MD5]::Create()
    try {
        $hash = [System.BitConverter]::ToString($md5.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($Url))).Replace('-', '')
    }
    finally {
        $md5.Dispose()
    }
    $localFile = Join-Path $imgCacheDir ($hash + '.bin')

    try {
        $bytes = $null
        if (Test-Path $localFile) { $bytes = [System.IO.File]::ReadAllBytes($localFile) }
        if (-not (Test-ImageBytes -Bytes $bytes)) {
            $bytes = $script:httpClient.GetByteArrayAsync($Url).GetAwaiter().GetResult()
            if (-not (Test-ImageBytes -Bytes $bytes)) {
                $script:imgCache[$key] = $null
                return $null
            }
            [System.IO.File]::WriteAllBytes($localFile, $bytes)
        }
        $ms = New-Object System.IO.MemoryStream(, $bytes)
        try {
            $tmpImg = [System.Drawing.Image]::FromStream($ms)
            try {
                # Создаём независимую копию Bitmap, чтобы безопасно закрыть MemoryStream
                $bmp = New-Object System.Drawing.Bitmap($tmpImg)
                $script:imgCache[$key] = $bmp
                return $bmp
            }
            finally {
                $tmpImg.Dispose()
            }
        }
        finally {
            $ms.Dispose()
        }
    }
    catch {
        $script:imgCache[$key] = $null
        return $null
    }
}

function Get-FlagImage {
    param([string]$CountryCode)
    if (-not $CountryCode) { return $null }
    $cc = $CountryCode.ToLower().Trim()
    if ($cc.Length -ne 2) { return $null }
    if ($script:flagCache.ContainsKey($cc)) { return $script:flagCache[$cc] }
    $img = Get-CachedImage -Url "https://flagcdn.com" -CacheKey "flag_$cc"
    $script:flagCache[$cc] = $img
    return $img
}

# =========================================================
# Station Model & Favorites
# =========================================================
function ConvertTo-Station {
    param($item, [bool]$isFav = $false)
    [PSCustomObject]@{
        Id          = $item.stationuuid
        Name        = $item.name
        Url         = $item.url_resolved
        ImageUrl    = if ($item.favicon) { $item.favicon } else { '' }
        CountryCode = $item.countrycode
        CountryName = Get-CountryName $item.countrycode
        Languages   = ($item.language -split ',') -join ', '
        Tags        = ($item.tags -split ',') -join ', '
        Codec       = $item.codec
        Bitrate     = $item.bitrate
        IsFavorite  = $isFav
    }
}

function Load-Favorites {
    if (Test-Path $favPath) {
        try {
            $json = Get-Content $favPath -Raw -Encoding UTF8 | ConvertFrom-Json
            foreach ($s in $json) {
                [void]$script:favStations.Add([PSCustomObject]@{
                        Id = $s.Id; Name = $s.Name; Url = $s.Url; ImageUrl = $s.ImageUrl
                        CountryCode = $s.CountryCode; CountryName = $s.CountryName
                        Languages = $s.Languages; Tags = $s.Tags
                        Codec = $s.Codec; Bitrate = $s.Bitrate; IsFavorite = $true
                    })
            }
        }
        catch { Write-Log "Load-Favorites: $($_.Exception.Message)" 'ERROR' }
    }
}

function Save-Favorites {
    try {
        $script:favStations | ConvertTo-Json -Depth 5 | Set-Content $favPath -Encoding UTF8
    }
    catch { Write-Log "Save-Favorites: $($_.Exception.Message)" 'ERROR' }
}

function Test-CodecSupported {
    param([string]$Codec)
    if (-not $Codec) { return $true }
    $c = $Codec.ToUpper()
    if ($c -match 'OPUS|VORBIS|FLAC') { return $false }
    return $true
}

# =========================================================
# Pure PowerShell Custom Controls (Zero C# / Add-Type)
# =========================================================
function New-RoundedPath {
    param([System.Drawing.Rectangle]$Rect, [int]$Radius)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $Radius * 2
    if ($d -le 0) {
        $path.AddRectangle($Rect)
        return $path
    }
    $path.AddArc($Rect.X, $Rect.Y, $d, $d, 180, 90)
    $path.AddArc($Rect.Right - $d, $Rect.Y, $d, $d, 270, 90)
    $path.AddArc($Rect.Right - $d, $Rect.Bottom - $d, $d, $d, 0, 90)
    $path.AddArc($Rect.X, $Rect.Bottom - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

function New-StyledButton {
    param(
        [int]$Left, [int]$Top, [int]$Width, [int]$Height, [string]$Text,
        [System.Drawing.Color]$NormalBack, [System.Drawing.Color]$HoverBack,
        [System.Drawing.Color]$BorderColor = [System.Drawing.Color]::Empty,
        [bool]$IsBold = $false
    )
    $btn = New-Object System.Windows.Forms.Button
    $btn.Left = $Left; $btn.Top = $Top; $btn.Width = $Width; $btn.Height = $Height
    $btn.Text = $Text
    $btn.FlatStyle = 'Flat'
    $btn.FlatAppearance.BorderSize = 0
    $btn.BackColor = $NormalBack
    $btn.ForeColor = $script:ClrText
    $btn.Cursor = 'Hand'
    $btn.Font = if ($IsBold) {
        New-Object System.Drawing.Font('Segoe UI', 9, [System.Drawing.FontStyle]::Bold)
    }
    else {
        New-Object System.Drawing.Font('Segoe UI', 9)
    }

    $btn | Add-Member -NotePropertyName NormalBack  -NotePropertyValue $NormalBack -Force
    $btn | Add-Member -NotePropertyName HoverBack   -NotePropertyValue $HoverBack  -Force
    $btn | Add-Member -NotePropertyName BorderColor -NotePropertyValue $BorderColor -Force
    $btn | Add-Member -NotePropertyName IsHover     -NotePropertyValue $false -Force

    $btn.add_MouseEnter({ param($s, $e) $s.IsHover = $true; $s.Invalidate() })
    $btn.add_MouseLeave({ param($s, $e) $s.IsHover = $false; $s.Invalidate() })
    $btn.add_Paint({
            param($s, $e)
            $g = $e.Graphics
            $g.SmoothingMode = 'AntiAlias'
            $parentBg = if ($s.Parent) { $s.Parent.BackColor } else { $script:ClrBg }
            $g.Clear($parentBg)

            $bg = if (-not $s.Enabled) { $script:ClrBorder } elseif ($s.IsHover) { $s.HoverBack } else { $s.NormalBack }
            $fg = if ($s.Enabled) { $s.ForeColor } else { $script:ClrTextDim }

            $path = New-RoundedPath -Rect (New-Object System.Drawing.Rectangle(0, 0, ($s.Width - 1), ($s.Height - 1))) -Radius 8
            $brush = New-Object System.Drawing.SolidBrush($bg)
            try {
                $g.FillPath($brush, $path)
                if ($s.BorderColor -ne [System.Drawing.Color]::Empty) {
                    $pen = New-Object System.Drawing.Pen($s.BorderColor, 1)
                    try { $g.DrawPath($pen, $path) } finally { $pen.Dispose() }
                }
            }
            finally {
                $brush.Dispose()
                $path.Dispose()
            }

            [System.Windows.Forms.TextRenderer]::DrawText(
                $g, $s.Text, $s.Font, (New-Object System.Drawing.Rectangle(0, 0, $s.Width, $s.Height)), $fg,
                ([System.Windows.Forms.TextFormatFlags]::HorizontalCenter -bor
                [System.Windows.Forms.TextFormatFlags]::VerticalCenter -bor
                [System.Windows.Forms.TextFormatFlags]::EndEllipsis))
        })
    return $btn
}

# =========================================================
# Form & Controls
# =========================================================
$winSettings = Load-WindowSettings

$form = New-Object System.Windows.Forms.Form
$form.Text = 'Radio Browser (PowerShell)'
$form.Width = if ($winSettings -and $winSettings.Width -ge 430) { $winSettings.Width } else { 840 }
$form.Height = if ($winSettings -and $winSettings.Height -ge 400) { $winSettings.Height } else { 720 }
$form.MinimumSize = New-Object System.Drawing.Size(430, 400)
$form.BackColor = $script:ClrBg
$form.ForeColor = $script:ClrText
$form.Font = New-Object System.Drawing.Font('Segoe UI', 9)

if ($winSettings -and $null -ne $winSettings.Left -and $null -ne $winSettings.Top) {
    $form.StartPosition = 'Manual'
    $form.Location = New-Object System.Drawing.Point($winSettings.Left, $winSettings.Top)
}
else {
    $form.StartPosition = 'CenterScreen'
}

try {
    $prop = $form.GetType().GetProperty('DoubleBuffered', [System.Reflection.BindingFlags]'Instance,NonPublic')
    if ($prop) { $prop.SetValue($form, $true, $null) }
}
catch { }

$tabs = New-Object System.Windows.Forms.TabControl
$tabs.Dock = 'Fill'
$tabs.DrawMode = 'OwnerDrawFixed'
$tabs.SizeMode = 'Fixed'
$tabs.ItemSize = New-Object System.Drawing.Size(140, 34)
$tabs.Padding = New-Object System.Drawing.Point(12, 4)

$tabs.add_DrawItem({
        param($s, $e)
        $g = $e.Graphics
        $g.TextRenderingHint = 'ClearTypeGridFit'
        $isSel = ($s.SelectedIndex -eq $e.Index)
        $rect = $e.Bounds

        $bgCol = if ($isSel) { $script:ClrCardBg } else { $script:ClrBg }
        $fgCol = if ($isSel) { $script:ClrText } else { $script:ClrTextDim }
        $fnt = if ($isSel) { $script:FontTabBold } else { $script:FontTab }

        $bgBrush = New-Object System.Drawing.SolidBrush($bgCol)
        try {
            $g.FillRectangle($bgBrush, $rect)
            if ($isSel) {
                $pen = New-Object System.Drawing.Pen($script:ClrAccent, 2)
                try { $g.DrawLine($pen, ($rect.X + 8), ($rect.Bottom - 2), ($rect.Right - 8), ($rect.Bottom - 2)) } finally { $pen.Dispose() }
            }
        }
        finally {
            $bgBrush.Dispose()
        }

        [System.Windows.Forms.TextRenderer]::DrawText(
            $g, $s.TabPages[$e.Index].Text, $fnt, $rect, $fgCol,
            ([System.Windows.Forms.TextFormatFlags]::HorizontalCenter -bor
            [System.Windows.Forms.TextFormatFlags]::VerticalCenter))
    })

$searchTab = New-Object System.Windows.Forms.TabPage
$searchTab.Text = 'Search'
$searchTab.BackColor = $script:ClrBg
$searchTab.ForeColor = $script:ClrText

$favTab = New-Object System.Windows.Forms.TabPage
$favTab.Text = 'Favorites'
$favTab.BackColor = $script:ClrBg
$favTab.ForeColor = $script:ClrText

$tabs.TabPages.Add($searchTab) | Out-Null
$tabs.TabPages.Add($favTab)    | Out-Null

# --- Search panel ---
$searchPanel = New-Object System.Windows.Forms.Panel
$searchPanel.Dock = 'Top'
$searchPanel.Height = 42
$searchPanel.BackColor = $script:ClrBg

$countryCombo = New-Object System.Windows.Forms.ComboBox
$countryCombo.Left = 4; $countryCombo.Top = 8; $countryCombo.Width = 220
$countryCombo.DropDownStyle = 'DropDownList'
$countryCombo.FlatStyle = 'Flat'
$countryCombo.BackColor = $script:ClrCardBg
$countryCombo.ForeColor = $script:ClrText

$tagCombo = New-Object System.Windows.Forms.ComboBox
$tagCombo.Left = 232; $tagCombo.Top = 8; $tagCombo.Width = 160
$tagCombo.DropDownStyle = 'DropDown'
$tagCombo.FlatStyle = 'Flat'
$tagCombo.BackColor = $script:ClrCardBg
$tagCombo.ForeColor = $script:ClrText

$nameBox = New-Object System.Windows.Forms.TextBox
$nameBox.Left = 400; $nameBox.Top = 8; $nameBox.Width = 240; $nameBox.Height = 24
$nameBox.BorderStyle = 'FixedSingle'
$nameBox.BackColor = $script:ClrCardBg
$nameBox.ForeColor = $script:ClrText

$searchBtn = New-StyledButton -Left 650 -Top 6 -Width 104 -Height 28 -Text 'Search' `
    -NormalBack $script:ClrAccent -HoverBack $script:ClrAccentHov -IsBold $true

$searchPanel.Controls.AddRange(@($countryCombo, $tagCombo, $nameBox, $searchBtn))

$listHost = New-Object System.Windows.Forms.Panel
$listHost.Dock = 'Fill'
$listHost.BackColor = $script:ClrBg
$listHost.AutoScroll = $true

$favHost = New-Object System.Windows.Forms.Panel
$favHost.Dock = 'Fill'
$favHost.BackColor = $script:ClrBg
$favHost.AutoScroll = $true

$searchTab.Controls.Add($listHost)
$searchTab.Controls.Add($searchPanel)
$favTab.Controls.Add($favHost)

# --- Player panel ---
$playerPanel = New-Object System.Windows.Forms.Panel
$playerPanel.Dock = 'Bottom'
$playerPanel.Height = 68
$playerPanel.BackColor = [System.Drawing.Color]::FromArgb(40, 40, 40)
$nowPlayingLabel = New-Object System.Windows.Forms.Label
$nowPlayingLabel.Left = 12; $nowPlayingLabel.Top = 12; $nowPlayingLabel.Width = 320; $nowPlayingLabel.Height = 44
$nowPlayingLabel.Text = 'No station selected'
$nowPlayingLabel.ForeColor = $script:ClrText
$nowPlayingLabel.AutoEllipsis = $true
$nowPlayingLabel.Font = $script:FontTitle
$youtubeBtn = New-StyledButton -Left 340 -Top 18 -Width 96 -Height 32 -Text 'YouTube' `
    -NormalBack $script:ClrCardBg -HoverBack $script:ClrCardSel -BorderColor $script:ClrBorder
$youtubeBtn.Enabled = $false
$favBtn = New-StyledButton -Left 442 -Top 18 -Width 106 -Height 32 -Text '[+] Fav' `
    -NormalBack $script:ClrCardBg -HoverBack $script:ClrCardSel -BorderColor $script:ClrBorder
$favBtn.Enabled = $false
$volumeLabel = New-Object System.Windows.Forms.Label
$volumeLabel.Left = 558; $volumeLabel.Top = 26; $volumeLabel.Width = 40
$volumeLabel.Text = 'Vol:'
$volumeLabel.ForeColor = $script:ClrText
$initVol = if ($winSettings -and $null -ne $winSettings.Volume) { [int]$winSettings.Volume } else { 50 }
$wmp.settings.volume = $initVol
$volumeSlider = New-Object System.Windows.Forms.TrackBar
$volumeSlider.Left = 596; $volumeSlider.Top = 14; $volumeSlider.Width = 100
$volumeSlider.Minimum = 0; $volumeSlider.Maximum = 100
$volumeSlider.Value = $initVol
$volumeSlider.TickFrequency = 10
$playBtn = New-StyledButton -Left 702 -Top 18 -Width 90 -Height 32 -Text '> Play' `
    -NormalBack $script:ClrAccent -HoverBack $script:ClrAccentHov -IsBold $true
$playBtn.Enabled = $false
$playerPanel.Controls.AddRange(@($nowPlayingLabel, $youtubeBtn, $favBtn, $volumeLabel, $volumeSlider, $playBtn))
$form.Controls.Add($tabs)
$form.Controls.Add($playerPanel)

# =========================================================
# Station Card Builder (Safe GDI+ disposal)
# =========================================================
function New-StationCardControl {
    param($station)

    $card = New-Object System.Windows.Forms.Panel
    $card.Width = $script:CardWidth
    $card.Height = $script:CardHeight
    $card.BackColor = $script:ClrCardBg
    $card.Tag = $station
    $card.Cursor = 'Hand'

    try {
        $prop = $card.GetType().GetProperty('DoubleBuffered', [System.Reflection.BindingFlags]'Instance,NonPublic')
        if ($prop) { $prop.SetValue($card, $true, $null) }
    }
    catch { }

    $card | Add-Member -NotePropertyName IsSelected -NotePropertyValue $false -Force
    $card | Add-Member -NotePropertyName IsHover    -NotePropertyValue $false -Force
    $card | Add-Member -NotePropertyName IconImage  -NotePropertyValue $null   -Force

    if ($station.ImageUrl) {
        if ($script:imgCache.ContainsKey($station.ImageUrl)) {
            $card.IconImage = $script:imgCache[$station.ImageUrl]
        }
        else {
            $script:iconQueue.Enqueue([PSCustomObject]@{ Station = $station; Card = $card })
        }
    }

    $card.add_Paint({
            param($sender, $e)
            $g = $e.Graphics
            $g.SmoothingMode = 'AntiAlias'
            $g.TextRenderingHint = 'ClearTypeGridFit'

            $st = $sender.Tag
            $sel = [bool]$sender.IsSelected
            $hov = [bool]$sender.IsHover

            $rect = New-Object System.Drawing.Rectangle(0, 0, ($sender.Width - 1), ($sender.Height - 1))
            $cardColor = if ($sel) { $script:ClrCardSel } elseif ($hov) { $script:ClrCardHover } else { $script:ClrCardBg }

            $path = New-RoundedPath -Rect $rect -Radius 8
            $bgBrush = New-Object System.Drawing.SolidBrush($cardColor)
            try {
                $g.FillPath($bgBrush, $path)
                if (-not $sel) {
                    $borderCol = if ($hov) { $script:ClrAccent } else { $script:ClrBorder }
                    $borderPen = New-Object System.Drawing.Pen($borderCol, 1)
                    try { $g.DrawPath($borderPen, $path) } finally { $borderPen.Dispose() }
                }
            }
            finally {
                $bgBrush.Dispose()
                $path.Dispose()
            }

            $iconSize = 56; $iconX = 8; $iconY = [int](($sender.Height - $iconSize) / 2)
            if ($sender.IconImage) {
                try { $g.DrawImage($sender.IconImage, $iconX, $iconY, $iconSize, $iconSize) } catch { }
            }
            else {
                $phBrush = New-Object System.Drawing.SolidBrush($script:ClrBorder)
                $txtBrush = New-Object System.Drawing.SolidBrush($script:ClrTextDim)
                $sf = New-Object System.Drawing.StringFormat
                $sf.Alignment = 'Center'; $sf.LineAlignment = 'Center'
                try {
                    $g.FillRectangle($phBrush, $iconX, $iconY, $iconSize, $iconSize)
                    $g.DrawString('RAD', $script:FontMeta, $txtBrush,
                        (New-Object System.Drawing.RectangleF($iconX, $iconY, $iconSize, $iconSize)), $sf)
                }
                finally {
                    $sf.Dispose(); $txtBrush.Dispose(); $phBrush.Dispose()
                }
            }

            $textLeft = $iconX + $iconSize + 10
            $starSize = 18
            $textRight = $sender.Width - $starSize - 14
            $textW = [Math]::Max(40, $textRight - $textLeft)
            $flags = ([System.Windows.Forms.TextFormatFlags]::Left -bor
                [System.Windows.Forms.TextFormatFlags]::SingleLine -bor
                [System.Windows.Forms.TextFormatFlags]::EndEllipsis -bor
                [System.Windows.Forms.TextFormatFlags]::NoPrefix -bor
                [System.Windows.Forms.TextFormatFlags]::VerticalCenter)

            $line1Y = 8; $flagX = $textLeft; $flagY = $line1Y + 3
            $flagImg = Get-FlagImage -CountryCode $st.CountryCode
            if ($flagImg) {
                try { $g.DrawImage($flagImg, $flagX, $flagY, 22, 15) } catch { }
            }
            $countryText = if ($st.CountryName) { $st.CountryName } else { $st.CountryCode }
            $countryW = 100
            [System.Windows.Forms.TextRenderer]::DrawText(
                $g, [string]$countryText, $script:FontMeta,
                (New-Object System.Drawing.Rectangle(($flagX + 26), $line1Y, $countryW, 20)),
                $script:ClrTextDim, $flags)

            $nameLeft = $flagX + 26 + $countryW + 6
            $nameW = [Math]::Max(40, $textRight - $nameLeft)
            [System.Windows.Forms.TextRenderer]::DrawText(
                $g, [string]$st.Name, $script:FontTitle,
                (New-Object System.Drawing.Rectangle($nameLeft, $line1Y, $nameW, 20)),
                $script:ClrText, $flags)

            $meta = "{0} : {1} kbps   {2}" -f $st.Codec, $st.Bitrate, $st.Languages
            [System.Windows.Forms.TextRenderer]::DrawText(
                $g, [string]$meta, $script:FontMeta,
                (New-Object System.Drawing.Rectangle($textLeft, 30, $textW, 18)),
                $script:ClrTextDim, $flags)

            if ($st.Tags) {
                [System.Windows.Forms.TextRenderer]::DrawText(
                    $g, [string]$st.Tags, $script:FontTags,
                    (New-Object System.Drawing.Rectangle($textLeft, 48, $textW, 16)),
                    $script:ClrTextDim, $flags)
            }

            # Звезда избранного
            $starX = $sender.Width - $starSize - 8; $starY = 8
            $cx = [double]($starX + [int]($starSize / 2))
            $cy = [double]($starY + [int]($starSize / 2))
            $rOuter = [double]$starSize / 2.0; $rInner = $rOuter * 0.45
            $pts = New-Object 'System.Drawing.PointF[]' 10
            for ($i = 0; $i -lt 10; $i++) {
                $r = if ($i % 2 -eq 0) { $rOuter } else { $rInner }
                $a = [Math]::PI / 5 * $i - [Math]::PI / 2
                $pts[$i] = New-Object System.Drawing.PointF(
                    ([float]($cx + $r * [Math]::Cos($a))),
                    ([float]($cy + $r * [Math]::Sin($a))))
            }
            if ($st.IsFavorite) {
                $sBrush = New-Object System.Drawing.SolidBrush($script:ClrStar)
                try { $g.FillPolygon($sBrush, $pts) } finally { $sBrush.Dispose() }
            }
            else {
                $sPen = New-Object System.Drawing.Pen($script:ClrStar, 1.2)
                try { $g.DrawPolygon($sPen, $pts) } finally { $sPen.Dispose() }
            }
        })

    $card.add_MouseEnter({ param($s, $e) $s.IsHover = $true; $s.Invalidate() })
    $card.add_MouseLeave({ param($s, $e) $s.IsHover = $false; $s.Invalidate() })
    $card.add_Click({
            param($s, $e)
            if ($script:selectedCard -and $script:selectedCard -ne $s) {
                $script:selectedCard.IsSelected = $false
                $script:selectedCard.Invalidate()
            }
            $script:selectedCard = $s
            $s.IsSelected = $true
            $s.Invalidate()
            Set-CurrentStation $s.Tag
        })
    $card.add_DoubleClick({
            param($s, $e)
            if ($wmp.playState -eq $script:WMPS_PLAYING) { Stop-Playback }
            Start-Playback
        })

    return $card
}

# =========================================================
# Grid Layout & Paging
# =========================================================
function Set-CardPosition {
    param([System.Windows.Forms.Panel]$hostPanel, [System.Windows.Forms.Control]$card, [int]$index)
    $clientW = $hostPanel.ClientSize.Width - 4
    $cols = [Math]::Max(1, [int][Math]::Floor(($clientW + $script:CardGapX) / ($script:CardWidth + $script:CardGapX)))
    $row = [int][Math]::Floor($index / $cols)
    $col = $index % $cols
    $card.Location = New-Object System.Drawing.Point(($col * ($script:CardWidth + $script:CardGapX)), ($row * ($script:CardHeight + $script:CardGapY)))
}

function Update-ScrollSize {
    param([System.Windows.Forms.Panel]$hostPanel, [System.Collections.ArrayList]$cards)
    $maxBottom = 0
    foreach ($c in $cards) {
        if (-not $c.IsDisposed -and $c.Bottom -gt $maxBottom) { $maxBottom = $c.Bottom }
    }
    $hostPanel.AutoScrollMinSize = New-Object System.Drawing.Size(0, [Math]::Max(100, $maxBottom + $script:CardGapY))
}

function Layout-Cards {
    param([System.Windows.Forms.Panel]$hostPanel, [System.Collections.ArrayList]$cards)
    if ($cards.Count -eq 0) { return }
    $hostPanel.SuspendLayout()
    $i = 0
    foreach ($card in $cards) {
        if ($card.IsDisposed) { continue }
        Set-CardPosition -hostPanel $hostPanel -card $card -index $i
        $i++
    }
    $hostPanel.ResumeLayout()
    Update-ScrollSize -hostPanel $hostPanel -cards $cards
}

function Clear-Host-Panel {
    param([System.Windows.Forms.Panel]$hostPanel, [System.Collections.ArrayList]$cards)
    $hostPanel.SuspendLayout()
    foreach ($c in @($cards)) {
        try { $hostPanel.Controls.Remove($c); $c.Dispose() } catch { }
    }
    $cards.Clear()
    $hostPanel.ResumeLayout()
}

function Start-AsyncLoad-MoreStations {
    if ($script:searchInFlight -or -not $script:searchHasMore -or -not $script:searchQuery) { return }
    $script:searchInFlight = $true
    $searchBtn.Enabled = $false; $searchBtn.Invalidate()

    $sep = if ($script:searchQuery -match '\?') { '&' } else { '?' }
    $url = "$($script:searchQuery)$($sep)limit=$($script:searchLimit)&offset=$($script:searchOffset)"

    try {
        $rs = [System.Management.Automation.Runspaces.RunspaceFactory]::CreateRunspace()
        $rs.ApartmentState = 'MTA'
        $rs.Open()
        $ps = [System.Management.Automation.PowerShell]::Create()
        $ps.Runspace = $rs
        [void]$ps.AddScript({
                param($TargetUrl)
                try {
                    $hc = New-Object System.Net.Http.HttpClient
                    $hc.Timeout = [TimeSpan]::FromSeconds(8)
                    $hc.DefaultRequestHeaders.UserAgent.ParseAdd('PowerShellRadio/1.0')
                    $res = $hc.GetStringAsync($TargetUrl).GetAwaiter().GetResult()
                    $hc.Dispose()
                    return $res
                }
                catch { return $null }
            }).AddArgument($url)

        $script:asyncPending = [PSCustomObject]@{ PS = $ps; RS = $rs; AsyncResult = $ps.BeginInvoke() }
    }
    catch {
        Write-Log "Start-AsyncLoad error: $($_.Exception.Message)" 'ERROR'
        $script:searchInFlight = $false
        $searchBtn.Enabled = $true; $searchBtn.Invalidate()
    }
}
function Poll-AsyncLoad {
    if (-not $script:asyncPending -or -not $script:asyncPending.AsyncResult.IsCompleted) { return }
    $pending = $script:asyncPending
    $script:asyncPending = $null
    $json = $null
    try {
        $out = $pending.PS.EndInvoke($pending.AsyncResult)
        if ($out -and $out.Count -gt 0) { $json = [string]$out[0] }
    } finally {
        try { $pending.PS.Dispose() } catch { }
        try { $pending.RS.Close(); $pending.RS.Dispose() } catch { }
        $searchBtn.Enabled = $true; $searchBtn.Invalidate()
    }

    if (-not $json) { $script:searchInFlight = $false; return }
    $resp = $null
    try { $resp = $json | ConvertFrom-Json } catch { }
    if (-not $resp) { $script:searchInFlight = $false; return }

    $stations = @($resp)
    if ($stations.Count -eq 0) {
        $script:searchHasMore  = $false
        $script:searchInFlight = $false
        return
    }

    $wasAtTop = ($listHost.AutoScrollPosition.Y -eq 0)
    $favIds   = $script:favStations | ForEach-Object { $_.Id }
    $listHost.SuspendLayout()
    foreach ($s in $stations) {
        $st = ConvertTo-Station $s ($favIds -contains $s.stationuuid)
        [void]$script:allStations.Add($st)
        $card = New-StationCardControl -station $st
        $idx  = $script:searchCards.Count
        [void]$script:searchCards.Add($card)
        $listHost.Controls.Add($card)
        Set-CardPosition -hostPanel $listHost -card $card -index $idx
    }
    $listHost.ResumeLayout()

    $script:searchOffset += $stations.Count
    if ($stations.Count -lt $script:searchLimit) { $script:searchHasMore = $false }
    Update-ScrollSize -hostPanel $listHost -cards $script:searchCards
    if ($wasAtTop) { $listHost.AutoScrollPosition = New-Object System.Drawing.Point(0, 0) }
    $script:searchInFlight = $false
}

function Refresh-FavListBox {
    Clear-Host-Panel -hostPanel $favHost -cards $script:favCards
    $favHost.SuspendLayout()
    foreach ($s in $script:favStations) {
        $card = New-StationCardControl -station $s
        $idx  = $script:favCards.Count
        [void]$script:favCards.Add($card)
        $favHost.Controls.Add($card)
        Set-CardPosition -hostPanel $favHost -card $card -index $idx
    }
    $favHost.ResumeLayout()
    Update-ScrollSize -hostPanel $favHost -cards $script:favCards
}

$listHost.add_Resize({ Layout-Cards -hostPanel $listHost -cards $script:searchCards })
$favHost.add_Resize({ Layout-Cards -hostPanel $favHost -cards $script:favCards })

function Scroll-ActivePanel {
    param([int]$notches)
    $target = if ($tabs.SelectedIndex -eq 0) { $listHost } else { $favHost }
    if (-not $target) { return }
    $cur = -$target.AutoScrollPosition.Y
    $max = [Math]::Max(0, $target.AutoScrollMinSize.Height - $target.ClientSize.Height)
    $new = [Math]::Min($max, [Math]::Max(0, $cur - ($notches * 60)))
    $target.AutoScrollPosition = New-Object System.Drawing.Point(0, $new)
}

$form.add_MouseWheel({ param($s, $e) Scroll-ActivePanel -notches ([int]($e.Delta / 120)) })
$listHost.add_MouseWheel({ param($s, $e) Scroll-ActivePanel -notches ([int]($e.Delta / 120)) })
$favHost.add_MouseWheel({ param($s, $e) Scroll-ActivePanel -notches ([int]($e.Delta / 120)) })

# =========================================================
# Async ICY Metadata Fetcher (Non-blocking Runspace)
# =========================================================
function Start-AsyncIcyFetch {
    param([string]$Url)
    if ($script:icyPending -or -not $Url) { return }
    try {
        $rs = [System.Management.Automation.Runspaces.RunspaceFactory]::CreateRunspace()
        $rs.ApartmentState = 'MTA'
        $rs.Open()
        $ps = [System.Management.Automation.PowerShell]::Create()
        $ps.Runspace = $rs
        [void]$ps.AddScript({
            param($StreamUrl)
            try {
                $req = New-Object System.Net.Http.HttpRequestMessage([System.Net.Http.HttpMethod]::Get, $StreamUrl)
                $req.Headers.TryAddWithoutValidation('Icy-MetaData', '1') | Out-Null
                $req.Headers.TryAddWithoutValidation('User-Agent', 'PowerShellRadio/1.0') | Out-Null
                $hc = New-Object System.Net.Http.HttpClient
                $hc.Timeout = [TimeSpan]::FromMilliseconds(3000)
                $resp = $hc.SendAsync($req, [System.Net.Http.HttpCompletionOption]::ResponseHeadersRead).GetAwaiter().GetResult()
                if (-not $resp.IsSuccessStatusCode) { $resp.Dispose(); $hc.Dispose(); $req.Dispose(); return $null }

                $metaInt = 0; $v = $null
                if ($resp.Headers.TryGetValues('icy-metaint', [ref]$v)) { [void][int]::TryParse((@($v)[0]), [ref]$metaInt) }
                elseif ($resp.Content.Headers.TryGetValues('icy-metaint', [ref]$v)) { [void][int]::TryParse((@($v)[0]), [ref]$metaInt) }
                if ($metaInt -le 0) { $resp.Dispose(); $hc.Dispose(); $req.Dispose(); return $null }

                $stream = $resp.Content.ReadAsStreamAsync().GetAwaiter().GetResult()
                $buf = New-Object byte[] $metaInt
                $read = 0
                while ($read -lt $metaInt) {
                    $n = $stream.Read($buf, $read, $metaInt - $read)
                    if ($n -le 0) { break }
                    $read += $n
                }
                if ($read -lt $metaInt) { $stream.Dispose(); $resp.Dispose(); $hc.Dispose(); $req.Dispose(); return $null }

                $lenByte = $stream.ReadByte()
                $metaLen = if ($lenByte -gt 0) { $lenByte * 16 } else { 0 }
                if ($metaLen -le 0) { $stream.Dispose(); $resp.Dispose(); $hc.Dispose(); $req.Dispose(); return $null }

                $metaBuf = New-Object byte[] $metaLen
                $metaRead = 0
                while ($metaRead -lt $metaLen) {
                    $n = $stream.Read($metaBuf, $metaRead, $metaLen - $metaRead)
                    if ($n -le 0) { break }
                    $metaRead += $n
                }
                $metaStr = [System.Text.Encoding]::UTF8.GetString($metaBuf, 0, $metaRead).TrimEnd([char]0)
                $stream.Dispose(); $resp.Dispose(); $hc.Dispose(); $req.Dispose()

                $m = [regex]::Match($metaStr, "StreamTitle='([^']*)'")
                if (-not $m.Success) { return $null }
                $raw = $m.Groups[1].Value.Trim()
                if ($raw.EndsWith('-')) { $raw = $raw.Substring(0, $raw.Length - 1).Trim() }
                return $raw
            } catch { return $null }
        }).AddArgument($Url)

        $script:icyPending = [PSCustomObject]@{ PS = $ps; RS = $rs; AsyncResult = $ps.BeginInvoke() }
    } catch { }
}

function Poll-AsyncIcyFetch {
    if (-not $script:icyPending -or -not $script:icyPending.AsyncResult.IsCompleted) { return }
    $pending = $script:icyPending
    $script:icyPending = $null
    $title = $null
    try {
        $out = $pending.PS.EndInvoke($pending.AsyncResult)
        if ($out -and $out.Count -gt 0) { $title = [string]$out[0] }
    } finally {
        try { $pending.PS.Dispose() } catch { }
        try { $pending.RS.Close(); $pending.RS.Dispose() } catch { }
    }
    if ($title) { Update-NowPlaying -Title $title }
}

# =========================================================
# Data Loading, Playback & Timers
# =========================================================
function Load-Countries {
    $countryCombo.Items.Clear()
    [void]$countryCombo.Items.Add('(All countries)')
    $src = $null
    if (Test-Path $countriesPath) {
        try { $src = Get-Content $countriesPath -Raw -Encoding UTF8 | ConvertFrom-Json } catch { }
    }
    if (-not $src) {
        $src = Invoke-RadioApi 'https://de1.api.radio-browser.info/json/countries'
        if ($src) {
            $src = $src | Select-Object iso_3166_1, stationcount
            $src | ConvertTo-Json | Set-Content $countriesPath -Encoding UTF8
        }
    }
    if (-not $src) { return }
    $items = foreach ($c in $src) {
        $code  = if ($c.iso_3166_1) { $c.iso_3166_1 } else { $c.Name }
        $count = if ($null -ne $c.stationcount) { [int]$c.stationcount } else { [int]$c.Count }
        [PSCustomObject]@{ Code = $code; Count = $count }
    }
    foreach ($it in ($items | Sort-Object Count -Descending)) {
        [void]$countryCombo.Items.Add([PSCustomObject]@{
            Name  = $it.Code
            Label = "$(Get-CountryName $it.Code) ($($it.Count))"
            Count = $it.Count
        })
    }
    $countryCombo.DisplayMember = 'Label'
}

function Load-Tags {
    $tagCombo.Items.Clear()
    [void]$tagCombo.Items.Add('')
    $resp = Invoke-RadioApi 'https://de1.api.radio-browser.info/json/tags?order=stationcount&reverse=true&limit=200'
    if ($resp) {
        $names = foreach ($t in $resp) { [void]$tagCombo.Items.Add($t.name); $t.name }
        $names | ConvertTo-Json | Set-Content $tagsPath -Encoding UTF8
    }
}

function Get-DefaultStations {
    $script:allStations.Clear(); $script:selectedCard = $null
    Clear-Host-Panel -hostPanel $listHost -cards $script:searchCards
    $script:searchOffset = 0; $script:searchHasMore = $true; $script:searchInFlight = $false
    $script:searchQuery  = 'https://de1.api.radio-browser.info/json/stations/topvote'
    Start-AsyncLoad-MoreStations
}

function Do-Search {
    $script:allStations.Clear(); $script:selectedCard = $null
    Clear-Host-Panel -hostPanel $listHost -cards $script:searchCards
    $script:searchOffset = 0; $script:searchHasMore = $true; $script:searchInFlight = $false

    $name = $nameBox.Text.Trim()
    $tag  = if ($tagCombo.Text) { $tagCombo.Text.Trim() } else { '' }
    $country = if ($countryCombo.SelectedItem -is [PSCustomObject]) { $countryCombo.SelectedItem.Name } else { '' }

    $params = @()
    if ($name) { $params += "name=" + [uri]::EscapeDataString($name) }
    if ($tag) {
        $params += "tag=" + [uri]::EscapeDataString($tag)
        if ($tagCombo.SelectedIndex -gt 0) { $params += 'tagExact=true' }
    }
    if ($country) { $params += "countrycode=" + [uri]::EscapeDataString($country) }
    $params += 'hidebroken=true'; $params += 'order=votes'; $params += 'reverse=true'

    $script:searchQuery = "https://de1.api.radio-browser.info/json/stations/search?" + ($params -join '&')
    Start-AsyncLoad-MoreStations
}

function Set-CurrentStation {
    param($station)
    $script:currentStation = $station
    if ($station) {
        $nowPlayingLabel.Text = $station.Name
        $playBtn.Enabled = $true; $favBtn.Enabled = $true; $youtubeBtn.Enabled = [bool]$station.Name
        $favIds = $script:favStations | ForEach-Object { $_.Id }
        $favBtn.Text = if ($favIds -contains $station.Id) { '[-] Unfav' } else { '[+] Fav' }
    } else {
        $nowPlayingLabel.Text = 'No station selected'
        $playBtn.Enabled = $false; $favBtn.Enabled = $false; $youtubeBtn.Enabled = $false
    }
    $playBtn.Invalidate(); $favBtn.Invalidate(); $youtubeBtn.Invalidate()
}

function Start-Playback {
    if (-not $script:currentStation) { return }
    if (-not (Test-CodecSupported $script:currentStation.Codec)) {
        [System.Windows.Forms.MessageBox]::Show("WMP does not support codec '$($script:currentStation.Codec)'.", 'Unsupported codec', 'OK', 'Warning') | Out-Null
        return
    }
    try {
        $script:nowPlaying = $null
        $wmp.URL = $script:currentStation.Url
        $wmp.controls.play()
        $playBtn.Text = 'Stop'; $playBtn.Invalidate()
        $script:icyKickRestart = $true
    } catch { Write-Log "Playback error: $($_.Exception.Message)" 'ERROR' }
}

function Stop-Playback {
    try { $wmp.controls.stop() } catch { }
    $playBtn.Text = '> Play'; $playBtn.Invalidate()
    $script:nowPlaying = $null
}

function Toggle-Favorite {
    if (-not $script:currentStation) { return }
    $favIds = $script:favStations | ForEach-Object { $_.Id }
    if ($favIds -contains $script:currentStation.Id) {
        foreach ($x in @($script:favStations | Where-Object { $_.Id -eq $script:currentStation.Id })) { [void]$script:favStations.Remove($x) }
        $script:currentStation.IsFavorite = $false; $favBtn.Text = '[+] Fav'
    } else {
        $script:currentStation.IsFavorite = $true; [void]$script:favStations.Add($script:currentStation); $favBtn.Text = '[-] Unfav'
    }
    $favBtn.Invalidate()
    if ($script:selectedCard) { $script:selectedCard.Invalidate() }
    Save-Favorites; Refresh-FavListBox
}

function Search-YouTube {
    $query = if ($script:nowPlaying) { $script:nowPlaying } elseif ($script:currentStation) { $script:currentStation.Name } else { '' }
    if ($query) { Start-Process ('https://www.youtube.com/results?search_query=' + [uri]::EscapeDataString($query)) }
}

function Update-NowPlaying {
    param([string]$Title)
    if (-not $Title -or $Title -eq $script:nowPlaying) { return }
    $script:nowPlaying = $Title
    $stationName = if ($script:currentStation) { $script:currentStation.Name } else { '' }
    $nowPlayingLabel.Text = if ($stationName) { "$stationName  -  $Title" } else { $Title }
    $youtubeBtn.Enabled = $true; $youtubeBtn.Invalidate()
}

$searchBtn.add_Click({ Do-Search })
$nameBox.add_KeyDown({ if ($_.KeyCode -eq 'Enter') { Do-Search } })
$tagCombo.add_KeyDown({ if ($_.KeyCode -eq 'Enter') { Do-Search } })
$playBtn.add_Click({ if ($wmp.playState -eq $script:WMPS_PLAYING) { Stop-Playback } else { Start-Playback } })
$favBtn.add_Click({ Toggle-Favorite })
$youtubeBtn.add_Click({ Search-YouTube })
$volumeSlider.add_Scroll({ $wmp.settings.volume = $volumeSlider.Value })

$mainTimer = New-Object System.Windows.Forms.Timer
$mainTimer.Interval = 250
$mainTimer.add_Tick({
    try {
        Poll-AsyncLoad
        Poll-AsyncIcyFetch

        if ($script:searchHasMore -and -not $script:searchInFlight -and $script:searchQuery -and $tabs.SelectedIndex -eq 0) {
            if ((-$listHost.AutoScrollPosition.Y + $listHost.ClientSize.Height + 300) -ge $listHost.AutoScrollMinSize.Height) {
                Start-AsyncLoad-MoreStations
            }
        }

        if ($script:iconQueue.Count -gt 0) {
            $entry = $script:iconQueue.Dequeue()
            if ($entry -and -not $entry.Card.IsDisposed) {
                $img = Get-CachedImage -Url $entry.Station.ImageUrl
                if ($img -and -not $entry.Card.IsDisposed) { $entry.Card.IconImage = $img; $entry.Card.Invalidate() }
            }
        }

        $isPlayingNow = ($wmp.playState -eq $script:WMPS_PLAYING)
        $targetText = if ($isPlayingNow) { 'Stop' } else { '> Play' }
        if ($playBtn.Text -ne $targetText) { $playBtn.Text = $targetText; $playBtn.Invalidate() }

        if ($isPlayingNow -and $script:currentStation -and -not $script:icyPending -and (Test-CodecSupported $script:currentStation.Codec)) {
            if ($script:icyKickRestart) {
                $script:icyKickRestart = $false
                $script:icyInitialDelay = 12
            }
            if ($script:icyInitialDelay -gt 0) {
                $script:icyInitialDelay--
                if ($script:icyInitialDelay -eq 0) { Start-AsyncIcyFetch -Url $script:currentStation.Url }
            } else {
                $script:icyTickCounter++
                if ($script:icyTickCounter -ge 60) {
                    $script:icyTickCounter = 0
                    Start-AsyncIcyFetch -Url $script:currentStation.Url
                }
            }
        }
    } catch { }
})
$mainTimer.Start()

$form.add_FormClosing({
    $mainTimer.Stop()
    $mainTimer.Dispose()
    Save-WindowSettings -Form $form
    Save-Favorites
    try { $wmp.controls.stop() } catch { }
    try { [System.Runtime.InteropServices.Marshal]::ReleaseComObject($wmp) | Out-Null } catch { }
    try { $script:httpClient.Dispose() } catch { }
    foreach ($p in @($script:asyncPending, $script:icyPending)) {
        if ($p) {
            try { $p.PS.Stop(); $p.PS.Dispose() } catch { }
            try { $p.RS.Close(); $p.RS.Dispose() } catch { }
        }
    }
    foreach ($img in $script:imgCache.Values) {
        if ($img) { try { $img.Dispose() } catch { } }
    }
})

Load-Favorites
Refresh-FavListBox
[void][System.Windows.Forms.Application]::DoEvents()

$form.Add_Shown({
    Load-Countries
    Load-Tags
    Get-DefaultStations
})

[void]$form.ShowDialog()
