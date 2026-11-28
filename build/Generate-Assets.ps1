# Generates the MSIX visual assets with System.Drawing. No external tooling required.
Add-Type -AssemblyName System.Drawing

$root = Split-Path $PSScriptRoot -Parent
$assets = Join-Path $root 'packaging\Assets'
New-Item -ItemType Directory -Force -Path $assets | Out-Null

function New-RoundedPath([System.Drawing.RectangleF]$rect, [float]$radius) {
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $diameter = $radius * 2
    $arc = New-Object System.Drawing.RectangleF($rect.X, $rect.Y, $diameter, $diameter)
    $path.AddArc($arc, 180, 90)
    $arc.X = $rect.Right - $diameter
    $path.AddArc($arc, 270, 90)
    $arc.Y = $rect.Bottom - $diameter
    $path.AddArc($arc, 0, 90)
    $arc.X = $rect.X
    $path.AddArc($arc, 90, 90)
    $path.CloseFigure()
    return $path
}

function Draw-Microphone([System.Drawing.Graphics]$graphics, [float]$cx, [float]$cy, [float]$unit) {
    $pen = New-Object System.Drawing.Pen([System.Drawing.Color]::White, (2.4 * $unit))
    $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round

    $capsule = New-Object System.Drawing.RectangleF(($cx - 3.6 * $unit), ($cy - 8.6 * $unit), (7.2 * $unit), (11.2 * $unit))
    $path = New-RoundedPath $capsule (3.6 * $unit)
    $graphics.DrawPath($pen, $path)
    $path.Dispose()

    $arcRect = New-Object System.Drawing.RectangleF(($cx - 6.8 * $unit), ($cy - 2.6 * $unit), (13.6 * $unit), (10.4 * $unit))
    $graphics.DrawArc($pen, $arcRect, 0, 180)
    $graphics.DrawLine($pen, $cx, ($cy + 7.8 * $unit), $cx, ($cy + 11.2 * $unit))
    $graphics.DrawLine($pen, ($cx - 3.6 * $unit), ($cy + 11.4 * $unit), ($cx + 3.6 * $unit), ($cy + 11.4 * $unit))

    $pen.Dispose()
}

function New-Logo([int]$width, [int]$height, [string]$name, [switch]$Wide) {
    $bitmap = New-Object System.Drawing.Bitmap($width, $height)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $graphics.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAlias
    $graphics.Clear([System.Drawing.Color]::Transparent)

    $background = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(30, 33, 42))
    if ($Wide) {
        $rect = New-Object System.Drawing.RectangleF(0, 0, $width, $height)
        $path = New-RoundedPath $rect ([Math]::Min($height, $width) * 0.16)
        $graphics.FillPath($background, $path)
        $path.Dispose()

        $unit = $height / 42.0
        Draw-Microphone $graphics ($height * 0.42) ($height * 0.5) $unit

        $font = New-Object System.Drawing.Font('Segoe UI', ($height * 0.22), [System.Drawing.FontStyle]::Bold)
        $textBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White)
        $format = New-Object System.Drawing.StringFormat
        $format.LineAlignment = [System.Drawing.StringAlignment]::Center
        $graphics.DrawString('VoiceFlow', $font, $textBrush, ($height * 0.78), ($height * 0.5), $format)
        $format.Dispose(); $font.Dispose(); $textBrush.Dispose()
    }
    else {
        $graphics.FillEllipse($background, 0, 0, ($width - 1), ($height - 1))
        Draw-Microphone $graphics ($width / 2.0) ($height / 2.0) ($width / 32.0)
    }

    $background.Dispose()
    $graphics.Dispose()

    $pathOut = Join-Path $assets $name
    $bitmap.Save($pathOut, [System.Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()
    Write-Host "Wrote $pathOut"
}

New-Logo 44 44 'Square44x44Logo.png'
New-Logo 71 71 'Square71x71Logo.png'
New-Logo 150 150 'Square150x150Logo.png'
New-Logo 310 310 'Square310x310Logo.png'
New-Logo 50 50 'StoreLogo.png'
New-Logo 310 150 'Wide310x150Logo.png' -Wide
