# Troubleshooting

Start with the log: `%LOCALAPPDATA%\VoiceFlow\logs\voiceflow.log`. It records metadata, never
transcripts or API keys. The global exception log is `crash.log` in the same folder.

## How do I finish or cancel dictation?

While VoiceFlow is listening:

* release the shortcut in **Hold** or **Hold + double tap** mode, **or**
* press the global shortcut again in **Toggle** mode, **or**
* press **Enter** or **Space** (VoiceFlow swallows the key so it does not reach the target app), **or**
* press **Escape** to cancel without inserting anything.

After processing, the pill disappears and the text is inserted. Modifier combinations such as
Ctrl+Space are not intercepted.

There is only one shortcut. If there is no selection, it dictates; if there is a selection, what you
say is an instruction for that text. Voice editing works the same way: press the shortcut, speak the
instruction, then release, press it again, **Enter** or **Space**. **Escape** cancels and leaves the
selection untouched.

Shortcut behaviour is chosen in **Settings → General → Shortcut behaviour**:

| Mode | Action |
| --- | --- |
| Toggle | Press to start, press again to stop. |
| Hold | Keep pressed while speaking; release inserts. |
| Hold + double tap | Hold for push-to-talk. Two quick presses keep listening until the next press; a single quick press inserts nothing. |

## The shortcut does nothing

1. Open the tray menu. **Start dictation or edit selection** is the manual fallback when the
   shortcut is not registered.
2. Check the log for `Dictation shortcut unavailable`. Windows error **1409** means another
   application owns the combination.
3. Open **Settings → General**, pick a different combination and press **Save**. VoiceFlow restores
   the previous shortcut if the new one cannot be registered.

