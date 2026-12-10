# ADR 0006: Assistant, proposals and appointments (Milestone 4)

- Status: **Accepted**. The design and its refinements were approved on 2026-12-03.
- Date: 2026-12-03

## Context
Milestone 4 (`plan.md` §1.5, §2) lets a fake model collect an intake and propose an appointment that staff confirm. The new
risks are **double booking**, **an assistant that invents or books something**, and **booking on terms nobody agreed to**.

## Approved decisions

| # | Decision |
|---|---|
| 1 | Offered slots are stored, and bound to tenant, conversation, service and exact interval |
| 2 | Confirmation holds a per-shop lock (section 2) |
| 3 | A pending proposal holds no bench. One is pending per conversation; a new request supersedes it |
| 4 | Two elapsed hours' notice, judged again at confirmation |
| 5 | Staff may confirm another service or time, after accepting explicitly that it differs from what the customer saw |
| 6 | The instant decides. The zone and both offsets are kept to show the local times seen |
| 7 | Changed hours, closures, capacity or zone cancel nothing. Affected appointments are found when read (PR 2) |
| 8 | Staff can cancel: it releases the bench, records who and when, and tolerates a retry. **No message is sent**, and the UI says so. A confirmation that is not being handed over yet is stopped (section 4a). No rescheduling |
| 9 | Services are archived, never deleted, and archiving clears the live price |
| 10 | Closures stay Owner-only (ADR 0004, obligation 10). Staff can reject and cancel. Every create, change and deletion of a closure is recorded in `closure_changes` with the acting user, the time and the values before and after, in the same transaction; the table is tenant-scoped and append-only (M7, #109) |
| 11 | The assistant is switched per shop by the Owner and is off by default. A staff reply, a handoff or a rejected proposal stops it for that conversation until staff resume it |
| 12 | Replies are approved templates with validated, typed references (plan deviation D11, section 5) |
| 13 | Model calls run outside transactions. Buffered effects are committed once, after rechecking (section 5) |
| 14 | 20 turns per conversation, reset by resuming, and 8 model rounds per turn |
| 15 | `STOP` suppresses appointment messages too. Staff may still book after acknowledging that no message is sent |
| 16 | Estimates are "the shop's listed estimate; the shop confirms the final price". Tax presentation is settled before a real customer |
| 17 | The assistant's first message says that it is automated |

## 1. Ownership
Scheduling owns offers, proposals and appointments. Assistant (PRs 3 and 4) owns the library, intake, turns and checker, and
uses the Contracts of Scheduling, Conversations and Shops. Conversations uses neither, so there are no cycles.

**Only staff create appointments.** `ConfirmProposal` is internal to Scheduling and never in its Contracts, it needs a user,
and `confirmed_by_user_id` is required.

| Table | Notes |
|---|---|
| `offered_slots` | Conversation, service, interval and terms offered |
| `appointment_proposals` | What the customer asked for and saw. A key ties it to its offer's conversation and service |
| `appointments` | What staff accepted. Unique (tenant, proposal) |

All are tenant-owned with forced RLS, and their references include `tenant_id`.

## 2. Booking lock
The confirming transaction runs at **Read Committed** (`TenantUnitOfWork.BeginAsync`); the command refuses any other level.
Its locks, in order:

1. contact `FOR UPDATE`, conversation `FOR UPDATE`. Everything that decides a proposal takes these, so two
   confirmations of one proposal are serialized;
2. schedule header `FOR UPDATE`: the **booking lock**, one per shop;
3. profile `FOR SHARE`, service `FOR SHARE`.

**Why the availability read is current.** At Read Committed every statement takes its own snapshot when it starts. The lock
is a statement of its own. It returns only after the previous holder committed or rolled back, and holds until this
transaction ends. The reads of appointments, hours, closures, profile and service are later statements. So they see every
booking whose transaction held the lock before, and no booking can commit between them and this commit. At Repeatable Read
the snapshot would be taken before the wait, and a booking committed meanwhile would be missed.

**Edits.** Each edit of what a booking reads conflicts with one of its locks, whichever comes first:

| Edit | Its lock | Conflicts with |
|---|---|---|
| Weekly hours | Updates the header (first statement) | Header `FOR UPDATE` |
| Closure added, changed or deleted | Header `FOR SHARE`, new in M4 | Header `FOR UPDATE` |
| Profile: capacity, zone, currency | Updates the profile | Profile `FOR SHARE` |
| Service: terms, archive | Updates the service | Service `FOR SHARE` |

Closure saves share-lock, so they do not hold each other up. A price save takes a key-share lock on the profile, which is
compatible with `FOR SHARE`. No edit takes a booking's locks in the opposite order: none of them locks more than one of
header, profile and service in a conflicting mode.

**Capacity** is the shop's, whatever the service. The slot generator receives every confirmed appointment that has not ended
and refuses an interval whose peak use would exceed it. Cancelling needs no booking lock: a booking that runs meanwhile
either sees the bench free or refuses, and both are safe.

**Repeats.** Confirming again with the same selection returns the first appointment and writes nothing; another selection is
refused. The unique key is the backstop. The confirmation message is written in the same transaction as the appointment
(section 4a).

Not locked: requesting a proposal. It holds no bench, and confirming judges everything again.

## 3. Offers and terms
- **Terms** are the service's name, duration and estimate. An estimate is **Unpriced** or **Priced**, stored explicitly, so a
  missing amount cannot mean either. Free is Priced 0–0.
- **Requesting** needs an offer of this conversation and service whose terms, interval, zone and offsets are all unchanged and
  still available. Anything else needs a fresh choice. The proposal copies the offer and never changes.
- **Confirming** takes the interval and the terms **as staff saw them**:

| Situation | Result |
|---|---|
| Service archived or unknown | Select another |
| Terms differ from those staff saw | Refused, with the current terms. Accepting changes does not cover terms that were not seen |
| Whole interval not available now: notice, hours, closures, capacity, duration | Select another |
| Service, terms, interval, zone or offsets differ from the proposal | Needs explicit acceptance |
| Otherwise | Booked. The appointment stores the accepted terms; the proposal keeps the original |

Staff screens show both: what the customer saw and what would be booked (section 5a).

## 4. Archiving
`DELETE /api/shop/services/{id}` archives. An archived service is treated as missing everywhere except in bookings, and cannot
be restored. Its price is cleared, because the currency key would otherwise let a service that nobody can see block a
currency change. Snapshots have no such key. Migrating down makes archived services visible again, without their prices.

## 4a. Confirmation messages
- **Origin.** An outbound message is from `Staff`, the `Assistant` or a `Confirmation`. The database checks what each must
  have. Only staff replies have a client ID. A confirmation has its **appointment's ID**, unique per shop, so no client's ID
  can stand for it or block it.
- **Text.** English, and only from the appointment's snapshot. Both local times show their UTC offset.
- **Repeats** are answered before the opt-out is read, from what the appointment stored: whether a message was queued.
- **Opt-out.** Confirming is refused for an opted-out customer unless staff acknowledge that no message is sent. `no_message`
  is stored, and no later `START` changes it. The contact lock puts `STOP` before or after the booking; after it, the
  delivery check blocks the message and the appointment stays.
- **Cancelling** separates what was tried from what may still be tried:

| On the message | Meaning |
|---|---|
| `delivery_attempted_at` | Committed by the delivery handler before its first hand-over. From then on the customer may have it |
| `withdrawn_at` | Set by cancelling. No further hand-over begins. It says nothing about earlier ones |

  Both update the message's row, so whichever commits first is seen by the other: the attempt is stopped, or the cancellation
  learns of it and staff are told that the customer may have the confirmation. An attempt in progress finishes, within ADR
  0005's guarantee and its accepted gap. A stopped message still asks the channel first: it becomes Sent if an earlier
  attempt reached the customer, and otherwise `Cancelled`.

- **Handling.** A conversation is handled by the assistant or by staff, with a reason and whether the customer is waiting. A
  staff reply sets staff; a rejection sets staff, waiting. Resuming sets the assistant. Existing conversations start with the
  assistant, which does nothing while its shop's switch is off.
- **Migrating down** works only while every outbound message is a staff reply. Once a confirmation or an assistant message
  exists, the old constraints refuse it and the down-migration fails, changing nothing. Recover by restoring a backup or
  fixing forward. Do not delete messages to make it pass.

## 5. Assistant (PRs 3 and 4)
- **D11.** The model chooses approved customer-facing templates and gives typed references to services, prices, slots and
  troubleshooting steps. The server validates each and renders the facts. An unknown or mismatched reference causes a
  handoff. Hazards (battery, liquid, smoke) use fixed handoff text (below). The assistant may say that a proposal
  awaits staff confirmation. Booking-success wording belongs to the staff confirmation path only.
- **One copy of the facts.** Services, offers, the pending request and library entries are resolved once, in the shop and
  conversation, then checked and rendered from that copy. An offer counts only if it still holds exactly; a price read
  separately must match its terms.
- **Hazards** are found in the customer's English text before the model, without a model. Explicit danger signs (smoke, fire,
  swelling, hissing, extreme heat, a burning smell) come first, then battery, then liquid. The check knows no negation and
  hands off conservatively: every battery complaint, in M4. The turn sends only the approved text. It is for the simulator:
  **a qualified review of the copy and the terms is required before a real customer.** Other languages are not detected.
