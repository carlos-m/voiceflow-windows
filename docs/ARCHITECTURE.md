# VoiceFlow architecture

VoiceFlow is a tray application with two strictly separated processing stages:

```text
Microphone
   │  (audio stays local)
   ▼
Windows speech recognition            Stage 1 — on-device
   │  raw text
   ▼
VoiceFlow.Core (DictationController)  state machine + orchestration
   │  text only
   ▼
Configured AI provider (optional)     Stage 2 — text correction only
   │  corrected text (or the raw text if anything fails)
   ▼
Windows clipboard + Ctrl+V
   │
   ▼
Original application window

One smart shortcut
   │  start local recording immediately
   ├── parallel: probe selection (UI Automation or Ctrl+Insert)
   │
   ▼ at stop
   ├── no selection  → dictation pipeline above
   └── selection     → AI selection prompt → edited text
                          │
                          ├── same window? ── no: copy to clipboard, warn
                          ▼ yes
                   Ctrl+V replaces the selection
```

There is no chatbot, no browser, no Copilot/Claude UI automation, and no audio upload.

## Projects

| Project | Target | Purpose |
| --- | --- | --- |
| `src/VoiceFlow.Core` | `net10.0` | Domain models, interfaces, state machine, dictation pipeline, prompt, chunking, settings model, insertion logic (with IO abstracted) |
| `src/VoiceFlow.AI` | `net10.0` | Provider adapters and factory. The only project that knows provider HTTP shapes |
| `src/VoiceFlow.Speech` | `net10.0-windows10.0.26100.0` | `WhisperSpeechRecognizer` (local whisper.cpp via Whisper.net + NAudio), model locator/installer, availability probe |
| `src/VoiceFlow.Windows` | `net10.0-windows10.0.26100.0` | `WH_KEYBOARD_LL` shortcut hook with `RegisterHotKey` fallback, foreground window capture/activation, STA clipboard access, `SendInput`, Credential Manager, JSON settings, file logging |
| `src/VoiceFlow.App` | `net10.0-windows10.0.26100.0` | WinForms/Win32 tray shell, floating indicator, settings window, composition root |
| `tools/VoiceFlow.Diagnostics` | `net10.0-windows10.0.26100.0` | Phase 1/2 diagnostic window plus `--self-test` headless verification |
| `tests/*` | mixed | 201 automated tests (see below) |

Dependency direction: `App → AI, Speech, Windows → Core`. Core references nothing Windows-specific,
so providers and recognizers can be replaced without touching the pipeline.

## Key interfaces

| Interface | Responsibility |
| --- | --- |
| `ISpeechRecognizer` | Start/stop/cancel a local recognition session, raise partial and final text, report structured errors |
| `ISpeechRecognizerFactory` | Engine ordering (`Auto` → Windows Media → SAPI), engine creation, availability report |
| `ITextEnhancer` | `EnhanceAsync`, `ValidateConnectionAsync`, `GetAvailableModelsAsync`, `Capabilities` |
| `ITextEnhancerFactory` | Build the configured provider from provider-neutral settings; return `null` when unconfigured |
| `ITextInjector` | Insert into the captured window, or copy to the clipboard as an explicit fallback |
| `ISelectionCaptureService` | Capture the current selection (UI Automation first, Ctrl+Insert fallback), report selected/empty/failed and restore the clipboard |
| `IUiAutomationSelectionReader` | Read `TextPattern.GetSelection()` from the focused element or target window and report whether TextPattern is supported; Windows-only implementation in `VoiceFlow.Windows` |
| `VoiceCommandRouter` | Pure decision: selection + AI availability → dictation, selection edit or unavailable. No Win32 dependency |
| `AppProfileResolver` | Pure process-name → profile resolution for dictation, with the global profile as fallback |
| `IHotkeyService` | Register/unregister the single global shortcut, probe availability without changing it, and report the Win32 error. The app implementation is `GlobalHotkeyHook` (low-level hook) with a `Win32HotkeyService` fallback |
| `ISettingsService` | Load/save/observe settings |
| `ICredentialStore` | Store per-provider secrets in Windows Credential Manager |
| `IAppLogger` | Append-only diagnostics with secret redaction |

