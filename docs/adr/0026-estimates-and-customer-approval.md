# ADR 0026: Estimates, customer approval and the repair authority (Milestone 9)

Status: **Accepted** by the owner on 2026-12-12, with the decisions below. Three items gate the pilot, not the build: the
retention period (decision 14), the pilot tax decision (decision 4), and the two pilot flags (decision 14). Where the owner's
decision list did not cover a point, this record states a default, marked *(default)*. The owner may change a default
before the pilot. The owner's decisions and where each is recorded are listed at the end.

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
  estimate. A confirmed estimate is never edited.
- Once it leaves `Draft`, an estimate's terms and lines never change. The database refuses the change (decision 13).

### 2. Lines and money
- A line is `Labour` (copied from a service) or `Other` (typed by staff). Each line has a `description` (1 to 200
  characters, plain text), an integer `quantity` (1 to 99), and `unit_min` and `unit_max`, decimal amounts in the shop's
  currency, stored as `numeric(14,2)` (0 to 999,999,999,999.99, with `unit_min <= unit_max`). A fixed price has equal bounds.
  Amounts are never converted to minor units: services store `numeric(12,3)`, and a copy must not round silently.
- An estimate has 1 to 50 lines.
- A labour line copies the service's description and price range when it is drafted, and keeps a reference to the service for
  history. Changing a service's price later changes no estimate (AC4). An archived service (`ArchivedAt` set) cannot be copied
  into a new line. A service price with more than two decimal places is not copied: the copy is refused (`estimate-incomplete`),
  and staff enter the amount. A service with no price (price on request) copies its name only, and staff enter the amounts
  before confirmation.
- Manually priced lines are allowed. A line without valid amounts blocks confirmation (owner decision 2). No model writes a line.

### 3. Pricing terms: explicit, set by the owner, no default
- Each shop has pricing terms: its tax treatment:
  - `Exclusive`: tax is added to the subtotal;
  - `Inclusive`: the prices include tax;
  - `None`: no tax applies.
  Tax has a rate in basis points (0 to 10,000) and a label of 1 to 20 characters. The currency is not stored here: it is the
  shop profile's existing `Currency` (ISO 4217), which services already reference, and each estimate records it at confirmation.
- The shop has **no default**. Until the owner records the terms, confirmation is refused (`pricing-terms-required`).
- Every change increments the shop's `pricing_version`. Only `ManageShopConfiguration` may change the terms, and each change is
  recorded in an append-only `shop_pricing_terms_changes` table, as closures are (`ClosureChange`).
- Totals are decimal amounts with two places. Tax is computed once on each total, not per line, rounded half-up to two places
  (`MidpointRounding.AwayFromZero`; the amounts are never negative). The minimum and the maximum are computed separately:
  - `Exclusive`: `tax = round2(total * rate / 10000)`, and `payable = total + tax`.
  - `Inclusive`: `net = round2(total * 10000 / (10000 + rate))`, `tax = total - net`, and `payable = total`.
  - `None`: `tax = 0`, and `payable = total`.
- An estimate shows its subtotal, its tax (with the mode in words) and the amount payable, as a minimum and a maximum. The
  subtotal is never presented as the amount payable.

### 4. Price limits, and the tax decision as a pilot gate
- A confirmed estimate's `payable_max` is its **price limit**: the most the customer agreed to pay. An approval covers that
  limit, the currency, the pricing version and the tax treatment, and nothing above them.
- A future charge (M13, not built here) must not exceed the `payable_max` of the work order's authority (decision 12).
- The code assumes no jurisdiction and no rate. The owner records the pilot tax decision (jurisdiction, rule, mode and rate)
  before the pilot, and sets `Estimates:TaxDecisionRecorded` (decision 14).

### 5. Charge and no-charge work
- An estimate is `Charge` (`payable_max` above zero) or `NoCharge` (`payable_max` of zero). A `NoCharge` estimate carries a
  reason: `Warranty`, `Goodwill` or `Other`, the last with a note of 1 to 200 characters. *(default)*
- A zero total must be `NoCharge`, and a `NoCharge` estimate must total zero. Confirmation refuses any other combination.
- **No-charge work still needs the customer's approval at the counter**, through the same binding (decision 11). This is the
  explicit no-charge path. No repair starts, charged or not, without an approved estimate. *(default: the owner's list did not
  cover this point.)*
- **A device returned without repair** has its own path: outcome `NotRepaired` (decision 12). It needs no estimate.

