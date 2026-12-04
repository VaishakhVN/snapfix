# ADR 0011: The Anthropic provider adapter (Milestone 5, PR 5)

- Status: **Accepted**. Approved on 2026-12-04 as M5 PR 5 for offline implementation, with the owner's refinements.
- Date: 2026-12-04
- Builds on ADR 0008 (the model session), ADR 0009 (the usage ledger) and ADR 0010 (photos for the model).
- **Offline only.** Every test uses a stub HTTP handler, a dummy key and synthetic JSON. No live model lookup, token
  counting, inference, customer data transfer or spending was approved or done. Credentials, live calls, data sharing and a
  positive spend ceiling remain separate decisions by the owner.

## Context
Until now the only model was a scripted fake. This PR adds Anthropic's first-party Messages API, through the official C# SDK
(`Anthropic` 13.17.0, pinned in `Directory.Packages.props`). It sits behind `IAssistantModel` and keeps everything ADRs
0008–0010 decided: one session per attempt, a whole round validated before any tool runs, a reservation before every call,
and photos checked under RLS before storage is read.

## Decisions

### 1. External calls are off unless explicitly switched on
- `Assistant:Anthropic:LiveAccess` is the one switch for every request that leaves the process: the model lookup and
  inference. It is **off by default** and independent of the key, `Assistant:Provider`, `SendImages` and the spend ceiling.
  A zero ceiling alone would still let a metadata request leave.
- It is enforced three times:
  1. The adapter is not available, and the turn hands off with `ProviderUnavailable` before any reservation.
  2. `AnthropicModel.NextAsync` checks again and throws before building a request.
  3. `LiveAccessGate`, a `DelegatingHandler` directly above the network, refuses every request. Without live access the
     SDK is never given the configured key.
- Selecting a provider still requires `Simulator:Enabled`: no channel reaches a real customer before M8.
- The SDK client is built with an explicit key, an explicit base URL (`https://api.anthropic.com`) and OpenTelemetry off. No
  environment variable can supply a credential, redirect requests or put request content in traces. A test runs with
  `ANTHROPIC_BASE_URL` set and asserts the host.

### 2. Readiness is checked in the background
- `ProviderVerification` is a hosted service. With live access off it sets `Off` and sends nothing. Otherwise it retrieves
  the configured model (`GET /v1/models/{id}`) and requires:
  - the exact ID;
  - image input, if `SendImages` is on.

  It records the model's maximum input. On failure it retries after `RecheckInterval`.
- Until the model is verified the assistant is unavailable: every turn hands off with `ProviderUnavailable`. The API's
  readiness, the inbox, delivery and hazard handling at ingestion do not depend on it. Tests cover an outage, an unknown
  model and a missing image capability through the stub.
- Logs carry only a fixed reason code: `network`, `unknown-model`, `no-image-input` or `rejected`.
- Invalid local configuration fails at start (`ValidateOnStart`):
  - always: a missing or untrimmed model ID, or limits out of range;
  - with live access on: a missing key, or a missing or zero price.

### 3. Retries, failures and usage
- **SDK retries are zero** (`MaxRetries = 0`). The session owns deadlines and retries (ADR 0008), so every HTTP request is
  one invocation with its own prior, committed reservation (ADR 0009). An integration test proves this at the handler: the
  first request sees `1/open`, and the retry after a 529 sees `1/Transient, 2/open`.
- **Classification:**

  | Failure | Classified as |
  |---|---|
  | Spend limit reached (enforced, contract or linked organization), even as a 429; any 402 | Permanent |
  | 429 rate limit, 529 overloaded, 408, 504, other 5xx, connection errors | Transient |
  | Other 4xx | Permanent |

- **Sanitizing:** the session sees an `AssistantModelException` with a fixed message and the HTTP status only. It never
  carries the SDK exception (no inner exception), the response body, headers or the key. The verification logs only its
  reason code.
- **Usage:**
  - What the provider reports is kept, including on a rejected round or a truncated answer (`max_tokens`, `pause_turn`, a
    full context window). Cache creation and cache reads count as input.
  - A failure without a response reports nothing, so the reservation stays charged in full (ADR 0009).

### 4. The bound on billable input, and why no inference is defensible yet
ADR 0009 requires a defensible maximum for each call's complete billable input before it is reserved. This adapter sends
these request shapes:

| Shape | Contents |
|---|---|
| Text turn, first round | System instructions; 8 tool definitions with JSON schemas; transcript (history ≤ 24,000 characters, the turn's message whole) |
| Text turn, later rounds | The above, plus each earlier round's assistant blocks (tool calls, any thinking blocks) and tool results (each ≤ the session's result limit) |
| Turn with photos | Either of the above, plus up to 3 JPEG images (long edge ≤ 1,568 px, ≤ 1,150,000 pixels each) |

