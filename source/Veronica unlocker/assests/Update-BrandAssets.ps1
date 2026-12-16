$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

# Derive Windows assets from the original without changing logo.png.
$source = [System.Drawing.Bitmap]::new((Join-Path $PSScriptRoot 'logo.png'))
try {
    $left = $source.Width
    $top = $source.Height
    $right = -1
    $bottom = -1
    for ($y = 0; $y -lt $source.Height; $y++) {
        for ($x = 0; $x -lt $source.Width; $x++) {
            $pixel = $source.GetPixel($x, $y)
            if ($pixel.A -gt 0 -and [Math]::Max($pixel.R, [Math]::Max($pixel.G, $pixel.B)) -gt 24) {
                $left = [Math]::Min($left, $x)
                $top = [Math]::Min($top, $y)
                $right = [Math]::Max($right, $x)
                $bottom = [Math]::Max($bottom, $y)
            }
        }
    }
    if ($right -lt $left) { throw 'logo.png contains no visible artwork.' }

    $padding = 20
    $crop = [System.Drawing.Rectangle]::new($left, $top, $right - $left + 1, $bottom - $top + 1)
    $header = [System.Drawing.Bitmap]::new($crop.Width + 2 * $padding, $crop.Height + 2 * $padding)
    try {
        $graphics = [System.Drawing.Graphics]::FromImage($header)
        try {
            $graphics.Clear([System.Drawing.Color]::Black)
            $destination = [System.Drawing.Rectangle]::new($padding, $padding, $crop.Width, $crop.Height)
            $graphics.DrawImage($source, $destination, $crop, [System.Drawing.GraphicsUnit]::Pixel)
        }
        finally { $graphics.Dispose() }
        $header.Save((Join-Path $PSScriptRoot 'logo-header.png'), [System.Drawing.Imaging.ImageFormat]::Png)

        # PNG-backed ICO frames preserve quality at standard Windows/DPI sizes.
        $sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)
        $frames = @()
        foreach ($size in $sizes) {
            $bitmap = [System.Drawing.Bitmap]::new($size, $size)
            $buffer = [System.IO.MemoryStream]::new()
            try {
                $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
                try {
                    $graphics.Clear([System.Drawing.Color]::Black)
                    $graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
                    $graphics.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
                    $scale = [Math]::Min($size / $header.Width, $size / $header.Height)
                    $width = [Math]::Max(1, [int][Math]::Round($header.Width * $scale))
                    $height = [Math]::Max(1, [int][Math]::Round($header.Height * $scale))
                    $destination = [System.Drawing.Rectangle]::new([int](($size - $width) / 2), [int](($size - $height) / 2), $width, $height)
                    $graphics.DrawImage($header, $destination)
                }
                finally { $graphics.Dispose() }
                $bitmap.Save($buffer, [System.Drawing.Imaging.ImageFormat]::Png)
                $frames += ,($buffer.ToArray())
            }
            finally {
                $buffer.Dispose()
                $bitmap.Dispose()
            }
        }

        $file = [System.IO.File]::Create((Join-Path $PSScriptRoot 'logo.ico'))
        $writer = [System.IO.BinaryWriter]::new($file)
        try {
            $writer.Write([uint16]0)
            $writer.Write([uint16]1)
            $writer.Write([uint16]$sizes.Count)
            $offset = 6 + 16 * $sizes.Count
            for ($i = 0; $i -lt $sizes.Count; $i++) {
                $dimension = if ($sizes[$i] -eq 256) { 0 } else { $sizes[$i] }
                $writer.Write([byte]$dimension)
                $writer.Write([byte]$dimension)
                $writer.Write([byte]0)
                $writer.Write([byte]0)
                $writer.Write([uint16]1)
                $writer.Write([uint16]32)
                $writer.Write([uint32]$frames[$i].Length)
                $writer.Write([uint32]$offset)
                $offset += $frames[$i].Length
            }
            foreach ($frame in $frames) { $writer.Write([byte[]]$frame) }
        }
        finally { $writer.Dispose() }
    }
    finally { $header.Dispose() }
}
finally { $source.Dispose() }
Write-Output 'Updated logo-header.png and logo.ico from logo.png.'
