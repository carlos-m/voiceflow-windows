# Registers the packaged (MSIX identity) build for development and launches it.
# Requires Windows Developer Mode, which is enabled on the verified machine.
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',
    [switch]$Uninstall
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

if ($Uninstall) {
    $package = Get-AppxPackage -Name 'VoiceFlow'
    if ($package) {
        Remove-AppxPackage $package.PackageFullName
        Write-Host "Removed $($package.PackageFullName)" -ForegroundColor Green
    } else {
        Write-Host 'VoiceFlow is not registered.' -ForegroundColor Yellow
    }
    return
}

& (Join-Path $PSScriptRoot 'Package.ps1') -Configuration $Configuration -Register

$package = Get-AppxPackage -Name 'VoiceFlow'
if (-not $package) { throw 'Package registration did not produce a VoiceFlow package.' }
$appId = "$($package.PackageFamilyName)!App"
Write-Host "Launching $appId" -ForegroundColor Cyan
Start-Process "shell:AppsFolder\$appId"
