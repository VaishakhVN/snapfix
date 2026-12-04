# ADR 0009: The model usage ledger (Milestone 5, PR 3)

- Status: **Accepted**. Approved on 2026-12-04 as M5 PR 3, with the owner's refinements.
- Date: 2026-12-04
- Builds on ADR 0008 (the model session).
- **Fake-only.** No provider, credential, live call or dollar amount is decided here. **Real spending is off by default**: the
  platform's monthly ceiling is zero, so no call that costs anything can be reserved.

## Context
Before a real provider, every model call has to be bounded before it is made, attributed to a shop, and audited without keeping
customer content. ADR 0008 bounds a turn's time and input size, but not tokens or money.

## Decisions

### 1. Limits
| Limit | Scope | Default (`Assistant:Usage`) |
|---|---|---|
| Input tokens | Per shop, per UTC day | 200,000 |
| Output tokens | Per shop, per UTC day | 20,000 |
| Input tokens | Per shop, per UTC month | 2,000,000 |
| Output tokens | Per shop, per UTC month | 200,000 |
| Spend, in millionths of a US dollar | All shops together, per UTC month | **0**: real spending is off |

- Token limits apply whatever the price, the fake's zero price included.
- There is no daily platform cap. The monthly ceiling bounds total exposure across shops.
- The options are validated at start-up: a negative limit stops the host.

### 2. Reserve before every call
- Before **every actual call**, retries included, `ModelSession` asks the adapter for a bound and reserves it. One short
  transaction:
  1. locks the shop's counters;
  2. checks every applicable limit;
  3. adds the bound to the counters;
  4. inserts the invocation row.
- **A denied reservation** rolls that transaction back. It makes no call and records no spend. The turn ends with the general
  staff handoff (`HandoffReason.Budget`). This happens after the turn's existing eligibility checks (hazard, binding,
  freshness, turn limit), which are unchanged. So is the shop switch.
- **The charge stays in the UTC day and month in which it was reserved**, even if the call ends after midnight. The row
  records both periods, and settlement adjusts those counters.

### 3. What makes the reservation an upper bound
- `IAssistantModel.Bound(request)` returns a `ModelBound`:
  - the input tokens for the **complete outbound request**;
  - the maximum output tokens;
  - the prices per million tokens;
  - whether the bound is **defensible**.
- **A bound that is not defensible is denied.** A real adapter may spend only when it can show three things:
  - an input count that cannot understate the whole request (instructions, tool definitions, history, every round);
  - the maximum output the request allows;
  - the price that applies.

  An estimated input count does not qualify.
- Micros are rounded up per million. Arithmetic is checked, so an overflow fails the call instead of wrapping.
- **The fake's accounting is deterministic** (`FakeAccounting`):
  - input: one token per character of `ModelSession.Measure(request)`, which is the whole request, so the bound is exact;
  - output: at most 1,000 tokens;
  - price: zero unless a test sets one;
  - usage: the same input count, plus the length of the answer's rendering. It is labelled `Estimated`.

### 4. Usage sources and settlement
- Each count says where it came from:
  - `Estimated`: computed by SnapFix;
  - `Reported`: reported by the provider for this call;
  - `Unknown`: nothing trustworthy, as after a timeout.
- **Settlement** happens once per call, whatever its outcome: answered, transient, permanent, timed out or cancelled.
  - Known usage replaces the reservation as the charge, **also when it is larger**. The counters then hold the full amount,
    and later calls are checked against that balance.
  - Unknown usage keeps the full reservation charged.
- On cancellation, the session tries to settle with a token of its own, for at most 5 seconds. Otherwise recovery deals with
  the call.

### 5. Identity, idempotency and recovery
- Every actual call has its own row and identity (a version 7 GUID). It is also unique by `(job_id, job_attempt, number)`
  across job attempts and in-attempt retries. The row records the lease token under which it was reserved.
- **Counters are the sum of their invocations' charges.** Each change to a charge changes the counters by the difference, in
  the same transaction, so nothing can count twice.
- **Settlement is idempotent.** A row that is settled already is left alone. The exception is a row that recovery marked
  `Unresolved`: a late answer may still settle it.
- **Recovery** marks a call `Unresolved` with `Unknown` usage when its row is still open and its job's lease is no longer
  live, meaning the job is not Running with that token and an unexpired lease.
  - A call whose lease is live may still settle, so recovery leaves it alone.
  - It changes no balance: an unresolved call keeps its full reservation charged. Running it twice changes nothing.
  - It reuses the existing lease information; nothing new is stored for it.
  - It runs inside each reservation, for the reserving shop. There is no periodic sweep. Until a shop's next reservation, its
    open calls show as outstanding.
- **Lock order**, the same in reserve, settle and recovery:
  1. the shop's day counter;
  2. the shop's month counter;
  3. the platform's month row (only when money is involved);
  4. invocation rows.
- A database trigger refuses to delete invocation rows or truncate the table. It also refuses to change a row's identity,
  reservation or periods, and refuses any change to a row once it is final.

### 6. The audit is metadata only
| Kept | Never kept |
|---|---|
| Provider, model, prompt version (`TurnProtocol.Version`: templates and tool definitions, not a request) | Customer text, tool arguments, tool results |
| Reserved, settled, latency in milliseconds | Model output and errors |
| Outcome, output kind (Reply, CallTools, HandOff) | Provider blocks |
| Tokens reserved, charged and used, with their source | Any hash of a customer-bearing request |
| Known tool names and how often each was called; anything else counts as `other` | Unknown tool names |

- `model_invocations` and `model_usage_counters` are tenant tables with row-level security.
- `platform_model_spend` is a platform table with no tenant. No shop endpoint reads it.

### 7. The usage endpoint
`GET /api/shop/assistant/usage` is for owners only (`ManageShopConfiguration`). For the current UTC day and month it returns:
- input and output tokens, each with its limit, used, outstanding and remaining;
- the number of outstanding calls.

Remaining is never below zero. The endpoint shows nothing of other shops or of the platform's spend. **The UI tile is
deferred.**

### 8. Retention
- Synthetic audit data stays for the life of its disposable M5 environment.
- **Production retention is open.** M7 decides cleanup, and M8 decides erasure. Erasure needs an audited way around the
  trigger, as for the other append-only tables.

## Consequences
- A real adapter needs a defensible `Bound` and a platform ceiling above zero before it can make any call that costs money.
- A call can be charged more than it reserved. The limits then hold for later calls, not for that one.
- A shop that stops reserving keeps its dead calls open until its next reservation. The endpoint shows them as outstanding,
  and they stay charged.

## Not decided here
Provider, credentials, data sent out, live calls, any dollar amount, and production retention.