What the provider's documentation gives, as read for this PR on 2026-12-04 (to be read again before live access):
- **Images:** a per-image token figure is documented (⌈width / 28⌉ × ⌈height / 28⌉, capped at 1,568 tokens at the standard
  resolution). It would bound the images, but the images are not the whole request.
- **Text and schemas:** no tokens-per-character maximum is documented. The tool-use system prompt overhead is documented per
  model, but the tokenization of schemas, history and tool results is not. An average ratio is not a bound, and the
  application's character limits do not translate into a documented token limit.
- **Token counting** (`count_tokens`) is documented as an estimate. It is also a live call, which is not approved.
- **The model's maximum input** (`max_input_tokens` from the Models API, the context window) is the one documented ceiling.
  A request above it is rejected. It covers everything above: instructions, tools, history, earlier blocks, results and
  images.

**Conclusion.** The only defensible input bound for each shape and model is that model's verified maximum input. It is
usable only if the owner sets `BoundInputByContextWindow` and the shop allowances (ADR 0009) admit it. A shop's default daily
input allowance (200,000 tokens) is below a current model's context window (up to 1,000,000). So with the defaults the
ledger denies every inference before HTTP, and the turn hands off with `Budget`. The fake's image constant and stubbed usage
play no part in this.

`Bound()` reports not defensible, so the ledger denies the call before HTTP, unless all of these hold:
- live access is on;
- the model is verified;
- `BoundInputByContextWindow` is on;
- both prices are set above zero;
- any images may be sent.

`max_tokens` (`MaxOutputTokens`, default 1,024) bounds the output. Thinking is not enabled. Missing or zero prices make a call
not defensible, so a paid model never looks free.

### 5. Tool authority
- The model acts only through the tools in `AnthropicPrompt`: six information and state tools, then `reply` (a template ID
  and references, enumerated in the schema) and `hand_off`. The instructions and tools are fixed and versioned with
  `TurnProtocol.Version` (now `2026-12-04.3`). Customer text goes in as data in the user turn, never as instructions.
- `AnthropicModel.Read` accepts exactly one of:
  - one `reply` with exactly `template` and `references`;
  - one `hand_off` with no arguments;
  - a round of information tools whose arguments are all strings.

  Everything else is `Rejected`, which ends the turn with the Policy handoff before any buffered write. That includes:
  - a terminal call mixed with any other call;
  - no tool call (plain text, which is never shown);
  - an unknown block;
  - malformed arguments.

  A refusal hands off.
- Results are bound to the provider's `tool_use` IDs: each round sends the provider's own blocks back unchanged
  (`ModelRound.ProviderState`), and each `tool_result` carries its call's ID. The session's ID checks (ADR 0008) still apply.
- Customer-visible wording still comes only from `ReplyComposer` and approved templates.

### 6. Photos when image sending is off
- `SendImages` is off by default; sending photos is the owner's data-sharing decision. While it is off, or the model lacks
  image input:
  - no photo is selected or read;
  - a photo-only turn hands off with `PhotosWithheld` and the General copy, so the customer is never told a photo was
    inspected;
  - a turn with text goes ahead, and the transcript says only how many photos a message had;
  - `PhotoObservation` is neither offered in the tools nor mentioned in the instructions, and `TurnTools` refuses it
    without images (ADR 0010).

## Configuration
Section `Assistant:Anthropic`. Nothing here is a decision to go live.

| Setting | Default | Meaning |
|---|---|---|
| `LiveAccess` | `false` | The one switch for any external call |
| `ApiKey` | none | From a secret store, required with live access. Never logged |
| `Model` | none | The exact model ID, configuration only, verified before use |
| `MaxOutputTokens` | 1024 | `max_tokens` of every request |
| `InputMicrosPerMillion`, `OutputMicrosPerMillion` | none | Prices; both above zero are required with live access |
| `SendImages` | `false` | Whether photos may be sent |
| `BoundInputByContextWindow` | `false` | Whether the verified maximum input may serve as the input bound |
| `RecheckInterval` | 5 min | Wait after a failed verification |
| `HttpTimeout` | 60 s | The SDK's timeout, above the session's own |

## Before live access (blockers)
1. **The bound.** The owner either accepts the context-window bound (section 4) with shop allowances at or above one call's
   maximum input, or a tighter documented bound is found. Until then every inference is denied before HTTP.
2. **Credentials, live access and a positive platform ceiling.** Each is a separate decision, as are the prices to
   configure.
3. **Data sharing.** Customer text goes to Anthropic once inference runs. Photos go only if `SendImages` is also approved.
4. **An evaluation** of the prompt, tools and templates against the model, before any customer (PR 6 plan).
5. Already listed in the handoff: a qualified review of the hazard copy, and real channels (M8).

## Consequences
- With the defaults, a configured Anthropic provider behaves exactly like no provider for customers: staff get every turn,
  and nothing leaves the process.
- When live access is approved, the first request is the model lookup. Inference still waits for the bound decision.
