# Build environment

This page lists the tooling VoiceFlow expects. It deliberately does **not** contain a dump of a
specific developer machine.

## Requirements

| Component | Requirement |
| --- | --- |
| OS | Windows 10 19041 or later, x64 |
| .NET SDK | 10.0.404 or later (`global.json` allows a later feature band) |
| PowerShell | Windows PowerShell 5.1 or PowerShell 7 |
| Windows SDK build tools | Optional; `build/Package.ps1` downloads them from NuGet for MSIX packing |
| Visual Studio | Not required (the shell is WinForms/Win32) |
| Administrator rights | Not required for build or tests; only for trusting a self-signed MSIX certificate |

## Verify

```powershell
dotnet --info
powershell -File build\Build.ps1
```

`build/Build.ps1` uses `%USERPROFILE%\.dotnet\dotnet.exe` when it exists and falls back to `dotnet`
on `PATH`.

## Speech runtime

- Whisper is the only speech engine. The model (`ggml-small-q5_1`, 181 MB) is downloaded on first
  use and is not part of the MSIX.
- The app selects the Vulkan runtime when the driver is available and falls back to CPU.
- No Windows speech privacy consent or language pack is needed.

## MSIX signing

The generated package is unsigned. To distribute it, create a code-signing certificate whose
subject matches the `Publisher` in `packaging/AppxManifest.xml`, sign with
`build/Package.ps1 -Sign -CertificateThumbprint <thumbprint>`, and trust the certificate on the
target machine. **Never commit the certificate or its private key.**
