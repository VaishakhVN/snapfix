# M12: inventory and spare parts

Status: **accepted** by the owner on 2026-12-30 (D1 to D17). PR 2 and PR 3, the backend, are implemented and not merged. PR 4 is
split into 4a and 4b: its plan was approved on 2027-01-01. PR 5 has not started. The decisions are in
[ADR 0027](adr/0027-inventory-and-spare-parts.md), whose "As built in PR 3" section (B1 to B13) is the authority on current behaviour.
This document gives the workflows, the acceptance criteria, the tests and the PR plan.

## Scope

In scope for the pilot: a parts catalogue with SKUs; goods receipts with unit costs; stock on hand and reserved; reservations
against approved estimates; consumption on work orders; returns; count adjustments and write-offs; low-stock lists; an
auditable movement history.

Out of scope: locations and transfers; barcode scanning; purchase orders and supplier management; lots and expiry dates; any
outbound message to a supplier or customer; invoicing (M13).

## Workflows

**1. Add a part.** The owner creates a part with a shop-assigned SKU, a name and an optional reorder level. The SKU is unique in
the shop, ignoring case. An archived part cannot be used on a new estimate or receive stock, but its history stays.

**2. Receive stock.** Staff record a receipt: the part, a whole quantity above zero, and a unit cost. The balance's average cost is
recomputed. The movement records the actor and the time.

**3. Estimate with parts.** The technician adds a `Part` line to a draft: the part, a quantity and a manual price, as for labour.
Confirmation works as in M9. The part's stock does not set the price.

**4. Customer approves.** On approval, each part line is reserved in the same transaction. If the shop has too little available
stock, the approval still records, but the shortfall is shown on the work order (decision 12 of ADR 0027 applies at repair start).
Nothing is reserved before an approval, so a decline releases nothing. Replacing the approval, `NotRepaired` and closing the work order
release what was not used (B2). A background job then offers the freed stock to repairs that wait (B5).

**5. Start repair.** Allowed only when every approved unit is reserved, used or waived. Otherwise the server refuses with
`parts-not-reserved`. The same holds when a repair resumes, and when a device goes from diagnosis straight to ready as `Repaired` (B1).
A shortfall clears in three ways: stock arrives and a background job reserves it, the owner waives it with a reason, or the customer
approves a revised estimate.

**6. Use parts.** The assigned technician, or an owner, records a consumption against the work order, for a part on the approved estimate and within its
approved quantity. The reservation converts to a consumption. A part not on the approval, or beyond its quantity, is refused, and
the technician is told to ask for a revised estimate.

**7. Return or correct.** The owner returns units of one recorded use to stock, with a reason, up to what is still out from that use.
The unit may be reserved again for the same repair, if that repair is next in line (B3). The owner corrects a count with an adjustment, with a reason, which cannot take the stock below what is reserved or below
zero.

**8. Low stock.** The staff and owner screens list parts whose available quantity (on hand minus reserved) is at or below their
reorder level. Nothing is sent outside the application.

**9. Close.** Closing the work order, as in M8, leaves the consumption records in place. The approved estimate becomes `Completed`
(ADR 0026, section 12). Unused reservations are released in that same change, not earlier at ready or collected (B2).

## Acceptance criteria (M12)

- **AC-A. Catalogue.** A SKU is unique within the shop, ignoring case; a second part with the same SKU is refused. An archived part
  takes no new receipt, reservation or estimate line. Nothing is deleted.
- **AC-B. Receipts and cost.** A receipt above zero updates `on_hand` and the weighted average cost in the same transaction as
  its movement. A zero or negative receipt is refused and writes nothing.
- **AC-C. No negative stock.** No path (API, adjustment, consumption, reservation, or raw SQL against the application role)
  can leave `on_hand` or `reserved` below zero or `reserved` above `on_hand`. A refusal writes nothing.
- **AC-D. Reservation at approval.** An approval reserves the available quantity of each part line in the approval transaction. It
  succeeds even when stock is short, and records the shortfall (ADR 0027, decision 5 as amended). Supersession, `NotRepaired` and closing
  release the unconsumed reservations. Every release, receipt, upward count, return and restored part enqueues a durable fill job in its
  own transaction, and that job covers the shortfalls that can now be covered (B5).
- **AC-E. Consumption bounded by approval.** A consumption is refused if the part is not on the approved estimate, or if the total
  consumed for that part on that work order would exceed its approved total across all lines (ADR 0027, F1), or if the work order
  is not `InRepair`. A refusal writes nothing.
- **AC-F. Repair start needs stock.** Starting or resuming `InRepair`, and a `Repaired` return straight from diagnosis, are refused with
  `parts-not-reserved` while any approved unit is not reserved, used or waived, and write nothing. A running repair may finish (B1).
- **AC-G. Returns and adjustments.** A return is refused above what is still out from the use it names, and by anyone but the owner. An
  adjustment is refused if it takes `on_hand` below `reserved` or below zero, and by anyone but the owner. A receipt or count is refused
  above 1,000,000 units on hand or a unit cost of 1,000,000 (B4).
- **AC-H. Movement history.** Every change writes exactly one movement. The movement table refuses updates and deletes (database
  trigger). Each movement holds no customer identity, message text or phone number.
- **AC-I. Balance equals history.** For any sequence of operations, each balance equals the sum of its movements. A test replays
  random sequences and checks this.
