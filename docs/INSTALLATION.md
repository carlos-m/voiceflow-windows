# Installation

VoiceFlow is a native Windows tray application. It runs unpackaged (simplest) or as an MSIX package
with package identity (required by Windows speech recognition's consent flow and recommended for
distribution).

## 1. Prerequisites

| Requirement | Notes |
| --- | --- |
| Windows 10 19041+ or Windows 11 | Verified on Windows 11 build 26300 |
| .NET 10 Desktop Runtime | Framework-dependent build. The SDK includes the runtime |
| .NET 10 SDK 10.0.404+ | Only needed to build |
| **Required:** Whisper model | 181 MB one-time download from Settings → Speech (or `build\Get-WhisperModels.ps1`) |
| Windows Developer Mode | Only for loose MSIX registration (`Add-AppxPackage -Register`) |
| Administrator | Only to trust a self-signed certificate for a signed MSIX |

If the SDK is missing, install it without administrator rights:

```powershell
Invoke-WebRequest https://dot.net/v1/dotnet-install.ps1 -OutFile "$env:TEMP\dotnet-install.ps1"
powershell -File "$env:TEMP\dotnet-install.ps1" -Channel 10.0 -InstallDir "$env:USERPROFILE\.dotnet" -NoPath
```

The build scripts use `%USERPROFILE%\.dotnet\dotnet.exe` when present and otherwise `dotnet`.

## 2. Build and test

```powershell
cd C:\ruta\al\proyecto\VoiceFlow
powershell -NoProfile -ExecutionPolicy Bypass -File build\Build.ps1
```

This builds `VoiceFlow.sln` and runs the 119 automated tests (including a real Spanish TTS → Whisper
transcription test). For a release build:

```powershell
powershell -File build\Build.ps1 -Configuration Release
```

### Enable high-quality local dictation

The Whisper model is required (the legacy engines are gone). Download it once:

```powershell
powershell -File build\Get-WhisperModels.ps1            # small model, ~181 MB (default)
powershell -File build\Get-WhisperModels.ps1 -Model medium  # ~514 MB, more accurate, slower
powershell -File build\Get-WhisperModels.ps1 -Model base  # ~57 MB, faster, lower accuracy
```

You can also press **Download Whisper model** in Settings → Speech. The model is stored in
`%LOCALAPPDATA%\VoiceFlow\models` and is not part of the MSIX. No audio is uploaded; transcription
runs on the Vulkan GPU when available (CPU fallback otherwise) and the temporary WAV is deleted after
each session. The first launch of a build spends ~15 s compiling Vulkan shaders in the background;
later launches warm up in ~1.7 s.

> Exit a running VoiceFlow tray instance before rebuilding: Windows locks the loaded DLLs, and the
> build will fail with `MSB3027`/`MSB3026` copy errors while the app is running.

## 3. Run without packaging

```powershell
src\VoiceFlow.App\bin\Debug\net10.0-windows10.0.26100.0\win-x64\VoiceFlow.App.exe
```

A microphone icon appears in the notification area and the default shortcut
**Ctrl+Alt+Space** becomes active. On the test machine `Ctrl+Win+Space` is already owned by another
application (Windows reports error 1409), which is why the shipped default differs.

## 4. Register the MSIX layout for development

Developer Mode must be on. This gives the app package identity without signing.

```powershell
powershell -File build\RunDev.ps1                    # publish, register, launch
powershell -File build\RunDev.ps1 -Uninstall         # remove the package
```

Or register an already-published layout:

```powershell
Add-AppxPackage -Register artifacts\package\layout\AppxManifest.xml
$pkg = Get-AppxPackage -Name VoiceFlow
Start-Process "shell:AppsFolder\$($pkg.PackageFamilyName)!App"
```

Verified identity is shown by `Get-AppxPackage -Name VoiceFlow`; the package family name depends on
the publisher in `packaging/AppxManifest.xml`.

