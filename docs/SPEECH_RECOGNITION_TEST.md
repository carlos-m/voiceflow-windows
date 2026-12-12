# Windows speech recognition test

Performed on the test machine on **2026-11-26**. This document records what was actually
executed and observed. Nothing here is estimated or invented.

## 1. Question

Can the built-in Windows speech APIs provide continuous dictation in **Spanish (Spain, es-ES)** and
**English (United States, en-US)**, and what are the real limitations on the test machine?

## 2. Engines under test

| Engine | API | Location |
| --- | --- | --- |
| Windows Media (OneCore) | `Windows.Media.SpeechRecognition` — `SpeechRecognizer`, `SpeechRecognitionTopicConstraint(Dictation)`, `ContinuousRecognitionSession` | `src/VoiceFlow.Speech/WindowsMediaSpeechRecognizer.cs` |
| Windows desktop (SAPI) | `System.Speech.Recognition` — `SpeechRecognitionEngine`, `DictationGrammar`, `RecognizeMode.Multiple` | `src/VoiceFlow.Speech/SapiSpeechRecognizer.cs` |

Installed languages detected at runtime:

* WinRT `SpeechRecognizer.SupportedTopicLanguages`: `en-US`, `es-ES`
* SAPI `InstalledRecognizers()`: `MS-1033-80-DESK` (en-US), `MS-3082-80-DESK` (es-ES)
* OneCore tokens present in the registry: `MS-1033-110-WINMO-DNN`, `MS-3082-110-WINMO-DNN`

## 3. Method

1. A throwaway console probe (`Windows.Media.SpeechRecognition`) created a recognizer per language,
   added a dictation topic constraint, compiled it, then attempted a continuous session.
2. The production recognizers were exercised by `VoiceFlow.Diagnostics --self-test`, which starts a
   real microphone session, counts final utterances/hypotheses, stops cleanly and reports only counts
   and character lengths — never transcript content.
3. The `VoiceFlow.Diagnostics` window exposes the same engines with a language selector, Start/Stop,
   live transcription, microphone status, errors and Clear, for manual validation.

No audio was recorded to disk. No transcript text was written to the report.

## 4. Results

### 4.1 Windows Media (WinRT) — both languages

| Step | en-US | es-ES |
| --- | --- | --- |
| `new SpeechRecognizer(language)` | OK | OK |
| `CompileConstraintsAsync` with dictation grammar | `Success` | `Success` |
| `ContinuousRecognitionSession.StartAsync` | **FAILED** | **FAILED** |
| Error | `0x80045509` — "The speech privacy policy was not accepted prior to attempting a speech recognition" | same |

`0x80045509` is `SPERR_SPEECH_PRIVACY_POLICY_NOT_ACCEPTED`. Windows requires the user to accept its
speech privacy policy (Settings → Privacy & security → Speech). VoiceFlow does not bypass this OS
consent. The failure is surfaced as `SpeechErrorCode.PrivacyPolicyNotAccepted` with actionable
guidance, and the engine is not silently replaced.

**Conclusion:** the neural WinRT engine is present and its grammar compiles for both languages, but
continuous recognition cannot be validated on the test machine until the user grants consent. That is an
environment limitation, not a language-specific API limitation.

### 4.1b After consent was granted (2026-11-26, 11:12)

The Windows speech privacy policy was accepted on the test machine. `Windows Media` then **started**
successfully for `es-ES` (and `en-US`), but produced no recognized text. A controlled comparison over
the same real microphone window (7 seconds per engine/language, counts only) gave:

| Engine | Language | Final utterances | Hypotheses | Characters |
| --- | --- | --- | --- | --- |
| Windows Media | en-US | **0** | **0** | **0** |
| SAPI desktop | en-US | 1 | 4 | 4 |
| Windows Media | es-ES | **0** | **0** | **0** |
| SAPI desktop | es-ES | 1 | 6 | 8 |