## Dictation state machine

`DictationStateMachine` rejects every transition not in this table, so the UI can never show a state
the pipeline is not in.

| From | Allowed next |
| --- | --- |
| Ready | Initializing |
| Initializing | Listening, Error, Ready |
| Listening | Processing, Error, Ready (cancelled) |
| Processing | Inserting, Completed (no auto-insert), Error, Ready |
| Inserting | Completed, Error |
| Completed | Ready, Initializing |
| Error | Ready, Initializing |

`DictationController.ToggleAsync` and `SelectionEditController.ToggleAsync` are serialized by their own
semaphores: the second press stops, enhances and inserts or replaces; presses while processing are
ignored. `SelectionEditController` reuses `DictationState` and `DictationStateMachine` for the
indicator, but has its own state machine, semaphore and outcome.

The single shortcut starts local recording immediately and starts the selection probe in parallel.
When the user stops, `VoiceCommandRouter` makes the decision: a captured selection is processed as a
selection edit (or refused if AI is unavailable); no selection runs the normal dictation pipeline; a
failed probe is treated as no selection so dictation is never discarded, and VoiceFlow retries the
probe once when the user stops. The recognized text is passed to
`DictationController.SelectionEditHandler`, which calls
`SelectionEditController.ProcessInstructionAsync` for edits. There is no pre-recording wait, and the
selection is never captured twice.

## Global shortcut and gesture modes

`RegisterHotKey` only reports the press, so the dictation shortcut moved to a low-level keyboard hook
(`GlobalHotkeyHook`, `WH_KEYBOARD_LL`). It matches the exact recorded gesture (modifiers plus virtual
key, including OEM keys such as `Ctrl+<` / `VK_OEM_102`), ignores auto-repeat and the keys VoiceFlow
itself synthesizes (marked in `dwExtraInfo`), and swallows only that key's press/release so the target
application does not receive them. Other combinations, including Enter/Space/Escape while listening,
pass through untouched. Keys injected by mouse buttons, macro tools or accessibility software are
accepted; because their tap has no reliable hold, `AppHost` routes them through a second machine fixed
to Toggle, so one click starts and the next stops regardless of the keyboard mode.

The hook is only a sensor: `HotkeyGestureStateMachine` in Core is pure and turns timestamped
`KeyDown`/`KeyUp` events into `Start`, `Stop`, `Lock`, `Cancel` or `Ignore`, so every mode is tested
without Win32.

| Mode | Behaviour |
| --- | --- |
| `Toggle` | Press starts; the next press stops. |
| `Hold` | Press starts; release after `MinimumHoldMs` stops and inserts; a shorter tap is cancelled. |
| `HoldOrDoubleTap` | A normal hold is push-to-talk. A release before `MinimumHoldMs` opens a `DoubleTapWindowMs` window; a second press inside it locks the session until the next press. A lone quick tap is cancelled by the window timer, so it inserts nothing. |

`AppHost` forwards hook events to the machine and owns the session orchestration. If the release
arrives while the controller is still `Initializing` (Whisper model load), the stop is deferred and
applied as soon as the state reaches `Listening`. The smart selection probe is unchanged: it starts
in parallel when the session reaches `Listening`. When the hook cannot be installed (antivirus,
group policy, RDP shell restrictions) `GlobalHotkeyHook` falls back to `RegisterHotKey`, forces Toggle
because there is no release, logs the Win32 error and shows a tray warning. The hook is released on
exit, on a shortcut change and while the settings recorder is capturing keys.

## Stage 1 — speech recognition

There is one engine: `WhisperSpeechRecognizer`. It records 16 kHz mono PCM with NAudio and
transcribes locally with whisper.cpp (`Whisper.net`). The model (`ggml-small-q5_1.bin`, 181 MB) is
loaded once per process and cached; the temporary WAV is deleted immediately after transcription.
Audio never leaves the machine. The processor is built with a short language-specific decoder prompt
(product name, punctuation, accents) that keeps the model from producing phonetically plausible
nonsense.

