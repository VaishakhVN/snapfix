# ADR 0008: The model session (Milestone 5, PR 2)

- Status: **Accepted**. Approved on 2026-12-04 as M5 PR 2, with the owner's refinements.
- Date: 2026-12-04
- Amends: ADR 0006 ("Limits", "Commit"). Builds on ADR 0007 (the assistant lane).
- **Fake-only.** No provider, credentials, live calls, external data sharing or spending are decided or used here.

## Context
The model's interface could not carry a real provider's protocol:
- The model saw only the messages and a flat list of tool results, never its own earlier tool calls.
- Nothing paired a call with its result.
- There was no bound on the size of the model's input.
- There was no time budget within an attempt.
- A malformed tool call was answered with an error result, and the turn went on.

## Decisions

### 1. One session per attempt
- `ModelSession` lives for one attempt of one turn's job. It is never stored. A retry of the job starts a new session, and
  the turn's buffered effects (`TurnDraft`) go with the old one.
- It holds a transcript that only grows:
  - the history, built once;
  - the shop-local date;
  - each accepted round: the model's calls, then exactly one result for each, by ID and in the same order.
- A round's results are kept in memory and passed to the model.
- `AssistantModelRequest` is rebuilt from the transcript for every call. A retry sends **the same request object**, so no
  tool runs and no result is recorded twice.
- **One logical turn per source message**, as before. It is counted once when the turn starts (`StartedAt`), whatever its
  rounds, retries and job attempts (20 per handling period).
- **At most 8 model invocations per attempt, retries included** (`TurnLimits.MaxInvocations`).

### 2. Tool calls and their results
- Every `ToolCall` has an `Id`. The shared protocol requires only three things:
  - the ID is present;
  - it is at most 128 characters;
  - it is unique within the attempt.

  A provider's own ID syntax belongs to its adapter. The fake uses `demo-{round}`.
- **The whole round is validated before any tool runs.** A round needs 1 to 8 calls, each with an acceptable ID, a known tool
  and exactly that tool's arguments, each well-formed (`TurnTools.IsValid`).
- An unknown tool, malformed or extra arguments, or a missing or repeated ID **ends the turn with the approved Policy
  handoff**. That turn's buffered writes are discarded. No later answer can build on a rejected round, so it cannot commit
  a proposal or intake from it.
- A well-formed call about something that does not exist, or belongs to another shop, finds nothing. That is not an error.

### 3. Limits of the model's input
| Limit | Value | When it is exceeded |
|---|---|---|
| Messages read | 30 | Older ones are not read |
| History text | 24,000 characters | Older messages are left out whole, oldest first |
| The turn's own message | Always whole, up to the inbound limit of **4,000 characters** (`InboundMessageRules.TextMaxLength`) | Cannot happen |
| One tool result | 8 KiB in UTF-8 | Limit handoff |
| **The complete input** | **64,000 characters**: history, date, and every round's IDs, tool names, arguments and results | Limit handoff, before the call |

The design proposal quoted 2,000 characters for the source message. That is the limit for staff replies. The code's inbound
limit is 4,000 characters, and the history budget keeps the whole message at that size.

- Photos are counted, not sent.
- The shop-local date comes from the shop's configured time zone and the scheduling clock (`IClock`), the clock that the slot
  tools use. "Today" therefore means the same to the model and to the times it is shown.

### 4. Time
| | Value |
|---|---|
| Model work per attempt, retry delays included | 60 s, below the assistant lane's 75 s handler timeout |
| One call | At most 20 s, and never more than the time left |
| Minimum window for a call | 5 s. No call starts with less time left |
| Retry delay | 1 s, or the provider's retry-after hint |
| Freshness of the source message | 2 minutes, checked in every attempt and before every call |

- **Transient failure** (the call's own timeout, or the adapter's `ModelFailure.Transient`): the same request is retried
  within the attempt, but only if all of these hold:
  - an invocation is left;
  - the message is still fresh;
  - the delay **and** the 5 s window fit before the deadline.

  The hint is honoured only on those terms, and a huge hint cannot overflow. Otherwise the attempt fails and the job's own
  retries apply (10 s, 30 s, 2 min, 10 min, ADR 0005).
- **Permanent failure**: the turn ends with a Failed handoff in the first attempt.
- **A stale message** (stored more than 2 minutes before an attempt or a call) reaches no model. The turn ends with an Expired
  handoff. As for every handoff, the stale-turn and consent rules come first: a newer turn, STOP, staff handling or the switch
  turns it into Discarded, with nothing sent.
- **Shutdown, the handler timeout, and a lost lease** are cancellation, not failure. They end the attempt with nothing
  written and nothing sent to the customer. The lease is checked again before every retry.

### 5. Logging
Nothing in the session logs or throws customer text or tool payloads. `AssistantModelException` carries a generic message.
Requests, rounds, calls and results print without their content.

### 6. Handoff reasons
`Expired` (this ADR) and `UncheckedHazard` (ADR 0007) are internal reasons. Today neither the staff API nor the UI shows a
turn's reason. If one is shown, `UncheckedHazard` is to read **"Safety check inconclusive"**.

## Consequences
- A real adapter can map the transcript to a provider's messages, with tool calls and their results paired by ID, without
  changing the turn.
- Rounds are judged as a whole. A model that makes one malformed call loses its turn instead of seeing an error result.
- The limits live in `TurnLimits`, which is not configuration. Tests replace it.

## Not decided here
Provider, credentials, data sent out, live calls, token counting and budgets. PR 3 brings the audit and budget design for
review.