> Exit any unpackaged instance first: VoiceFlow is single-instance and will show an "already running"
> message instead of starting twice.

## 5. Build a distributable MSIX

```powershell
powershell -File build\Package.ps1 -Configuration Release
```

Output: `artifacts\package\VoiceFlow.msix` (~26 MB, unsigned; includes the Vulkan and CPU Whisper
runtimes, not the 181 MB model). `makeappx.exe` is obtained from the
`Microsoft.Windows.SDK.BuildTools` NuGet package, so Visual Studio is not required.

### Sign it (optional, needs an elevated shell for trust)

```powershell
# 1. Create a code-signing certificate whose subject matches the manifest Publisher (CN=VoiceFlow)
$cert = New-SelfSignedCertificate `
  -Type CodeSigningCert -Subject "CN=VoiceFlow" `
  -KeyUsage DigitalSignature -FriendlyName "VoiceFlow development" `
  -CertStoreLocation "Cert:\CurrentUser\My" `
  -TextExtension @("2.5.29.37={text}1.3.6.1.5.5.7.3.3")

# 2. Sign
powershell -File build\Package.ps1 -Configuration Release -Sign -CertificateThumbprint $cert.Thumbprint

# 3. Trust it on the test machine (elevated), then install
Export-Certificate -Cert "Cert:\CurrentUser\My\$($cert.Thumbprint)" -FilePath "$env:TEMP\VoiceFlow.cer"
Import-Certificate -FilePath "$env:TEMP\VoiceFlow.cer" -CertStoreLocation Cert:\LocalMachine\Root
Add-AppxPackage .\artifacts\package\VoiceFlow.msix
```

Change `Name`, `Publisher` and `Version` in `packaging\AppxManifest.xml` before distributing.

## 6. First-run configuration

Left-click the tray icon to open **Settings**; right-click it for the menu (start dictation,
copy the last text, open the log folder or exit).

1. **General** — confirm the shortcut. Choose another combination if Windows reports it as taken.
   "Automatically insert the final text" should stay on unless you prefer copying instead.
2. **Speech** — choose Spanish (Spain) or English (United States). Whisper is the only engine. If the
   model is not installed, press **Download Whisper model** (181 MB, one time) and wait for the green
   “Installed” status. After that, dictation needs no network.
3. **AI correction** — the default provider is the **offline normalizer**, which never uses the
   network. To use a real model:
   * choose a provider (OpenAI, Anthropic, Gemini, Ollama, LM Studio, a custom OpenAI-compatible
     endpoint, or OpenCode Console);
   * press **Refresh models**, choose a model, enter the API key and press **Save key**;
   * press **Test connection**;
   * keep "Enable AI text correction" on.

Keys are stored in Windows Credential Manager under `VoiceFlow/<providerId>` and are never written
to settings or logs. Leave AI off to insert raw transcriptions.

4. **Diagnostics** — copy an environment report or open the log folder.

## 7. Data locations

| Data | Path |
| --- | --- |
| Settings | `%LOCALAPPDATA%\VoiceFlow\settings.json` |
| Logs | `%LOCALAPPDATA%\VoiceFlow\logs\voiceflow.log` |
| Crash log | `%LOCALAPPDATA%\VoiceFlow\logs\crash.log` |
| API keys | Windows Credential Manager, target `VoiceFlow/<providerId>` |

No recordings and no transcript history are stored.

## 8. Uninstall / reset

```powershell
# Packaged
Get-AppxPackage -Name VoiceFlow | Remove-AppxPackage
# Unpackaged: delete the folder / shortcut; settings remain until removed
Remove-Item "$env:LOCALAPPDATA\VoiceFlow" -Recurse -Force
# Remove any stored keys (Settings → AI → Delete does this too)
```

## 9. Troubleshooting

See `TROUBLESHOOTING.md`. The legacy SAPI and Windows Media engines are no longer part of VoiceFlow;
Windows speech packs and speech privacy settings are not required.