For long dictations the recognizer is incremental, not one-shot: `AudioChunker` buffers the live PCM
and, from ~5 s of audio onward, cuts a chunk as soon as it sees 600 ms of silence (250 ms of the
pause is kept as a tail so no word is clipped). A hard 10 s ceiling applies to completely pause-free
audio, preferring the last pause. Each completed chunk is written to its own temporary WAV and
transcribed on a background worker while capture continues; results are stored by index and joined in
order. On stop, only the final fragment is transcribed, then the complete text goes to the AI stage
in one request. Short dictations never cut and take the same path with a single chunk. `StopAsync`
transcribes the tail, so the controller keeps a 120 s budget; if any chunk fails, the recognizer
retries the full session WAV once and keeps the completed chunks only if that also fails.

The native runtime prefers **Vulkan** (GPU) and falls back to **CPU** automatically. VoiceFlow also
warms up the model and shader pipeline in the background after startup, so the first real dictation
does not pay the load/compile cost; a native failure forces the CPU runtime and clears the cached
processors. Measured: ~0.8 s for 7 s of Spanish speech on the a Vulkan-capable GPU, ~4 s on CPU.

The legacy `Windows.Media.SpeechRecognition` and SAPI engines were removed after measurement: SAPI's
accuracy was far below Whisper, and Windows Media started but produced zero results for both
languages on the verified PC. Only `WhisperLocal` is exposed; legacy enum values remain in
`SpeechEngineKind` solely so older `settings.json` files still deserialize, and normalization maps
them to Whisper.

`StopAsync` transcribes the remaining tail, so the controller keeps a 120 s budget; there is no
second engine to fall back to. If the model is missing, start fails with a clear `NotSupported` error
and Settings offers a one-click download (`WhisperModelInstaller`, 181 MB from the official
whisper.cpp repository).
No silent language substitution: `es-ES` and `en-US` are explicit settings.

### Language handling and technical English terms

`SpeechSettings.LanguageMode` has three values and is normalized to `Fixed` when a settings file
contains anything else:

* **Fixed** (product default): force the configured language and keep the original generic prompt.
* **Mixed**: force the configured language and append a bounded list of English technical terms to
  the decoder prompt (`SpeechVocabulary.BuildDecoderPrompt`).
* **Auto**: call `WithLanguageDetection()` and let Whisper choose the language per recording.

`DictationController` and `SelectionEditController` build the term list with
`SpeechVocabulary.BuildPromptTerms` and pass the mode plus the filtered terms in
`SpeechSessionOptions`. Built-in engineering/product/sales terms (commit, deploy, merge, pipeline,
KPI, OKR, QBR…) come first so they always fit; `AiSettings.Vocabulary` fills the rest of the budget,
so the user's own product names and acronyms reach the recognizer too. The filter rejects sentences,
over-long values and prompt-breaking characters, deduplicates without case and is bounded to
60 terms / 600 characters. `WhisperSpeechRecognizer` forwards the mode and terms on every chunk,
including the pre-transcription `PrepareModelAsync` warm-up.

`WhisperTranscriber` keys its processor cache by **model + effective language + mode + SHA-256 of the
exact prompt**. Building a processor for a different key disposes the previous one immediately, so a
mode or vocabulary change never leaves a stale prompt resident. This is deliberately a one-processor
cache: VoiceFlow runs one dictation at a time and the Whisper model itself stays loaded per model path.
The prompt is a short context line plus the term list; it contains no user text and is never written
to the journal (only the mode name and the terms are recorded, with the transcript metadata).

Measured with `VoiceFlow.Diagnostics --asr-mixed` (synthetic Spanish SAPI sentence, `small-q5_1`):

| Variant | English terms kept | Spanish anchors | Latency |
| --- | --- | --- | --- |
| `es` + generic | 0/3 | 3/3 | 484–558 ms |
| `es` + terms (Mixed) | 3/3 | 3/3 | 541–546 ms |
| `auto` + terms | 3/3 | 3/3 | 702–717 ms |
| `en` reference | 2/3 | 0/3 | 512–532 ms |

