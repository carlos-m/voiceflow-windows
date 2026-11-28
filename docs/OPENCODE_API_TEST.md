# OpenCode API test and usage decision

Performed on **2026-11-26** from a test machine. No API key was supplied for the first
read-only probes; later, the key already stored by the user in Windows Credential Manager was used for
a **read-only** account check. No inference request was sent during development, so no allowance was
consumed by the tests.

## 1. Connectivity results (actual)

| Request | Result | Notes |
| --- | --- | --- |
| `GET https://opencode.ai/inference/go/v1/models` | **200 OK**, 49,432 bytes | Public model list, 37 models, no auth required |
| `GET https://opencode.ai/inference/v1/models` (Console) | **200 OK**, 137,432 bytes | 108 models listed |
| `GET https://opencode.ai/inference/go/v1/usage` without a key | **401 Unauthorized**, 70 bytes | `{"type":"error","error":{"type":"AuthError","message":"Unauthorized"}}` |
| `GET https://opencode.ai/inference/v1/usage` | **404 Not Found** | No usage endpoint at the Console base root |
| `POST https://opencode.ai/inference/go/openai/v1/chat/completions` (no key, no session header) | **400 Bad Request**, 206 bytes | `{"type":"error","error":{"type":"MissingSessionID",...}}` |
| Same POST with `x-opencode-session`, still no key | **401 Unauthorized**, 85 bytes | `{"error":{"type":"authentication_error","message":"OpenCode Go requires an API key"}}` |

Observed model metadata fields included `id`, `object`, `created`, `owned_by`, `name`,
`canonical_id`, `type`, `description`, `family`, `open_weights`, `knowledge`, `release_date`,
`last_updated`, `modalities` and `capabilities`.

The Go model list includes `deepseek-v4.1-flash`, `glm-5.3-flash`, `mimo-v2.6-flash`,
`deepseek-v4-pro`, `glm-5.3`, `grok-4.7`, `gpt-5.6-luna`, `gpt-6-luna`, `claude-haiku-5-5`,
`gemini-4-argon`, `kimi-k3`, `minimax-m3.1-flash`, `qwen3.8-flash`, `hy4`, plus decision and
embedding models.

Usage requires `Authorization: Bearer <key>` and returns one meter per limit:

```json
{
  "usage": {
    "rolling": { "status": "ok", "percent": 0, "resetsAt": "<ISO-8601>" },
    "weekly":  { "status": "ok", "percent": 0, "resetsAt": "<ISO-8601>" },
    "monthly": { "status": "ok", "percent": 0, "resetsAt": "<ISO-8601>" }
  }
}
```

`OpenCodeGoTextEnhancer.GetUsageAsync` parses exactly these fields. A mocked copy of this schema is
covered by an automated test.

## 2. Read-only credential check

`VoiceFlow.Diagnostics.exe --opencode-go-check` reads the credential stored in Windows Credential
Manager and calls **only** `/v1/usage` and `/v1/models`. It never prints the key and never sends
inference.

Possible outcomes:

| Check | Meaning |
| --- | --- |
| No stored credential | Configure a key in Settings first |
| `GET /v1/usage` → 200 | The key can read the three usage meters |
| `GET /v1/usage` → 401 | The key is invalid or was revoked |
| `GET /v1/usage` → 403 `OpenCode Go subscription required` | The key is valid, but its workspace has no active Go plan |
| `GET /v1/models` → 200 | The model catalogue is reachable |

**Interpretation:** API keys in OpenCode are scoped to one workspace, chosen when the key is
created. Using Go requires a key **from the workspace where the Go plan is active**. A subscription
login in the OpenCode app does not automatically authenticate an API key.

To fix it:

1. Open <https://opencode.ai/console> and select the workspace that shows the active **Go** plan.
2. **Account → Personal API keys → Add API key**, choose that workspace, create it and copy it once.
3. In VoiceFlow: **Settings → AI correction → OpenCode Go**, paste the key and press
   **Test connection**. The key is stored automatically. A working key returns the three usage meters
   (`rolling`, `weekly`, `monthly`) instead of 403.
4. Then tick the acknowledgment, **Save**, and press **Send test correction** for one explicit
   inference request.

If the Console shows no active Go plan on any workspace, the subscription is not attached to an API
key and Go cannot be used from VoiceFlow until it is.

## 3. Policy reading

Sources checked on 2026-11-26:

* <https://opencode.ai/docs/go/>
* <https://opencode.ai/legal/terms-of-service> (effective 2026-11-25)
* <https://opencode.ai/docs/console/api/>
* LiteLLM's provider documentation for OpenCode Go

Key points:

* The Go documentation says the service is **designed for OpenCode and other coding agents that
  produce similar types of requests**, and asks clients to send a real user agent and a stable
  `x-opencode-session` ID. It says traffic is monitored for abuse.
* The Terms require **personal/internal use** (not resale or making the key available to third
  parties) and prohibit purposes "not reasonably intended by OpenCode". They do **not** contain an
  explicit "coding only" clause, but the intended purpose is clearly the coding agent.
