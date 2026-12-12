# Draws MusicDeck's icon (a pink-to-purple tile with a white pair of notes) as icon-256.png + a multi-size icon.ico.
param([string]$Out = (Join-Path $PSScriptRoot '..\MusicDeck\Assets'))
Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'

function New-Frame([int]$s) {
  $bmp = New-Object System.Drawing.Bitmap $s, $s
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = 'AntiAlias'; $g.Clear([System.Drawing.Color]::Transparent)
  $f = $s / 256.0
  function RoundRect($x, $y, $w, $h, $r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $p.AddArc([float]$x, [float]$y, [float]($r * 2), [float]($r * 2), 180, 90)
    $p.AddArc([float]($x + $w - $r * 2), [float]$y, [float]($r * 2), [float]($r * 2), 270, 90)
    $p.AddArc([float]($x + $w - $r * 2), [float]($y + $h - $r * 2), [float]($r * 2), [float]($r * 2), 0, 90)
    $p.AddArc([float]$x, [float]($y + $h - $r * 2), [float]($r * 2), [float]($r * 2), 90, 90)
    $p.CloseFigure(); $p
  }
  # the tile: a pink-to-purple rounded square filling the icon
  $tile = RoundRect (8 * $f) (8 * $f) (240 * $f) (240 * $f) (52 * $f)
  $p0 = New-Object System.Drawing.PointF 0, 0
  $p1 = New-Object System.Drawing.PointF ([float](256 * $f)), ([float](256 * $f))
  $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush $p0, $p1, ([System.Drawing.Color]::FromArgb(255, 0xFF, 0x6A, 0x8E)), ([System.Drawing.Color]::FromArgb(255, 0x7B, 0x3F, 0xE4))
  $g.FillPath($grad, $tile)
  # a white pair of beamed notes
  $white = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::White)
  $stem = [float](14 * $f)
  $g.FillEllipse($white, [float](58 * $f), [float](160 * $f), [float](56 * $f), [float](42 * $f))
  $g.FillEllipse($white, [float](142 * $f), [float](142 * $f), [float](56 * $f), [float](42 * $f))
  $g.FillRectangle($white, [float](100 * $f), [float](70 * $f), $stem, [float](112 * $f))
  $g.FillRectangle($white, [float](184 * $f), [float](52 * $f), $stem, [float](112 * $f))
  $beam = New-Object System.Drawing.Drawing2D.GraphicsPath
  $beam.AddPolygon([System.Drawing.PointF[]]@((New-Object System.Drawing.PointF ([float](100 * $f)), ([float](62 * $f))), (New-Object System.Drawing.PointF ([float](198 * $f)), ([float](40 * $f))), (New-Object System.Drawing.PointF ([float](198 * $f)), ([float](72 * $f))), (New-Object System.Drawing.PointF ([float](100 * $f)), ([float](94 * $f)))))
  $g.FillPath($white, $beam)
  $g.Dispose(); $bmp
}

$big = New-Frame 256; $big.Save((Join-Path $Out 'icon-256.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = foreach ($s in $sizes) { $ms = New-Object IO.MemoryStream; (New-Frame $s).Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); ,$ms.ToArray() }
$fs = [IO.File]::Create((Join-Path $Out 'icon.ico')); $w = New-Object IO.BinaryWriter $fs
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
  $d = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
  $w.Write([byte]$d); $w.Write([byte]$d); $w.Write([byte]0); $w.Write([byte]0); $w.Write([uint16]1); $w.Write([uint16]32)
  $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$offset); $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $w.Write($p) }
$w.Close()
"icon written to $Out"