Mixed is the only mode that fixes the English terms without slowing transcription; Auto works but
adds ~175 ms and its language decision can change per recording. Product default remains `Fixed`;
`Mixed` is available for mixed-language dictation. The benchmark uses TTS, not a human voice; see
`ROADMAP.md` and the generated local reports.

### Spoken formatting commands

`VoiceCommandProcessor` (`VoiceFlow.Core.Text`) is a pure, deterministic pass between the normalized
Whisper transcript and the correction request. It is enabled by
`GeneralSettings.VoiceCommandsEnabled` (Off by default) and is called only from
`DictationController.StopAndFinishAsync`, before `PromptComposer.Create`. `SelectionEditController`
never calls it: a spoken selection instruction is data, not a formatting command.

The processor understands Spanish and English phrases. Multi-word commands (`punto y aparte`,
`nueva línea`, `abre paréntesis`, `new paragraph`, `open quotes`, …) match on Unicode word
boundaries and therefore work inside a sentence. One-word commands (`coma`, `guion`, `comma`,
`period`, `colon`, `semicolon`, `hyphen`) are only applied when they are the complete clause, which
protects ordinary sentences such as “la coma es un signo” or “un guion largo”. Content inside an
existing quotation (`«…»`, `“…”`, `"…"`) is replaced by an inert placeholder before the pass, so a
quoted example is never interpreted. Capitalization commands (`todo en mayúsculas`,
`todo en minúsculas`, `all caps`, `all lowercase`) transform the remaining text; `mayúscula`
capitalizes the next word when it starts a clause.

List requests are not deterministic: the processor only detects them (`VoiceListStyle.Bulleted`
or `Numbered`) and leaves the phrase in the text. When AI correction is enabled,
`PromptComposer.BuildUserMessage` adds an explicit formatting rule (one item per line, no invented
or reordered items, no repetition of the command phrase). When AI is off or the request fails, the
text is inserted as-is, the session gets a `Notice`, and the tray shows that lists need AI.

The processor output is the fallback text whenever the model is unavailable. `DictationSession`
keeps both `RawText` (Whisper) and `FormattedText`; the opt-in journal writes the raw transcript
under `--- whisper`, the deterministic result under `--- formatted` and the model answer under
`--- model`. Commands are local: they add no request and never send audio anywhere.

## Stage 2 — text correction

