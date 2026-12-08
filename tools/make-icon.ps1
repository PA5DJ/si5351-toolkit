# Draws the program icon (a square wave on a blue tile) and writes src\SI5351Toolkit\SI5351Toolkit.ico
# with PNG images of 16..256 px. Run again after changing the drawing.
Add-Type -AssemblyName System.Drawing
$out = Join-Path $PSScriptRoot '..\src\SI5351Toolkit\SI5351Toolkit.ico'
$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = foreach ($s in $sizes) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)
    $r = [single]($s * 0.18)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $w = [single]($s - 1)
    $path.AddArc(0, 0, 2 * $r, 2 * $r, 180, 90)
    $path.AddArc($w - 2 * $r, 0, 2 * $r, 2 * $r, 270, 90)
    $path.AddArc($w - 2 * $r, $w - 2 * $r, 2 * $r, 2 * $r, 0, 90)
    $path.AddArc(0, $w - 2 * $r, 2 * $r, 2 * $r, 90, 90)
    $path.CloseFigure()
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.Point 0, 0), (New-Object System.Drawing.Point 0, $s), ([System.Drawing.Color]::FromArgb(40, 110, 200)), ([System.Drawing.Color]::FromArgb(20, 55, 120))
    $g.FillPath($brush, $path)
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 200, 60)), ([single][Math]::Max(1.5, $s * 0.09))
    $pen.LineJoin = 'Round'
    $m = $s * 0.2; $top = $s * 0.3; $bot = $s * 0.7; $step = ($s - 2 * $m) / 4
    $pts = @()
    $x = $m
    for ($i = 0; $i -lt 4; $i++) {
        $y = if ($i % 2 -eq 0) { $bot } else { $top }
        $y2 = if ($i % 2 -eq 0) { $top } else { $bot }
        $pts += New-Object System.Drawing.PointF $x, $y
        $pts += New-Object System.Drawing.PointF $x, $y2
        $x += $step
        $pts += New-Object System.Drawing.PointF $x, $y2
    }
    $g.DrawLines($pen, [System.Drawing.PointF[]]$pts)
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    , $ms.ToArray()
}
$fs = [System.IO.File]::Create($out)
$bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $d = $pngs[$i]
    $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
    $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
    $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$d.Length); $bw.Write([uint32]$offset)
    $offset += $d.Length
}
foreach ($d in $pngs) { $bw.Write($d) }
$bw.Close()
Write-Host "Written: $out"