### 6. Lifecycle, and at most one open estimate
States: `Draft` (editable, never shown to a customer), `Confirmed` (fixed, waiting for the customer), `Approved`, `Declined`,
`Superseded`, `Withdrawn`, and `Discarded` (a draft thrown away).

| From | To | Who | Notes |
|---|---|---|---|
| `Draft` | `Confirmed` | Owner or staff | Supersedes the work order's `Confirmed` estimate, if any (a re-quote) |
| `Draft` | `Discarded` | Technician or owner | |
| `Confirmed` | `Approved` | The counter device (decision 10) | Supersedes the work order's `Approved` estimate, if any |
| `Confirmed` | `Declined` | The counter device | Final for this estimate; a revised estimate is a new draft |
| `Confirmed` | `Withdrawn` | Owner or staff; or the work order's entry to `ReadyForCollection` | Recorded with its reason |
| `Confirmed` | `Superseded` | Owner or staff, through a new confirmation | Re-quote |
| `Approved` | `Superseded` | Owner or staff, through a new approval | The authority moves to the new estimate |

- Partial unique indexes allow at most one `Draft`, one `Confirmed` and one `Approved` estimate per work order. Within one
  transaction the replaced row is updated before the new row is written, so the indexes hold.
- A superseded estimate keeps its record and its events. Its open approval session, if any, is closed.
- Expiry does not change a status (decision 7). An expired `Confirmed` estimate stays `Confirmed` until it is superseded or
  withdrawn, and staff see that it has expired.

### 7. Validity and expiry
- `valid_until` is a UTC instant chosen by staff when the estimate is confirmed. It must be after the confirmation and no more
  than `Estimates:MaxValidityDays` ahead (default 30). *(default)*
- Approval at or after `valid_until` is refused (`estimate-expired`). Expiry is derived from the stored time. Nothing sweeps
  it, and nothing is written when it passes.
- Validity limits the time in which the customer may approve. **It does not revoke an approval already given.** That approval
  stays the work order's authority until it is superseded, or until the work order is returned unrepaired. *(default: this is
  the one reading of "expiry" the owner did not state. The owner may choose that an approval also lapses.)*

### 8. Changes that make an estimate unapprovable
- A change to the shop's pricing terms after confirmation makes that estimate unapprovable (`estimate-terms-changed`). Staff
  re-quote; the estimate is not edited.
- An estimate that is no longer `Confirmed` (superseded, withdrawn, declined or approved) is refused (`estimate-not-open`).
- Approval is refused unless the work order is `Diagnosing` or `InRepair` (`estimate-work-order-closed`). Confirmation and
  drafting follow the same rule.

### 9. Who may do what
| Action | Who | Refused otherwise |
|---|---|---|
| Set the pricing terms | Owner (`ManageShopConfiguration`) | 403 |
| Draft, edit lines, discard a draft | The assigned technician, or an owner; the work order is `Diagnosing` or `InRepair` | `not-the-technician` (403); `estimate-work-order-closed` (409) |
| Confirm, withdraw | Any owner or staff account; the work order is `Diagnosing` or `InRepair` | 403 for a counter device; 409 for the state |
| Start a counter approval session | Any owner or staff account. It names a Counter account of the same shop, and the estimate is `Confirmed` and unexpired | 404 for an unknown or other-shop device; `estimate-not-open` or `estimate-expired` (409) for the estimate |
| Cancel a counter approval session | Any owner or staff account | 404 when unknown |
| **Record approve or decline** | **Only the counter device's own account**, through the `CounterDevice` policy | 403 for every staff account, tested |
| Close a session without a decision | The device, or staff | 404 when unknown |

Staff can start a session and cancel it. They can never record the customer's decision, because that route admits only a
counter device (ADR 0013, decision 1). Staff may still sit at the counter and press the device's button themselves: the
technical control stops the staff account, the procedure must stop the rest (section 14, residual risk).

### 10. Counter approval sessions (ADR 0013 applies unchanged)
- A table `counter_approval_sessions` has RLS, the same as `counter_sessions`. Its columns: `id`, `tenant_id`,
  `counter_device_user_id`, `estimate_id`, `work_order_id`, `started_by_user_id`, `started_at`, `idle_expires_at`,
  `absolute_expires_at`, `closed_at` and `closed_reason` (`Completed`, `Cancelled`, `Closed` or `Replaced`).
- At most one open session per device: a unique partial index on `(tenant_id, counter_device_user_id)` where `closed_at` is
  null. Starting a session takes the device's advisory lock, closes the device's open session (`Replaced`), and inserts the
  new one, all in one transaction.
