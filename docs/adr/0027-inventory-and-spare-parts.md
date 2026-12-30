# ADR 0027: Inventory and spare parts (Milestone 12)

Status: **Accepted** by the owner on 2026-12-30: D1 to D13 as proposed, with the resolutions at the end of this document, which
amend decisions 5 and 12. Implementation follows the PR plan in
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
   in full".)*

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
    `parts-not-reserved` (409). A shortfall fills itself when stock is received (resolution R2). *(amended 2026-12-30.)*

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

**R1. Allocations.** Each approved part line has one **allocation** row per estimate line: `approved_qty`, `reserved_qty` and
`consumed_qty`, with `0 <= consumed_qty <= reserved_qty + consumed_qty <= approved_qty`. The allocation is what the work order
reads, and what reconciliation checks (R9). Its shortfall is `approved_qty - consumed_qty - reserved_qty`.

**R2. Replenishment.** A receipt raises `on_hand` and nothing else, in its own transaction. A second transaction then fills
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
  needs no work order lock. A return is allowed after the work order closes: the physical part has come back.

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
