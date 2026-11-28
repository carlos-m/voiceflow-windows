# Produces an MSIX package layout, registers it for development, or packs/signs an MSIX.
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [switch]$Register,
    [switch]$Sign,
    [string]$CertificateThumbprint
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$dotnet = if (Test-Path (Join-Path $env:USERPROFILE '.dotnet\dotnet.exe')) {
    Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
} else {
    'dotnet'
}

$artifacts = Join-Path $root 'artifacts\package'
$layout = Join-Path $artifacts 'layout'
$msix = Join-Path $artifacts 'VoiceFlow.msix'

Write-Host "Publishing VoiceFlow ($Configuration)..." -ForegroundColor Cyan
if (Test-Path $layout) { Remove-Item $layout -Recurse -Force }
New-Item -ItemType Directory -Force -Path $layout | Out-Null

& $dotnet publish (Join-Path $root 'src\VoiceFlow.App\VoiceFlow.App.csproj') `
    -c $Configuration -r win-x64 --self-contained false -o $layout --nologo
if ($LASTEXITCODE -ne 0) { throw "Publish failed with exit code $LASTEXITCODE." }

# Keep only the Windows x64 native runtimes. Whisper.net ships Linux/ARM/x86 binaries too, which
# would add ~70 MB to the package for no benefit on this app's supported target.
$runtimes = Join-Path $layout 'runtimes'
if (Test-Path $runtimes) {
    Get-ChildItem $runtimes -Directory |
        Where-Object { $_.Name -notin @('win-x64', 'vulkan') } |
        Remove-Item -Recurse -Force
    $vulkan = Join-Path $runtimes 'vulkan'
    if (Test-Path $vulkan) {
        Get-ChildItem $vulkan -Directory |
            Where-Object { $_.Name -ne 'win-x64' } |
            Remove-Item -Recurse -Force
    }
}

# Symbols are not needed at runtime.
Get-ChildItem $layout -Recurse -Filter '*.pdb' -File | Remove-Item -Force

Copy-Item (Join-Path $root 'packaging\AppxManifest.xml') (Join-Path $layout 'AppxManifest.xml') -Force
Copy-Item (Join-Path $root 'packaging\Assets') (Join-Path $layout 'Assets') -Recurse -Force

if ($Register) {
    $manifest = Join-Path $layout 'AppxManifest.xml'
    Write-Host "Registering development package from $manifest..." -ForegroundColor Cyan
    Add-AppxPackage -Register $manifest
    $package = Get-AppxPackage -Name 'VoiceFlow'
    Write-Host "Registered $($package.PackageFullName)" -ForegroundColor Green
    Write-Host "Launch with: Start-Process 'shell:AppsFolder\$($package.PackageFamilyName)!App'"
    return
}

function Get-BuildTool([string]$name) {
    $candidates = Get-ChildItem -Path (Join-Path $env:USERPROFILE '.nuget\packages\microsoft.windows.sdk.buildtools') `
        -Recurse -Filter $name -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -match '\\x64\\' } |
        Sort-Object FullName -Descending
    if ($candidates) { return $candidates[0].FullName }

    $version = '10.0.26100.4948'
    $toolsRoot = Join-Path $root 'artifacts\tools'
    $packageDirectory = Join-Path $toolsRoot "sdkbuildtools-$version"
    if (-not (Test-Path $packageDirectory)) {
        New-Item -ItemType Directory -Force -Path $toolsRoot | Out-Null
        $zip = Join-Path $toolsRoot "sdkbuildtools-$version.zip"
        $url = "https://api.nuget.org/v3-flatcontainer/microsoft.windows.sdk.buildtools/$version/microsoft.windows.sdk.buildtools.$version.nupkg"
        Write-Host "Downloading Windows SDK build tools $version..." -ForegroundColor Cyan
        Invoke-WebRequest -Uri $url -OutFile $zip -UseBasicParsing
        Expand-Archive -Path $zip -DestinationPath $packageDirectory -Force
    }

    $tool = Get-ChildItem -Path $packageDirectory -Recurse -Filter $name |
        Where-Object { $_.FullName -match '\\x64\\' } |
        Select-Object -First 1
    if (-not $tool) { throw "$name was not found in the build tools package." }
    return $tool.FullName
}

$makeAppx = Get-BuildTool 'makeappx.exe'
Write-Host "Packing $msix..." -ForegroundColor Cyan
& $makeAppx pack /d $layout /p $msix /o
if ($LASTEXITCODE -ne 0) { throw "makeappx failed with exit code $LASTEXITCODE." }

if ($Sign) {
    if (-not $CertificateThumbprint) { throw 'Pass -CertificateThumbprint when using -Sign.' }
    $signtool = Get-BuildTool 'signtool.exe'
    & $signtool sign /fd SHA256 /sha1 $CertificateThumbprint /td SHA256 $msix
    if ($LASTEXITCODE -ne 0) { throw "signtool failed with exit code $LASTEXITCODE." }
}

Write-Host "Package ready: $msix" -ForegroundColor Green
if (-not $Sign) {
    Write-Host 'Unsigned packages can be registered for development with: .\build\RunDev.ps1' -ForegroundColor Yellow
}
