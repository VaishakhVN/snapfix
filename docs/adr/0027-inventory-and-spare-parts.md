# ADR 0027: Inventory and spare parts (Milestone 12)

Status: **Accepted** by the owner on 2026-12-30: D1 to D13 as proposed, with the resolutions at the end of this document, which
amend decisions 5 and 12. **PR 3 is implemented; [As built in PR 3](#as-built-in-pr-3-2027-01-01) replaces the earlier text where
they differ**, and marks such as *(B5)* point to it. Implementation follows the PR plan in
[`m12-inventory-and-spare-parts.md`](../m12-inventory-and-spare-parts.md).

## Context

M9 estimates a repair in labour and other lines. Parts are text today. M12 makes a part a stock item: the shop holds it, reserves
it for an approved estimate, uses it on a work order and records every change. M13 invoices from the approved estimate and the
parts used, so M12 must produce a record the invoice can cite.

Constraints from the existing decisions:
- The AI never invents inventory (plan section 1.5). Stock levels come from the ledger, not from a model.
- Approved estimates constrain paid repair work, and no price increases without a new approval (ADR 0026, sections 8 and 12).
- Tenancy: tenant-owned tables use RLS and `TenantUnitOfWorkFilter`; a person is named only through `IStaffDirectory`.
- Lock order: the work order first, then the device, its sessions, the estimate, and the shop profile and pricing terms shared
  (ADR 0026, section 10). Stock takes its locks after the estimate.
- Append-only records are enforced by the database, as `consent_events`, `estimate_decisions` and `work_order_events` are.
- Local first, zero recurring cost: PostgreSQL in the existing stack, no supplier or cloud service, no barcode hardware.

## Decisions

1. **Catalogue.** A part is tenant-owned: an ID, a shop-assigned SKU unique within the shop (case-insensitive), a name, a unit
   (`each` for the pilot), an optional reorder level, and an archived flag. Parts are archived, never deleted, as services are.
   A part carries **no selling price**. A customer price comes only from an estimate line, entered by staff (ADR 0026, section
   2). A part's cost never sets a price.

2. **One stock pool.** The pilot has one pool per shop. Locations are out of scope; adding them later is a new migration.
   *(default)*

3. **Movements are the ledger; balances are derived and checked.** Every change is an append-only movement row: `Receipt`,
   `Reserve`, `ReleaseReservation`, `Consume`, `ReturnToStock`, `Adjust`, `WriteOff`. A movement holds the part, a non-zero
   signed quantity, the actor, the time, and where relevant the work order, the estimate, the estimate line position, the unit
   cost snapshot and a reason of 1 to 200 characters. It holds no customer name, phone or message text. A database trigger refuses
   updates and deletes, as for `consent_events`.

4. **Balances are locked and constrained.** A balance row per part holds `on_hand` and `reserved`. The database enforces
   `on_hand >= 0`, `reserved >= 0` and `reserved <= on_hand`. Every movement changes its balance in the same transaction, after
   locking the balance row. A change that would break a check is refused before it is written, with a conditional `UPDATE` that
   takes effect only when it still holds. Negative stock cannot be recorded by any path, including raw SQL.

5. **Reservation at approval, for what is available.** When the customer approves an estimate, each part line reserves the
   quantity that is available at that moment, in the same transaction as the approval. Approval succeeds even when stock is short.
   The unreserved remainder is the line's **shortfall**, recorded and shown. Declining, withdrawing, superseding, or ending the
   approval with `NotRepaired` releases the reservations that were not consumed. *(amended 2026-12-30, from "each line is reserved
   in full". When they are released, as built: B2.)*

6. **Consumption is bounded by the approval.** A technician records parts used against a work order. A consumption is refused
   unless the part is on the work order's approved estimate and the total consumed is within the approved quantity. Otherwise a
   revised estimate is needed first (`parts-exceed-approval` or `part-not-approved`, 409, nothing written). *(default)* Consumption
   converts a reservation: `reserved` and `on_hand` both fall by the quantity used. Consumption is allowed only while the work order
   is `InRepair`.

7. **Returns and corrections.** A consumed part can return to stock (`ReturnToStock`), only by the owner, with a reason, and only up
   to the quantity consumed on that line. A count correction is an `Adjust`, by the owner, with a reason, and it cannot take
   `on_hand` below `reserved` or below zero. A write-off is an `Adjust`-like movement, by the owner, with a reason. *(default)*

8. **Costing: weighted average.** A receipt gives a unit cost, stored with two decimals in the shop's currency. The balance keeps
   a weighted average cost, and each `Consume` snapshots it. *(default; FIFO needs lot tracking that the pilot does not justify.)*
   The currency's minor unit is a pilot gate (ADR 0026, section 14), so the cost precision is confirmed with it.

9. **Who sees what.** Owners and staff see stock levels and reorder status. Only the owner sees costs and the average cost.
   Staff record receipts and consumptions on work orders they may act on (the assigned technician, or an owner, as for notes).
   Only the owner makes adjustments, write-offs, returns and archives. Counter devices have no stock access. *(default)*

10. **Low stock is a derived list.** `available = on_hand - reserved`. A part is low when `available <= reorder_level`. The list is
    shown on the staff and owner screens. No email, SMS or supplier message is sent. *(default; zero cost, and no outbound messages
    without the owner's decision.)*

11. **Parts on the estimate.** An estimate line may be of kind `Part`, referencing a part by ID and carrying a quantity and a
    manually entered price. Parts without stock remain allowed on an estimate, so that a shortfall can be quoted.

12. **A shortfall blocks the repair until it is filled.** `InRepair` needs every part line of the approved estimate to be fully
    covered: reserved or consumed for the whole approved quantity. A shortfall is shown on the work order and refused with
    `parts-not-reserved` (409). A shortfall fills itself when stock is received (resolution R2). *(amended 2026-12-30. The gate as
    built, with waivers: B1.)*

13. **Lock order.** Work order, then the device and its sessions, then the estimate, then the part balances in ascending part ID,
    then the shop profile and pricing terms shared. Every multi-part operation sorts its part IDs first, so two operations cannot
    wait in a cycle. ADR 0026, section 10 gains this step.

14. **Tenancy and roles.** Every table is tenant-owned with RLS and a composite foreign key `(tenant_id, part_id)`, so a movement
    cannot reference another shop's part. Each endpoint is `.RequireTenant()`, carries `.ClassifyWrite(...)`, and is listed in
    `EndpointGuardTests`. `DatabaseRoleTests` covers the new tables.

15. **Invoicing compatibility (M13).** A `Consume` names its estimate and line, and holds the cost snapshot. An invoice bills the
    estimate line's price, never the stock cost. The invoice cites the consumptions, which are bounded by the approved quantity, so
    the parts billed are the parts approved. M13 does not change the ledger.

16. **Retention.** The movement history is append-only and is kept until the owner decides a retention rule. That rule is a pilot
    gate with the others (ADR 0026, section 14). No movement is deleted, and no code path invents a period.

## Consequences

- Positive: stock can never go negative; every change has an actor, a reason and a time; M13 has the record it needs; no new
  service or cost.
- Negative: the design adds the most complex locking so far. The interleavings need tests with two connections (AC below).
- Changes to M9: the approval transaction also writes reservations; `estimate` lines gain kind `Part`; the lock order gains a
  step. Each is a migration and a test change, in the PR that makes it.

## Alternatives considered

- **Balances computed from the ledger only.** Simpler, with no balance row to keep right, but every check would sum history under
  a lock. Rejected for the pilot's concurrency needs; the balance is kept and tested to equal the sum of its movements.
- **Reserve at repair start.** Less stock held for unstarted repairs, but the approved promise is not protected. Recommended
  against (decision 5).
- **FIFO costing.** More accurate, but it needs lot tracking. Deferred.
- **Locations from the start.** Needed by larger shops, but not by a single-site pilot. Deferred.

## Owner decisions this ADR depends on

Each answer below is a yes or no to the default, or a choice where the default is marked.

| # | Decision | Default |
|---|---|---|
| D1 | Reserve on approval (decision 5) | Yes |
| D2 | Costing by weighted average (decision 8) | Yes |
| D3 | Staff see stock levels; only the owner sees cost (decision 9) | Yes |
| D4 | Consumption beyond the approved quantity needs a revised estimate (decision 6) | Yes |
| D5 | A part not on the approved estimate cannot be used (decision 6) | Yes |
| D6 | A shortfall blocks the repair (decision 12) | Yes |
| D7 | Only the owner returns, adjusts and writes off (decision 7) | Yes |
| D8 | Stock never goes negative, with no override (decision 4) | Yes |
| D9 | One stock pool for the pilot (decision 2) | Yes |
| D10 | Low-stock alerts on screen only, no outbound messages (decision 10) | Yes |
| D11 | Shop-assigned SKUs; no barcode hardware in the pilot | Yes |
| D12 | Whole units (`each`) only for the pilot | Yes |
| D13 | Cost precision waits for the minor-unit pilot gate | Yes |

## Resolutions of 2026-12-30

These answer the owner's questions on the proposal. They are part of the accepted decision.

**R1. Allocations.** *(Replaced by F1 and B7: there is no allocation table.)* Each approved part line has one **allocation** row per estimate line: `approved_qty`, `reserved_qty` and
`consumed_qty`, with `0 <= consumed_qty <= reserved_qty + consumed_qty <= approved_qty`. The allocation is what the work order
reads, and what reconciliation checks (R9). Its shortfall is `approved_qty - consumed_qty - reserved_qty`.

**R2. Replenishment.** *(As built: B5 and B6.)* A receipt raises `on_hand` and nothing else, in its own transaction. A second transaction then fills
shortfalls of approved estimates on open work orders, in order of approval time and then allocation ID, until the stock runs out.
Each fill writes a `Reserve` movement against the allocation. The fill runs under the lock order in R7, so it never holds a part
lock while it waits for a work order. A shortfall on an ended estimate cannot exist, because ending releases it (decision 5).

**R3. Concurrent reservations.** Approval, fill and consumption all read available stock under the part's row lock, after the
work order and estimate locks, in ascending part ID. The second of two competing reservations therefore reads the state the first
committed. The `CHECK` constraints in decision 4 back this up, so a bug in the read cannot overbook stock.

**R4. Revised estimates.** A revision is a new estimate. Its approval supersedes the work order's approved estimate (ADR 0026,
section 6), and the superseded estimate's unconsumed reservations are released in the same transaction as the new approval. Its
reservations are then made as in R1. A revision must list every part already consumed on the work order: for each part, its
approved quantity must be at least the quantity consumed for that part across the work order. Otherwise the approval is refused
with `estimate-omits-consumed-part` (409), and nothing is written. The device shows the revised estimate as it does any other.

**R5. Previously consumed parts.** Consumed parts stay consumed. A revision does not undo a consumption. Returning a consumed part
is the owner's act (decision 7, and R7's returns rule). Consumption is bounded per work order and per part, not per estimate line,
so a part moved between lines of a revision does not change what was consumed.

**R6. The digest binds parts.** The estimate digest gains, for each part line, the part ID, the SKU as it stands at confirmation,
and the quantity. The price stays in the digest as today. A change to any of them is `estimate-changed` (409), as for other
fields. The encoding is versioned: estimates confirmed before M12 keep `digest_version = 1` and their existing bytes, and new
confirmations use `digest_version = 2`. The golden-string test pins both. ADR 0026, section 11 is amended accordingly.

**R7. Lock order, and where it applies.** The order is: work order; device and its sessions; estimate (`FOR UPDATE` for approval,
`FOR SHARE` for consumption and for reads that must not change); part balances in ascending part ID; then the shop profile and
pricing terms, shared. Each operation takes only the prefix it needs, in this order:
- approval: work order, device, sessions, estimate, parts;
- consumption: work order, estimate (shared), parts;
- receipt: part balance only (R2 handles the fill separately);
- fill: work orders of the affected allocations in ascending ID, then their estimates, then parts;
- adjustment, write-off, archive, return: part balance only. A return reads its consumption movement, which is immutable, so it
  needs no work order lock *(as built, a return locks the work order first: B9)*. A return is allowed after the work order closes: the physical part has come back.

**R8. Archive.** An archived part takes no new receipt, no new estimate line, and no new reservation. Its existing allocations on
approved estimates continue, so an open repair can finish. Its shortfalls are not filled, and it is excluded from low-stock lists.
Only the owner archives or unarchives. Unarchiving restores the normal rules. Nothing is deleted.

**R9. Ledger reconciliation.** For every part, `on_hand` equals the sum of its `Receipt`, `Consume`, `Return`, `Adjust` and
`WriteOff` quantities, and `reserved` equals the sum of its `Reserve`, `Release` and `Consume` quantities. Consume is counted in
both, because a consumption leaves the shelf and the reservation together. The allocation rows equal the same sums per estimate
line. The owner has a reconciliation check that reports any difference, and a test replays random sequences (AC-I).

**R10. Return costing.** A return is credited at the unit cost of the consumption it reverses, read from the consumption's cost
snapshot, not at the current average. The return quantity may not exceed what is still outstanding on that consumption. The
weighted average is recomputed with the returned quantity at that cost. A return reverses a cost exactly, and it never changes a
historical margin.

**R11. Cost and margins.** Staff who record a receipt see the quantity and cost they typed, on their own screen. The server does
not return costs to staff: the receipt response omits them. Historical costs, average costs and margins are owner-only, on the
endpoints and screens that show them. A margin is the estimate line's price minus its cost snapshot, shown only to the owner.

**R12. Migrations.** M12 adds tables and nullable columns only. New tables are tenant-owned with RLS and composite keys. The
estimate gains `digest_version`, defaulting to 1, so existing estimates and their digests are untouched. New migrations sort after
the latest M9 migration (`M9ApprovalCloseReason`). No existing row is rewritten, and no protected volume is reset or removed to
apply them.

**Amended lock order (ADR 0026, section 10).** Work order, device and sessions, estimate, part balances in ascending ID, then the
shop profile and pricing terms shared. This is R7 in full.

## Review resolutions of 2026-12-30

An independent review of the accepted design found one blocker and six major findings, and the minor ones. The fixes below
replace the matching resolutions where they conflict. Items marked **new decision** need the owner's answer before implementation.

**F1 (blocker). Authority is per work order and part.** Each work order and part pair has one demand row: `approved_total`
(the sum of the approved estimate's part lines for that part), `reserved_total` and `consumed_total`. CHECKs: `reserved_total >= 0`,
`consumed_total >= 0` and `reserved_total + consumed_total <= approved_total`. Consumption and reservation are bounded by this row,
so a part revised into a second line, or split across lines, cannot be consumed beyond its approval. The per-line allocations of R1
are a breakdown, and their sums must equal the demand row (checked in reconciliation). A part may appear on several lines of one
estimate.

**F2 (major). Every release or increase of available stock fills shortfalls.** *(The inline fill below was not built. Every fill is a
job: B5.)* The fill runs after receipts, positive
adjustments, returns, declines, withdrawals, supersession, `NotRepaired` and completion. Where the work order's locks are already
held (the release paths and the approval), the fill runs inline in the same transaction. Where only a part is locked (receipts,
adjustments, returns), the transaction enqueues a fill job, in the same transaction, in the job lane for deliveries. The job takes
the R7 locks and re-reads allocation state after locking, so a stale candidate list cannot over-fill. A failed fill is retried and
is idempotent. The repair gate reads allocations, not stock, so a delayed fill never admits a repair early. **New decision D14:**
fills run as jobs, as above (default).

**F3 (major). Lock order covers every path.** Release (work order, estimate, then the sorted union of parts) and the repair gate
(work order, then reads of its demand rows) are added to R7. An approval that supersedes a previous approved estimate locks the
union of old and new part IDs in one ascending sort.

**F4 (major). Part identity is stored and bound.** A part line of a confirmed estimate stores `part_id`, the SKU as it stood at
confirmation, and `quantity` in its columns, so the digest is built from stored columns only. SKUs are immutable once a part has
any movement or allocation (**new decision D17**, default). `digest_version` selects the renderer; the version is inside the hashed
text (`.../2`), and a v2 golden string is added.

**F5 (major). Cost is shown to the owner only, endpoint by endpoint.** Every new endpoint has separate owner and staff response
shapes, and a test asserts that staff responses have no cost, average, value or margin field (AC-K). Movement history for staff
omits cost. Margin for a line is the line's price minus the sum of its net consumption costs (consumptions minus returns, at their
snapshots), and it is owner-only.

**F6 (major). A positive adjustment carries cost.** *(Stored fields and precision as built: B12 and D15.)* A positive adjustment needs an owner-entered unit cost and a reason. Each
costed movement stores the average before and after. Stock value is tracked and reconciled: the stored value equals the sum of
signed quantity times recorded unit cost, rounded to two decimals per movement, and AC-I checks it. **New decision D15:** the
rounding rule above (default). The average is stored to four decimals.

**F7 (major). Archive, and an unfillable shortfall have exits.** Archive takes the part's balance row `FOR UPDATE`. Every reader of
the archived flag (draft edit, confirmation, approval) takes that row `FOR SHARE`. Approval refuses a line on an archived part with
`part-archived` (409). An unfillable shortfall has two exits: a revision that removes the line (which needs a new approval), or an
owner waiver with a reason, recorded on the timeline. A waived quantity counts as covered for the repair gate, is never consumed, and
is released with the estimate. **New decision D16:** the waiver exit (default).

**F8 (minor). Documents aligned.** AC-D and the trade-offs in the proposal now state that approval succeeds with the available
stock and the shortfall is recorded.

**F9 (minor). Allocation invariant.** The checks are `reserved >= 0`, `consumed >= 0` and `reserved + consumed <= approved`,
on the demand row (F1).

**F10 (minor). Reconciliation covers every kind.** *(Direction as built: B12.)* Each movement has a kind and a positive quantity, and the kind sets its effects:
`Receipt` and `Return` raise `on_hand`; `Reserve` raises `reserved`; `Release` lowers `reserved`; `Consume` lowers `on_hand` and
`reserved`; `Adjust` raises or lowers `on_hand` by its direction; `WriteOff` lowers `on_hand`. A CHECK enforces a positive quantity,
and the direction of an adjustment is a separate column with its own CHECK. Reconciliation sums the effects, including `Return`.
Composite keys: movements and demand rows reference `(tenant_id, part_id)`, `(tenant_id, estimate_line_id)` and
`(tenant_id, work_order_id)`.

**F11 (minor). R2 wording.** A receipt raises `on_hand` and recomputes the weighted average (decision 8). The fill is separate (F2).

**F12 (minor). Migration constraints.** `digest_version` is `NOT NULL DEFAULT 1`. The migration drops and recreates
`ck_estimate_lines_kind` to allow `Part`, and `ck_estimate_lines_service` so that a `Labour` line keeps its service and a `Part`
line has a part and no service. Existing rows are not rewritten.

**F13 (minor). Append-only exactly.** Movement tables refuse `UPDATE`, `DELETE` and `TRUNCATE` by trigger, and the application role
has no `TRUNCATE` privilege. The test checks the trigger's event bits, as the M9 decision table test does.

**F14 (minor). Returns name their consumption.** A return names the consumption movement it reverses. A composite key
`(tenant_id, consumption_id, part_id)` ensures the returned part is the consumed part, so no value is created across parts. The
outstanding amount is per consumption.

**F15 (minor). The counter shows what is bound.** The counter line shows the part's name and SKU, and never its cost. The digest binds
the SKU (F4), so the customer accepts the part, not only a staff-written description. ADR 0026, section 11 is amended.

**F16 (minor). Lock order states the approval's order.** The shop profile and pricing terms (shared) are read before the parts, as
approval does in code. Pricing writers take no part lock, so no cycle exists. R7 is restated in that order.

**F17 (minor). Amendments owned by a PR.** ADR 0026 sections 6, 8, 11 and 12 and the digest encoding (R6) are amended in PR 2 as
docs, before any code that depends on them. The implementation PRs name them in their descriptions.

**Owner decisions added by the review:** D14 (fills run as jobs), D15 (positive adjustments carry cost and a rounding rule), D16
(waiver as an exit for an unfillable shortfall), D17 (SKU immutable after first movement). Each has a default above.

## Owner acceptance of D14 to D17, 2026-12-30

The owner approved D14 to D17 with these safeguards. They are binding on the implementation.

- **D14 (fills run as jobs), with safeguards.** The background allocation is durable (it is a job row in the existing job
  infrastructure, written in the same transaction as the event that frees stock), idempotent (a rerun changes nothing once its
  allocations are filled), retryable (a failure leaves the job pending, never half-applied), and safe across crashes and concurrent
  operations (it takes the R7 locks and re-reads allocation state after locking). No fill ever writes a balance without its movement.
- **D15 (cost precision).** Stock quantities are whole units. The weighted average and stock value are stored with sufficient
  internal precision (four decimal places). Rounding to two decimals happens only when a value is shown or compared with money, and
  the test suite checks that cumulative rounding over long sequences of receipts and consumptions does not drift from the exact sum.
- **D16 (waiver), with limits.** A waiver never permits negative stock, unreserved consumption, or work outside the customer's approved
  scope. A waiver removes a shortfall from the repair gate's requirement only; it creates no stock, and nothing can be consumed
  against it. If the required repair scope changes, the shop obtains a revised customer approval first. Every waiver is recorded in
  the audit history: the work order timeline and the movement history, with the actor, the reason and the quantity.
- **D17 (SKU immutability).** Approved as proposed: a SKU cannot change once the part has any movement or allocation.

**Implementation order, as agreed.** PR 2 backend core; PR 3 backend integration (allocations, approvals, consumption, returns,
waivers, fills); PR 4 web screens; PR 5 end-to-end stories, mutation checks and hardening. Each PR stays unmerged until the owner's
final review. M13 is not started.

## As built in PR 3, 2027-01-01

PR 3 implements the reservation, use, return, waiver and repair-gate flow. This section says what the code does where the text
above was open, or where the implementation differs from it. **Where they differ, this section replaces the earlier text.** B1 to
B4 are the four choices that the owner approved on 2027-01-01.

**B1. The repair gate (decision 12, approved choice).** An approved unit is covered when it is reserved, used or waived. The gate
refuses `parts-not-reserved` (409) in three cases: a repair starts, a repair resumes from `ReadyForCollection`, or a device goes
from `Diagnosing` straight to `ReadyForCollection` as `Repaired`. The last case would otherwise be a way around the gate. A repair
that is already `InRepair` may finish with a part missing, because the technician may not have needed it. *Example: a revision adds
a second battery during the repair. The technician cannot use that battery until it is reserved, but can still finish the work.*

**B2. When unused reservations go back (decision 5, approved choice).** They are released when a new approval replaces the old one,
on `NotRepaired`, and when the work order becomes `Closed`. They are **not** released at `ReadyForCollection` or `Collected`. A device
that is ready can still go back to `InRepair`, and its part should still be there. Until it is collected, such a work order can also
still receive a fill. *Cost of this choice: an unused screen stays held until someone closes the work order, so a shop that forgets
to close finished jobs sees less stock as available.* A decline, or the withdrawal of an estimate that was not yet approved, has
nothing to release, because only an approval reserves.

**B3. A returned unit may serve the same repair again (R7, approved choice).** A return puts the unit on the shelf, unreserved, and
asks for a fill. While the approval is open, the unit is a shortfall of its work order again, so the fill may reserve it for that
same repair if that approval is the oldest one waiting. Nothing keeps the unit aside for that repair. *Example: a technician takes
two screws and the owner returns one. If an older repair waits for that screw, the older repair gets it.*

**B4. Limits on what a person enters (approved choice).** A receipt or an upward count may not leave more than 1,000,000 units of a
part on hand, and a unit cost is at most 1,000,000 with at most two decimals. A mistyped number is refused with a message. At both
limits together, the value still fits its column. A return is not held to the first limit, because those units were already counted.

**B5. Every fill is a durable background job (replaces the inline fill in F2).** No path fills inline. Whatever adds or frees stock
writes an `inventory.fill-part` job row in its own transaction: a receipt, an upward count, a return, a release, and the restoring of
an archived part. Stock and its fill therefore commit together or not at all.
- The job runs in the delivery lane. All it writes (the reservation, its `Reserve` movement and the job's own success) commits in one
  transaction. A crash or a lost lease leaves nothing half done, and a rerun starts from what is stored.
- One run locks one work order and then the part, re-reads both, and fills one shortfall: the oldest approval first, then the
  demand's ID. If stock is left, it enqueues the next run. It works one at a time because no work order may be locked after a part.
- A fill has no person behind it, so its movement has no actor. It does not advance the work order's version, so nobody loses an edit.
- It skips an archived part, and a device that was collected.
- *Why not inline:* an approval that releases parts holds its own work order and its parts. Filling another work order from there
  would lock a work order after a part, which is the order that deadlocks.
- *What it costs:* for a moment, stock is on the shelf and a shortfall is still shown. The gate reads reservations, never stock, so
  the delay can only make a repair wait. It can never let one start early.
- *If it keeps failing:* after 5 attempts the job is dead and visible to the owner, who can only mark it handled (ADR 0020). The
  shortfall stays recorded and keeps blocking its repair until the next receipt, upward count, return, release or restore of that
  part asks for a new fill.

**B6. Who gets stock first.** Waiting repairs are served by approval time. An approval takes what is available at its own moment,
so it can take a unit that arrived a moment earlier and whose fill has not run yet. A revised approval gives back and re-reserves its
own units in one transaction, so it does not lose them, but its approval time is the new one: for units it still misses, it moves
behind repairs approved before the revision.

**B7. One demand row, and no allocation table (replaces the per-line allocations of R1 and F1).** `estimate_part_demands` has one row
per work order and part for good, with `approved_total`, `reserved_total`, `consumed_total` and `waived_total`. A CHECK keeps the last
three together at or below the first. A revision changes the row, so what was used under an earlier estimate still counts. Reservations
are not split by line. Each `Consume` names one estimate line, for the invoice, and a use that spans two lines writes two movements.

**B8. Uses.** The assigned technician or an owner uses parts, only `InRepair`, only units reserved for that work order, and only
within the approved total (`part-not-approved`, `parts-exceed-approval` or `parts-not-reserved`, all 409). Use, return and waiver each
name the work order's version, so the same request sent twice counts once.

**B9. Returns also lock the work order (changes R7).** R7 let a return lock the part alone. It locks the work order first, so that the
gate cannot read a demand while a return changes it, and so that the return is on the timeline. Owners only, with a reason, in any
status. A return in several parts gives back exactly the value that left.

**B10. Waivers (D16).** An owner waives at most the current shortfall, with a reason, until the device is collected. It is a `Waive`
movement with no effect on stock or value, and a `ShortfallWaived` entry on the timeline. It ends with the approval it was given under, so
a revision starts without it. Stock that arrives later does not fill waived units.

**B11. Revisions.** An approval that lists less of a part than the work order has used is refused with
`estimate-omits-consumed-part`. The check runs at the approval, not at the confirmation, so staff learn of it when the customer tries to
approve.

**B12. Ledger shape (changes F6 and F10).** An adjustment's direction is its kind, `AdjustIn` or `AdjustOut`, not a separate column.
A movement stores the value and the stock on hand after it, from which the average follows, rather than the average before and after.
Values are kept to four decimals (D15), not rounded to two per movement.

**B13. Migrations (refines R12).** Besides new tables and nullable columns, M12 adds columns with constant defaults, makes a movement's
actor nullable (B5), and replaces CHECK constraints with wider ones. No existing row is rewritten, and a test upgrades a copied shop to
show it. Undoing a migration is refused while the shop's history needs what it would remove.

**Not in PR 3. Required before M12 merges:**
- The counter API returns each part line's SKU, but the counter **screen** does not show it yet. The digest binds the SKU, and F15 says
  the customer sees what is bound. PR 4 must show it.
- The estimate editor would save a part line as an `Other` line, and the timeline shows the new part events by their raw names. PR 4
  fixes both. No screen can create a part line until then.
- Margins (F5), and the random-sequence property test over the whole flow (AC-I), are in PR 5.

## PR 4: the approved plan, 2027-01-01

The owner approved the screen plan, its split into two PRs and the two backend fixes below on 2027-01-01. Each PR stops for the
owner's review. Nothing of M12 merges before the final review.

| PR | Content |
|---|---|
| 4a | C1 and C2 below, and the Stock pages: parts, receipts, counts, write-offs, low stock, and for the owner costs, history and the stock check |
| 4b | The part picker in the estimate editor, each part's SKU on the counter screen, the parts panel and the gate's reason on the work order, the timeline wording, the counter's way out of a refused approval, and one E2E story from delivery to closing |

**C1. A receipt, a count or a write-off is recorded once (adds to decision 3).** These four changes had no protection against a
repeat. *Example: staff receive 10 screens, the connection drops before the answer arrives, and they press the button again. The
stock then says 20.* Uses, returns and waivers are already safe, because each names the work order's version.
- The browser makes a random ID, `submissionId`, when a form opens, and sends it with the change. The movement stores it.
- The server takes the part's lock, then looks the ID up **before it judges any rule**. The same change again returns the stock as it is
  now and adds nothing, also when the part was archived in between. The same change means the same kind, part, quantity, cost, reason
  and person.
- The same ID with anything different is refused with `submission-reused` (409), and nothing is written. This catches someone who
  corrects an entry whose first version was in fact saved.
- `ux_stock_movements_submission` makes the ID unique in the shop. It settles the one case that the part's lock cannot: two requests
  with one ID for two parts. Another shop may use the same ID.
- The column is nullable, because a movement from before this change has none, and because only these four kinds may have one
  (`ck_stock_movements_submission`). The API requires it on every new request.
- An undo drops the column. That loses no stock history, only the protection of requests that were still being repeated.

*Trade-off: the ID lives as long as the open form. Someone who reloads the page after a lost answer gets a new ID, so the screen tells
them to look at the stock first. Keeping the ID for longer would be worse: a second, real delivery of the same amount would silently
be taken for a repeat.*

**C2. The owner may retry a failed fill (amends ADR 0020, decision 4).** A fill that failed 5 times could only be marked handled, and
the repair then waited until that part's stock next changed. A fill is as safe to repeat as a photo clean-up: everything it writes is in
one transaction, and it reads the shortfall again under the locks. Like a clean-up, a failed fill can now only be retried, never put
aside, because its shortfall is still there.

**Not in PR 4.** Margins, the random-sequence property test and the E2E story of a shortage that blocks a repair are in PR 5. A "waiting
for parts" filter on the work order list needs a new API and is not planned for M12.