The same microphone and time window produced text with SAPI and nothing with Windows Media, for both
languages. Starting successfully is therefore not proof that an engine works; this is exactly the
failure mode the product must not hide. VoiceFlow now prefers the verified SAPI engine in `Auto`,
keeps Windows Media selectable (it may work on other PCs), and reports "Windows Media started but
recognized no speech" instead of a generic error.

### 4.2 SAPI desktop — measured sessions

All sessions used the default microphone (several capture devices were present). Durations were
wall-clock; the microphone was open only for the session.

| Session | Final utterances | Hypothesis events | Characters returned | Result |
| --- | --- | --- | --- | --- |
| en-US, 5 s | 2 (repeat: 1) | 7 (10) | 18 (32) | started, captured, stopped cleanly |
| es-ES, 5 s | 2 (repeat: 0 — silent room) | 3 (0) | 6 (0) | started, captured, stopped cleanly |
| **en-US, 30 s continuous** | **4 (repeat: 5)** | 21 (46) | 52 (156) | continuous session survived pauses and produced multiple utterances |
| **es-ES, 30 s continuous** | **5 (repeat: 4)** | 67 (73) | 253 (225) | same, with more speech in the room |

Two independent runs per configuration are shown. The variance is expected: the engine only emits text
when it hears speech, and one 5 s Spanish window happened to be silent.

Both languages:

* report `available=True` from `SpeechRecognizerFactory.GetAvailabilityAsync`;
* start and stop without leaving the microphone open;
* emit partial hypotheses followed by finalized utterances;
* report `AlreadyRunning` if started twice;
* return `LanguageNotInstalled` for a culture with no recognizer (verified with `de-DE`) **before**
  opening the audio device.

### 4.3 Local Whisper (added after SAPI quality proved insufficient)

Win+H is **not** SAPI. Win+H voice typing is documented by Microsoft as a cloud service; the
`Windows.Media.SpeechRecognition` dictation grammar is also documented as a remote web service. SAPI
is the legacy on-device recognizer from 2006. To get modern quality without uploading audio,
VoiceFlow now includes a local whisper.cpp engine (`Whisper.net`, CPU).

Measured on a test machine with 8 logical cores, the same microphone and 7-second windows:

| Engine | Language | Finals | Characters | Time in StopAsync |
| --- | --- | --- | --- | --- |
| **Whisper `ggml-small-q5_1` (181 MB)** | en-US | 1 | 46 | **3,790 ms** |
| Whisper `ggml-small-q5_1` | es-ES | 1 | 53 | **4,253 ms** |
| Windows Media | en-US / es-ES | 0 | 0 | 3–10 ms |
| SAPI desktop | en-US | 2 | 56 | 428 ms |
| SAPI desktop | es-ES | 1 | 54 | 228 ms |

The time in `StopAsync` includes transcription; the first transcription in a process also loads the
model. The model is cached afterwards.

A deterministic text-to-speech benchmark (16 kHz mono, Spanish voice `Microsoft Helena`) measured:

| Model | Time | Transcript |
| --- | --- | --- |
| `ggml-small-q5_1` | 3,818 ms | “Hola, esto es una prueba dedicado con VoiceFlow. Quiero comprobar la calidad del reconocimiento en español, incluyendo números como 42 y nombres como Barcelona.” |
| `ggml-base-q5_1` | 1,312 ms | “Hola, esto es una prueba dedicado con Boyzflow…” (misheard the product name) |

The small model keeps `VoiceFlow`, `Barcelona` and the number (as digits); the base model is twice as
fast but loses proper nouns. `small-q5_1` was the default at the time; the default is now
`medium-q5_0` (section 4.6). An automated test synthesizes Spanish speech and asserts that the
transcription contains “prueba”, so the native runtime is verified on every test run.

### 4.2b Vulkan GPU runtime (added after the latency review)

`Whisper.net.Runtime.Vulkan` was added alongside the CPU runtime. Whisper.net selects Vulkan first
and falls back to CPU if the runtime is unavailable or fails. Measured on the same model and audio
(a Vulkan-capable GPU):

