# 프로그램 아이콘을 만든다. 기준은 design/STYLE_GUIDE.md의 '프로그램 아이콘'에 있다.
#   pwsh -File design/아이콘/make-icon.ps1
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$root = Split-Path (Split-Path $PSScriptRoot)
$source = [System.Drawing.Bitmap]::new((Join-Path $PSScriptRoot 'icon.png'))
$target = Join-Path $root 'src/app/SonyVoLTE.App/Assets/app.ico'

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256

function New-Picture([int]$size) {
    $picture = [System.Drawing.Bitmap]::new($size, $size, 'Format32bppArgb')
    $graphics = [System.Drawing.Graphics]::FromImage($picture)
    $graphics.InterpolationMode = 'HighQualityBicubic'
    $graphics.PixelOffsetMode = 'HighQuality'
    # 가장자리를 투명한 바깥과 섞지 않는다.
    $attributes = [System.Drawing.Imaging.ImageAttributes]::new()
    $attributes.SetWrapMode('TileFlipXY')
    $all = [System.Drawing.Rectangle]::new(0, 0, $size, $size)
    $graphics.DrawImage($source, $all, 0, 0, $source.Width, $source.Height, 'Pixel', $attributes)
    $graphics.Dispose()
    $picture
}

function Get-PngBytes($picture) {
    $stream = [System.IO.MemoryStream]::new()
    $picture.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
    , $stream.ToArray()
}

# 아이콘 안의 비트맵: 머리말, 아래 줄부터 적은 BGRA, 쓰지 않는 1비트 마스크(투명도는 알파가 정한다).
function Get-BitmapBytes($picture) {
    $size = $picture.Width
    $stream = [System.IO.MemoryStream]::new()
    $writer = [System.IO.BinaryWriter]::new($stream)
    $writer.Write([int]40); $writer.Write([int]$size); $writer.Write([int]($size * 2))
    $writer.Write([int16]1); $writer.Write([int16]32)
    foreach ($field in 1..6) { $writer.Write([int]0) }
    for ($y = $size - 1; $y -ge 0; $y--) {
        for ($x = 0; $x -lt $size; $x++) { $writer.Write($picture.GetPixel($x, $y).ToArgb()) }
    }
    $writer.Write([byte[]]::new([Math]::Ceiling($size / 32) * 4 * $size))
    , $stream.ToArray()
}

$entries = foreach ($size in $sizes) {
    $picture = New-Picture $size
    @{ Size = $size; Data = $size -ge 256 ? (Get-PngBytes $picture) : (Get-BitmapBytes $picture) }
}

$file = [System.IO.MemoryStream]::new()
$writer = [System.IO.BinaryWriter]::new($file)
$writer.Write([int16]0); $writer.Write([int16]1); $writer.Write([int16]$entries.Count)
$offset = 6 + 16 * $entries.Count
foreach ($entry in $entries) {
    $side = [byte]($entry.Size % 256)
    $writer.Write($side); $writer.Write($side); $writer.Write([int16]0)
    $writer.Write([int16]1); $writer.Write([int16]32)
    $writer.Write([int]$entry.Data.Length); $writer.Write([int]$offset)
    $offset += $entry.Data.Length
}
foreach ($entry in $entries) { $writer.Write([byte[]]$entry.Data) }
[System.IO.File]::WriteAllBytes($target, $file.ToArray())
"$target ($($entries.Size -join ', '))"
