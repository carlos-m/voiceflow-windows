# Publicar en GitHub

Este repositorio está preparado para publicarse sin datos personales, credenciales ni rutas de una
máquina concreta.

## Qué no se sube

`.gitignore` excluye y el checker verifica:

- `artifacts/`, `bin/`, `obj/`, `.vs/`, `TestResults/`.
- Certificados y claves: `*.pfx`, `*.p12`, `*.cer`, `*.jks`, `*.snk`, `*.pem`, `*.key`.
- Logs, `transcripts.log`, `settings.local.json` y capturas/modelos locales.
- MSIX, APPX, paquetes NuGet y archivos comprimidos.

Las claves de IA viven en Windows Credential Manager, no en el repositorio.

## Antes de cada push

```powershell
powershell -ExecutionPolicy Bypass -File tools\check-public.ps1
```

Si el checker falla, **no hagas push**.

## Ajustar los enlaces del README

Cuando crees el repositorio, sustituye el usuario y el nombre del repo:

```powershell
$user = "tu-usuario"
$repo = "voiceflow-windows"
$text = Get-Content README.md -Raw
$text = $text.Replace("TU_USUARIO", $user).Replace("voiceflow-windows", $repo)
Set-Content README.md $text -Encoding UTF8
```
## Primera publicación

```powershell
git init -b main
git add .
powershell -ExecutionPolicy Bypass -File tools\check-public.ps1
git status --short
git commit -m "VoiceFlow Windows"
git remote add origin https://github.com/<usuario>/<repositorio>.git
git push -u origin main
```

No uses `git add -f` sobre rutas ignoradas. Si ya publicaste una versión con secretos, rota las
credenciales afectadas: borrar el archivo en un commit posterior no las elimina del historial.

## Publicar el ZIP portable de descarga

```powershell
$dotnet = "$env:USERPROFILE\.dotnet\dotnet.exe"
if (-not (Test-Path $dotnet)) { $dotnet = "dotnet" }

& $dotnet publish src\VoiceFlow.App\VoiceFlow.App.csproj -c Release -r win-x64 `
  --self-contained true -o dist\windows-portable --nologo

# Quita runtimes de otras plataformas y símbolos antes de comprimir.
Get-ChildItem dist\windows-portable\runtimes -Directory |
  Where-Object { $_.Name -notin @('win-x64','vulkan') } | Remove-Item -Recurse -Force
Get-ChildItem dist\windows-portable -Recurse -Filter *.pdb -File | Remove-Item -Force

Compress-Archive -Path dist\windows-portable\* `
  -DestinationPath dist\VoiceFlow-Windows-0.1.4-portable.zip -Force

gh release create v0.1.4 dist\VoiceFlow-Windows-0.1.4-portable.zip `
  --title "VoiceFlow Windows 0.1.4" `
  --notes "ZIP portable autocontenido. Requiere Windows 10 19041+ x64; incluye .NET 10."
```

Después, sustituye `TU_USUARIO` y el nombre del repositorio en `README.md`. El enlace
`releases/latest/download/VoiceFlow-Windows-0.1.4-portable.zip` funcionará cuando el asset exista.

## Compilar tras clonar

```powershell
powershell -File build\Build.ps1
```

El modelo Whisper (181 MB) se descarga la primera vez que se activa el dictado; no está en el repo
ni en el MSIX. El MSIX generado queda sin firmar hasta que crees tu propio certificado.
