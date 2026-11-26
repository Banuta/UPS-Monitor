<#
.SYNOPSIS
  Generates the application icon (battery with a lightning bolt) as a multi-size .ico file.
  Output: src\UpsMonitor.Tray\app.ico (used by the programs and by the installer).
#>
param([string]$Out = (Join-Path (Split-Path -Parent $PSScriptRoot) 'src\UpsMonitor.Tray\app.ico'))
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function New-Frame([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)
    $s = $size / 256.0

    # rounded square background (dark blue)
    $r = New-Object System.Drawing.RectangleF (8 * $s), (8 * $s), (240 * $s), (240 * $s)
    $d = 56 * $s
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc($r.X, $r.Y, $d, $d, 180, 90); $path.AddArc($r.Right - $d, $r.Y, $d, $d, 270, 90)
    $path.AddArc($r.Right - $d, $r.Bottom - $d, $d, $d, 0, 90); $path.AddArc($r.X, $r.Bottom - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    $bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush $r, ([System.Drawing.Color]::FromArgb(0x23, 0x2F, 0x48)), ([System.Drawing.Color]::FromArgb(0x13, 0x1A, 0x29)), 90
    $g.FillPath($bg, $path)

    # battery body (white outline) with green charge
    $penW = [Math]::Max(1.5, 14 * $s)
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), $penW
    $g.DrawRectangle($pen, [float](46 * $s), [float](78 * $s), [float](150 * $s), [float](100 * $s))
    $tip = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::White)
    $g.FillRectangle($tip, [float](196 * $s), [float](106 * $s), [float](16 * $s), [float](44 * $s))
    $green = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(0x22, 0xC5, 0x5E))
    $g.FillRectangle($green, [float](62 * $s), [float](94 * $s), [float](118 * $s), [float](68 * $s))

    # lightning bolt
    $bolt = New-Object System.Drawing.Drawing2D.GraphicsPath
    $pts = @((132, 70), (94, 134), (122, 134), (108, 190), (154, 118), (126, 118), (140, 70)) | ForEach-Object { New-Object System.Drawing.PointF ($_[0] * $s), ($_[1] * $s) }
    $bolt.AddPolygon([System.Drawing.PointF[]]$pts)
    $g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(0xFA, 0xCC, 0x15))), $bolt)
    $g.DrawPath((New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(0x13, 0x1A, 0x29)), ([Math]::Max(1, 5 * $s))), $bolt)
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    if ($size -ge 256) {
        # 256 px frame as PNG (standard for large icons)
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    } else {
        # smaller frames as classic 32-bit DIB (BITMAPINFOHEADER + BGRA bottom-up + AND mask): read by every Windows component
        $bw = New-Object System.IO.BinaryWriter $ms
        $bw.Write([UInt32]40); $bw.Write([Int32]$size); $bw.Write([Int32]($size * 2)); $bw.Write([UInt16]1); $bw.Write([UInt16]32)
        $bw.Write([UInt32]0); $bw.Write([UInt32]0); $bw.Write([Int32]0); $bw.Write([Int32]0); $bw.Write([UInt32]0); $bw.Write([UInt32]0)
        for ($y = $size - 1; $y -ge 0; $y--) {
            for ($x = 0; $x -lt $size; $x++) {
                $c = $bmp.GetPixel($x, $y)
                $bw.Write([byte]$c.B); $bw.Write([byte]$c.G); $bw.Write([byte]$c.R); $bw.Write([byte]$c.A)
            }
        }
        $maskRow = [int]([Math]::Ceiling($size / 32.0) * 4)
        $bw.Write((New-Object byte[] ($maskRow * $size)))
        $bw.Flush()
    }
    $bmp.Dispose()
    return $ms.ToArray()
}

$sizes = 16, 24, 32, 48, 64, 128, 256
$frames = New-Object 'System.Collections.Generic.List[byte[]]'
foreach ($sz in $sizes) { $frames.Add([byte[]](New-Frame $sz)) }
$fs = [System.IO.File]::Create($Out)
$w = New-Object System.IO.BinaryWriter $fs
$w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $sz = $sizes[$i]; $data = $frames[$i]
    $w.Write([byte]($(if ($sz -ge 256) { 0 } else { $sz }))); $w.Write([byte]($(if ($sz -ge 256) { 0 } else { $sz })))
    $w.Write([byte]0); $w.Write([byte]0); $w.Write([UInt16]1); $w.Write([UInt16]32)
    $w.Write([UInt32]$data.Length); $w.Write([UInt32]$offset)
    $offset += $data.Length
}
foreach ($data in $frames) { $w.Write($data) }
$w.Close()
Write-Host "Pictogramă creată: $Out"