- **AC-J. Tenancy.** A shop cannot read, reserve or consume another shop's part or movement. The composite key `(tenant_id,
  part_id)` refuses a cross-shop reference. `DatabaseRoleTests` covers every new table.
- **AC-K. Roles.** Counter devices reach no stock endpoint. Staff cannot see cost. Staff cannot return, adjust, write off or archive.
- **AC-L. Interleavings, two connections.** (a) Two reservations for the last unit: exactly one succeeds, neither waits in a cycle.
  (b) A consumption and an adjustment on the same part: both serialise, and the balance never goes negative. (c) Two operations on
  two parts in opposite orders: both complete, because part IDs are sorted. (d) An approval reserving parts while a repair start on
  another work order reads the same part: both complete in order.
- **AC-M. Deterministic expiry.** Any expiry the stock path depends on is tested with a controllable clock. The M9 approval-session
  expiry test is the first case, and it is outstanding before the pilot (ADR 0026, decisions of 2026-12-23).
- **AC-N. Zero cost.** No new service, container or subscription. Every dependency is already in the stack.
- **AC-O. Migrations.** New migrations sort after the latest M9 migration. They add tables, columns and constraints, and rewrite no
  existing row (B13).
  The protected volumes are not reset or removed to apply them.

## Testing strategy

- **Unit tests (domain).** Balance arithmetic, the weighted average, the rules for reserve, release, consume, return and adjust,
  and the refusals. Pure functions only, no database.
- **Integration tests.** Each acceptance criterion above, with the real database and RLS. Two-connection tests for AC-L use the
  fixture's existing interleaving helpers (`ApprovalInterleavingTests` shows the pattern).
- **Database guard tests.** The `CHECK` constraints, the append-only trigger, and the composite foreign key each refuse a bad write
  made by raw SQL, with the SQLSTATE asserted.
- **Mutation checks.** On each critical guarantee (the non-negative check, the sorted lock, the reservation in the approval
  transaction, the approval bound on consumption), remove the guarantee and confirm a test fails. Record each in the PR.
- **Property test.** Random sequences of receipts, reservations, consumptions, returns and adjustments, checking AC-I after each.
- **Web tests.** Vitest for the stock and low-stock screens, the part line on the estimate, and the refusals shown with their
  reasons. The shortfall display is tested against the server's refusal, not a copy of its rule.
- **E2E.** One Playwright story: add a part, receive stock, a technician drafts an estimate with the part, staff confirm, the
  counter approves, the part is reserved, the technician starts the repair, consumes the part, and the owner closes the work order.
  A second story: a shortfall blocks the repair until stock is received. Tests use `createDisposableShop`.

## Trade-offs

- **Ledger with balance rows, versus balances computed from the ledger.** The balance row makes each check a single locked read.
  The cost is one more invariant (AC-I), which the property test holds.
- **Reserve at approval, versus at repair start.** Reserving protects the promise made at the counter; it can hold stock for a
  repair that never starts, which the release rules bound.
- **Weighted average, versus FIFO.** The average is simple and needs no lot tracking. FIFO would be more accurate for a shop with
  price changes, and can be added later with a migration.
- **Approving despite shortfalls, versus refusing the approval.** Approval succeeds and records the shortfall, so the customer is not
  refused for a part the shop has not yet received. Repair still waits until the shortfall is covered (ADR 0027, decision 12).

## Dependencies and risks

- Depends on M9 being on `main` (done) and on the currency's minor-unit pilot gate for cost precision.
- The lock order gains a step. ADR 0026 section 10 is amended in the same PR, and the ordering tests extend the existing ones.
- Approval now writes stock. A failure of stock writes must fail the approval, never leave an approval with no reservation.
- Retention of the movement history is open (pilot gate).

## PR breakdown

Each PR is a draft, and nothing merges without review. Each keeps `main` green on its own, or is merged together with the PR it
depends on.

| PR | Content | Depends on |
|---|---|---|
| 1 | This proposal and ADR 0027 (docs only) | none |
| 2 | Backend core: parts catalogue, receipts, movement ledger, balances, adjustments, low-stock query, RLS and guard tests, OpenAPI | PR 1 |
| 3 | Backend integration: `Part` estimate lines, reservation at approval, release on end, consumption and returns on work orders, the repair-start gate, lock-order amendment, interleaving tests, mutation checks | PR 2 |
| 4a | One-time IDs for receipts, counts and write-offs; the owner can retry a failed fill; web: catalogue, receipts, stock and low stock, and for the owner counts, write-offs, costs, history and the stock check | PR 3 |
| 4b | Web: part lines on the estimate, SKUs on the counter screen, the parts panel and its refusals on the work order, the timeline wording, the counter's way out of a refused approval; one E2E story from delivery to closing | PR 4a |
| 5 | The E2E story of a shortage that blocks a repair, property test, margins, hardening, and the handoff update | PR 4b |

PR 4b must also show each part line's SKU on the counter screen, keep a part line a part line in the estimate editor, and name the new
timeline events (ADR 0027, "Not in PR 3"). The approved plan is in ADR 0027, "PR 4: the approved plan".

PR 2 and PR 3 are expected to be merged together, as M9 was, if the intermediate state cannot keep the E2E stories green.

## Owner decisions

D1 to D17 are in [ADR 0027](adr/0027-inventory-and-spare-parts.md), accepted on 2026-12-30. The four choices made during PR 3 (the gate's
reach, when reservations go back, returned units, and the limits) were approved on 2027-01-01, and are B1 to B4 there.

## Not started

PR 4b starts only after the owner has reviewed PR 4a. Nothing of M12 merges before the owner's final review. M13 is not started.
