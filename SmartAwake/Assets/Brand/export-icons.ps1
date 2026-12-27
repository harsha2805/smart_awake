param([ValidateSet('v1', 'v2', 'v3', 'v4')][string]$Version = 'v1')
# Format conversion only: preserve the generated artwork and its transparency.
Add-Type -AssemblyName System.Drawing
$sourcePath = Join-Path $PSScriptRoot "smart-awake-logo-$Version.png"
$source = [System.Drawing.Bitmap]::new($sourcePath)
$sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)
$frames = [System.Collections.Generic.List[byte[]]]::new()
try {
    foreach ($size in $sizes) {
        $bitmap = [System.Drawing.Bitmap]::new($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        $stream = [System.IO.MemoryStream]::new()
        try {
            $graphics.Clear([System.Drawing.Color]::Transparent)
            $graphics.CompositingMode = [System.Drawing.Drawing2D.CompositingMode]::SourceCopy
            $graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $graphics.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
            $graphics.DrawImage($source, [System.Drawing.Rectangle]::new(0, 0, $size, $size))
            $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
            $frames.Add($stream.ToArray())
            if ($size -eq 32) {
                [System.IO.File]::WriteAllBytes((Join-Path $PSScriptRoot "smart-awake-tray-$Version-32.png"), $stream.ToArray())
            }
        } finally {
            $stream.Dispose()
            $graphics.Dispose()
            $bitmap.Dispose()
        }
    }
    $outputPath = Join-Path $PSScriptRoot "smart-awake-$Version.ico"
    $output = [System.IO.File]::Create($outputPath)
    $writer = [System.IO.BinaryWriter]::new($output)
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
        foreach ($frame in $frames) { $writer.Write($frame) }
    } finally {
        $writer.Dispose()
    }
    # Verify that Windows can load the tray-sized frame from the ICO container.
    $icon = [System.Drawing.Icon]::new($outputPath, 16, 16)
    try { Write-Output "Validated Windows icon: $($icon.Width)x$($icon.Height), $($sizes.Count) frames" }
    finally { $icon.Dispose() }
} finally {
    $source.Dispose()
}
