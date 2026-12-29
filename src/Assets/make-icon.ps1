# Draws app.ico: a person stepping out through an open doorway. Usage: make-icon.ps1 [-Preview <png>]
# The tile is neutral slate on purpose: the accent colour in the app always means "this client".
param([string]$Out = (Join-Path $PSScriptRoot 'app.ico'), [string]$Preview)
Add-Type -AssemblyName System.Drawing

function New-RoundRect([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return , $p
}

function New-Mark([int]$size) {
    # Drawn on a 32-unit grid at 8x, then scaled down, so small sizes stay clean.
    $k = 8
    $big = New-Object System.Drawing.Bitmap ($size * $k), ($size * $k), ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($big)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.ScaleTransform($size * $k / 32.0, $size * $k / 32.0)
$small = $size -le 24

    # Small sizes fill the whole canvas and sit on whole pixels; larger ones get a hair of breathing room.
    $tile = if ($small) { New-RoundRect 0 0 32 32 7 } else { New-RoundRect 1 1 30 30 7 }
    $fill = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.PointF 0, -1), (New-Object System.Drawing.PointF 0, 33), ([System.Drawing.Color]::FromArgb(255, 66, 88, 110)), ([System.Drawing.Color]::FromArgb(255, 36, 50, 66))
    $g.FillPath($fill, $tile)

    # Doorway: a frame that is open on the right
    $stroke = if ($small) { 4 } else { 3 }
    $l = if ($small) { 6 } else { 7 }
    $r = 3
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 141, 166, 189)), $stroke
    $pen.StartCap = 'Flat'; $pen.EndCap = 'Flat'; $pen.LineJoin = 'Round'
    $door = New-Object System.Drawing.Drawing2D.GraphicsPath
    $door.AddLine(15, 8, ($l + $r), 8)
    $door.AddArc($l, 8, ($r * 2), ($r * 2), 270, -90)
    $door.AddLine($l, (8 + $r), $l, (24 - $r))
    $door.AddArc($l, (24 - $r * 2), ($r * 2), ($r * 2), 180, -90)
    $door.AddLine(($l + $r), 24, 15, 24)
    $g.DrawPath($pen, $door)

    # Person, stepping out: a gap in the tile colour separates them from the frame
    $person = New-Object System.Drawing.Drawing2D.GraphicsPath
    $person.FillMode = 'Winding'
    $person.AddEllipse(16, 6, 8, 8)
    $body = New-Object System.Drawing.Drawing2D.GraphicsPath
    $body.AddArc(12, 16, 16, 16, 180, 180)
    $body.AddArc(26, 24, 2, 2, 0, 90)
    $body.AddArc(12, 24, 2, 2, 90, 90)
    $body.CloseFigure()
    $person.AddPath($body, $false)
    $gap = New-Object System.Drawing.Pen $fill, 4
    $gap.LineJoin = 'Round'
    $g.DrawPath($gap, $person)
    $g.FillPath([System.Drawing.Brushes]::White, $person)
    $g.Dispose()

    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $s = [System.Drawing.Graphics]::FromImage($bmp)
    $s.InterpolationMode = 'HighQualityBicubic'
    $s.PixelOffsetMode = 'HighQuality'
    $s.CompositingMode = 'SourceCopy'
    $s.DrawImage($big, (New-Object System.Drawing.Rectangle 0, 0, $size, $size), 0, 0, $big.Width, $big.Height, [System.Drawing.GraphicsUnit]::Pixel)
    $s.Dispose(); $big.Dispose()
    return $bmp
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$images = foreach ($n in $sizes) {
    $b = New-Mark $n
    $ms = New-Object System.IO.MemoryStream
    $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    [pscustomobject]@{ Size = $n; Png = $ms.ToArray(); Bitmap = $b }
}

# 256 is stored as PNG; smaller sizes as 32-bit BMP, which every Windows icon reader accepts.
function Get-Dib($bmp) {
    $n = $bmp.Width
    $ms = New-Object System.IO.MemoryStream
    $w = New-Object System.IO.BinaryWriter $ms
    $w.Write([int]40); $w.Write([int]$n); $w.Write([int]($n * 2)); $w.Write([int16]1); $w.Write([int16]32)
    $w.Write([int]0); $w.Write([int]0); $w.Write([int]0); $w.Write([int]0); $w.Write([int]0); $w.Write([int]0)
    for ($y = $n - 1; $y -ge 0; $y--) { for ($x = 0; $x -lt $n; $x++) { $c = $bmp.GetPixel($x, $y); $w.Write([byte]$c.B); $w.Write([byte]$c.G); $w.Write([byte]$c.R); $w.Write([byte]$c.A) } }
    $stride = [math]::Floor(($n + 31) / 32) * 4
    $w.Write((New-Object byte[] ($stride * $n)))
    $w.Flush()
    return , $ms.ToArray()
}

$fs = [System.IO.File]::Create($Out)
$bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([int16]0); $bw.Write([int16]1); $bw.Write([int16]$images.Count)
$offset = 6 + 16 * $images.Count
$blobs = foreach ($i in $images) { , $(if ($i.Size -eq 256) { $i.Png } else { Get-Dib $i.Bitmap }) }
for ($i = 0; $i -lt $images.Count; $i++) {
    $n = $images[$i].Size
    $bw.Write([byte]($n % 256)); $bw.Write([byte]($n % 256)); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([int16]1); $bw.Write([int16]32); $bw.Write([int]$blobs[$i].Length); $bw.Write([int]$offset)
    $offset += $blobs[$i].Length
}
foreach ($b in $blobs) { $bw.Write([byte[]]$b) }
$bw.Close()

if ($Preview) {
    $sheet = New-Object System.Drawing.Bitmap 900, 620
    $g = [System.Drawing.Graphics]::FromImage($sheet)
    $g.InterpolationMode = 'NearestNeighbor'; $g.PixelOffsetMode = 'Half'
    $g.Clear([System.Drawing.Color]::FromArgb(243, 245, 247))
    $g.FillRectangle((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(28, 28, 30))), 0, 310, 900, 310)
    foreach ($row in 0, 310) {
        $x = 20
        foreach ($i in $images | Where-Object { $_.Size -in 16, 24, 32, 48 }) { $g.DrawImage($i.Bitmap, $x, $row + 20, $i.Size, $i.Size); $x += $i.Size + 20 }
        $x = 20
        foreach ($i in $images | Where-Object { $_.Size -in 16, 24, 32 }) { $z = [int](176 / $i.Size) * $i.Size; $g.DrawImage($i.Bitmap, $x, $row + 100, $z, $z); $x += $z + 16 }
        $g.DrawImage($images[-1].Bitmap, 620, $row + 26, 256, 256)
    }
    $g.Dispose(); $sheet.Save($Preview); $sheet.Dispose()
}
'{0}  {1:N0} KB' -f $Out, ((Get-Item -LiteralPath $Out).Length / 1KB)