On the test machine, `Ctrl+Win+Space` (the brief's proposal) and `Ctrl+Shift+Space` were already
taken, so VoiceFlow ships with **Ctrl+Alt+Space** as the single global shortcut. Any combination can
be recorded in Settings.

## Hold or double tap does not work

VoiceFlow sees the key release through `WH_KEYBOARD_LL` and needs that hook for Hold and Hold +
double tap.

| Symptom | Cause / action |
| --- | --- |
| A balloon says “push-to-talk unavailable” | Windows refused the low-level hook (antivirus, endpoint security or group policy). VoiceFlow falls back to `RegisterHotKey`, which only has Toggle. The log records the Win32 error. Add VoiceFlow to the security tool's allow list and restart it. |
| Hold works only in some apps | Low-level hooks do not receive keys while an **elevated** window has focus (UIPI). Run VoiceFlow at the same integrity level, or use a non-elevated app. |
| Nothing happens over Remote Desktop | Hooks run inside the session where VoiceFlow runs. Keep VoiceFlow running in the same RDP session that has focus; reconnect may restart the desktop and its hooks. |
| A quick tap inserts nothing | Expected: in Hold + double tap a single press shorter than **Minimum hold** is discarded. Hold the shortcut while speaking, or press twice inside the double-tap window. |
| A mouse button that emulates the shortcut does nothing | Update to the current build: injected keyboard events are accepted. Mouse/macro software uses **Toggle** semantics (one click starts, the next stops) because its synthetic tap cannot hold reliably. If it still does nothing, check that the mouse tool sends the same key and modifiers recorded in Settings → General, and that it is not sending the key only to a specific window. |
| A mouse click types the shortcut into the app | The hook should swallow the matching gesture. If it does not, the mouse software may be sending a different key (for example `Shift+,` instead of `Ctrl+<`); record that exact combination in Settings. |
| A quick tap starts listening and stops immediately | Raise **Minimum hold** (100–400 ms) so short taps count as taps, or use Toggle. |
| Double tap does not lock | Press the second time within the configured **Double-tap window** (200–600 ms), measured from the release of the first press. |
| Toggle still works but Hold does not | The hook could not be installed; check the log for `keyboard hook could not be installed` and the tray warning. |

## Voice editing

Voice editing is chosen automatically: select text, press the shortcut, say an instruction (“hazlo
más corto”, “más formal”, “en inglés”, “quita repeticiones”), and the selection is replaced by the
edited text. It is not dictation: it needs AI correction and never inserts the raw instruction. To
dictate while a selection exists, click once to collapse it first.

| Symptom | Cause / action |
| --- | --- |
| I wanted to edit but VoiceFlow dictated | No selection was detected. The caret alone is not a selection; select the text and press the shortcut again. |
| I wanted to dictate but VoiceFlow edited | There was an active selection. Click to collapse it, or press Left/Right to deselect, then dictate. This is the intended smart mode. |
| "VoiceFlow could not check whether text is selected" | You should no longer see this: if UI Automation and the Ctrl+Insert probe both fail (clipboard busy, target lost), VoiceFlow **dictates** instead of refusing. If you had selected text and wanted an edit, undo the dictation and retry when the clipboard is free. VoiceFlow retries the probe once when you stop. |
| “Voice editing needs AI text correction” | Enable **Settings → AI correction** and configure a provider. Voice editing has no raw-text fallback. |
| “Offline normalizer cannot follow selection-edit instructions” | The default mock provider only normalizes dictation and ignores system prompts. Choose OpenAI, Anthropic, Gemini, OpenCode, Ollama/LM Studio or another provider that supports system prompts. |
| “The provider returned no text” / “Timed out” | The AI failed or exceeded **Request timeout**. Nothing was pasted; the selection is intact. Retry, raise the timeout or use a faster/local model. |
| “The original window changed…” | You switched applications while VoiceFlow was listening or waiting for the model. VoiceFlow did **not** paste; the edited text is on the clipboard. |
| “The selection is too long” | Selections above roughly `Max input characters − 1500` (and never more than 7000 characters) are refused when you stop, to avoid chunking a single instruction into partial edits. Split the selection. |
| Nothing happens in a terminal | Terminals are supported through **Ctrl+Insert**, not Ctrl+C, so a running command is not interrupted. Some terminals/remote sessions disable Ctrl+Insert; use a normal editor or select text with the mouse and try again. |
| A secure field or custom editor does not work | Password boxes, some Electron/custom controls and elevated apps reject both UI Automation text patterns and Ctrl+Insert. Some controls implement only Ctrl+C; VoiceFlow will not send Ctrl+C because a terminal would interpret it as SIGINT. Those controls cannot be edited by voice; the smart shortcut may treat them as having no selection, so collapse the selection before dictating. |
| The clipboard was busy during capture | VoiceFlow bounds the selection probe to about 1.2 s (UI Automation gets up to 800 ms, then Ctrl+Insert). If another clipboard manager holds the clipboard open, the probe is refused with a clear message instead of hanging. |
| The edit pasted into the wrong place | This should not happen: VoiceFlow verifies the original window is foreground and otherwise copies to the clipboard. If it does, include the target app and the log lines around `Selection edit` in a report. |
| The clipboard changed after an edit | VoiceFlow restores the clipboard captured before the copy/paste. If another clipboard manager holds it open, the restore can fail; the log says `clipboard could not be restored`. |

## Why is there only Whisper?

The legacy SAPI and Windows Media recognizers were removed after measuring them: SAPI's accuracy was
far below Whisper, and Windows Media started but produced no text on the test machine. Whisper is now the only
engine, runs fully on-device, and does not need Windows speech privacy consent or language packs.

## "No speech was detected"

The microphone was opened but Whisper produced no text.

* Check the microphone is not muted and is the default input device.
* Open `tools\VoiceFlow.Diagnostics` → **Speech recognition** to see live status and errors, or press
  **Check model and microphone** in Settings.
* Corporate machines may block microphone access for desktop apps:
  **Settings → Privacy & security → Microphone**.
* For the packaged MSIX, check that **VoiceFlow** appears in that page and its toggle is **On**. A
  development re-registration can reset the per-app microphone consent to Prompt/Off; the registry
  value alone is not authoritative. Toggle VoiceFlow On and restart the app.
* If the model is missing or corrupted, Settings shows it in red; download it again.
* Make sure the language in **Settings → Speech** matches what you are speaking. In **Fixed** and
  **Mixed** modes Whisper is forced to that language, and a mismatch produces empty or garbled text.
  **Automatic** detects the language per recording and can mistake short phrases.

## It stays in "Processing" for a long time

Every phase is now bounded so it cannot hang forever:

| Phase | Hard limit |
| --- | --- |
| Whisper transcription (during stop) | 120 s |
| AI correction | `Request timeout` (5–120 s, default 30) |
| Clipboard capture/set/restore | 8 s |
| Test correction / model listing | 35–45 s |

If it still appears stuck, open the log: the last line identifies the phase. `Whisper capture
started` without `Whisper produced` points to transcription; `Enhancing transcript with …` without a
following line points to the AI provider.

## Accuracy is poor, or there is no punctuation

* Whisper local is the only engine, and it is far more accurate than the removed SAPI recognizer.
  The default `small-q5_1` model (181 MB) is the balance of accuracy and speed; `medium-q5_0`
  (514 MB) is more accurate but slower, and `base` should only be used for experiments.
* **Win+H is not the same engine.** Windows voice typing (Win+H) is a cloud service; VoiceFlow
  deliberately keeps audio local with Whisper.
* Check that **Settings → Speech → Language** matches what you are speaking; in Fixed and Mixed modes
  Whisper is forced to that language. The AI correction request also carries that locale (for example
  `es-ES`) and is told to use European Spanish and not to invent words.
* **English technical terms come out as Spanish words** (“commit” → “camis”, “deploy” → “diploye”,
  “QBR” → “QVR”): set **Settings → Speech → Language handling** to **Mixed**. Mixed keeps the
  configured language but adds English technical terms to the decoder prompt: commit, deploy, merge,
  push, pull, build, release, sprint, backlog, ticket, branch, feature, hotfix, rollback, pipeline,
  endpoint, payload, framework, cache, query, schema, migration, dashboard, roadmap, stakeholder,
  KPI, OKR, QBR, demo, deck, follow-up, onboarding, churn and lead, plus the personal vocabulary from
  Settings → AI. The list is limited to 60 terms / 600 characters. In the synthetic benchmark Mixed
  kept 3/3 terms where the generic prompt kept 0/3, at the same latency. Automatic detection also
  kept them but was slower and can change language between recordings. All modes keep audio local.
* AI correction fixes punctuation and obvious recognition errors; the raw text is preserved if it fails.

## Spoken commands and auto-format

Turn on **Settings → General → Enable spoken commands and auto-format**. The commands are applied
to dictation only: the instruction you speak to edit a selection is never interpreted as formatting.

| Spanish | English | Result |
| --- | --- | --- |
| `punto y aparte` | `new paragraph` | blank line (`\n\n`) |
| `punto y seguido` | — | `. ` |
| `punto final` | `full stop` | `.` |
| `nueva línea` / `salto de línea` | `new line` | new line |
| `coma` | `comma` | `, ` |
| `punto y coma` | `semicolon` | `; ` |
| `dos puntos` | `colon` | `: ` |
| `abre paréntesis` / `cierra paréntesis` | `open parenthesis` / `close parenthesis` | `(` / `)` |
| `abre comillas` / `cierra comillas` | `open quotes` / `close quotes` | `«` / `»` (Spanish) or `"` (English) |
| `abre interrogación` / `cierra interrogación` | `question mark` | `¿` / `?` |
| `abre exclamación` / `cierra exclamación` | `exclamation mark` | `¡` / `!` |
| `guion` | `hyphen` | `-` |
| `todo en mayúsculas` / `todo en minúsculas` | `all caps` / `all lowercase` | whole text changes case |
| `mayúscula` | — | capitalizes the next word |

Notes:

* **One-word commands are conservative.** `coma`, `guion`, `comma`, `period`, `colon`, `semicolon`
  and `hyphen` only apply when they are the whole phrase; “la coma es un signo” and “un guion largo”
  are left untouched. A command inside an existing quotation (`«punto y aparte»`, `"new line"`) is
  also left as text. `mayúscula` capitalizes the next word only when it starts a clause, so “la
  mayúscula es importante” is not modified.
* **Lists need AI.** `lista con viñetas`, `numera esto`, `haz una lista`, `bulleted list`,
  `numbered list` and similar requests add an explicit list rule to the correction request: one
  item per line and no invented items. If AI correction is off or fails, the spoken request is kept
  in the text and VoiceFlow shows a notice; nothing is lost, but the text stays a sentence.
* **The journal keeps both versions.** The opt-in `transcripts.log` records the raw Whisper text
  under `--- whisper` and the deterministic result under `--- formatted`, before the model answer
  (`--- model`). This makes it easy to see whether a command was recognized or the model changed
  something else.
* **Commands are local and deterministic.** No extra request is made for punctuation or
  capitalization; only the usual text correction request is sent, and only when AI is enabled.

## The first startup or dictation is slow

* On the **first launch of a new build**, Vulkan compiles its shaders once (~15 s). VoiceFlow does
  this in the background two seconds after startup; it is not on the dictation path.
* Later startups warm up in ~1.7 s and each dictation transcribes in ~0.8 s for 7 s of audio.
* If Vulkan is unavailable or fails, VoiceFlow forces the CPU runtime (~4 s per 7 s of audio) and logs
  it. Nothing needs to be configured.
* The Whisper model load itself is cached per process; the background warm-up covers it.

## Whisper is missing, slow, or fails to load

| Symptom | Action |
| --- | --- |
| "The local Whisper model is not installed" | In **Settings → Speech**, press **Download Whisper model** (181 MB), or run `build\Get-WhisperModels.ps1`. |
| First dictation is slower | The model is loaded once per process (~2–3 s) and cached. Later sessions only pay transcription time. |
| Transcription takes seconds | GPU (Vulkan) is used when available: ~0.8 s for 7 s of speech with `small-q5_1`. CPU fallback is ~4 s. The model is loaded once and cached. |
| Native library error | Rebuild/publish the app so `runtimes\win-x64\whisper.dll` and `ggml-*.dll` are present next to the executable. |
| Model file corrupted | Check its size: `small-q5_1` = 539,212,467 bytes, `small-q5_1` = 190,085,487 bytes, `base-q5_1` = 59,707,625 bytes. |

## Insertion failed / text went nowhere

VoiceFlow refuses to paste when it cannot prove the original window regained focus.

* If the target application was closed or navigated away, the text is copied to the clipboard (when
  "copy if insertion fails" is on) and a tray balloon says so. Use **Copy last corrected text**.
* If the target app runs **elevated** and VoiceFlow does not, Windows blocks synthesized input
  (UIPI). Run VoiceFlow at the same integrity level.
* Some terminals and remote-desktop clients block Ctrl+V. Switch **Insertion method** to
  **Send keystrokes** in Settings.
* If you click another window while VoiceFlow is processing, the focus check fails on purpose rather
  than pasting into the wrong place. For a selection edit the edited text is copied to the clipboard
  and the original selection is kept.

## The clipboard was not restored

VoiceFlow retries restoring the previous clipboard three times. Some applications hold the clipboard
open. The log records `Could not restore the previous clipboard contents`; the inserted text remains
on the clipboard in that case. Disable **Restore the previous clipboard** if an application conflicts.

## AI correction errors

Results are shown in a coloured banner at the **top** of the AI tab and in the footer, which is always
visible. A key typed into the box is stored in Windows Credential Manager automatically when you
press **Refresh models** or **Test connection**; there is no need to press Save key first.

| Symptom | Cause / action |
| --- | --- |
| `NotAuthorized` (401/403) | Key rejected, or the account cannot use the model. Replace the key (Settings → AI → Delete, then Save key) and check the model ID. |
| `RateLimited` (429) | Provider quota reached. The raw transcription is inserted; retry later or change provider. |
| `Timeout` | Raise **Request timeout** (5–120 s) or choose a faster/local model. |
| `Unknown` (404) | Wrong base URL or model. Press **Refresh models** and pick an ID from the list. |
| `InvalidResponse` | Endpoint is not actually OpenAI-compatible, or returned no text. |
| `UsageNotPermitted` | OpenCode Go is deliberately disabled; see `OPENCODE_API_TEST.md`. |

In every one of these cases the **raw transcription is inserted**, never lost.

## OpenCode Go

Go is available as a provider, but dictation through it is a **grey area**: the official documentation
describes Go for coding agents. Free checks are always allowed; dictation requires you to tick the
acknowledgment in Settings, and VoiceFlow identifies itself honestly (`voiceflow/0.1` plus
`x-opencode-session`).

| Result | Meaning / action |
| --- | --- |
| `403 ... OpenCode Go subscription required` | The key is valid but its **workspace has no active Go plan**. Open <https://opencode.ai/console>, select the workspace that shows the Go plan, go to **Account → Personal API keys**, create a key there and paste it into VoiceFlow. A Console login in the desktop app is not an API key. |
| `401 Unauthorized` | The key is wrong, expired or revoked. Create a new personal key. |
| `UsageNotPermitted` | You have not ticked the acknowledgment in Settings → AI. |
| Usage meters returned | Entitlement works. Tick the acknowledgment, Save, then **Send test correction** to make one explicit inference request. |

Go may treat non-coding traffic as outside its intended use and rate-limit it. If that happens, switch
to OpenAI, Anthropic, Gemini, Ollama/LM Studio, or OpenCode Console pay-as-you-go.

## A self-correction remains in the text

If you dictate “Voy a ir el lunes, no, mejor dicho, el martes” and both versions survive, the
dictation used a profile without the self-correction rule. **Minimal** is the only built-in profile
that deliberately omits it. Check **Settings → AI → Correction profile** (the global profile) and the
per-application rules: a rule for the target app overrides the global profile for dictation. Choose
**Clarity** (recommended) or **Faithful** for the text where corrections should be resolved.

A genuine negation is not a correction: “No quiero ir el lunes” stays as spoken, and a standalone
apology (“Perdón, llego tarde”) is not a self-correction. Natural connectors (“o sea”, “pues”,
“bueno”) are preserved in both profiles. If you want the self-correction behaviour
while keeping the *Minimal* style, add the rule to `MinimalPrompt` and accept that Minimal will then
make a semantic decision; that trade-off is a product choice, not a bug.

## I want to see what was dictated and what the model returned

Enable **Settings → Diagnostics → Privacy → Save raw and corrected transcripts to transcripts.log**, dictate once,
then press **Settings → Diagnostics → Open transcripts.log**. Each entry contains:

* the language, correction profile and provider/model;
* the `Kind`: `dictation` or `selection-edit`, plus the target application for edits;
* the recognition mode (`fixed`, `mixed` or `auto`) and the exact decoder terms, never audio;
* the audio duration and how long the correction took;
* the **raw Whisper transcript** (or, for an edit, the **selected text**);
* the **spoken instruction** for a selection edit;
* the **exact message sent to the model** (transcript/selection, instruction, locale hint and
  vocabulary);
* the **model answer**, or the error that prevented one.

The file is local, rotates at 2 MB and is off by default. Do not enable it on a shared machine.

## Settings keep resetting

A corrupt `settings.json` is ignored and defaults are used for that run (the log records it). Delete
the file to start clean. Invalid values are also repaired on load: unknown languages become `en-US`,
an unknown language-handling mode becomes `Fixed`, unsafe limits are clamped, invalid shortcuts return
to `Ctrl+Alt+Space`, an unknown shortcut mode becomes `Toggle`, the double-tap window is clamped to
200–600 ms and the minimum hold to 100–400 ms.

## MSIX registration problems

| Error | Fix |
| --- | --- |
| `0x80073CFF` / developer mode required | Enable **Settings → System → For developers → Developer Mode** |
| `0x800B0109` certificate not trusted | Trust the signing certificate in `LocalMachine\Root` (elevated), or use `RunDev.ps1` loose registration |
| Package already installed | `Get-AppxPackage -Name VoiceFlow \| Remove-AppxPackage`, then register again |
| "VoiceFlow is already running" | Exit the unpackaged instance (tray → Exit) before launching the packaged one; the mutex is shared |
| App launches but no tray icon | Check the notification-area overflow; inspect `crash.log` |

## Only one instance runs

VoiceFlow uses a per-user mutex (`Local\VoiceFlow.SingleInstance`). A second launch shows a message
instead of starting another tray icon. This is deliberate: two instances would fight over the global
shortcut.

## Verifying the environment independently

```powershell
# speech engines, microphone, hotkey conflict, credentials, real paste, API reachability
tools\VoiceFlow.Diagnostics\bin\Debug\net10.0-windows10.0.26100.0\win-x64\VoiceFlow.Diagnostics.exe --self-test
# reports are written to artifacts\self-test-*.md
```

The diagnostic window also offers a live speech test, read-only OpenCode endpoint probes and an
insertion self-test.