`PromptComposer` wraps the transcript in `<transcript>` delimiters and attaches the provider-neutral
system prompt from `TextEnhancementProfiles` (the brief's 18 rules, kept in the Standard profile). The
user message also carries a
**locale hint** derived from the configured speech language: `es-ES` asks for European Spanish
spelling, grammar and vocabulary and forbids switching to Latin American Spanish; `en-US` asks for US
English. It also forbids inventing words or substituting synonyms. Only the speech locale is used —
no IP address, geolocation or device region is sent.

The user message also carries the optional **personal vocabulary** (`AiSettings.Vocabulary`, edited
in Settings → AI): names, brands and terms the corrector must write exactly when a similar-sounding
word appears. This is how names the recognizer cannot know (a company name, a product) are fixed
reliably without rewriting anything else. Clarity, Faithful and Selection-edit system prompts also
contain an explicit rule to keep technical terms that are in English and never translate or
castilianize them, so the correction step cannot undo what Mixed-mode recognition preserved.

### Self-corrections

`ClarityPrompt` and `FaithfulPrompt` carry an explicit self-correction rule. When the speaker
abandons an attempt and replaces it — “no”, “no, mejor dicho”, “perdón”, “quiero decir”, “en
realidad”, or the English equivalents — the model keeps only the final version and deletes the
abandoned words, even mid-sentence. Both prompts also state that these markers introduce a
correction only when a replacement follows, so a real negation (“No quiero ir el lunes”) and an
apology (“Perdón, llego tarde”) survive, and that natural connectors (“o sea”, “pues”, “bueno”) and
verb tense are never changed.

`MinimalPrompt` does not contain this rule by design: Minimal is the conservative cleanup profile and
must not make semantic decisions about what the speaker meant. There is no regex or deterministic
rewriter; the decision stays in the model so complex corrections are handled in context. The rule is
covered by `PromptAndChunkingTests` and was measured against the real `glm-5.3-flash` provider; see
the Sprint 4 state in `ROADMAP.md`.

### Per-application profiles

`AiSettings.AppProfiles` is an ordered list of `AppProfileRule(Process, ProfileId)`. Before a
dictation request is built, `DictationController` calls
`AppProfileResolver.Resolve(session.Target?.ProcessName, settings.Ai.ProfileId, settings.Ai.AppProfiles)`.
The resolver normalizes both sides (trim, lowercase, one optional trailing `.exe`) and returns the
first matching rule; no match, an empty process or a null target returns the global
`Ai.ProfileId`. The resolved profile is used for `PromptComposer.Create` and written to the journal
together with the target application. The speech language is not selected per application.

`SettingsDefaults.Normalize` repairs rules loaded from disk or edited by hand: invalid profile ids
are removed (validated through `TextEnhancementProfiles.Get`), duplicated processes keep the first
rule, and the list is capped at 50. The settings UI offers a process/profile list with add/remove and
presets for chats, email and code/terminals.

Selection editing is deliberately outside this mechanism. `SelectionEditController` always uses
`TextEnhancementProfiles.SelectionEdit`, regardless of any matching application rule, because the
spoken instruction already defines the edit and a correction profile would change its contract.

`OpenCodeGoTextEnhancer` sends `reasoning_effort: "none"`. The Go models are reasoning models: with
thinking enabled they can spend the entire `max_tokens` budget in `reasoning_content` and return
`content: null`, which the adapter correctly rejects as an empty correction and the pipeline replaces
with the raw transcript. Disabling reasoning yields `finish_reason: "stop"`, zero reasoning tokens and
a correction in about 2 s instead of an empty answer after 7–11 s.

`ChunkingTextEnhancer` splits **the transcript** (not the composed instructions) at sentence or word
boundaries, rebuilds a complete request for each chunk so the locale hint survives, and joins the
corrected chunks. `ProviderCapabilities` advertises model listing, system-prompt support, temperature
support, input limits and whether a key is required.

Adapters:

| Provider id | Adapter | API |
| --- | --- | --- |
| `mock` | `MockTextEnhancer` | Local normalization only; default |
| `openai` | OpenAI-compatible | `POST /chat/completions`, `GET /models` |
| `openai-compatible` | OpenAI-compatible | user base URL + model |
| `ollama` / `lmstudio` | OpenAI-compatible | local base URL, no key required |
| `anthropic` | `AnthropicTextEnhancer` | `POST /v1/messages` with `x-api-key` + `anthropic-version` |
| `gemini` | `GeminiTextEnhancer` | `POST /models/{model}:generateContent` with `x-goog-api-key` |
| `opencode-console` | OpenAI-compatible | `https://opencode.ai/inference/openai/v1`, session header |
| `opencode-go` | `OpenCodeGoTextEnhancer` | gated; see `OPENCODE_API_TEST.md` |

Temperature is omitted unless it is greater than zero, because several reasoning models reject
`temperature` with HTTP 400. Error mapping is centralized: 401/403 → `NotAuthorized`,
429 → `RateLimited`, 5xx → `ProviderUnavailable`, invalid JSON → `InvalidResponse`,
request timeout → `Timeout`, transport failure → `Network`.

## Selection editing (voice edit)

`SelectionEditController` is deliberately separate from `DictationController` for the editing logic:
a selection edit never inserts raw speech. The single shortcut starts the normal dictation
recording immediately and probes the selection in parallel; when the user stops,
`VoiceCommandRouter` chooses what the recording meant. One edit interaction is:

1. **Start recording immediately.** `DictationController` captures the target and opens the local
   Whisper microphone without waiting for any selection check.
2. **Parallel selection probe.** At the same time, AppHost starts `SelectionCaptureService` against
   the captured target. It first asks `UiAutomationSelectionReader` for
   `TextPattern.GetSelection()` from the target thread's focused control, then the window root and its
   direct children. The reader reports whether the control exposes TextPattern: a supported control
   with no selection is authoritative and starts dictation without touching the clipboard. Only an
   unsupported control falls back to clipboard capture: save the clipboard, write a unique sentinel,
   send **Ctrl+Insert** with `SendInput`, poll for at most the remaining budget, and always restore
   the original clipboard. UIA is bounded to ~800 ms of the ~2 s budget (real cross-process
   TextPattern queries can take 600–800 ms); the rest is reserved for Ctrl+Insert. Ctrl+Insert is
   used instead of Ctrl+C so a terminal running a process is never sent SIGINT. If the probe fails
   (for example another app holds the clipboard open), VoiceFlow retries once when the user stops;
   if it still cannot decide, it dictates instead of blocking the session. It never falls back to
   Ctrl+C.
3. **Smart decision at stop.** The dictation controller receives the normalized recognized text and
   invokes `SelectionEditHandler`. `VoiceCommandRouter` receives the probe result and whether AI is
   enabled. A captured selection means edit; no selection or a failed probe continues as dictation;
   a selection without AI produces a failure result and nothing is inserted.
4. **Edit.** `PromptComposer.CreateSelectionEdit` wraps the instruction and selection in separate
   `<instruction>` / `<selection>` blocks and attaches `TextEnhancementProfiles.SelectionEditPrompt`.
   The prompt applies only the instruction, returns only the edited text, preserves facts, names,
   numbers, tone and connectors (“o sea”, “pues”, “bueno”), translates only when asked and makes the
   smallest useful change when the instruction is ambiguous. The **selected text's language and
   regional variety win over the dictation language**: selecting English text while dictating in
   Spanish and saying “improve the wording” keeps English. The normal `ITextEnhancerFactory`
   provider, timeout, locale hint and vocabulary are reused. Providers that advertise
   `SupportsSystemPrompt = false` (the offline mock normalizer) are refused with a clear message,
   because pasting their output would paste the prompt itself.
5. **Verify and replace.** Before pasting, the controller checks that the original window still
   exists and is foreground. If it changed, the edited text is copied to the clipboard and a warning
   is shown instead of pasting. Otherwise `ClipboardTextInjector` re-activates the target, pastes and
   restores the previous clipboard. The original selection is replaced because Ctrl+Insert does not
   clear it.
6. **Journal.** With the opt-in journal enabled, the entry has `Kind = "selection-edit"`, the
   selected text (`--- selection`), the spoken instruction (`--- instruction`), the exact request,
   the model answer or error, the target process name, the instruction duration and the AI time.
   Spoken formatting commands are not applied to the instruction, even when
   `GeneralSettings.VoiceCommandsEnabled` is on.

Failure rules are strict: AI disabled, unconfigured, failing, timing out, returning empty, or a
selection over the input limit all leave the original selection untouched and raise a clear message.
Escape while listening cancels without pasting.

## Preservation rules

* If the provider is disabled, unconfigured, times out, returns empty text, or throws, the **raw
  transcription is inserted** and the session note records why.
* If insertion fails, the final text is kept in memory, offered from the tray menu, and copied to the
  clipboard when "copy on failure" is enabled.
* Empty recognitions produce an error, never an empty insert.
* Selection edits never fall back to raw speech: if any stage after capture fails, nothing is pasted
  and the existing selection is kept.
* There is no persistent transcript history by default. The opt-in transcript journal
  (`transcripts.log`) records the raw transcript (or the selected text), the instruction, the request
  and the model answer locally, rotates at 2 MB and can be enabled in Settings → Diagnostics →
  Privacy. Entries
  carry `Kind` (`dictation` or `selection-edit`), the resolved profile and the target application;
  for edits they also carry the spoken instruction.

## Insertion

1. At the first shortcut press, `Win32TargetWindowProvider` captures the foreground HWND, PID,
   process name and title. VoiceFlow's own windows, the desktop and the taskbar are ignored; a recent
   external target is used only if a VoiceFlow window happened to be foreground.
2. At insertion time the injector verifies `IsWindow` + `IsWindowVisible`, saves the clipboard
   (`IDataObject`, all formats, best effort, 20 MB per format cap), and puts the final text on the
   clipboard.
3. `Win32WindowFocusService` reactivates the target with `AttachThreadInput` + `ShowWindow` +
   `BringWindowToTop` + `SetForegroundWindow`, then the injector verifies that the target (or its root
   owner) really is foreground. It will not paste into an unrelated window.
4. `SendInput` sends Ctrl+V. After a settle delay the previous clipboard is restored with retries.
5. Clipboard work runs on a dedicated STA thread so it is independent of the UI thread.
6. `TypeText` mode sends Unicode keystrokes instead of pasting, for applications that block paste.
7. Selection capture uses the same focus verification but a separate path: UIA `TextPattern` when
   available, otherwise Ctrl+Insert with a temporary sentinel and a guaranteed clipboard restore.

## The floating indicator

`IndicatorForm` is a `WS_EX_NOACTIVATE` layered window rendered with `UpdateLayeredWindow`, so its
rounded corners and soft shadow are per-pixel smooth and it never takes focus. Normal states use a
compact 76×20 pill on a 92×30 canvas at 100% DPI (a third smaller than the previous 112×28), drawn
at 90% opacity. Only an error expands to the full 208×52 pill so the message stays readable. It is
anchored 8 px to the **left of the text caret** captured when dictation starts (flipping right if
there is no room, clamped to the monitor) and stays there. `CaretLocator` uses `GetGUIThreadInfo`
for classic Win32 controls and a background UI Automation `TextPattern` lookup for Chromium, Electron
and other apps that draw their own caret; when neither exposes a caret it anchors to the rectangle of
the **focused input**, so the pill always appears next to the field that will receive the text and
never follows the mouse pointer. Listening is a 9-bar live waveform; Initializing,
Processing and Inserting show a small neural pulse (four nodes, links and travelling packets) instead
of text; Completed is a check. Error shows an amber alert, a short reason and a copy glyph. Animation
runs on a 33 ms UI timer. The window fades in and out and ignores `WM_MOUSEACTIVATE`. Clicking an
error pill copies the preserved text.
While listening, a low-level keyboard hook (active only in that state) accepts **Enter** or **Space**
to finish and **Escape** to cancel, swallowing those keys so they do not reach the target app;
modifier combinations pass through. `--preview-indicator` cycles every state without touching the
microphone.

## Settings, credentials, logging

* Settings: `%LOCALAPPDATA%\VoiceFlow\settings.json`, atomic write, enum values as strings.
* Shortcut recorder: `HotkeyEditor` uses a focusable `HotkeyRecorder` that captures the next key
  event, including OEM punctuation and `VK_OEM_102` (`Ctrl+<`). Ctrl/Alt/Shift come from the key
  event; Win remains an explicit checkbox because Windows normally consumes it. `HotkeyFormat`
  parses and formats the recorded virtual key, with friendly symbols for punctuation keys. The
  recorder calls `IHotkeyService.CheckAvailability`, which registers a probe hotkey under a second
  id and releases it immediately, so conflicts are shown without unregistering the active shortcut.
  The Save path checks availability again and, if a race makes registration fail, restores and
  persists the previous shortcut. **Shortcut behaviour** (`HotkeyMode`) and its two timings are saved
  in the same `general` block and normalized on load: unknown modes become `Toggle`, the double-tap
  window is clamped to 200–600 ms and the minimum hold to 100–400 ms.
* Secrets: Windows Credential Manager generic credentials named `VoiceFlow/{providerId}`. Secrets are
  never written to settings, logs, diagnostics or exports.
* Logs: `%LOCALAPPDATA%\VoiceFlow\logs\voiceflow.log`, 2 MB rotation, 3 files retained. Logs contain
  metadata, never transcripts or keys; `LogRedaction` strips bearer tokens and `sk-`/`oc_sk-`/`AIza`
  shaped strings defensively.

### Settings window layout

`SettingsForm` is presentation-only: it reads `ISettingsService.Current` into the same controls and
writes the same `AppSettings` clone on **Save**. The old `TabControl` was replaced by a 220 px
sidebar plus a scrollable content area with five sections: **General, Speech, AI correction,
Diagnostics, About**.

* **Sidebar** (`SidebarNavButton`): brand block, five entries and the version. The selected entry has
  an accent bar, a soft blue background and bold text; hover is a neutral tint. Each entry is a
  focusable `PageTab` with a visible focus rectangle and an accessible selected state.
* **Cards** (`CardPanel`): dark, 12 px radius, `#262E38` border, 24 px padding on the `#0B0E13`
  page. The palette mirrors the floating indicator: `#161B22` panels, `#1B212A` raised surfaces,
  `#F2F5F9` primary text, `#AAB4C0` secondary text, `#AEC4DA` accent, `#7EC9A8` success and
  `#E06C75` danger. `Application.SetColorMode(SystemColorMode.Dark)` makes native combo boxes,
  scrollbars, list headers and message boxes match. Card titles are 13 pt semibold; descriptions
  are 9 pt `#AAB4C0`. Content is built with
  `TableLayoutPanel`/`FlowLayoutPanel` and the `AddCard`, `AddRow`, `AddFieldRow`, `AddTwoFieldRow`,
  `AddToggleRow` and `AddButtons` helpers, so no absolute positions are used and long text wraps.
* **Controls** (`UI/ModernControls.cs`): `ToggleSwitch` for booleans (44×24, keyboard Space/Enter,
  exposed as a checked `CheckButton` with a default action), `ModernButton` for primary (accent,
  white text), secondary (white with border) and destructive (red) actions, `FieldShell` for 32 px
  rounded text/numeric fields and `ComboFrame` for combos. Focused fields draw an accent border;
  disabled fields use a muted surface.
* **Sections**: General → Startup, Shortcut, Insertion, Voice commands. Speech → Language, Model.
  AI correction → Provider, Correction, Vocabulary, Application rules. Diagnostics → Privacy,
  Diagnostics. About → version, storage paths and privacy summary. The diagnostic-log and transcript
  journal switches moved from General to **Diagnostics → Privacy**; no other setting moved.
* **Footer**: fixed 72 px bar with the status message on the left and **Save / Cancel** on the right.
  Cancel closes without persisting; Save still validates the shortcut, saves atomically and
  re-registers the hotkey exactly as before.
* **DPI and accessibility**: `AutoScaleMode.Dpi` with 96 DPI design units, auto-sizing rows and a
  working-area clamp in `OnLoad`. The layout was checked at 100 % native and with 1.25×/1.5× scale
  passes; the test setup used 96 DPI monitors, so per-monitor DPI relies on the standard
  WinForms scaling path. Nav entries, toggles and buttons expose names, roles, states and focus
  rings; selected state never relies on colour alone.

## Packaging

`packaging/AppxManifest.xml` declares `uap10:RuntimeBehavior="packagedClassicApp"`,
`uap10:TrustLevel="mediumIL"`, `runFullTrust` and the `microphone` device capability. The app is a
full-trust Win32 executable (`EntryPoint="Windows.FullTrustApplication"`). MSIX gives the app package
identity, which Windows speech recognition requires for its privacy consent flow.

## Documented UI deviation

The brief specifies WinUI 3. The reference build environment has no Visual Studio, no Windows SDK and
no administrator access, so the WinUI 3 XAML toolchain is unavailable (see `ENVIRONMENT.md`). WinUI 3
was also a poor fit for two hard requirements: a no-activate floating pill and low memory/startup cost.

The shell is therefore native Win32/WinForms: a tray icon, a `WS_EX_NOACTIVATE` rounded indicator,
and a settings dialog. It is not a browser or Electron UI. Everything except the shell is independent
of WinForms, so a WinUI 3 shell can be added later without touching speech, AI or insertion code.

## Extensibility

* **Whisper / faster-whisper:** Whisper is the built-in engine. Adding another local engine means
  implementing `ISpeechRecognizer` and registering it in `SpeechRecognizerFactory`; the pipeline,
  settings and UI treat engines as interchangeable.
* **New AI providers:** add an `ITextEnhancer` adapter plus a `ProviderDescriptor`; no Core changes.
* **Custom gateways:** `openai-compatible` accepts any base URL and model at runtime.
* **New languages:** add a `SpeechLanguage` and ensure the Windows speech pack is installed;
  availability is reported honestly rather than assumed.
