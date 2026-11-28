# Builds VoiceFlow and runs the automated test suite.
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',
    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$dotnet = if (Test-Path (Join-Path $env:USERPROFILE '.dotnet\dotnet.exe')) {
    Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
} else {
    'dotnet'
}

Push-Location $root
try {
    Write-Host "Building VoiceFlow.sln ($Configuration)..." -ForegroundColor Cyan
    & $dotnet build 'VoiceFlow.sln' -c $Configuration --nologo
    if ($LASTEXITCODE -ne 0) { throw "Build failed with exit code $LASTEXITCODE." }

    if (-not $SkipTests) {
        Write-Host 'Running tests...' -ForegroundColor Cyan
        & $dotnet test 'VoiceFlow.sln' -c $Configuration --no-build --nologo
        if ($LASTEXITCODE -ne 0) { throw "Tests failed with exit code $LASTEXITCODE." }
    }

    Write-Host 'Build complete.' -ForegroundColor Green
} finally {
    Pop-Location
}