- **A session exposes exactly one estimate**: its number, lines, subtotal, tax, amount payable, currency, `valid_until` and
  charge mode. It shows no customer name, phone, address, reference, other work order or message.
- The device reaches its session two ways, and both are found by the signed-in device:
  - `GET /api/counter/approval` returns the device's own open session. It is the only read; no route lists sessions or
    estimates for a device or a shop.
  - `POST /api/counter/approval/{id}/decision` and `.../close` find the session by its ID **and** the device.
- A closed, expired or unknown session answers 404, the same as a session of another device, another shop or no session.
- Expiry comes from the stored times: `Counter:IdleTimeout` (10 minutes) and `Counter:AbsoluteTimeout` (30 minutes), as in
  ADR 0013. Reading the session does not extend it.
- **Lock order**: the device's advisory lock, then the device's session rows, then the work order (`FOR UPDATE` for a decision,
  `FOR SHARE` when starting), then the estimate. A decision never takes the device lock, so it cannot deadlock with a start.
  Writes lock the session row first.

### 11. The binding: exactly what was shown
- The estimate's **digest** is SHA-256 over a canonical rendering of: the estimate's ID, number, version, currency,
  `pricing_version`, tax mode, tax label and rate, `valid_until` in UTC, charge mode and reason; each line in position order
  (position, kind, description, quantity, `unit_min`, `unit_max`, line minimum and maximum); and the subtotal, tax and
  amount payable as minimum and maximum. No digest exists in the code, and `RequestReview` is not a precedent for one: it
  compares a string the browser builds with `JSON.stringify` (`web/src/features/bookings/RequestReview.tsx`), and the server
  compares the submitted terms with the current ones (`ConfirmProposal`, answered with 409 `terms-changed`). M9 therefore
  defines its own encoding, inside the Estimates module: a fixed field order; amounts as invariant strings with exactly two
  decimals; times as UTC `yyyy-MM-ddTHH:mm:ssZ`; absent values as an explicit token. The digest is SHA-256, written as
  lower-case hex, and a golden-string test pins the encoding, so any change to it is visible. The approval screen follows
  the principle of `RequestReview` (acceptance is bound to exactly what is shown), not its component, which is specific to
  bookings.
- Confirmation stores the digest. The device's session response carries it. The decision request must send back the digest
  the device received.
- Inside the transaction the server recomputes the digest from the stored rows. A mismatch with the request, or with the stored
  digest, is `estimate-changed` (409), and nothing is written. The digest is the proof that the terms, the currency, the
  price limit and the tax treatment are the ones the device showed.
- The decision row (decision 13) keeps the digest, the decision, the device account, the session, the staff account that
  started the session, `decided_at`, the currency, `payable_max` and `pricing_version`. It holds no customer identity.

### 12. Repair authority, and the gates on the work order
- The work order's **authority** is its `Approved` estimate, if it has one. There is at most one. Nothing else authorises
  work or a charge: not a confirmed, declined or superseded estimate, a note, or a previous approval.
- WorkOrders declares the gate in its own `Contracts` (`IRepairAuthority`). Estimates implements it. No module refers to
  another module's internals, and WorkOrders never refers to Estimates. The gate is checked inside the transaction that changes
  the status, after the work order's row is locked:
  - Entering `InRepair` (Start repair, or reopening) needs an authority. Otherwise `estimate-approval-required` (409).
  - Entering `ReadyForCollection` with outcome `Repaired` needs an authority. Otherwise the same refusal.
  - Entering `ReadyForCollection` with outcome `NotRepaired` (a device returned without repair) needs none.
- Entering `ReadyForCollection`, with either outcome, withdraws the work order's `Confirmed` estimate and records the reason. A
  quote cannot be approved after the work has moved on.
- **Additional work** found during a repair is handled by a revised estimate. Staff draft and confirm it, and the customer
  approves it at the counter. That approval becomes the authority and supersedes the previous one. Until then the previous
  authority is the most that may be authorised, and the work order shows its `payable_max`. The system cannot see physical
  work, so this rule rests on the gates, the displayed limit and staff procedure.
- **Approval does not change the status** (owner decision 4). The technician starts the repair as in M8.
- Reopening (`ReadyForCollection` to `InRepair`) needs the authority to exist. Nothing revokes it, so it does.

