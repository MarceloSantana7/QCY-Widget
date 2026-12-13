# Desenha widget.ico: bloco arredondado azul com o glifo de cancelamento (pessoa + arco).
param([string]$Out = "$PSScriptRoot\widget.ico")
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase

$person = [Windows.Media.Geometry]::Parse('M14,7.4 A4.1,4.1 0 1 1 13.99,7.4 Z M6.3,24.2 C6.3,19.6 9.6,17.5 14,17.5 C18.4,17.5 21.7,19.6 21.7,24.2 Z')
$arc    = [Windows.Media.Geometry]::Parse('M3.4,16.8 A10.9,10.9 0 1 1 24.6,16.8')

function New-Frame([int]$n) {
    $v  = New-Object Windows.Media.DrawingVisual
    $dc = $v.RenderOpen()
    $bg = New-Object Windows.Media.LinearGradientBrush ([Windows.Media.Color]::FromRgb(64,160,255)), ([Windows.Media.Color]::FromRgb(0,98,230)), 90
    $m  = if ($n -le 32) { 0 } else { $n * 0.05 }          # respiro nas versoes grandes
    $s  = $n - 2 * $m
    $dc.DrawRoundedRectangle($bg, $null, (New-Object Windows.Rect $m, $m, $s, $s), $s * 0.235, $s * 0.235)
    $k  = $s * $(if ($n -le 32) { 0.80 } else { 0.66 }) / 28 # glifo maior nas versoes pequenas
    $t  = New-Object Windows.Media.TransformGroup
    $t.Children.Add((New-Object Windows.Media.TranslateTransform -14, -13.8))
    $t.Children.Add((New-Object Windows.Media.ScaleTransform $k, $k))
    $t.Children.Add((New-Object Windows.Media.TranslateTransform ($n / 2), ($n / 2)))
    $dc.PushTransform($t)
    $white = [Windows.Media.Brushes]::White
    $pen = New-Object Windows.Media.Pen $white, 2.4
    $pen.StartLineCap = $pen.EndLineCap = 'Round'
    $dc.DrawGeometry($white, $null, $person)
    $dc.DrawGeometry($null, $pen, $arc)
    $dc.Pop(); $dc.Close()
    $bmp = New-Object Windows.Media.Imaging.RenderTargetBitmap $n, $n, 96, 96, ([Windows.Media.PixelFormats]::Pbgra32)
    $bmp.Render($v)
    $ms = New-Object IO.MemoryStream
    if ($n -ge 256) {
        $e = New-Object Windows.Media.Imaging.PngBitmapEncoder
        $e.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bmp)); $e.Save($ms)
    } else {
        # Quadros pequenos em DIB de 32 bits: e o formato que o System.Drawing.Icon le sem surpresas.
        $c = New-Object Windows.Media.Imaging.FormatConvertedBitmap $bmp, ([Windows.Media.PixelFormats]::Bgra32), $null, 0
        $px = New-Object byte[] ($n * $n * 4); $c.CopyPixels($px, $n * 4, 0)
        $w = New-Object IO.BinaryWriter $ms
        $w.Write([uint32]40); $w.Write([int]$n); $w.Write([int]($n * 2)); $w.Write([uint16]1); $w.Write([uint16]32)
        0..5 | ForEach-Object { $w.Write([uint32]0) }
        for ($y = $n - 1; $y -ge 0; $y--) { $w.Write($px, $y * $n * 4, $n * 4) }
        $w.Write((New-Object byte[] ([int][Math]::Ceiling($n / 32.0) * 4 * $n)))
    }
    , $ms.ToArray()
}

$sizes  = 16, 20, 24, 32, 40, 48, 64, 256
$frames = @{}; foreach ($n in $sizes) { $frames[$n] = New-Frame $n }
$w = New-Object IO.BinaryWriter ([IO.File]::Create($Out))
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
foreach ($n in $sizes) {
    $b = [byte]($n % 256)
    $w.Write($b); $w.Write($b); $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$frames[$n].Length); $w.Write([uint32]$offset)
    $offset += $frames[$n].Length
}
foreach ($n in $sizes) { $w.Write([byte[]]$frames[$n]) }
$w.Close()
