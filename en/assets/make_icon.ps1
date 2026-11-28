# Generates app.ico (RAM chip glyph). ASCII-only on purpose (Windows PowerShell 5.1 reads BOM-less files as ANSI).
Add-Type -AssemblyName System.Drawing
$here = Split-Path -Parent $MyInvocation.MyCommand.Path

function New-RoundPath([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

function Draw-Icon([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)
    # background tile
    $bg = New-RoundPath ($s * 0.03) ($s * 0.03) ($s * 0.94) ($s * 0.94) ($s * 0.2)
    $rect = New-Object System.Drawing.RectangleF 0, 0, $s, $s
    $br = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(34, 40, 56)), ([System.Drawing.Color]::FromArgb(13, 15, 21)), 90
    $g.FillPath($br, $bg)
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(70, 80, 100)), ([single]([Math]::Max(1, $s * 0.012)))
    $g.DrawPath($pen, $bg)
    # pins
    $pinBrush = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(205, 214, 228))
    for ($i = 0; $i -lt 5; $i++) {
        $x = $s * (0.255 + $i * 0.125)
        $g.FillRectangle($pinBrush, [single]$x, [single]($s * 0.15), [single]($s * 0.07), [single]($s * 0.13))
        $g.FillRectangle($pinBrush, [single]$x, [single]($s * 0.72), [single]($s * 0.07), [single]($s * 0.13))
    }
    # chip body
    $body = New-RoundPath ($s * 0.18) ($s * 0.25) ($s * 0.64) ($s * 0.50) ($s * 0.07)
    $brect = New-Object System.Drawing.RectangleF ($s * 0.18), ($s * 0.25), ($s * 0.64), ($s * 0.50)
    $bb = New-Object System.Drawing.Drawing2D.LinearGradientBrush $brect, ([System.Drawing.Color]::FromArgb(110, 180, 255)), ([System.Drawing.Color]::FromArgb(48, 112, 224)), 90
    $g.FillPath($bb, $body)
    # usage bars
    $bar = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(238, 246, 255))
    $dim = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(40, 12, 24, 52))
    $widths = @(0.46, 0.30, 0.38)
    for ($i = 0; $i -lt 3; $i++) {
        $y = $s * (0.335 + $i * 0.12)
        $full = New-RoundPath ($s * 0.27) $y ($s * 0.46) ($s * 0.06) ($s * 0.03)
        $g.FillPath($dim, $full)
        $part = New-RoundPath ($s * 0.27) $y ($s * $widths[$i]) ($s * 0.06) ($s * 0.03)
        $g.FillPath($bar, $part)
    }
    $g.Dispose()
    return $bmp
}

$sizes = @(256, 64, 48, 32, 24, 16)
$pngs = @()
foreach ($s in $sizes) {
    $bmp = Draw-Icon $s
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngs += , $ms.ToArray()
    $bmp.Dispose()
}

$out = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter $out
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]
    $dim = if ($s -ge 256) { 0 } else { $s }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $w.Write($p) }
$w.Flush()
[System.IO.File]::WriteAllBytes((Join-Path $here 'app.ico'), $out.ToArray())
Write-Host ("app.ico written: " + $out.Length + " bytes")