### 13. Storage: append-only records and privacy
- `estimate_decisions` is append-only, the same way as `consent_events`: a trigger refuses `UPDATE`, `DELETE` and `TRUNCATE`.
  The tests check the `TRUNCATE` clause structurally, because the application role has no `TRUNCATE` grant.
- `estimate_lines` are immutable once the parent estimate leaves `Draft`. A trigger refuses insert, update and delete for a
  parent that is not `Draft`.
- The estimate header's status changes only along the table in decision 6. A trigger refuses any other change, and any change
  to terms after confirmation.
- `shop_pricing_terms_changes` is append-only, as `ClosureChange` is. The timeline rows (decision 15) stay append-only, as
  WorkOrders keeps them. Both are listed in the append-only tests.
- No customer name, address, phone number or message text goes into a line, an event, a log or a URL. Line descriptions are
  staff text, limited to 200 characters. The screen tells staff not to type customer details. The server cannot check that.
- **Retention is not decided.** M9 keeps every estimate and decision, and nothing deletes them. A retention period and its
  jurisdiction are the owner's choice before the pilot (decision 14). No compliance is claimed.

### 14. Pilot gates, and what they do in code
Outside Development and Testing, the confirmation route refuses (`estimates-not-enabled`, 503) unless both flags are `true`:
- `Estimates:TaxDecisionRecorded`: the owner has recorded the pilot tax decision (decision 4);
- `Estimates:RetentionDecisionRecorded`: the owner has chosen the retention period and jurisdiction, and the retention work
  that follows from it is in place (decision 13).

Only confirmation is gated, because only a confirmed estimate can be shown or approved. Drafting and the rest of the
application keep working. A 503 is used, not a startup failure, so the rest of the application keeps running.

The pilot also depends on two things the code does not decide:
- **Currency.** The owner confirms that the pilot shop's currency has two decimal places. The code rounds to two places and does
  not check the currency's minor unit (decision 3).
- **The counter.** `Counter:Enabled` is refused outside Development and Testing until `Counter:HazardWordingReviewed` is set
  (ADR 0013). A real counter device also needs its account, and production creation of device accounts is M6 Part B, which
  ADR 0013 defers. The approval routes depend on both.

**Residual risk, stated rather than hidden.** The record holds the counter device, not the person. A staff member who sits at
the counter can press the device's button. The technical control stops a staff account from recording the decision (decision
9). The rest rests on the shop's counter procedure: the customer presses the button, and staff hand the device over for that
purpose only. The owner has accepted the device model (decision 6).

### 15. Timeline
- Estimate events join the work order's timeline (ADR 0025), so the timeline stays the one history of the order. The events are
  `EstimateDrafted` (once, when a draft is created, not for each edit), `EstimateConfirmed`, `EstimateApproved`,
  `EstimateDeclined`, `EstimateWithdrawn`, `EstimateSuperseded` and `ApprovalSent` (a session started for a device).
- Each event carries the estimate number, the currency and `payable_max`, the actor and, for approval events, the device
  account's ID. It never carries line text, a name or a message.
- WorkOrders writes the events through its own contract, so the table and its kind check stay with WorkOrders.

### 16. Authorisation and guards
- Staff routes use the default policy (owners and staff). The draft, confirm, withdraw, discard, session-start and
  session-cancel routes call `ClassifyWrite`. The pricing-terms write is a configuration write: it uses
  `ClassifyWrite(WriteKind.Configuration)` and `ManageShopConfiguration`, as the other configuration writes do.
- The decision route uses `CounterDevice`, and `EndpointGuardTests` names it. A staff account gets 403 from it, and a counter
  device gets 403 from every staff route (`CounterTests`).
- Every state-changing route requires the antiforgery header.
- `expectedVersion` is required on the work order and on the draft, as in M8. A stale request is refused with
  `stale-work-order` (409), and nothing is written.

### 17. Problem types (new)
`estimate-not-open` (409), `estimate-expired` (409), `estimate-terms-changed` (409), `estimate-changed` (409),
`estimate-approval-required` (409), `estimate-work-order-closed` (409), `pricing-terms-required` (409),
`estimate-incomplete` (422: no line, or a line without valid amounts), `estimates-not-enabled` (503) and `counter-device-not-found`
(404). Existing types are unchanged: `not-the-technician`, `stale-work-order` and `assignment-requires-owner`.

