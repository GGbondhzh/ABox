# Regenerate the ABox application mark from vector paths. Run with Windows PowerShell.
param([string]$OutputPath = (Join-Path $PSScriptRoot 'ABox.ico'))
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase

function Add-BoxFace($Canvas, [string]$Path, [string]$Start, [string]$End, [double]$Angle) {
    $brush = [Windows.Media.LinearGradientBrush]::new(
        [Windows.Media.ColorConverter]::ConvertFromString($Start),
        [Windows.Media.ColorConverter]::ConvertFromString($End), $Angle)
    $Canvas.DrawGeometry($brush, $null, [Windows.Media.Geometry]::Parse($Path))
}

function New-BoxFrame([int]$Size) {
    $mark = [Windows.Media.DrawingVisual]::new()
    $drawing = $mark.RenderOpen()
    $scale = $Size / 256.0
    $drawing.PushTransform([Windows.Media.ScaleTransform]::new($scale, $scale))
    # Three rounded planes. The lid floats above the base with a transparent seam.
    Add-BoxFace $drawing 'M 21,94 Q 21,85 31,90 L 128,138 L 128,245 Q 121,245 113,241 L 34,201 Q 21,194 21,180 Z' '#31B9FF' '#1261E4' 65
    Add-BoxFace $drawing 'M 235,94 Q 235,85 225,90 L 127,138 L 127,245 Q 135,245 143,241 L 222,201 Q 235,194 235,180 Z' '#245FED' '#2433B5' 58
    Add-BoxFace $drawing 'M 117,13 Q 128,8 139,13 L 228,55 Q 246,64 228,73 L 139,117 Q 128,122 117,117 L 28,73 Q 10,64 28,55 Z' '#5DF7EE' '#00A2F0' 44
    if ($Size -ge 32) {
        Add-BoxFace $drawing 'M 27,57 L 117,14 Q 128,9 139,14 L 212,49 Q 148,24 129,25 Q 105,25 27,57 Z' '#CAFFFFFF' '#16C6FFFE' 28
        Add-BoxFace $drawing 'M 127,138 L 131,136 L 131,244 L 127,245 L 125,244 L 125,137 Z' '#9048E1FF' '#023DE1FF' 90
    }
    # Folded strip visually joins both planes without any type or glyph.
    Add-BoxFace $drawing 'M 55,102 L 74,111 L 74,145 Q 74,150 69,147 L 58,142 Q 55,140 55,136 Z' '#F1FFFF' '#8BDFFF' 96
    Add-BoxFace $drawing 'M 53,85 L 159,23 L 180,33 L 74,95 Z' '#3FD5FFFE' '#E9FFFFFF' 152
    $drawing.Pop()
    $drawing.Close()
    $bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new($Size,$Size,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($mark)
    $stream = [IO.MemoryStream]::new()
    if ($Size -eq 256) {
        $png = [Windows.Media.Imaging.PngBitmapEncoder]::new()
        $png.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
        $png.Save($stream)
    } else {
        # Small frames use bottom-up BGRA DIBs for Explorer and the tray.
        $image = [Windows.Media.Imaging.FormatConvertedBitmap]::new($bitmap,[Windows.Media.PixelFormats]::Bgra32,$null,0)
        $stride = $Size * 4
        $pixels = [byte[]]::new($Size * $stride)
        $image.CopyPixels($pixels,$stride,0)
        $dib = [IO.BinaryWriter]::new($stream)
        $dib.Write(40)
        $dib.Write($Size)
        $dib.Write([int]($Size * 2))
        $dib.Write([uint16]1)
        $dib.Write([uint16]32)
        $dib.Write([byte[]]::new(24))
        for ($row = $Size - 1; $row -ge 0; $row--) { $dib.Write($pixels,$row * $stride,$stride) }
        $dib.Write([byte[]]::new([int]([Math]::Ceiling($Size / 32.0) * 4 * $Size)))
        $dib.Flush()
        $dib.Dispose()
    }
    $result = $stream.ToArray()
    $stream.Dispose()
    return ,$result
}

$sizes = @(16,20,24,32,40,48,64,96,128,256)
$frames = foreach ($size in $sizes) { New-BoxFrame $size }
$writer = [IO.BinaryWriter]::new([IO.File]::Create($OutputPath))
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $dimension = [byte]($sizes[$i] % 256)
        $writer.Write($dimension)
        $writer.Write($dimension)
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([int]$frames[$i].Length)
        $writer.Write([int]$offset)
        $offset += $frames[$i].Length
    }
    foreach ($frame in $frames) { $writer.Write([byte[]]$frame) }
} finally {
    $writer.Dispose()
}
