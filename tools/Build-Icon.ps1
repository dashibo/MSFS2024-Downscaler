# Renders the DownScaler24K app icon (same artwork as design/DownScaler24K-icon.svg) into a multi-size .ico.
# Usage: powershell -File tools\Build-Icon.ps1 -Out src\DownScaler24K.App\Assets\DownScaler24K.ico
param([Parameter(Mandatory)][string]$Out)
Add-Type -AssemblyName System.Drawing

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

function New-Plane {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $p.AddBezier(50, 4, 54, 4, 56.5, 9, 56.5, 16)
    $pts = @(
        @(56.5,16), @(56.5,38), @(93,59), @(93,67), @(56.5,56), @(56.5,78), @(69,87), @(69,93), @(50,88),
        @(31,93), @(31,87), @(43.5,78), @(43.5,56), @(7,67), @(7,59), @(43.5,38), @(43.5,16)
    ) | ForEach-Object { New-Object System.Drawing.PointF ([single]$_[0]), ([single]$_[1]) }
    $p.AddLines([System.Drawing.PointF[]]$pts)
    $p.AddBezier(43.5, 16, 43.5, 9, 46, 4, 50, 4)
    $p.CloseFigure()
    $m = New-Object System.Drawing.Drawing2D.Matrix
    $m.Translate(164, 92); $m.Rotate(225); $m.Scale(0.96, 0.96); $m.Translate(-50, -50)
    $p.Transform($m)
    return $p
}

function Render([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'; $g.CompositingQuality = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)
    $g.ScaleTransform($size / 256.0, $size / 256.0)
    $shapes = @(
        @((New-RoundRect 8 8 240 240 54), '#0C2F52'),
        @((New-RoundRect 40 40 176 176 14), '#1767B8'),
        @((New-RoundRect 40 128 88 88 10), '#2F8EEA'),
        @((New-RoundRect 40 172 44 44 7), '#7CC6FF'),
        @((New-RoundRect 40 194 22 22 4), '#FFFFFF'),
        @((New-Plane), '#FFFFFF')
    )
    foreach ($s in $shapes) {
        $brush = New-Object System.Drawing.SolidBrush ([System.Drawing.ColorTranslator]::FromHtml($s[1]))
        $g.FillPath($brush, $s[0]); $brush.Dispose(); $s[0].Dispose()
    }
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
    return ,$ms.ToArray()
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$images = foreach ($s in $sizes) { ,(Render $s) }

$fs = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $dim = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
    $bw.Write([byte]$dim); $bw.Write([byte]$dim); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$images[$i].Length); $bw.Write([uint32]$offset)
    $offset += $images[$i].Length
}
foreach ($img in $images) { $bw.Write([byte[]]$img) }
$bw.Flush()
$dir = Split-Path -Parent $Out
if ($dir) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
[System.IO.File]::WriteAllBytes((Join-Path (Resolve-Path $dir) (Split-Path -Leaf $Out)), $fs.ToArray())
"Icon geschrieben: $Out ($($fs.Length) Bytes, Größen: $($sizes -join ', '))"
