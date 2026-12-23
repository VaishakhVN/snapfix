# ADR 0026: Estimates, customer approval and the repair authority (Milestone 9)

Status: **Accepted** by the owner on 2026-12-12, with the decisions below. It was revised the same day after an independent
review; the changes are listed at the end. Three items gate the pilot, not the build: the retention period (decision 14), the
pilot tax decision (decision 4), and the two pilot flags (decision 14). Where the owner's decision list did not cover a point,
this record states a default, marked *(default)*. The points the owner should confirm before the pilot are listed at the end.

## Context

After a diagnosis the shop tells the customer what the repair will cost, and the customer decides. M9 records that decision as
a versioned fact: the exact terms shown, the counter device they were shown on, and what the customer chose. It also says what
authority an approved estimate gives the shop, so that unapproved amounts, superseded approvals and additional work are not
authorised.

M8 (ADR 0025) gives the work order its statuses, outcomes, technician rule and expected versions. ADR 0013 gives a counter
device its identity and its session rules. The product guardrails in CLAUDE.md apply: no model writes an estimate or a price,
staff confirm every consequential action, and nothing is approved on the customer's behalf.

## Decisions

### 1. An estimate is a whole, versioned quote
- An estimate is a complete set of lines for one work order, numbered 1, 2, ... per work order. A change to the work is a new
  estimate.
- An estimate has a `version`: 1 when it is drafted, one more on every draft edit, and fixed at confirmation. Staff writes that
  change an estimate name its version (section 16).
- Once it leaves `Draft`, an estimate's terms and lines never change. The database refuses the change (section 13).

### 2. Lines and money
- A line is `Labour` (copied from a service) or `Other` (typed by staff). Each line has a `description` (1 to 200 characters,
  plain text), an integer `quantity` (1 to 99), and `unit_min` and `unit_max`, decimal amounts in the shop's currency, stored as
  `numeric(14,2)` (0 to 999,999,999,999.99, with `unit_min <= unit_max`). A fixed price has equal bounds. Amounts are never
  converted to minor units: services store `numeric(12,3)`, and a copy must not round silently.
- An estimate has 1 to 50 lines.
- **Caps.** The line total (quantity times the unit amount), the subtotal, the tax and the amount payable, each as a minimum and
  a maximum, must be at most 999,999,999,999.99. Every save and every confirmation refuses a larger value (`estimate-incomplete`) and writes nothing, so a draft never holds an amount above the cap.
  A unit amount within the column limit can still overflow once it is multiplied, so the totals are capped as well.
- A labour line copies the service's description and price range when it is drafted, and keeps a reference to the service for
  history. Changing a service's price later changes no estimate (AC4). An archived service (`ArchivedAt` set) cannot be copied
  into a new line. A service price with more than two decimal places is not copied: the copy is refused
  (`estimate-incomplete`), and staff enter the amount. A service with no price (price on request) copies its name only, and
  staff enter the amounts before confirmation.
- Manually priced lines are allowed. A line without valid amounts blocks confirmation (owner decision 2). No model writes a line.

### 3. Pricing terms: explicit, set by the owner, no default
- Each shop has pricing terms: its tax treatment, one of
  - `Exclusive`: tax is added to the subtotal;
  - `Inclusive`: the prices include tax;
  - `None`: no tax applies.
  Tax has a rate in basis points (0 to 10,000) and a label of 1 to 20 characters. The currency is not stored here. It is the
  shop profile's existing `Currency` (ISO 4217), and each estimate records it at confirmation.
- The shop has **no default**. Until the owner records the terms, confirmation is refused (`pricing-terms-required`).
- Every change to the terms increments the shop's `pricing_version`, and only `ManageShopConfiguration` may make one. Each change
  is recorded in an append-only `shop_pricing_terms_changes` table, as closures are (`ClosureChange`).
- A change to the shop's currency is a pricing change too. The profile write does not touch `pricing_version`, so approval checks
  the currency itself (section 8).
- Totals are decimal amounts with two places. Tax is computed once on each total, not per line, rounded half-up to two places
  (`MidpointRounding.AwayFromZero`; the amounts are never negative). The minimum and the maximum are computed separately:
  - `Exclusive`: `tax = round2(total * rate / 10000)`, and `payable = total + tax`.
  - `Inclusive`: `net = round2(total * 10000 / (10000 + rate))`, `tax = total - net`, and `payable = total`.
  - `None`: `tax = 0`, and `payable = total`.
- An estimate shows its subtotal, its tax (with the mode, label and rate) and the amount payable, as a minimum and a maximum. The
  subtotal is never presented as the amount payable.

### 4. Price limits, and the tax decision as a pilot gate
- A confirmed estimate's `payable_max` is its **price limit**: the most the customer agreed to pay. An approval covers that limit,
  the currency, the pricing version and the tax treatment, and nothing above them.
