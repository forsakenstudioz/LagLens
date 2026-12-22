# Generates assets\LagLens.ico (multi-size, PNG frames) and assets\icon-256.png.
# Run with Windows PowerShell 5.1:  powershell -ExecutionPolicy Bypass -File tools\make-icon.ps1
Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$assets = Join-Path $root 'assets'
New-Item -ItemType Directory -Force $assets | Out-Null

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

function Draw-Icon([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)
    $k = $s / 256.0

    # Background tile
    $bg = New-RoundRect (6 * $k) (6 * $k) (244 * $k) (244 * $k) (58 * $k)
    $rect = New-Object System.Drawing.RectangleF 0, 0, $s, $s
    $c1 = [System.Drawing.Color]::FromArgb(255, 15, 23, 38)
    $c2 = [System.Drawing.Color]::FromArgb(255, 20, 46, 74)
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, $c1, $c2, 90
    $g.FillPath($brush, $bg)

    $cyan = [System.Drawing.Color]::FromArgb(255, 56, 208, 255)
    $minW = 1.6
    # Lens ring
    $ringW = [Math]::Max($minW, 20 * $k)
    $pen = New-Object System.Drawing.Pen $cyan, $ringW
    $cx = 112 * $k; $cy = 112 * $k; $rr = 70 * $k
    $g.DrawEllipse($pen, $cx - $rr, $cy - $rr, 2 * $rr, 2 * $rr)
    # Handle
    $hw = [Math]::Max($minW + 0.6, 30 * $k)
    $pen2 = New-Object System.Drawing.Pen $cyan, $hw
    $pen2.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen2.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $g.DrawLine($pen2, 170 * $k, 170 * $k, 218 * $k, 218 * $k)
    # Pulse line inside the lens
    $pw = [Math]::Max($minW, 13 * $k)
    $pen3 = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), $pw
    $pen3.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    $pen3.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen3.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $raw = @(@(60, 114), @(86, 114), @(99, 80), @(117, 148), @(131, 98), @(141, 114), @(164, 114))
    $pts = New-Object 'System.Drawing.PointF[]' $raw.Count
    for ($i = 0; $i -lt $raw.Count; $i++) { $pts[$i] = New-Object System.Drawing.PointF ($raw[$i][0] * $k), ($raw[$i][1] * $k) }
    $g.DrawLines($pen3, $pts)
    $g.Dispose()
    return $bmp
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$frames = @()
foreach ($s in $sizes) {
    $bmp = Draw-Icon $s
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    if ($s -eq 256) { $bmp.Save((Join-Path $assets 'icon-256.png'), [System.Drawing.Imaging.ImageFormat]::Png) }
    $bmp.Dispose()
    $frames += , @($s, $ms.ToArray())
}

$out = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter $out
$w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]$frames.Count)
$offset = 6 + 16 * $frames.Count
foreach ($f in $frames) {
    $s = $f[0]; $data = $f[1]
    $dim = if ($s -ge 256) { 0 } else { $s }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([UInt16]1); $w.Write([UInt16]32)
    $w.Write([UInt32]$data.Length); $w.Write([UInt32]$offset)
    $offset += $data.Length
}
foreach ($f in $frames) { $w.Write([byte[]]$f[1]) }
$w.Flush()
[System.IO.File]::WriteAllBytes((Join-Path $assets 'LagLens.ico'), $out.ToArray())
Write-Output ("Wrote " + (Join-Path $assets 'LagLens.ico') + " (" + $out.Length + " bytes)")
