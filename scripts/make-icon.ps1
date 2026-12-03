<#
    Draw PowerDial's icon and write it as a multi-size .ico.

        .\scripts\make-icon.ps1                      writes src\PowerDial\PowerDial.ico

    The icon is embedded in the exe (ApplicationIcon in PowerDial.csproj), which is what
    Explorer, a browser's download list, the taskbar and Start all read - an exe without
    one shows the blank generic-program icon. The app loads the same file at runtime for
    the window and the tray, so every place agrees.

    Every size is drawn on its own grid rather than scaled down from 256 px: a battery
    outline scaled to 16 px smears into a grey blob, drawn at 16 px it stays crisp.

    The colours are Theme.cs's: Sidebar for the tile, Edge for its rim, Save for the
    battery - green is "energy kept", which is the whole point of the app.
#>
param(
    [string]$Out = (Join-Path $PSScriptRoot "..\src\PowerDial\PowerDial.ico")
)
$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing

$tile  = [System.Drawing.Color]::FromArgb(0x14, 0x1A, 0x21)   # Theme.Sidebar
$rim   = [System.Drawing.Color]::FromArgb(0x2A, 0x32, 0x3E)   # Theme.Edge
$green = [System.Drawing.Color]::FromArgb(0x4F, 0xD6, 0xA9)   # Theme.Save

function New-RoundRect([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = 2 * $r
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

function Get-IconPng([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap($s, $s, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    # the tile: a rounded square, with a rim from 24 px up where it has room to show
    $tilePath = New-RoundRect 0 0 ($s - 1) ($s - 1) ([math]::Max(2, $s * 0.22))
    $g.FillPath((New-Object System.Drawing.SolidBrush($tile)), $tilePath)
    if ($s -ge 24) {
        $g.DrawPath((New-Object System.Drawing.Pen($rim, [math]::Max(1, $s / 48))), $tilePath)
    }

    # the battery, snapped to whole pixels so small sizes stay sharp
    $stroke = [math]::Max(1, [math]::Round($s * 0.075))
    $bx = [math]::Round($s * 0.17); $by = [math]::Round($s * 0.31)
    $bw = [math]::Round($s * 0.58); $bh = [math]::Round($s * 0.38)
    $half = $stroke / 2
    $bodyPath = New-RoundRect ($bx + $half) ($by + $half) ($bw - $stroke) ($bh - $stroke) ([math]::Max(1, $s * 0.06))
    $g.DrawPath((New-Object System.Drawing.Pen($green, $stroke)), $bodyPath)

    $brush = New-Object System.Drawing.SolidBrush($green)
    # terminal nub on the right
    $nw = [math]::Max(1, [math]::Round($s * 0.07)); $nh = [math]::Max(2, [math]::Round($bh * 0.42))
    $g.FillRectangle($brush, $bx + $bw, $by + [math]::Round(($bh - $nh) / 2), $nw, $nh)
    # charge, about two thirds full
    $gap = [math]::Max(1, [math]::Round($s * 0.05))
    $ix = $bx + $stroke + $gap; $iy = $by + $stroke + $gap
    $ih = $bh - 2 * ($stroke + $gap); $iw = [math]::Round(($bw - 2 * ($stroke + $gap)) * 0.66)
    if ($ih -ge 1 -and $iw -ge 1) { $g.FillRectangle($brush, $ix, $iy, $iw, $ih) }

    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    if ($s -ge 256) {
        # PNG at 256: what the shell expects there, and a tenth of the size.
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    } else {
        # A 32-bit DIB below that. PNG works in the shell at every size, but older
        # readers - including System.Drawing.Icon in .NET Framework - only accept PNG at
        # 256 and fail on a small PNG entry, so the small sizes use the classic format.
        $rect = New-Object System.Drawing.Rectangle(0, 0, $s, $s)
        $data = $bmp.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadOnly,
                              [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $pixels = New-Object byte[] ($data.Stride * $s)
        [System.Runtime.InteropServices.Marshal]::Copy($data.Scan0, $pixels, 0, $pixels.Length)
        $bmp.UnlockBits($data)
        $maskRow = [int]([math]::Ceiling($s / 32) * 4)
        $bw = New-Object System.IO.BinaryWriter($ms)
        $bw.Write([uint32]40); $bw.Write([int32]$s); $bw.Write([int32](2 * $s))   # height covers image + mask
        $bw.Write([uint16]1); $bw.Write([uint16]32); $bw.Write([uint32]0)
        $bw.Write([uint32]($s * $s * 4 + $maskRow * $s))
        $bw.Write([int32]0); $bw.Write([int32]0); $bw.Write([uint32]0); $bw.Write([uint32]0)
        for ($row = $s - 1; $row -ge 0; $row--) { $bw.Write($pixels, $row * $data.Stride, $s * 4) }   # bottom-up
        $bw.Write((New-Object byte[] ($maskRow * $s)))   # AND mask unused: alpha carries transparency
        $bw.Flush()
    }
    $bmp.Dispose()
    return ,$ms.ToArray()
}

# ICO container: classic 32-bit images up to 128 px, PNG at 256.
$sizes = 16, 20, 24, 32, 40, 48, 64, 96, 128, 256
$images = @(); foreach ($s in $sizes) { $images += ,(Get-IconPng $s) }

$buf = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter($buf)
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $len = $images[$i].Length
    $dim = if ($s -ge 256) { 0 } else { $s }      # 0 means 256 in an ICO directory
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$len); $w.Write([uint32]$offset)
    $offset += $len
}
foreach ($img in $images) { $w.Write($img) }
$w.Flush()
[System.IO.File]::WriteAllBytes((Resolve-Path (Split-Path $Out)).Path + "\" + (Split-Path $Out -Leaf), $buf.ToArray())
Write-Output ("wrote   : {0}  ({1} sizes, {2:N0} bytes)" -f $Out, $sizes.Count, $buf.Length)