| Scenario | Language | Time |
| --- | --- | --- |
| First inference in a fresh executable (shader compilation) | es-ES | 9.8 s |
| First inference in a fresh executable | en-US | 11.5 s |
| Warm inference | es-ES | **815–920 ms** |
| Warm inference | en-US | **680 ms** |
| CPU inference for comparison | es-ES / en-US | 3.8–4.3 s |

The first executable that uses Vulkan pays a one-time shader compilation; the driver cache then
makes it ~0.8 s. VoiceFlow hides this with a background warm-up (a 0.6 s silent clip) two seconds
after startup:

* first launch of a new build: **~14.9 s** warm-up, once, in the background;
* later launches: **~1.7 s** warm-up, still in the background;
* each dictation afterwards: **~0.7–0.9 s** for 7 s of speech.

The app forces `RuntimeLibrary.Cpu` and rebuilds the model if the Vulkan runtime throws, so a missing
or broken Vulkan driver cannot break dictation. The MSIX includes both runtimes (~26 MB after
removing Linux/ARM binaries from the package).

### 4.3 End-to-end with AI (packaged app)

A real session targeted an application window with the packaged MSIX build:

```text
Whisper capture started for es-ES using ggml-small-q5_1.bin (181 MB)
Whisper produced 47 character(s) for es-ES            (7.5 s including first model load)
Enhancing transcript with opencode-go                  (47 characters)
Enhancement completed in 5988 ms using deepseek-v4.1-flash
Final text inserted into the original window
```

The AI step can dominate the latency; switching to `glm-5.3-flash` measured 1.6 s on a short sample
in the Settings test. Both models have 0-day retention according to the Go privacy table.

### 4.4 Incremental transcription for long dictations (implemented)

Long dictations no longer wait for one transcription of the whole file. `AudioChunker` keeps the
live 16 kHz PCM and, from ~5 s onward, cuts a chunk at the first 600 ms pause, keeping 250 ms of
the pause as a tail so no word is clipped. Completely pause-free audio has a hard 10 s ceiling, and
the ceiling prefers the last detected pause. Each chunk is written to its own temporary WAV and
transcribed on a background worker while capture continues; results are joined by index. On stop
only the final fragment is transcribed, and the full text goes to the AI in one request.

> The measurements below were taken with the previous 20/30 s chunking configuration. The 5/10 s
> defaults shorten the wait after Stop further but have not been re-measured on this machine.

Measured with the `--chunk-benchmark` mode of `VoiceFlow.Diagnostics` (synthesized Spanish speech,
16 kHz mono, 1.2 s pauses, Vulkan runtime, model warm). This run used `small-q5_1`, which was the
default at the time. The recording ends with a 5 s utterance that is still in progress, which is the
normal way a user stops:

| Path | Pieces | Time |
| --- | --- | --- |
| One-shot transcription of 53.4 s | 1 | **2,572 ms** |
| Chunks transcribed while speaking | 26.3 s + 20.4 s | 2,142 ms (1,223 + 919 ms) |
| **Wait after Stop** | last 6.7 s only | **453 ms** |

The same benchmark with the optional `medium-q5_0` model gives **4,866 ms** one-shot and **1,192 ms**
after Stop (chunks 2,560 + 2,052 ms), i.e. the same ~4x reduction. Total GPU work is about the same;
the gain is that almost all of it happens while the user is still speaking, so a one-minute dictation
no longer ends with a multi-second transcription wait.

