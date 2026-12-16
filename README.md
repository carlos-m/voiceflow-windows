# VoiceFlow

[⬇️ **Descargar VoiceFlow Windows (ZIP portable)**](https://github.com/carlos-m/voiceflow-windows/releases/latest/download/VoiceFlow-Windows-0.1.5-portable.zip)

- ZIP portable (~90 MB), Windows 10 19041+ x64.
- Incluye .NET 10; no requiere instalar el runtime ni Visual Studio.
- El modelo Whisper (181 MB) se descarga la primera vez que uses el dictado.
- No incluye claves ni ajustes personales: la IA es opcional y se configura en la app.
- SHA-256 del ZIP: `4602fef83b98911f60d4f4bcf05c9659f961eb7c4598e3397c5ee0e1d1c1765d`

> El enlace apunta a la release de este repositorio. El ZIP se publica como
> `VoiceFlow-Windows-0.1.5-portable.zip` (ver `PUBLISHING.md`).

¿Android? [Descargar VoiceFlow Android](https://github.com/carlos-m/voiceflow-android/releases/latest)

A lightweight Windows dictation utility with optional AI text correction.

Press or hold the global shortcut, speak, and release. VoiceFlow checks whether you have text
selected: with a selection, what you say is an instruction for that text (“hazlo más corto”, “más
formal”, “en inglés”, “quita repeticiones”) and the selection is replaced by the result; with no
selection, VoiceFlow transcribes and inserts what you say. There is no second shortcut to remember:
one shortcut, two modes, chosen from what is selected. The shortcut can work as Toggle (press to
start, press again to stop), Hold (push-to-talk) or Hold + double tap (hands-free). No chatbot, no
browser window, no Copilot or Claude UI automation, and microphone audio never leaves the machine.

```
Microphone → local Whisper → raw text → optional AI correction → clipboard → original app
Selection  → AI selection edit (spoken instruction)           → clipboard → same selection
```

## Quick start

```powershell
# Build and run all tests (SDK 10.0.404+)
powershell -File build\Build.ps1

# Run the tray app
src\VoiceFlow.App\bin\Debug\net10.0-windows10.0.26100.0\win-x64\VoiceFlow.App.exe
```

Left-click the tray icon to open **Settings**; right-click for the menu (dictation, copy the last
text, logs, exit). Use Settings to choose the shortcut, language and AI provider.

Default shortcut: **Ctrl+Alt+Space**. `Ctrl+Win+Space` from the brief is already registered by another
application here (Windows error 1409), so it is selectable but not the default. It is configurable in
Settings → General.

One shortcut, chosen from the selection:

1. **No selection:** press or hold the shortcut, dictate, and release (or press again in Toggle
   mode). VoiceFlow inserts the corrected text at the cursor.
2. **Text selected:** select text in any application, press the shortcut, say an instruction
   (“hazlo más corto”, “más formal”, “en inglés”, “quita repeticiones”), then release, press the
   shortcut again, **Enter** or **Space**. VoiceFlow replaces the selection with the edited text.
3. **Escape** always cancels without touching anything.

The shortcut behaviour is configurable in **Settings → General**:

| Mode | How it works |
| --- | --- |
| **Toggle** (default) | Press to start; press again to stop. |
| **Hold** | Keep the shortcut pressed while speaking; releasing stops and inserts. |
| **Hold + double tap** | Hold for push-to-talk; two quick presses keep listening (hands-free) until the next press. A single quick press is discarded. |

The double-tap window (200–600 ms, default 400) and the minimum hold that counts as a hold (100–400
ms, default 150) are configurable. VoiceFlow uses a low-level keyboard hook so it can see the
release; if security software blocks the hook, it falls back to Toggle with `RegisterHotKey` and
warns you.

Mouse buttons and macro tools that emulate the shortcut are supported too: their injected key taps
are accepted and use **Toggle** semantics (one click starts, the next stops), because that kind of
software usually emits a complete tap instead of a real hold. VoiceFlow filters only the keys it
synthesizes itself (the Ctrl+V paste and Ctrl+Insert copy), so it never retriggers itself.

Voice editing needs AI correction (it is a text edit, not a transcription). Recording starts
immediately; VoiceFlow checks the selection in parallel and chooses the mode when you stop. If it
cannot safely check whether text is selected, it inserts nothing instead of risking inserting an
instruction as dictation. If you want to dictate while text is selected, click once to collapse the
selection first.

## What works (verified on a test machine)

| Capability | Status |
| --- | --- |
| Native Windows desktop app, no browser/Electron | ✅ Win32 tray shell |
| Global shortcut with conflict detection | ✅ one smart shortcut with Toggle, Hold and Hold + double tap; measured 1409 conflicts and recovery |
| On-device speech, English (US) and Spanish (Spain) | ✅ local Whisper: 46–53 characters from a real 7 s capture in **~0.8 s on Vulkan** (CPU fallback ~4 s) |
| Legacy SAPI / Windows Media recognizers | ❌ removed: SAPI quality was far below Whisper and Windows Media produced 0 results; Whisper is the only engine |
| Win+H parity | ⚠️ Win+H is a **cloud** service; VoiceFlow stays local with Whisper, the on-device quality equivalent |
| Floating no-activate indicator | ✅ fixed-size translucent pill, waveform, AI animation |
| Smart one-shortcut UX | ✅ selection → voice edit; no selection → dictation |
| Voice editing of the current selection | ✅ UI Automation or Ctrl+Insert capture, AI edit, in-place replacement, clipboard restored |
| AI text correction through a provider abstraction | ✅ 9 providers/adapters, 38 mocked-HTTP tests |
| Raw transcription preserved on every AI failure | ✅ tested; a failed selection edit leaves the selection untouched |
| Insertion at the original target + clipboard restore | ✅ real paste verified with accents and restored clipboard |
| Clipboard fallback when insertion fails | ✅ tested |
| Secure API keys | ✅ Windows Credential Manager, per provider |
| Settings (shortcut, language, provider, model, key, timeout) | ✅ modern sidebar + cards, switches, fixed Save/Cancel footer |
| MSIX package with package identity | ✅ built (26 MB; Vulkan + CPU runtimes; model downloaded separately); dev registration verified |
| OpenCode Go | ✅ working with the Go-entitled key; opt-in acknowledgment; measured end-to-end |

**280 automated tests pass** (Core 210, AI 39, Windows 14, Speech 17, including a real Spanish
text-to-speech → Whisper transcription test, selection-edit doubles and the pure shortcut gesture
state machine). A headless self-test additionally verifies real
microphone capture, real focus restoration, real Ctrl+V insertion, clipboard preservation, hotkey
conflicts, Credential Manager and provider reachability.

Full results: `docs/SPEECH_RECOGNITION_TEST.md`, `docs/OPENCODE_API_TEST.md`, and the diagnostic
reports generated locally (not versioned).

## Features

* **Two independent stages.** Speech is local and always available; AI correction is optional and
  replaceable. Turning AI off still gives working dictation and insertion.
* **One shortcut, smart mode.** The same global shortcut decides what you want from the selection.
  With no selection it dictates; with a selection it treats your speech as an instruction for that
  text. Recording starts immediately and the selection is checked in parallel, so there is no wait
  before the microphone opens; the mode is chosen when you stop. If the selection cannot be checked
  safely, VoiceFlow dictates rather than discarding what you said. This avoids a second shortcut
  while keeping the two behaviours explicit.
* **Voice editing of a selection.** Select text in Notepad, Teams, Outlook, a browser or an editor,
  press the shortcut, speak an instruction and press it again. VoiceFlow captures the selection
  with UI Automation when the control exposes `TextPattern`, otherwise it copies with **Ctrl+Insert**
  (not Ctrl+C, which would send SIGINT in a terminal), restores the previous clipboard, asks the
  configured provider for a minimal edit and pastes the result over the selection. The instruction
  prompt returns only the edited text, keeps facts, names, numbers and tone, translates only when
  asked, and never adds notes. It needs a provider that supports system prompts (the offline
  normalizer cannot edit). If AI is off, fails, times out or returns empty, the selection is not
  touched. If the target window changed, the result is copied to the clipboard instead of pasted.
* **Shortcut recorder with conflict detection.** In Settings → General, click the shortcut box and
  press the combination you want: VoiceFlow records the real key press instead of a fixed list, tells
  you immediately whether Windows can register it, and supports OEM/punctuation keys such as
  `Ctrl+<`, `Ctrl+,` or `Ctrl+.`. Win is an explicit checkbox because Windows normally consumes it
  before the key event.
* **Push-to-talk and hands-free.** The single shortcut can work in three ways: **Toggle** (the old
  behaviour), **Hold** (push-to-talk; releasing inserts) and **Hold + double tap** (hold to talk, two
  quick presses keep listening until the next press; a lone quick press is discarded). The double-tap
  window and minimum hold are configurable. A `WH_KEYBOARD_LL` hook sees the key release and matches
  any recorded gesture, including `Ctrl+<` (`VK_OEM_102`), suppressing only the exact shortcut;
  auto-repeat and the app's own synthesized keys are ignored. Mouse buttons and macro tools that
  emulate the shortcut are accepted and use Toggle semantics (their injected tap has no reliable
  hold). If the hook cannot be installed (antivirus, policy), VoiceFlow falls back to
  `RegisterHotKey` in Toggle mode and tells you.
* **A minimal, no-activate status pill.** A compact 76×20 translucent rounded rectangle (a third
  smaller than the previous 112×28) just to the **left of the text caret** — not the mouse pointer —
  with per-pixel alpha and a soft shadow. The caret is read with `GetGUIThreadInfo` for classic
  controls and with a background UI Automation lookup for Chromium/Electron apps; when neither
  exposes a caret, the pill anchors to the focused input's rectangle, so it always sits next to the
  field that will receive the text. While
  listening it shows only a live audio waveform; while the AI works, a small neural pulse; completion
  is a check. Only errors expand to a larger pill with the message and a copy action. Enter or Space
  finishes and Escape cancels. Preview it without dictating: `VoiceFlow.App.exe --preview-indicator`.
* **Local Whisper only, GPU-accelerated.** `ggml-small-q5_1` (181 MB) runs through whisper.cpp on
  the **Vulkan GPU** when available (measured ~0.8 s for 7 s of speech on a Vulkan-capable GPU), with
  automatic CPU fallback. A language-specific decoder prompt keeps product names and favours
  punctuated, accented transcription. The model is loaded and the GPU pipeline warmed in the
  background at startup, so the first dictation does not pay the load/compile cost. Fully on-device;
  the legacy SAPI and Windows Media engines were removed. Download the model once from Settings →
  Speech.
* **Spanish with English technical terms.** Settings → Speech → *Language handling* has three modes.
  **Fixed** is the original behaviour. **Mixed** forces the configured language and adds a bounded list
  of English technical terms — priority built-ins such as commit, deploy, merge, pipeline, KPI, OKR,
  QBR, AI, Model and Tailscale, then the personal vocabulary from Settings → AI — to the Whisper
  decoder prompt, so “commit”,
  “deploy” and “QBR” stay as spoken instead of becoming “camis”, “diploye” and “QVR”. **Automatic**
  lets Whisper detect the language per recording. On a synthetic Spanish SAPI sentence over three
  runs, Mixed kept 3/3 English terms and all Spanish anchors at ~0.54 s, versus 0/3 terms for the
  generic prompt at ~0.48–0.56 s; Automatic also kept 3/3 but cost ~0.70 s. The product default
  stays **Fixed**; the test machine's configuration was switched to **Mixed** because the measurement
  supported it. In Mixed, priority built-ins and earlier personal terms win the bounded decoder
  budget, so put the product names and acronyms you use most at the start of the vocabulary list.
  The audio is local in every mode.
* **Incremental transcription for long dictations.** From ~20 s onward, VoiceFlow cuts the recording
  at natural pauses (700 ms of silence, never in the middle of a word) and transcribes each completed
  chunk in the background while you keep speaking; a hard 30 s ceiling handles completely pause-free
  audio. When you stop, only the last phrase is left, then the full transcript goes to the AI in a
  single request. Short dictations still take the direct one-shot path; very small chunks made
  Whisper hallucinate outros and drop words, so the threshold stays at a full sentence. Trailing
  silence is trimmed and bracketed non-speech artifacts are removed before correction.
* **Locale-aware correction.** The correction request includes the configured speech locale (for
  example `es-ES`) and tells the model to use European Spanish vocabulary, spelling and punctuation.
  VoiceFlow never sends IP addresses, geolocation or device-region data.
* **Provider independence.** OpenAI, Anthropic, Gemini, OpenCode Go/Console, any OpenAI-compatible
  endpoint, Ollama, LM Studio, and an offline normalizer. Core never builds provider HTTP requests.
* **Four correction profiles.** *Clarity* (recommended) repairs ASR errors, removes repeated ideas
  and false starts, resolves ambiguity and allows a light rewrite so the text reads clearly; *Faithful*
  corrects without rewriting; *Standard* polishes prose and may reconstruct awkward sentences;
  *Minimal* only fixes capitalization, punctuation and fillers. The description of the selected
  profile is shown in Settings.
* **Mid-sentence self-corrections.** *Clarity* and *Faithful* detect a speaker correcting themselves
  with “no”, “no, mejor dicho”, “perdón”, “quiero decir” or “en realidad”: only the final version is
  kept and the abandoned words are removed, even in the middle of a sentence. A real negation (“No
  quiero ir el lunes”) and natural connectors (“o sea”, “pues”, “bueno”) are preserved, and verb
  tenses never change. *Minimal* deliberately omits this rule, so a correction stays in the text;
  choose Clarity or Faithful when you want this behaviour.
* **A modern, keyboard-friendly settings window.** A 220 px sidebar (**General, Speech, AI
  correction, Diagnostics, About**) replaces the old tabs. Settings live in dark rounded cards
  (radius 12, border `#262E38`) on a `#0B0E13` background, using the same blue-grey accent and
  near-black surfaces as the floating indicator, with 13 pt card titles and 9 pt descriptions.
  Boolean options use a pill switch; primary, secondary and destructive buttons are
  visually distinct; text and numeric fields have a top label, a 32 px rounded frame and a visible
  focus ring. A fixed footer shows the status and **Save / Cancel**. Layout is built with
  `TableLayoutPanel`/`FlowLayoutPanel` and the `AddCard`, `AddRow`, `AddFieldRow` and
  `AddToggleRow` helpers, so it reflows with DPI scaling (checked at 100 % and with 1.25×/1.5×
  scale passes) and the content scrolls instead of clipping. Selected sections show an accent bar,
  a soft background and bold text, and
  every custom control exposes an accessible name, role and state. Presentation only: saving,
  normalization, downloads and provider tests are unchanged.
* **Spoken commands and auto-format (opt-in).** Settings → General → *Enable spoken commands and
  auto-format* interprets punctuation while dictating: “punto y aparte”, “punto y seguido”,
  “punto final”, “nueva línea” / “salto de línea”, “punto y coma”, “dos puntos”, “coma”, “guion”,
  “abre/cierra paréntesis”, “abre/cierra comillas” (« » in Spanish, `"` in English),
  “abre/cierra interrogación”, “abre/cierra exclamación”, “todo en mayúsculas/minúsculas” and
  “mayúscula”, plus the English equivalents (`new paragraph`, `new line`, `comma`, `period`,
  `colon`, `semicolon`, `open/close parenthesis`, `open/close quotes`, `question mark`,
  `exclamation mark`, `hyphen`). The processor runs on dictation only — never on the instruction
  that edits a selection — and before the AI call, so the corrector keeps the formatting.
  One-word commands (“coma”, “guion”) only apply when they are the complete clause, and commands
  inside an existing quotation are left alone; a normal sentence such as “la coma es un signo” is
  never rewritten. “lista con viñetas”, “numera esto” and “haz una lista” are formatted by the
  model; without AI the request is kept as text and VoiceFlow warns that lists need AI. The opt-in
  journal keeps the raw Whisper text under `whisper` and records the formatted text under
  `formatted`. Off by default.
* **Per-application correction profiles.** The same dictation can be corrected differently depending
  on where you are writing: Settings → AI → *Correction profile by application* maps a process name
  to a profile, with one-click presets for chats (WhatsApp, Teams, Slack, Discord, Telegram → Clarity),
  email (Outlook, Thunderbird → Clarity) and code/terminals (VS Code, Windows Terminal, PowerShell,
  cmd → Minimal). Matching ignores `.exe` and case; an unknown or absent target uses the global
  profile. Rules apply only to dictation: voice editing of a selection always uses `selection-edit`.
  The opt-in journal records the target application and the resolved profile for every dictation.
* **One correction prompt for every provider**, kept in `VoiceFlow.Core`, with a personal vocabulary
  list for company names, brands and technical terms that the recognizer may mishear. Only the
  terms that appear or nearly appear in the text are sent (max. 30), so the list cannot drown out
  the correction rules for small models. Clarity,
  Faithful and Selection-edit also tell the model to keep English technical terms exactly as dictated
  and never translate or castilianize them. The correction request disables model "thinking" on
  OpenCode Go: reasoning models otherwise spend the whole token budget deliberating and return an
  empty answer.
* **Preservation first.** AI failure, timeout, empty response or a missing key all fall back to the raw
  transcription. Insertion failure leaves the text on the clipboard and in the tray menu.
* **Visibility while tuning.** The opt-in `transcripts.log` records, per interaction, the raw Whisper
  text, the exact request sent to the model, the model's answer or error, plus audio duration and
  timings. Dictation entries also record the target application, the resolved correction profile,
  the recognition mode (`fixed`, `mixed` or `auto`) and the exact decoder terms, never audio;
  selection edits are labelled `selection-edit` and record the selected text, the spoken instruction,
  the target application and the same recognition metadata. Off by default; enable it in Settings →
  Diagnostics → Privacy and open it from Diagnostics.
* **Privacy.** Only the most recent recording is kept, as one local `last-dictation.wav` that each
  new dictation overwrites; it never leaves the machine and can be turned off in Settings → Diagnostics
  → Privacy. No audio is ever uploaded. Recognized text — or, for a selection edit, only the selected
  text and the spoken instruction — is sent only to the provider you configure. An **opt-in transcript
  journal** can save the raw and corrected text locally for review; it is off unless you enable it.
* **Secure credentials.** Keys live in Windows Credential Manager, isolated per provider.
* **Small and quiet.** Tray-only, no background services, one process, no database.

## Requirements

* Windows 10 19041+ / Windows 11 (verified on 11 build 26300)
* .NET 10 Desktop Runtime (SDK 10.0.404 to build)
* **Required:** a local Whisper model (181 MB). Download it once from **Settings → Speech** or run
  `powershell -File build/Get-WhisperModels.ps1`. It is not bundled in the MSIX.
* No Windows speech language packs are needed; the legacy SAPI/Windows Media engines were removed.
* After registering the MSIX (or re-registering a development build), confirm **Settings → Privacy &
  security → Microphone → VoiceFlow** is **On**. Re-registration can reset that per-app toggle.

## Project layout

```
VoiceFlow.sln
src/VoiceFlow.Core            domain, interfaces, state machine, pipeline, prompt, chunking
src/VoiceFlow.AI              provider adapters + factory
src/VoiceFlow.Speech          local Whisper (whisper.cpp) + model installer
src/VoiceFlow.Windows         hotkey, focus, clipboard, SendInput, credentials, settings, logging
src/VoiceFlow.App             WinForms/Win32 tray shell, indicator, settings window
tools/VoiceFlow.Diagnostics   diagnostic UI and --self-test
tests/                        280 xUnit tests
packaging/                    AppxManifest + generated assets
build/                        Build.ps1, Package.ps1, RunDev.ps1, Get-WhisperModels.ps1
docs/                         environment, speech, API, architecture, installation, troubleshooting
```

## Documentation

* [Build environment](docs/ENVIRONMENT.md)
* [Speech recognition test](docs/SPEECH_RECOGNITION_TEST.md)
* [OpenCode API test and usage decision](docs/OPENCODE_API_TEST.md)
* [Architecture](docs/ARCHITECTURE.md)
* [Installation and MSIX](docs/INSTALLATION.md)
* [Troubleshooting](docs/TROUBLESHOOTING.md)

## Known limitations (stated honestly)

* Whisper is the only speech engine. The legacy SAPI and Windows Media recognizers were removed after
  measurement: SAPI was far less accurate and Windows Media started but produced no text on the test machine.
* Dictation requires a one-time Whisper model download (181 MB). It is not shipped in the MSIX; the
  MSIX is ~26 MB. With Vulkan, transcription takes ~0.8 s per 7 s of audio after the one-time shader
  warm-up; the CPU fallback takes ~4 s. The AI step is now usually the dominant latency.
* The first launch after installing a new build spends ~15 s compiling Vulkan shaders in the
  background (once per executable/driver); later startups warm up in ~1.7 s. If Vulkan is unavailable
  or fails, VoiceFlow automatically forces the CPU runtime.
* No controlled human-speech WER benchmark was performed. Whisper was verified with a real Spanish
  text-to-speech sample and real microphone captures; see the speech test document for exact numbers
  and methodology. The Sprint 5 Mixed-mode comparison (`--asr-mixed`) also uses synthetic SAPI voice:
  it shows a clear gain for English technical terms, but it does not replace a test with a real
  voice, accent and microphone.
* The brief specified WinUI 3. Without Visual Studio, the Windows SDK or administrator rights, the
  WinUI 3 XAML toolchain is unavailable; the shell is native WinForms/Win32. Speech, AI, insertion and
  state handling are UI-agnostic and can be rehosted. See `docs/ARCHITECTURE.md`.
* Insertion uses paste (default) or Unicode keystrokes. Applications that refuse both (some secure
  fields, elevated apps when VoiceFlow is not elevated) require the clipboard fallback.
* Voice editing needs the application to allow reading its selection. Most controls expose UI
  Automation; for the rest VoiceFlow falls back to Ctrl+Insert. A few secure fields and custom
  editors reject both UI Automation text patterns and Ctrl+Insert, and some controls only implement
  Ctrl+C: by design VoiceFlow never sends Ctrl+C, because in a terminal it would interrupt the
  running process. Those controls cannot be edited by voice, and because the smart shortcut cannot
  prove a selection exists there it may start dictation: collapse the selection first. Terminals
  that support Ctrl+Insert are supported without sending SIGINT.
* OpenCode Go is documented for coding agents, so dictation is a grey area. It is available as an
  opt-in provider: free usage/model checks work immediately, dictation requires an informed
  acknowledgment, and the client identifies honestly. If the credential's workspace has no active
  Go plan, `/v1/usage` returns HTTP 403; see `docs/OPENCODE_API_TEST.md` for the exact fix.
* A distributable MSIX must be signed with a certificate the target machine trusts. The generated
  package is unsigned, and creating/trusting a certificate requires administrator rights.

## License

MIT License. See [LICENSE](LICENSE).