- A future charge (M13, not built here) may charge only the lines of the work order's authority, and never more than that
  authority's `payable_max` (section 12).
- The code assumes no jurisdiction and no rate. The owner records the pilot tax decision (jurisdiction, rule, mode and rate)
  before the pilot, and sets `Estimates:TaxDecisionRecorded` (decision 14).

### 5. Charge and no-charge work
- An estimate is `Charge` (`payable_max` above zero) or `NoCharge` (`payable_max` of zero). A `NoCharge` estimate carries a
  reason, `Warranty`, `Goodwill` or `Other`, and for `Other` a note of 1 to 200 characters. Both are shown and bound (section 11).
  *(default)*
- A zero total must be `NoCharge`, and a `NoCharge` estimate must total zero. Confirmation refuses any other combination.
- **No-charge work still needs the customer's approval at the counter**, through the same binding. It is the explicit no-charge
  path: no repair starts, charged or not, without an approved estimate. *(default: the owner's list did not cover this point.)*
- **A device returned without repair** has its own path: outcome `NotRepaired` (section 12). It needs no estimate, and it ends
  any authority.

### 6. Lifecycle, and one open quote
States: `Draft` (a working copy, editable, never shown to a customer), `Confirmed` (fixed, waiting for the customer), `Approved`
(the work order's authority), `Declined`, `Superseded`, `Withdrawn`, `Discarded` (a draft thrown away) and `Completed` (an
approved estimate whose work order has closed).

Owner decision 3 says "one open estimate per work order". Here **open means `Confirmed`**: the quote the customer has been given
and has not decided. A draft has not been shown to anyone, and an approved estimate is the authority rather than an open quote.
*(Reading: the owner to confirm; see the list at the end.)* So a work order has at most one `Confirmed` estimate, a re-quote
supersedes it, and it has at most one `Draft` and at most one `Approved` estimate.

| From | To | Who | Notes |
|---|---|---|---|
| `Draft` | `Confirmed` | Owner or staff; `Diagnosing` or `InRepair` | Supersedes the work order's `Confirmed` estimate, if any. Its open session ends (section 10). |
| `Draft` | `Discarded` | Owner or staff, or the assigned technician; `Diagnosing` or `InRepair` | |
| `Confirmed` | `Superseded` | Owner or staff, through a new confirmation | A re-quote. Its open session ends. |
| `Confirmed` | `Approved` | The counter device (section 10) | Supersedes the work order's `Approved` estimate, if any. The session is decided. |
| `Confirmed` | `Declined` | The counter device | Final and immutable: a declined estimate is a historical record. A revised estimate is a new draft. |
| `Confirmed` | `Withdrawn` | Owner or staff; `Diagnosing` or `InRepair` | Recorded with a reason. Its open session ends. |
| `Approved` | `Superseded` | Owner or staff, through a new approval | The authority moves to the new estimate. |
| `Approved` | `Withdrawn` | The work order's entry to `ReadyForCollection` with outcome `NotRepaired` (section 12) | Reason `ReturnedUnrepaired`. |
| `Approved` | `Completed` | The work order's entry to `Closed` (section 12) | Terminal. |

- A draft or a confirmed estimate that is still open when the work order is to become ready blocks that change (section 12). Staff
  discard or withdraw it first, explicitly.
- A superseded, withdrawn, declined, discarded or completed estimate keeps its record and its events.
- Partial unique indexes give the at-most-one rules above. Within one transaction the replaced row is updated before the new row
  is written, so the indexes hold.
- Expiry does not change a status (section 7).

### 7. Validity and expiry
- `valid_until` is a UTC instant chosen by staff when the estimate is confirmed. It must be after the confirmation and no more
  than `Estimates:MaxValidityDays` ahead (default 30). *(default)*
- Approval at or after `valid_until` is refused (`estimate-expired`), and no session is started for an expired estimate. Expiry
  is derived from the stored time. Nothing sweeps it, and nothing is written when it passes.
- Validity limits the time in which the customer may approve. **It does not revoke an approval already given.** That approval
  stays the work order's authority until it is superseded, withdrawn (the work order was returned without repair) or completed
  (the work order closed). *(default: this is the one reading of "expiry" the owner did not state. The owner may choose that an
  approval also lapses.)*
- An expired `Confirmed` estimate stays `Confirmed` until staff withdraw it or supersede it. Staff see that it has expired, and the
  gate in section 12 treats it as open like any other.

### 8. Changes that make an estimate unapprovable
- A change to the shop's pricing terms, or to its currency, after confirmation makes that estimate unapprovable
  (`estimate-terms-changed`). Staff re-quote; the estimate is not edited.
- An estimate that is no longer `Confirmed` is refused (`estimate-not-open`). A decision already recorded is answered by the replay
  rule in section 10 instead.
- Approval is refused unless the work order is `Diagnosing` or `InRepair` (`estimate-work-order-closed`). Drafting and
  confirmation follow the same rule.

### 9. Who may do what
| Action | Who | Refused otherwise |
|---|---|---|
| Set the pricing terms | Owner (`ManageShopConfiguration`) | 403 |
| Draft and edit lines | The assigned technician, or an owner; `Diagnosing` or `InRepair` | `not-the-technician` (403); `estimate-work-order-closed` (409) |
| Discard a draft | An owner or any staff account, or the assigned technician; `Diagnosing` or `InRepair` | `not-the-technician` (403); `estimate-work-order-closed` (409) |
| Confirm; withdraw a confirmed estimate | Any owner or staff account; `Diagnosing` or `InRepair` | 403 for a counter device; 409 for the state |
| Start a counter approval session | Any owner or staff account. It names a Counter account of the same shop, and the estimate is `Confirmed` and unexpired | `counter-device-not-found` (404) for an unknown or other-shop device; `estimate-not-open` or `estimate-expired` (409) |
| Cancel a counter approval session | Any owner or staff account | 404 when no session is open |
| **Record approve or decline** | **Only the counter device's own account**, through the `CounterDevice` policy | 403 for every staff account, tested |
| Close a session without a decision | The counter device | 404 when no session is open |

Staff can start a session and cancel it. They can never record the customer's decision, because that route admits only a counter
device (ADR 0013, §1). Staff may still sit at the counter and press the device's button themselves: the technical control stops
the staff account, and the procedure must stop the rest (section 14, residual risk).

### 10. Counter approval sessions
- A table `counter_approval_sessions` has RLS, as `counter_sessions` does. Its columns are `id`, `tenant_id`,
  `counter_device_user_id`, `work_order_id`, `estimate_id`, `started_by_user_id`, `started_at`, `idle_expires_at`,
  `absolute_expires_at`, `closed_at` and `closed_reason`. The reason is one of `Decided` (an approve or decline was recorded),
  `Closed` (the device closed it), `Cancelled` (staff cancelled it), `Replaced` (a later start on the device, or for the same
  estimate, took its place), or `EstimateEnded` (the estimate was superseded or withdrawn while the session was open). A composite
  foreign key `(tenant_id, estimate_id, work_order_id)` ties the session to its estimate and work order (section 13).
- At most one open session per device, and at most one open session per estimate: unique partial indexes on
  `(tenant_id, counter_device_user_id)` and on `(tenant_id, estimate_id)`, each where `closed_at IS NULL`.
- **Starting a session** (staff) is one transaction. It locks the work order, then takes the device's start lock with the same key
  as ADR 0013 §2 (`counter-device:{id}`), then closes the device's open sessions of either kind and the estimate's open approval
  session (`Replaced`), inserts the new session, and writes `ApprovalSent` to the timeline.
- **A session exposes exactly one estimate**: its number, its lines (kind, description, quantity, and a minimum and maximum per
  line), its subtotal, its tax (mode, label and rate), its amount payable as a minimum and a maximum, the currency, `valid_until`,
  the charge mode, the no-charge reason and note, and its digest. It shows no customer name, phone number, address, reference,
  other work order or message.
- The device reaches its session in two ways, both found by the signed-in device:
  - `GET /api/counter/approval` returns the device's own open session. It is read-only and does not extend the session. No route
    lists sessions or estimates for a device or a shop.
  - `POST /api/counter/approval/{id}/decision` and `POST /api/counter/approval/{id}/close` find the session by its ID **and** the
    device. Both call `ClassifyWrite`.
- **The decision request** carries the decision (`approve` or `decline`), the digest the device received (section 11), and a
  `submissionId` chosen by the device, as ADR 0013 §4 requires for a request. Under the locks below:
  - The same `submissionId`, decision and digest on a session the device already decided return the recorded decision (200) and
    write nothing. This answers a lost response.
  - Any other request on a decided session is `estimate-not-open` (409), and writes nothing.
  - A closed session with no decision, an expired one, and an unknown one answer 404, as for a session of another device or shop.
- Expiry comes from the stored times: `Counter:IdleTimeout` (10 minutes without a change by the device) and
  `Counter:AbsoluteTimeout` (30 minutes in all), as ADR 0013 §2. Reading does not extend a session, and a session that has ended is
  never readable again.
- **Isolation across both session kinds.** A device has at most one open session of either kind. Starting an approval closes the
  device's open intake session, and an intake start (ADR 0013 §2) closes the device's open approval session, both with reason
  `Replaced`. The intake start reaches the approval table through a Contracts interface that Conversations declares and Estimates
  implements, so no module refers to the other's internals. A tablet that resumes an ended session by its stored ID gets 404, and
  its screen clears.
- **Lock order.** Every M9 write takes the work order's row first, as M8 does (ADR 0025, decision 7). After it, in this order:
  the assignee's account where M8 takes it; the device's start lock; the counter session rows of either kind; the estimate rows;
  and, for an approval, the shop profile and the pricing terms, both `FOR SHARE` (owner writes to either take the row exclusively).
  - **A decision** reads its session without a lock, which tells it the work order (a session's work order never changes). It then
    locks the work order and the session row, and re-checks everything under those locks: the session is open and unexpired; the
    estimate is `Confirmed` and unexpired; the work order is `Diagnosing` or `InRepair`; the currency and `pricing_version` are
    current; and the digest recomputed from the stored rows equals both the stored digest and the one the device sent. Only then
    does it write. It takes no device start lock, so it cannot wait for a start. A close is handled the same way.
  - **A re-quote, a withdrawal, or a status change** that ends an estimate takes the work order, then the open session of that
    estimate, then the estimate rows.
  - **An intake start** takes the device's start lock and then the device's open sessions of either kind. It takes no work-order
    lock, so it cannot wait for one.
  - Every writer takes the work order first, or only the device lock and session rows, so no two writers wait on each other in a
    cycle. Tests pin the interleavings (AC14).
- This amends ADR 0013 §2, which says that nothing else locks a session: the cross-kind close above locks the other kind's rows,
  under the device's start lock.

### 11. The binding: exactly what was shown
- The estimate's **digest** is SHA-256 over a canonical rendering of: the estimate's ID, number, `version`, currency,
  `pricing_version`, tax mode, tax label and rate, `valid_until` in UTC, charge mode, and the no-charge reason and note (an explicit
  null when absent); each line in position order (position, kind, description, quantity, `unit_min`, `unit_max`, line minimum and
  maximum); and the subtotal, tax and amount payable, each as a minimum and a maximum.
- The digest covers the internal fields listed above, including the estimate's ID, `version` and `pricing_version`. The device does
  **not** show the internal ID, `version` or `pricing_version` (decision of 2026-12-23, below). It shows the customer-facing
  rendering of every other covered field, in the same units, and the estimate's `number` as its reference. The digest still binds
  the internal fields, so a change to any of them is refused as `estimate-changed` even though the screen does not show them.
  A golden-string test pins the encoding, so any change to it is visible.
- No digest exists in the code, and `RequestReview` is not a precedent for one: it compares a string the browser builds with
  `JSON.stringify` (`web/src/features/bookings/RequestReview.tsx`). The server precedent is `ConfirmProposal`, which compares the
  submitted terms with the current ones and answers 409 `terms-changed`. M9 therefore defines its own encoding inside the Estimates
  module: a fixed field order; amounts as invariant strings with exactly two decimals; times as UTC `yyyy-MM-ddTHH:mm:ssZ`; absent
  values as an explicit token. The digest is written as lower-case SHA-256 hex. The approval screen follows the principle of
  `RequestReview`, that acceptance is bound to exactly what is shown, not its component, which is specific to bookings.
- Confirmation stores the digest. The device's session response carries it. The decision request sends back the digest the device
  received.
- Inside the locks the server recomputes the digest from the stored rows. A mismatch with the request, or with the stored digest,
  is `estimate-changed` (409), and nothing is written. A change to the pricing terms or to the currency is `estimate-terms-changed`
  (409). Together these prove that the terms, currency, price limit and tax treatment are the ones the device showed.
- The decision row (section 13) keeps the digest, the decision, the device account, the session, the staff account that started
  the session, the `submissionId`, the currency, `payable_max`, `pricing_version` and `decided_at`. It holds no customer identity.

### 12. Repair authority, and the gates on the work order
- The work order's **authority** is its `Approved` estimate, if it has one. There is at most one. Nothing else authorises work or
  a charge: not a confirmed, declined, superseded, withdrawn or completed estimate, not a note, and not a previous approval.
- WorkOrders declares its gates in its own Contracts (`IRepairAuthority`), and Estimates implements them. WorkOrders never refers to
  Estimates' internals and never writes an estimate table. Each gate runs inside the transaction that changes the status, after
  the work order's row is locked. Because every estimate write takes that row first, the estimate state a gate reads is stable
  under the lock.
  - `HasOpenEstimateAsync` (PR 1): true while the work order has a `Draft` or a `Confirmed` estimate.
  - `HasAuthorityAsync` (PR 2): true while it has an `Approved` estimate.
  - `EndAuthorityAsync(workOrderId, reason)` (PR 2): ends the `Approved` estimate, if any, as `Withdrawn` (reason
    `ReturnedUnrepaired`) or as `Completed`, and returns its number, which the work order's event names.
- The transitions:
  - Entering `ReadyForCollection`, with either outcome, is refused with `estimate-open` (409) while there is a `Draft` or a
    `Confirmed` estimate. Staff discard or withdraw it first, as an explicit recorded action. The work order does not do it for them. The staff screen gives the reason and offers no such change while the estimate is open (PR 3); the server is the only enforcement.
  - Entering `ReadyForCollection` with outcome `Repaired` needs an authority. Otherwise `estimate-approval-required` (409).
  - Entering `ReadyForCollection` with outcome `NotRepaired` (a device returned without repair) needs none. In the same change it
    ends the authority (`EndAuthorityAsync`, reason `ReturnedUnrepaired`), and the change's one event names the withdrawn estimate.
  - Entering `InRepair`, by starting repair or by reopening, needs an authority. Otherwise `estimate-approval-required` (409).
  - Entering `Closed` completes the authority, in the same change, and the event names the estimate.
- **Reopening after `NotRepaired` is refused**, because the authority has ended and a draft cannot be made in `ReadyForCollection`.
  The device needs a new work order. *(default; see the list at the end.)* Reopening after `Repaired` is allowed while the authority
  exists, and reopening clears the outcome (ADR 0025, decision 2).
- **Additional work** found during a repair is handled by a revised estimate. Staff draft and confirm it, and the customer approves
  it at the counter. That approval becomes the authority and supersedes the previous one. Until then the previous authority is the
  most that may be authorised, and the work order shows its `payable_max`.
- **The system cannot see physical work.** Three rules hold this: work outside the approved lines is not authorised, and staff must
  confirm a revision before doing it (staff procedure); the gate above refuses to finish the work order while a draft or a confirmed
  revision is open; and M13 charges only the lines of the authority, never more than its `payable_max`.
- **Approval does not change the status** (owner decision 4). The technician starts the repair as in M8.

### 13. Storage: append-only records, keys and privacy
- `estimates` has a unique key `(tenant_id, id, work_order_id)`, so that the session and decision tables can refer to an estimate
  together with its work order.
- `estimate_decisions` is append-only, as `consent_events` is: a trigger refuses `UPDATE`, `DELETE` and `TRUNCATE`. The tests check
  the `TRUNCATE` clause structurally, because the application role has no `TRUNCATE` grant. It has `tenant_id`, `estimate_id` and
  `work_order_id`, with a composite foreign key to the estimate, and the session ID.
- `counter_approval_sessions` refers to the estimate by the same composite key.
- `estimate_lines` are immutable once the parent estimate leaves `Draft`. A trigger refuses insert, update and delete for a parent
  that is not `Draft`.
- The estimate header changes only along the table in section 6. A trigger refuses any other change, and any change to the terms, the
  lines or the `version` after confirmation.
- `shop_pricing_terms_changes` is append-only, as `ClosureChange` is. The timeline rows (section 15) stay append-only, as WorkOrders
  keeps them. All of them are listed in the append-only tests.
- The totals are capped (section 2), so no trigger needs to do arithmetic.
- No customer name, address, phone number or message text goes into a line, an event, a log or a URL. Line descriptions and notes
  are staff text, limited in length. The screen tells staff not to type customer details. The server cannot check that.
- **Retention is not decided.** M9 keeps every estimate and decision, and nothing deletes them. A retention period and its
  jurisdiction are the owner's choice before the pilot (section 14). No compliance is claimed.

### 14. Pilot gates, and what they do in code
Outside Development and Testing, the confirmation route refuses (`estimates-not-enabled`, 503) unless both flags are `true`:
- `Estimates:TaxDecisionRecorded`: the owner has recorded the pilot tax decision (decision 4);
- `Estimates:RetentionDecisionRecorded`: the owner has chosen the retention period and jurisdiction, and the retention work that
  follows from it is in place (decision 13).

Only confirmation is gated, because only a confirmed estimate can be shown or approved. Drafting and the rest of the application keep
working. A 503 is used, not a startup failure, so the rest of the application keeps running.

The pilot also depends on two things the code does not decide:
- **Currency.** The owner confirms that the pilot shop's currency has two decimal places. The code rounds to two places and does not
  check the currency's minor unit (decision 3).
- **The counter.** `Counter:Enabled` is refused outside Development and Testing until `Counter:HazardWordingReviewed` is set (ADR 0013).
  A real counter device also needs its account, and production creation of device accounts is M6 Part B, which ADR 0013 defers. The
  approval routes depend on both.

**Residual risk, stated rather than hidden.** The record holds the counter device, not the person. A staff member who sits at the
counter can press the device's button. The technical control stops a staff account from recording the decision (section 9). The rest
rests on the shop's counter procedure: the customer presses the button, and staff hand the device over for that purpose only. The
owner accepts this procedural control in writing before the pilot (decision 6).

### 15. Timeline
- Estimate changes join the work order's timeline (ADR 0025), and follow its rule: each change adds one version and exactly one
  event, in the same transaction. A change that also ends another estimate names it in the same event. The events are:
  - `EstimateDrafted` (a draft is created, once, not on each edit), `EstimateChanged` (each draft edit, with the estimate's number and
    version, never its text), and `EstimateDiscarded`;
  - `EstimateConfirmed`, which names the estimate it supersedes, if any;
  - `EstimateApproved` (recorded by the device), which names the estimate it supersedes, if any;
  - `EstimateDeclined` (recorded by the device) and `EstimateWithdrawn` (by staff);
  - `ApprovalSent` (a session started for a device) and `ApprovalClosed` (a session closed without a decision, by the device or by
    staff, with its reason);
  - the work order's `ReadyForCollection` and `Closed` events name the estimate they withdrew or completed, if any.
- Each event carries the estimate number, the currency and `payable_max`, the actor and, for device events, the device account's ID.
  It never carries line text, a name or a message. A draft has no currency or payable amount until it is confirmed, so its events carry the number and the version only.
- Device actions carry no work-order `expectedVersion`. They are bound to the session and the digest instead (section 16).
- WorkOrders writes the events through its own contract, so the table and its kind check stay with WorkOrders. The migration of PR 1
  adds all the kinds above.

### 16. Authorisation and guards
- Staff routes use the default policy (owners and staff). Draft, edit, discard, confirm, withdraw, session start and session cancel call
  `ClassifyWrite(WriteKind.Other)`. The pricing-terms write is a configuration write: it uses
  `ClassifyWrite(WriteKind.Configuration)` and `ManageShopConfiguration`, as the other configuration writes do.
- The decision and close routes use `CounterDevice`, and both call `ClassifyWrite(WriteKind.Other)`. `EndpointGuardTests` names the
  decision route. A staff account gets 403 from it, and a counter device gets 403 from every staff route (`CounterTests`).
- Every state-changing route requires the antiforgery header.
- `expectedVersion` is required. A staff write names the work order's version, as in M8. A write that changes an estimate also names
  that estimate's `version`. A stale value is refused with `stale-work-order` or `stale-estimate` (409), and nothing is written.
- **Exemption for the counter routes.** A device never sees the work order, so its decision and close carry no work-order version. The
  decision is bound by the digest, which includes the estimate's version, and the close is bound by the session. The exemption is
  limited to the two device routes.

### 17. Problem types (new)
`estimate-not-open` (409), `estimate-expired` (409), `estimate-terms-changed` (409), `estimate-changed` (409),
`estimate-approval-required` (409), `estimate-open` (409), `estimate-work-order-closed` (409), `stale-estimate` (409), `estimate-draft-exists` (409, a second draft while one is open),
`pricing-terms-required` (409), `estimate-incomplete` (422: no line, a line without valid amounts, a total above the cap, or a
copied price with more than two decimals), `estimates-not-enabled` (503) and `counter-device-not-found` (404). Existing types are
unchanged: `not-the-technician`, `stale-work-order` and `assignment-requires-owner`.

### 18. Migrations and upgrade
- One migration per PR, both after the latest M8 migration, in timestamp order. PR 1 adds `M9EstimatesCore`: the estimate tables and
  their unique key, the partial unique indexes of section 6, RLS, the triggers, `shop_pricing_terms` and its change record, and the
  timeline kinds of section 15. PR 2 adds `M9CounterApprovals`: `counter_approval_sessions` and `estimate_decisions`, with their
  indexes and triggers. PR 2 also changes `CounterSessions.StartAsync` as section 10 says; that needs no migration. Migrations are in
  `src/SnapFix.Api/Infrastructure/Persistence/Migrations`.
- Existing work orders have no estimates, and nothing changes for them (AC11).

## Non-goals in M9
- Invoices, payments and tax on invoices (M13). A future charge must check the authority's lines and `payable_max`.
- Messages to customers about estimates (M10). No model writes lines or prices.
- Parts cost and stock (M12).
- Retention deletion or anonymisation. Nothing is deleted in M9.
- Verifying that the person at the counter is the customer. The record holds the device (section 14).

## Acceptance criteria (M9)
- **AC1.** Drafting is allowed only to the assigned technician or an owner, and only in `Diagnosing` or `InRepair`.
- **AC2.** Confirmation is refused, and writes nothing, for: no lines; a line without valid amounts; pricing terms not set; a `Charge`
  estimate with a zero total; a `NoCharge` estimate that is not zero; a `valid_until` in the past or beyond
  `Estimates:MaxValidityDays`; a total above the cap; and, outside Development and Testing, either pilot flag not set.
- **AC3.** A confirmed estimate's terms, lines and `version` cannot change, at the database and in the API.
- **AC4.** A change to a service's price changes no existing estimate.
- **AC5.** Approval succeeds only from `Confirmed`, only before `valid_until`, only on the device's own session, only when the digest
  matches the stored rows and the request, only when the pricing version and the currency are current, and only when the work order
  is `Diagnosing` or `InRepair`.
- **AC6.** Two approvals, or an approval and a re-quote, against one estimate: exactly one succeeds. The other is refused and writes
  nothing.
- **AC7.** `estimate_decisions`, `shop_pricing_terms_changes` and the timeline refuse every update, delete and truncate, checked
  structurally as M8's `pg_trigger` test does.
- **AC8.** The database allows at most one `Draft`, one `Confirmed` and one `Approved` estimate per work order, and at most one open
  session per device and one per estimate.
- **AC9.** Isolation: another shop's device, technician or estimate cannot read or change it. Another device of the same shop gets
  404 for a session it does not own. A staff account gets 403 from the decision route, tested. An approval start closes the device's
  open intake session, and an intake start closes its open approval session.
- **AC10.** The timeline and the lists never show line text or customer details beyond what M8 shows.
- **AC11.** Upgrade: existing work orders have no estimates, and nothing changes for them.
- **AC12.** Authority: (a) starting or reopening repair without an approved estimate is refused and writes nothing; (b) closing as
  `Repaired` without one is refused and writes nothing; (c) `NotRepaired` needs none, and ends the authority; (d) reopening after
  `NotRepaired` is refused; (e) closing completes the approved estimate; (f) `ReadyForCollection` is refused while a draft or a
  confirmed estimate is open; (g) a superseded approval authorises nothing; (h) a re-quote does not change the status.
- **AC13.** Playwright, in two stories. (a) A technician drafts after a diagnosis, staff confirm, the counter device approves, the
  owner sees the approval on the timeline, and the technician starts the repair. (b) A decline, then a revised estimate, which is
  approved. The declined estimate stays `Declined`, immutable (decision of 2026-12-23, below). Nothing supersedes it, and the
  approved revision is the only approval. Changed from the 2026-12-12 wording, which said the approval supersedes the declined one.
- **AC14.** Interleavings, tested with two connections: (a) a decision and a re-quote of the same estimate: exactly one succeeds, and
  neither waits in a cycle; (b) two starts for the same estimate on different devices leave one open session; (c) a decision on one
  work order and a start on another work order of the same device both complete; (d) an intake start and a decision on the same
  device complete, one after the other, with no deadlock.
- **AC15.** Replay: the same `submissionId`, decision and digest return the recorded decision and write nothing; a different request on
  a decided session is refused and writes nothing.

## Consequences
- M13 charges only the lines of the work order's authority, never more than its `payable_max`, and applies the pricing terms the
  estimate recorded.
- M10 messages about an estimate may cite its number and digest, never its lines.
- Counter devices gain approval routes. The ADR 0013 policy tests cover them, and the new routes are added to them.
- The pilot cannot use approvals until the counter's production prerequisites in section 14 are met. M9 adds no way to create device
  accounts, so it does not change M6 Part B.
- ADR 0013 changes in two places, both in PR 2: §2's "nothing else locks a session" gains the cross-kind close of section 10, and an
  intake start closes an open approval session of its device.
- The open-estimate gate (section 12) is wired in PR 1. The authority gates are wired with the approval path in PR 2. Until then
  WorkOrders keeps the M8 rules for those transitions.

## The owner's decisions of 2026-12-12, and where each is recorded
| Decision | Recorded in |
|---|---|
| 1. Any owner or staff account may confirm | Section 9 |
| 2. Manually priced lines, with valid amounts required before confirmation | Section 2 |
| 3. One open estimate; a re-quote supersedes it and keeps its history | Section 6 (open means `Confirmed`; to confirm) |
| 4. Approval does not change the repair status | Section 12 |
| 5. Retention is a pre-pilot requirement, with no period invented | Sections 13 and 14 |
| 6. Staff start a session for one customer on a counter device; staff never approve | Sections 9, 10 and 14 (a procedural control; to accept in writing) |
| 7. Tax explicit and configurable; no default; a pilot gate | Sections 3, 4 and 14 |
| 8. Explicit validity; expired, superseded or changed estimates cannot be approved | Sections 7 and 8 |
| Bind approval to the displayed estimate, currency, price limit and tax treatment | Section 11 |
| Reuse the counter session isolation | Section 10 |
| Authority, no-charge and returned-without-repair paths, revised estimates | Sections 5, 6 and 12 |

## Points for the owner to confirm before the pilot
These are the defaults in force now. Each changes only by the owner's decision.
1. "Open" means a `Confirmed` estimate (decision 3). A draft or an approved estimate is not open.
2. Decision 6 is a procedure for the staff, not a check of the person. Accept it in writing (section 14).
3. No-charge work still needs the customer's approval (section 5).
4. The validity window is at most 30 days (section 7).
5. An approval is not revoked when its validity ends (section 7).
6. `NotRepaired` ends the approval, and reopening after it is refused: the device needs a new work order (section 12).
7. An approved estimate becomes `Completed` when its work order closes (section 12).
8. An approval start and an intake start close each other's open session on the device (section 10). This changes M6 behaviour, in PR 2.
9. Retention, tax and the currency's minor unit are pilot gates (section 14).

## Revision of 2026-12-12, after an independent review
- Authority after an unrepaired return: the approval ends with the return, and reopening is refused (section 12). *(blocker)*
- Lock order: every M9 write takes the work order first; a decision reads its session without a lock, then locks and re-checks
  (section 10). *(blocker)*
- Authority is a price cap, not a scope: an open draft or revision blocks the change to `ReadyForCollection`, and M13 charges only the
  authority's lines (section 12). *(high)*
- Decision 3: "open" is defined as `Confirmed`; decision 6 is marked as a procedure to accept in writing (sections 6 and 14). *(high)*
- Isolation across both session kinds, and one open session per estimate (section 10). *(medium)*
- Bound fields: the tax label, rate and no-charge note are shown and bound; `version` is defined; a currency change is refused at
  approval (sections 3, 8 and 11). *(medium)*
- Versions: `estimates.version`; staff writes name both versions; the device exemption is stated (sections 1 and 16). *(medium)*
- Database: a composite key; the decision table carries the tenant and the estimate; totals are capped (sections 2 and 13). *(medium)*
- WorkOrders never writes estimate tables; it reads and ends them through its own contract (section 12). *(medium)*
- Routes and states: `ClassifyWrite` on the device writes; a staff cancel; a replay rule by `submissionId`; withdrawal and supersession
  close the estimate's open session, so no two devices hold one estimate; `Completed` on closing the order (sections 6, 9, 10 and 16).
  *(low)*
- Discard by staff is allowed while the order is in repair, so the open-estimate gate can always be passed (sections 6 and 9).
  *(found in the revision)*

## Implementation notes, PR 1 (2026-12-13)

The build of PR 1 (`m9-pr1-estimates-backend`) confirmed these points. They are part of the record, and nothing else in the record changes for them:
- A draft's events carry the number and the version only, because a draft has no currency or payable amount until it is confirmed (section 15).
- A second open draft for one work order is refused with `estimate-draft-exists` (409), a problem type in section 17.
- A line total above the cap is refused at every save, not only at confirmation (section 2).
- The staff screen for a work order shows why a change to `ReadyForCollection` is refused while an estimate is open (section 12, PR 3).

## Decisions of 2026-12-23, after M9 merged

These are the owner's decisions on the points that remained open after the merge. Each changes the sections it names.

| Decision | Where it applies | Status on `main` |
|---|---|---|
| A declined estimate is an immutable historical record. No transition leaves `Declined`, and its lines, totals and decision row are never changed or deleted. | Section 6, AC13(b) | The domain has no transition out of `Declined`. A database guard that refuses any change to a declined estimate is **not yet** on `main`, and is required before the pilot. |
| The counter screen does not show internal estimate IDs, `version` or `pricing_version`. The customer sees the estimate's `number`. | Section 11 | **Not yet.** `main` shows the IDs and versions on the counter response (PR 117's `CounterApprovalResponse`). A follow-up PR removes them from the screen, not from the digest. |
| Staff see a device's display name, not its login email. | Section 10 (device list) | **Not yet.** `main` returns the login email in the device list (`GET /api/shop/counter-devices`). A follow-up PR adds a display name, which the owner sets when creating the counter account, and stops returning the email. |
| `taxRateBasisPoints` normalisation is technical debt, tracked apart from M9. | Not an M9 requirement | Pre-existing: `JsonSerializerDefaults.Web` reads numbers from strings, so the client types the field `number \| string`. Recorded in the handoff. |
| Deterministic session-expiry testing, including expiry while a request waits for a lock, is outstanding security verification before the pilot. | Section 10, section 14 | **Not yet.** The API reads time through the injected `TimeProvider`. A test host that replaces it with a controllable clock can hold a lock, advance the clock past expiry, release the lock and check the refusal. No such test exists on `main`. |

**Why the device list changes.** A login email identifies an account to its owner, but it reveals more than the staff need to pick
a device. Staff see the display name; only the owner sees the account's identity.

**Pre-pilot verification, outstanding.** The clock-driven expiry test above is required before the pilot. Until it exists, the
expiry guarantee rests on the code fix (`ed9e576`, the clock is read after the session lock) and on the database guard, which
refuses any change to the expiry times (a test exists for that).