### 18. Migrations and upgrade
- One migration per PR, both after the latest M8 migration, in timestamp order. PR 1 adds `M9EstimatesCore`: the estimate
  tables, RLS, triggers and indexes, `shop_pricing_terms` and its change record, and the timeline's new kinds. PR 2 adds
  `M9CounterApprovals`: the approval sessions, `estimate_decisions`, and the index and triggers for `Approved`. Migrations are
  in `src/SnapFix.Api/Infrastructure/Persistence/Migrations`.
- Existing work orders have no estimates, and nothing changes for them (AC11).

## Non-goals in M9
- Invoices, payments and tax on invoices (M13). A future charge must check the authority's `payable_max`.
- Messages to customers about estimates (M10). No model writes lines or prices.
- Parts cost and stock (M12).
- Retention deletion or anonymisation. Nothing is deleted in M9.
- Verifying that the person at the counter is the customer. The record holds the device (section 14).

## Acceptance criteria (M9)
- **AC1.** Drafting is allowed only to the assigned technician or an owner, and only in `Diagnosing` or `InRepair`.
- **AC2.** Confirmation is refused, and writes nothing, for: no lines; a line without valid amounts; pricing terms not set; a
  `Charge` estimate with a zero total; a `NoCharge` estimate that is not zero; a `valid_until` in the past or beyond
  `Estimates:MaxValidityDays`; and, outside Development and Testing, either pilot flag not set.
- **AC3.** A confirmed estimate's terms and lines cannot change, at the database and in the API.
- **AC4.** A change to a service's price changes no existing estimate.
- **AC5.** Approval succeeds only from `Confirmed`, only before `valid_until`, only on the device's own session, only when the
  digest matches the stored rows, only when the pricing version is current, and only when the work order is `Diagnosing` or
  `InRepair`.
- **AC6.** Two approvals, or an approval and a re-quote, against one version: exactly one succeeds. The others are refused and
  write nothing.
- **AC7.** `estimate_decisions` refuses every update, delete and truncate, checked structurally as M8's `pg_trigger` test does.
- **AC8.** The database allows at most one `Draft`, one `Confirmed` and one `Approved` estimate per work order.
- **AC9.** Isolation: another shop's device, technician or estimate cannot read or change it. Another device of the same shop
  gets 404 for a session it does not own. A staff account gets 403 from the decision route, tested.
- **AC10.** The timeline and the lists never show line text or customer details beyond what M8 shows.
- **AC11.** Upgrade: existing work orders have no estimates, and nothing changes for them.
- **AC12.** Authority: starting repair, or closing as `Repaired`, without an approved estimate is refused and writes nothing. A
  `NotRepaired` outcome needs no estimate. A superseded approval authorises nothing. A re-quote does not change the status.
- **AC13.** Playwright, in two stories. (a) A technician drafts after a diagnosis, staff confirm, the counter device approves,
  the owner sees the approval on the timeline, and the technician starts the repair. (b) A decline, then a revised estimate,
  which is approved, and the approval supersedes the earlier one.

## Consequences
- M13 must refuse any charge above the authority's `payable_max`, and must apply the pricing terms the estimate recorded.
- M10 messages about an estimate may cite its number and digest, never its lines.
- Counter devices gain approval routes. The ADR 0013 policy tests cover them, and the new routes are added to them.
- The pilot cannot use approvals until the counter's production prerequisites in decision 14 are met. M9 adds no way to create
  device accounts, so it does not change M6 Part B.
- The authority gate (decision 12) is wired together with the approval path in PR 2. Until then WorkOrders keeps the M8 rules;
  the build plan in the proposal states the order.

## The owner's decisions of 2026-12-12, and where each is recorded
| Decision | Recorded in |
|---|---|
| 1. Any owner or staff account may confirm | Decision 9 |
| 2. Manually priced lines, with valid amounts required before confirmation | Decision 2 |
| 3. One open estimate; a re-quote supersedes it and keeps its history | Decision 6 |
| 4. Approval does not change the repair status | Decision 12 |
| 5. Retention is a pre-pilot requirement, with no period invented | Decisions 13 and 14 |
| 6. Staff start a session for one customer on a counter device; staff never approve | Decisions 9, 10 and 14 |
| 7. Tax explicit and configurable; no default; a pilot gate | Decisions 3, 4 and 14 |
| 8. Explicit validity; expired, superseded or changed estimates cannot be approved | Decisions 7 and 8 |
| Bind approval to the displayed estimate, currency, price limit and tax treatment | Decision 11 |
| Reuse the counter session isolation | Decision 10 |
| Authority, no-charge and returned-without-repair paths, revised estimates | Decisions 5, 6 and 12 |