- **Intake.** Append-only revisions by the assistant or staff. Per field, the latest staff correction is active, or, without
  one, the latest assistant value. Clearing is a correction. Limitation: a conversation has no separate cases yet, so a
  correction also holds for the customer's next device, until staff correct it again.
- **Provider.** None, or `Fake`, which startup refuses without the simulator. No real provider exists.
- **Starting.** Ingestion adds a turn and its job with each message (not STOP or START) while the shop's switch is on. Turns are
  ordered by contact and deliveries by conversation, so a stuck delivery cannot hold back a hazard. *Amended by ADR 0007:* a
  hazard is dealt with at ingestion, and its message gets no job.
- **Binding.** A turn keeps the handling period, consent sequence and switch version in which its message was stored. Staff and
  resume, STOP and START, or off and on again do not revive it. Only a real Staff to Assistant resume begins a new period.
- **Commit.** The job's completion holds the lease and commits atomically. Locks: job, contact, conversation; no path that holds
  a contact or conversation waits for an existing turn or delivery job. Before any buffered effect it checks that there is no
  newer turn, the binding, and that nothing stopped the assistant. Reads are then at Read Committed, after the locks.
- **Hazards** are classified before any of that can discard the turn. A newer message does not stop one. What stops a reply
  (STOP, staff, an earlier state) stops its text, but staff see the hazard, once per message. Staff who handle the conversation,
  or handed it back since, keep their decision: only the attention flag is set. Their reply or resume acknowledges it, and a
  repeated job does not reopen it. The switch, if off, stops everything. Migrating down fails while the assistant handles a
  conversation that needs attention. *Since ADR 0007* this happens in the ingestion transaction; the job keeps the same check
  as a backstop.