* LiteLLM documents calling Go with ordinary chat messages through its gateway
  (`opencode_go/glm-5.3-flash`, `completion(..., messages=[...])`), forwarding the session ID. That
  shows non-agent gateways are used in practice, but it is LiteLLM's documentation, not an OpenCode
  approval for dictation.

**Conclusion:** dictation from VoiceFlow is a **grey area**, not an explicit approval and not an
explicit prohibition. The account owner decides. VoiceFlow therefore:

* keeps Go **off for dictation until the owner ticks an informed acknowledgment** in Settings;
* allows the **free, read-only** diagnostics (usage and models) without that acknowledgment;
* identifies itself honestly as `voiceflow/0.1` and never imitates OpenCode, Codex or Claude Code;
* sends only plain recognized text, with small requests and a stable session ID;
* never sends audio;
* shows the server's refusal (including 403 "subscription required") instead of hiding it;
* is easy to disable if OpenCode restricts the use.

What VoiceFlow does **not** do: impersonate a validated coding client, fabricate coding traffic, share
the key with anyone, or resell access.

## 4. Adapter and UI controls

| Control | Behaviour |
| --- | --- |
| Provider | `opencode-go`, base `https://opencode.ai/inference/go` |
| User agent | `voiceflow/0.1` |
| Session | one stable `x-opencode-session` per app run, sent on every request |
| Inference gate | `OpenCodeGoTextEnhancer.EnhanceAsync` throws `UsageNotPermitted` until the owner acknowledges |
| Diagnostics | `Test connection` calls `/v1/usage` and `/v1/models` (no cost) |
| Inference test | `Send test correction` sends one short, non-personal sentence after an explicit confirmation dialog |
| Failure handling | the raw transcription is inserted if Go refuses or fails |
| Model default | `glm-5.3-flash` (0-day retention per the Go privacy table); alternatives: `deepseek-v4.1-flash`, `mimo-v2.6-flash` |
| Reasoning | `reasoning_effort: "none"` on every Go request. Without it, the Go reasoning models can spend the entire token budget in `reasoning_content` and return `content: null`; the adapter then reports an empty correction and the dictation is inserted uncorrected. |

Reproduced on 2026-11-26 with the same 293-character transcript and the Faithful profile:

| Model / request | Result |
| --- | --- |
| `glm-5.3-flash`, thinking enabled | `content: null`, 1,024 reasoning tokens, `finish_reason: "length"`, 7.2 s |
| `deepseek-v4.1-flash`, thinking enabled | `content: ""`, `finish_reason: "length"` |
| `mimo-v2.6-flash`, thinking enabled | `content: ""`, `finish_reason: "length"` |
| `glm-5.3-flash`, `reasoning_effort: "none"` | corrected text in 2.3 s, 0 reasoning tokens |
| `gpt-6-luna`, `reasoning_effort: "none"` | corrected text in 1.5 s, 0 reasoning tokens |

The adapter always sends `reasoning_effort: "none"`. The test suite asserts that field in the request
body.

### 4.1 Clarity profile and model choice (measured 2026-11-26)

The **Clarity** profile (default) repairs ASR errors, removes repeated ideas and false starts,
resolves ambiguity and allows a light rewrite. On a 120-word Spanish sample full of repetitions,
measured with `reasoning_effort: "none"`:

| Model | ZDR in Go | Time | Result |
| --- | --- | --- | --- |
| `glm-5.3-flash` | yes | 3.9 s | fixes accents, dequeísmo and repeated clauses; keeps some spoken fragments |
| `deepseek-v4-pro` | yes | 4.0 s | little cleanup |
| `qwen3.8-max` | yes | 4.6 s | good, still keeps one false start |
| `claude-haiku-5-5` | **no** | 2.1 s | cleanest: removes dangling fragments and duplicated ideas |
| `gpt-6-luna` | **no** | 3.3 s | good, but hallucinated on a shorter sample |

`glm-5.3-flash` stays the recommended model: it is zero-data-retention in Go and has the largest
allowance (60 vs. 15 for the others). Claude cleans more, but its Go entry declares `zdr: false`, so
it is a user choice, not the default. The model is editable in Settings → AI.

## 5. Console pay-as-you-go

Documented base URL is `https://opencode.ai/inference`, with the OpenAI-compatible chat path
`/openai/v1/chat/completions`. The provider `opencode-console` is implemented as an OpenAI-compatible
adapter with models from `https://opencode.ai/inference/v1/models`, a Bearer key and the session
header. It is billed to the Console workspace; VoiceFlow sends nothing until the user enables AI,
stores a key and dictates or presses a test button.

## 6. Reproduce

```powershell
# Free, read-only: reads the stored VoiceFlow/opencode-go credential, no inference
tools\VoiceFlow.Diagnostics\bin\Debug\net10.0-windows10.0.26100.0\win-x64\VoiceFlow.Diagnostics.exe --opencode-go-check

# Full local self-test (speech, insertion, credentials, public endpoints)
tools\VoiceFlow.Diagnostics\bin\Debug\net10.0-windows10.0.26100.0\win-x64\VoiceFlow.Diagnostics.exe --self-test
```
