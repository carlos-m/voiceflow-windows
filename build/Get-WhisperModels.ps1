# Downloads a local Whisper model for VoiceFlow's on-device engine.
# Models are data and are intentionally not committed to the repository.
param(
    [ValidateSet('base', 'small', 'medium')]
    [string]$Model = 'small'
)

$ErrorActionPreference = 'Stop'
$directory = Join-Path $env:LOCALAPPDATA 'VoiceFlow\models'
New-Item -ItemType Directory -Force -Path $directory | Out-Null

switch ($Model) {
    'medium' { $file = 'ggml-medium-q5_0.bin'; $expected = 539212467 }
    'small' { $file = 'ggml-small-q5_1.bin'; $expected = 190085487 }
    default { $file = 'ggml-base-q5_1.bin'; $expected = 59707625 }
}
$destination = Join-Path $directory $file

if ((Test-Path $destination) -and (Get-Item $destination).Length -eq $expected) {
    Write-Host "$file is already present ($([math]::Round($expected / 1MB)) MB)." -ForegroundColor Green
    return
}

$url = "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/$file"
Write-Host "Downloading $file (~$([math]::Round($expected / 1MB)) MB) to $directory..." -ForegroundColor Cyan
Invoke-WebRequest -Uri $url -OutFile $destination -UseBasicParsing -TimeoutSec 1800

if ((Get-Item $destination).Length -ne $expected) {
    throw "The downloaded model size does not match the expected size."
}

Write-Host "Whisper model ready: $destination" -ForegroundColor Green
Write-Host 'Whisper is the only speech engine. Restart the app if it is running.'