- **Times** that a turn sees are drafts in its memory. Only those that its committed reply presents are stored as offers, so no
  later turn can use a dropped turn's. A turn may request its own, if its reply tells the customer of that request.
- **First reply.** The greeting, which says that the assistant is automated, goes before the assistant's first reply. Handoff
  texts say it themselves.
- **Limits.** 20 turns that may call a model per handling period, and 8 model calls per attempt. Both end in a handoff.
  *Since ADR 0008* the 8 include retries, and the input, time and freshness have limits of their own.
- **After commit** a reply is delivered even if staff answer or the switch is turned off meanwhile. Only STOP blocks it.
- **M5 entry item: runner isolation.** One runner per process performs every job, so a slow model would delay deliveries. That is
  accepted for the simulator's fake only and must be solved before a real provider is enabled. *Solved by ADR 0007:* turns
  run in their own lane.
- **Counting.** A logical turn counts once, whatever its retries.
- **Policy failure.** The reply and every write are discarded, and the handoff is kept.
- **Opt-out.** Queued confirmations pass the existing check before delivery, within ADR 0005's guarantee.
- **The fake** follows a script of keywords (`DemoScript`) through the same tools, templates and checks as a model. Compose
  turns it on together with the simulator. Every shop's switch is off until its owner turns it on.

## 5a. Staff screens (PR 5)
- **One component** reviews a request, in the conversation and on the shop-wide page, so both behave the same.
- **Acceptance is bound to what is shown:** service, time, zone and terms together. If any of them changes, by a poll or by a
  refusal, it has to be given again. The server enforces the same: it refuses a confirmation whose terms are not the current
  ones, also when changes were accepted (section 3). The acknowledgement that no message is sent works alike.
- **Intake** shows what counts, the assistant's first value beside a correction, and the history with each author's email
  address. Staff can correct it at any time, also after confirming: an appointment keeps its own snapshot. Repeating the same
  correction records nothing. Authors are named only from the shop's own accounts; `users` has no RLS.
- **Hazards.** A conversation keeps when a hazard was last reported, and separately whether it needs attention now. A staff
  reply or resuming clears only the second. Another reason for attention does not bring an old hazard back.

## 6. ADR 0004's obligations

| # | Answer |
|---|---|
| 1, 2 | Section 2; the whole interval is judged under the lock |
| 3 | Stored offers |
| 4 | Notice stays elapsed time, not opening hours |
| 5 | Computed warnings on `GET /api/appointments` |
| 6 | Both: the instant decides, the zone and offsets are kept |
| 7, 8 | Sections 3 and 4 |
| 9 | Unpriced is a distinct kind with no number |
| 10 | Owner-only for M4 |

## Implementation
| PR | Content |
|---|---|
| 1 | This ADR; archiving; offers, proposals, appointments; bookings in availability; booking lock |
| 2 | Message origin, handling state, opt-out rule; confirm, reject and cancel API with the confirmation message |
| 3 | Library, templates, policy checker, intake revisions, model interface and fake |
| 4 | Turn job, tools, caps, races, shop switch |
| 5 | Review UI, E2E, acceptance |

## Alternatives considered
| Alternative | Why not |
|---|---|
| Exclusion constraint | Cannot express a capacity above one |
| Serializable transactions | Needs retries of every confirmation; the lock is simpler to reason about |
| Advisory lock | Edits of hours and closures would have to take it too; the header row already serializes hours |
| Holding a bench for a proposal | An unconfirmed booking, and one that can be abandoned |
| Calculated slot IDs | Cannot show which conversation was offered what, or on which terms |
| Keeping the archived price | Blocks a currency change invisibly |

## Consequences
- One confirmation at a time per shop.
- Two customers may be proposed the same slot; the second confirmation is refused.
- A late proposal cannot be confirmed within two hours of its start, even by choice.
- A mistaken archive means adding the service again.
