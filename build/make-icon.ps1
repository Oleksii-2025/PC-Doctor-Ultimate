param(
    [string]$OutFile = (Join-Path $PSScriptRoot '..\src\PcDoctor.App\Assets\PcDoctorUltimate.ico'),
    [string]$PreviewDir
)
# Генерирует иконку PC Doctor Ultimate (ICO с размерами 16–256 px) из векторного рисунка:
# синий скруглённый квадрат, белое сердце, линия пульса. Мелкие размеры упрощены (без пульса).
# Запуск: powershell -NoProfile -ExecutionPolicy Bypass -File build\make-icon.ps1

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase

$sizes = 16, 20, 24, 32, 40, 48, 64, 256

function New-IconFrame([int]$size) {
    $s = $size / 256.0
    $visual = New-Object System.Windows.Media.DrawingVisual
    $dc = $visual.RenderOpen()
    $dc.PushTransform((New-Object System.Windows.Media.ScaleTransform($s, $s)))

    # Фон: скруглённый квадрат с лёгким вертикальным градиентом (цвета Fluent).
    $bg = New-Object System.Windows.Media.LinearGradientBrush(
        [System.Windows.Media.Color]::FromRgb(0x2B, 0x88, 0xD8),
        [System.Windows.Media.Color]::FromRgb(0x0F, 0x5C, 0xB0), 90.0)
    $inset = if ($size -le 24) { 0 } else { 8 }
    $radius = if ($size -le 24) { 40 } else { 52 }
    $side = 256 - 2 * $inset
    $dc.DrawRoundedRectangle($bg, $null, [System.Windows.Rect]::new($inset, $inset, $side, $side), $radius, $radius)

    # Сердце.
    $heart = [System.Windows.Media.Geometry]::Parse(
        'M128,206 C70,164 44,136 44,102 C44,74 66,54 92,54 C108,54 120,62 128,74 C136,62 148,54 164,54 C190,54 212,74 212,102 C212,136 186,164 128,206 Z')
    $dc.DrawGeometry([System.Windows.Media.Brushes]::White, $null, $heart)

    # Линия пульса — только там, где её можно различить.
    if ($size -ge 32) {
        $pulseBrush = New-Object System.Windows.Media.SolidColorBrush([System.Windows.Media.Color]::FromRgb(0x0F, 0x5C, 0xB0))
        $pen = New-Object System.Windows.Media.Pen($pulseBrush, 13)
        $pen.StartLineCap = 'Round'; $pen.EndLineCap = 'Round'; $pen.LineJoin = 'Round'
        $pulse = [System.Windows.Media.Geometry]::Parse('M66,122 L100,122 L114,96 L132,150 L148,110 L158,122 L190,122')
        $dc.DrawGeometry($null, $pen, $pulse)
    }

    $dc.Pop()
    $dc.Close()

    $bmp = New-Object System.Windows.Media.Imaging.RenderTargetBitmap($size, $size, 96, 96, [System.Windows.Media.PixelFormats]::Pbgra32)
    $bmp.Render($visual)
    $encoder = New-Object System.Windows.Media.Imaging.PngBitmapEncoder
    $encoder.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($bmp))
    $stream = New-Object System.IO.MemoryStream
    $encoder.Save($stream)
    return , $stream.ToArray()
}

$frames = foreach ($size in $sizes) { , (New-IconFrame $size) }

# Формат ICO: заголовок, каталог, затем PNG-изображения.
$out = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter($out)
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $dim = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$frames[$i].Length); $w.Write([uint32]$offset)
    $offset += $frames[$i].Length
}
foreach ($frame in $frames) { $w.Write($frame) }
$w.Flush()

$full = [System.IO.Path]::GetFullPath($OutFile)
[System.IO.Directory]::CreateDirectory([System.IO.Path]::GetDirectoryName($full)) | Out-Null
[System.IO.File]::WriteAllBytes($full, $out.ToArray())
"Icon written: $full ($($out.Length) bytes, sizes: $($sizes -join ', '))"

if ($PreviewDir) {
    [System.IO.Directory]::CreateDirectory($PreviewDir) | Out-Null
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        [System.IO.File]::WriteAllBytes((Join-Path $PreviewDir "icon-$($sizes[$i]).png"), $frames[$i])
    }
}