The synthetic one-shot transcript had 940 characters and the incremental one 824. Reading both
(they are the benchmark's own synthetic text) showed why: the one-shot pass turned the final,
deliberately truncated 5 s sentence into a complete hallucinated sentence, while the chunked pass
transcribed only what was spoken. Chunking therefore did not lose speech, and it avoided a
window-boundary completion. Short dictations (< 20 s) take the direct one-shot path unchanged.

### 4.5 What was not measured

The brief's scenario list includes short and long sentences, natural pauses, punctuation, technical
vocabulary and language-specific accuracy. **No controlled scripted dictation was performed**, and no
transcripts were retained, so:

* **word error rate was not scored**;
* **punctuation behaviour on specific sentences was not scored**;
* **technical vocabulary accuracy was not scored**.

This is deliberate: the product must not store dictation content by default, and these tests would
have required retaining sample transcripts. What is proven is the platform capability: both languages
initialize, capture real audio, emit partial and final results, and support continuous sessions of at
least 30 seconds.

Observed qualitative limitation: the SAPI desktop recognizer frequently returns unpunctuated text and
inconsistent capitalization. The AI correction stage exists precisely to address this; with AI
disabled, raw unpunctuated text is inserted (never lost).

### 4.6 Why a dictation arrived uncorrected (2026-11-26, 19:00)

A dictation reached the application with recognisable ASR errors intact: a misheard company name,
a split word and a wrong verb form. The raw text was otherwise coherent, so the recognizer was not
the main fault. The log showed:

```text
AI enhancement failed: InvalidResponse OpenCode Go returned an empty correction.
Final text inserted into the original window.
```

Replaying a synthetic transcript with the same error types through a stored OpenCode Go credential
showed the cause: the Go models are reasoning models. With thinking enabled they spend the whole
`max_tokens` budget in `reasoning_content` and return `"content": null` with
`finish_reason: "length"`. The adapter correctly rejects an empty correction and the pipeline falls
back to the raw transcript — so **no correction was applied at all**, after 7–11 s of waiting.

Measured with the same transcript and the Faithful profile:

| Request | Result |
| --- | --- |
| `glm-5.3-flash`, thinking enabled, max_tokens 1024 | `content: null`, 1,024 reasoning tokens, `finish_reason: "length"`, 7.2 s |
| `deepseek-v4.1-flash`, thinking enabled | `content: ""`, `finish_reason: "length"` |
| `mimo-v2.6-flash`, thinking enabled | `content: ""`, `finish_reason: "length"` |
| `glm-5.3-flash` + `reasoning_effort: "none"` | correction returned in 2.3 s, 0 reasoning tokens |
| `deepseek-v4.1-flash` + `reasoning_effort: "none"` | correction returned in 2.5 s, 0 reasoning tokens |
| `gpt-6-luna` + `reasoning_effort: "none"` | correction returned in 1.5 s, 0 reasoning tokens |

Three fixes were adopted:

1. **`reasoning_effort: "none"`** on the OpenCode Go request, so the model answers instead of
   exhausting the token budget thinking. This is the actual bug behind the missing correction.
2. **A tighter Faithful prompt.** It now enumerates the ASR errors it must repair (homophones and
   verb agreement, split or joined words, misheard names, missing connectors, spurious words) and
   explicitly forbids notes, parentheses, alternatives or explanations, while still forbidding
   stylistic rewriting.
3. **A personal vocabulary** (Settings → AI), sent as “write exactly this form” for names the
   recognizer cannot know. Measured with two company names and a split word: `glm-5.3-flash`
   corrected both proper nouns in 2.5 s.

With those changes the same class of transcript came back corrected: the model kept natural
connectors and did not force a reading of ambiguous verb forms when both readings were valid
Spanish. Changing those would require knowing the speaker's intent.

The ASR model was compared during the investigation: `medium-q5_0` transcribed the synthetic sentence
perfectly, but costs 1.2 s instead of 0.45 s per 6.7 s fragment and a 514 MB download. It is **not**
the default. `small-q5_1` remains the default because the real sample's ASR output was intelligible
and the missing correction was the actual defect. `Get-WhisperModels.ps1 -Model medium` stays
available for anyone who prefers more ASR accuracy.

## 5. Decision

* **Whisper local is the only speech engine.** SAPI and Windows Media were removed after the
  measurements above: SAPI's accuracy was far below Whisper, and Windows Media started but produced
  zero results for both languages. Keeping them only added UI noise and misleading fallbacks.
* The model (`ggml-small-q5_1`, 181 MB) is required and downloadable from **Settings → Speech** (or
  `build/Get-WhisperModels.ps1`). It is not bundled in the MSIX (~26 MB). Whisper runs on the Vulkan
  GPU when available, with an automatic CPU fallback and a background warm-up at startup.
* Default language is `en-US`; `es-ES` is a first-class option. Never substitute one for the other
  silently. Whisper receives `es` or `en`; the correction model additionally receives the `es-ES`
  locale so it keeps European Spanish vocabulary.
* Keep the audio path entirely local. The AI provider receives text only.

## 6. Local Whisper — implemented

The native engines were measured and rejected (sections 4.1–4.2), so local Whisper is the only
recognizer:

* `WhisperSpeechRecognizer` captures 16 kHz mono PCM with NAudio and transcribes with whisper.cpp
  through `Whisper.net`; the model is loaded once per process and cached.
* Audio is transcribed in pause-bounded chunks after ~20 s (section 4.4), with a one-shot path for
  short dictations and a full-recording retry if a chunk fails.
* The temporary audio lives in a per-session directory under `%TEMP%` and is deleted after
  transcription. No recording, transcript history or transcript logging is kept, and no audio is
  uploaded.

| Criterion | Local Whisper (implemented) |
| --- | --- |
| Distribution | Native runtime + 181 MB model, downloaded once (not in the MSIX) |
| CPU / memory | Model resident in RAM; GPU (Vulkan) preferred, CPU fallback |
| Latency | ~0.7–0.9 s per 7 s of speech warm; long dictations amortize most work while speaking |
| Spanish / English | Both verified with real microphone captures and synthesized speech |
| Punctuation | Good with `ggml-small-q5_1`; the AI stage refines it |
| Privacy | Fully on-device |

### 6.1 Spanish with English technical terms (Sprint 5)

`SpeechSettings.LanguageMode` adds three ways to prepare the decoder: **Fixed** (original generic
prompt), **Mixed** (forced configured language plus English technical terms) and **Auto**
(`WithLanguageDetection`). Measured with `--asr-mixed` on the synthetic SAPI phrase “Voy a hacer
commit de los cambios, luego deploy a producción y revisamos el QBR el martes.”, three runs per
variant after a separate processor warm-up:

| Variant | English terms kept | Spanish anchors | Latency |
| --- | --- | --- | --- |
| `es` + generic | 0/3 | 3/3 | 484–558 ms |
| `es` + terms (Mixed) | 3/3 | 3/3 | 541–546 ms |
| `auto` + terms | 3/3 | 3/3 | 702–717 ms |
| `en` reference | 2/3 | 0/3 | 512–532 ms |

The generic prompt produced “camis”, “diploye” and “QVR”; Mixed transcribed the sentence exactly.
Mixed costs no measurable latency (the prompt adds tokens, not audio computation). Auto also keeps
the terms but adds ~175 ms and may choose a different language for another recording. This is TTS,
not a human recording: the result is a strong first signal, not a substitute for a real-voice test.
Reports are generated locally and are not versioned.

## 7. Reproduce

```powershell
# Headless: counts only, no transcript retention
tools\VoiceFlow.Diagnostics\bin\Debug\net10.0-windows10.0.26100.0\win-x64\VoiceFlow.Diagnostics.exe --self-test

# Incremental vs. one-shot transcription timings (synthesized speech, no microphone)
tools\VoiceFlow.Diagnostics\bin\Debug\net10.0-windows10.0.26100.0\win-x64\VoiceFlow.Diagnostics.exe --chunk-benchmark

# Spanish/English technical phrase: generic vs. Mixed vs. Auto vs. English
tools\VoiceFlow.Diagnostics\bin\Debug\net10.0-windows10.0.26100.0\win-x64\VoiceFlow.Diagnostics.exe --asr-mixed

# Manual: language selector, Start/Stop, live text, microphone status, errors, Clear
tools\VoiceFlow.Diagnostics\bin\Debug\net10.0-windows10.0.26100.0\win-x64\VoiceFlow.Diagnostics.exe
```

Automated coverage: `tests/VoiceFlow.Speech.Tests` verifies engine ordering, real availability,
Whisper transcription of synthesized speech, `AudioChunker` pause/ceiling boundaries,
double-start rejection and that the processor cache key includes model, language, mode and prompt
hash. `SpeechVocabularyTests` covers the term filter, deduplication, budget and prompt per mode.
