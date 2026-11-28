param(
    [switch]$AllFiles
)
$ErrorActionPreference = "Stop"
$project = Split-Path $PSScriptRoot -Parent
Set-Location $project

function Get-Files {
    if (-not $AllFiles -and (Test-Path ".git")) {
        $tracked = & git ls-files
        if ($LASTEXITCODE -eq 0) { return @($tracked) }
    }
    return Get-ChildItem -Recurse -File | Where-Object {
        $_.FullName -notmatch '\\(\.git|\.vs|artifacts|bin|obj|TestResults)\\|'
    } | ForEach-Object { $_.FullName.Substring($project.Length + 1).Replace('\','/') }
}

$files = Get-Files
$errors = New-Object System.Collections.Generic.List[string]

foreach ($f in $files) {
    if ($f -match '^(artifacts|bin|obj|TestResults)/' -or
        $f -match '\.(pfx|p12|cer|jks|keystore|snk|log|msix|appx|nupkg)$' -or
        $f -match '(^|/)transcripts\.log$' -or
        $f -match '(^|/)settings\.local\.json$') {
        $errors.Add("Ruta prohibida versionada: $f")
    }
}

$rules = @(
    @{ Name = 'Ruta de usuario de Windows'; Pattern = 'C:\\Users\\' },
    @{ Name = 'Cuenta AzureAD'; Pattern = 'AzureAD\\' },
    @{ Name = 'IP privada'; Pattern = '192\.168\.\d{1,3}\.\d{1,3}' },
    @{ Name = 'Serial ADB'; Pattern = 'adb-[a-z0-9]{10,}' },
    @{ Name = 'Token OpenAI'; Pattern = 'sk-[A-Za-z0-9]{16,}' },
    @{ Name = 'Bearer largo'; Pattern = 'Bearer\s+[A-Za-z0-9._-]{20,}' },
    @{ Name = 'Token GitHub'; Pattern = '(ghp_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{30,})' },
    @{ Name = 'Token Slack'; Pattern = 'xox[baprs]-[A-Za-z0-9-]{10,}' },
    @{ Name = 'Clave Google'; Pattern = 'AIza[0-9A-Za-z_-]{35}' },
    @{ Name = 'Clave privada'; Pattern = '-----BEGIN (RSA |EC |OPENSSH )?PRIVATE KEY-----' }
)

$textExtensions = @('.md','.cs','.xaml','.json','.ps1','.bat','.cmd','.sh','.csproj','.props','.targets','.sln','.xml','.txt','.yml','.yaml','.manifest','.appxmanifest','.gitignore')
foreach ($f in $files) {
    if ($f -eq 'tools/check-public.ps1') { continue }
    $ext = [System.IO.Path]::GetExtension($f).ToLowerInvariant()
    if ($textExtensions -notcontains $ext -and [System.IO.Path]::GetFileName($f) -notmatch '^\.') { continue }
    $path = Join-Path $project $f
    if (-not (Test-Path $path)) { continue }
    $lineNo = 0
    foreach ($line in [System.IO.File]::ReadLines($path)) {
        $lineNo++
        foreach ($rule in $rules) {
            if ($line -match $rule.Pattern) {
                $errors.Add("$($rule.Name): ${f}:$lineNo")
            }
        }
    }
}

if ($errors.Count -gt 0) {
    Write-Host "Se encontraron posibles datos privados:" -ForegroundColor Red
    $errors | Sort-Object -Unique | ForEach-Object { Write-Host "  $_" }
    exit 1
}

Write-Host "OK: no se detectaron secretos, rutas personales ni artefactos privados." -ForegroundColor Green
