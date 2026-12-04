# ADR 0007: Job lanes and hazards at ingestion (Milestone 5, PR 1)

- Status: **Accepted**. The design was approved on 2026-12-03 as M5 PR 1.
- Date: 2026-12-03
- Amends: ADR 0005, section 6 (one job at a time per process), and ADR 0006 ("Starting", "Commit", "Hazards" and the M5 entry
  item "runner isolation").

## Context
Until now each process had one job loop, which ran every kind of job one at a time. That was accepted for the fake model
only (ADR 0006). A real model can take tens of seconds, or ignore its cancellation. With one loop, that would delay every
delivery in the process, including staff replies and hazard warnings.

A hazard also waited for its turn's job. Turns are ordered by contact. A hazard sent while an older turn was waiting for a
retry, up to about 13 minutes, reached staff only after that retry. This must be fixed before any real provider is enabled.

Provider choice, credentials, the data sent to a provider, live calls and the budget are **not** decided here. Each needs a
separate decision.

## Decisions

### 1. Two lanes
| Lane | Kinds | Loops per process | Handler timeout | Lease |
|---|---|---|---|---|
| Delivery | `deliver-reply`, `delete-unreferenced-photo` (the default) | 1 | 30 s (`Jobs:HandlerTimeout`) | 60 s (`Jobs:Lease`) |
| Assistant | `assistant.turn` | 2 (`Jobs:Assistant:Slots`, 1 to 8) | 75 s (`Jobs:Assistant:HandlerTimeout`) | 180 s (`Jobs:Assistant:Lease`) |

- A module chooses a kind's lane when it registers its handler (`AddJobHandler<T>(kind, lane)`). A kind belongs to one lane.
- Each loop claims only its own lane's kinds, with that lane's lease, and stops a handler after that lane's timeout. The loops
  share nothing but the database. A handler that waits for a model, or ignores its cancellation, holds back one assistant
  loop and never the delivery lane.
- Every lane has the same timing rules (ADR 0005, section 6). The timeout is 100 ms to 5 minutes. The lease is at least twice
  the timeout and at most 15 minutes. The API refuses to start otherwise.
- Ordering keys, attempts, delays, dead-lettering and graceful shutdown are unchanged. Two assistant loops never run two
  turns of one contact at once, because turns are ordered by contact.
- Each loop uses at most one database connection at a time. With the defaults a process needs three for jobs, well inside
  `Maximum Pool Size`.
- The overdue warning now names the lane whose loop is blocked.

### 2. Hazards at ingestion
- `TurnTrigger` runs the deterministic hazard check (`Handoffs.BeforeModel`) in the transaction that stores the customer's
  message. That transaction still holds the contact, then the conversation. If the switch is off, nothing happens, as before.
- If there is a hazard, the same transaction records the turn and ends it as ADR 0006 describes. Nothing else changes:
  - staff are flagged (`hazard_reported_at`, `hazard_needs_attention`, `needs_attention`);
  - the conversation is handed to staff in the message's handling period, unless staff already handle it;
  - the approved text is queued as an outbound message, with its `deliver-reply` job keyed by the conversation, only when the
    turn is still in its state (the same switch, consent and handling period, no opt-out, not handled by staff).

  The message gets **no turn job**, and no model is called for it.
- One code path (`TurnEndings`) ends a hazard turn, for both ingestion and the turn's job, so the two cannot drift apart. The
  approved wording is unchanged.
- **Duplicates.** A duplicate inbound event changes nothing. Ingestion recognises it before any listener runs, or loses on the
  unique key and rolls back everything, so there is no second turn, flag or warning.
- **Fallback.** If the check runs out of time (`RegexMatchTimeoutException`), the message gets an ordinary turn job. That job
  checks again before any model. The log names only the message ID, never its text.
- **Two timeouts.** If the job's check also runs out of time, the job does not throw. A retry would most likely time out again,
  and a dead-letter step that throws is retried without limit (ADR 0005). Instead, the message is treated as a hazard of
  unknown kind (`UncheckedHazard`), in the same attempt and with no model call:
  - it goes through the same code as any hazard, so consent, staff handling and the switch apply as above;
  - staff are flagged;
  - the customer gets the general handoff text, because no hazard's text fits an unknown kind.

  The dead-letter step does the same. `IHazardCheck` is the seam that lets a test make the check time out
  (`A_message_whose_hazard_check_times_out_twice_goes_to_staff_once_without_the_model`).
- The turn's own check stays as that backstop. A repeated job for an ended turn changes nothing (ADR 0006).

### 3. Flagging staff versus delivering the warning
These are separate guarantees, and they must not be confused.

**Flagging staff happens immediately.** It commits with the message, or not at all. This does not depend on:
- an older turn waiting for a model or a retry;
- a stuck delivery;
- the job runner.

The inbox shows the hazard as soon as the message is stored.

**The warning to the customer goes through the ordered outbox.** It is an outbound message with a `deliver-reply` job keyed by
the conversation, so it is delivered in conversation order, like every other reply (ADR 0005). Therefore:
- It waits behind earlier undelivered messages in that conversation. A delivery that is retrying can hold it back by up to
  about 13 minutes, plus handler and lease time.
- A STOP committed before the hand-over blocks it, through the existing check immediately before handing over.
- It is not queued at all when the customer had opted out, when staff handle the conversation, or when the switch is off.
  Staff are still flagged in the first two cases.

Staff, not the outbox, are the safety net. The warning is a courtesy that the customer may receive late, or not at all.

## Consequences
- A slow or stuck model cannot delay delivery. `TurnTests.A_model_that_never_answers_does_not_hold_back_a_delivery` keeps
  a model blocked while the host's own loops deliver a staff reply. With the turn moved into the delivery lane, the same
  test fails (the reply stays Queued).
- A hazard is visible to staff even while an older turn waits for its retry
  (`A_hazard_is_flagged_at_once_while_an_older_turn_waits_to_retry`). That older turn is then discarded, because a newer turn
  exists.
- The rule "judge and write only in the job's completion" (ADR 0006) now has one exception. A hazard is judged and written at
  ingestion, under the same locks and binding rules.
- No schema change and no migration.

## Not decided here
- The model provider, its credentials, what customer data would leave SnapFix, live calls, and the proposed budget.
- Separate processes per lane. The lanes are loops in one process. Hosting them apart is possible later, because each process
  claims only the kinds it has handlers for.
