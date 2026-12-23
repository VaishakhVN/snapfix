# ADR 0027: Inventory and spare parts (Milestone 12)

Status: **Proposed**, 2026-12-23. Not accepted. The owner accepts it or changes the decisions marked *(default)*, which apply
until then. Nothing is implemented. The workflows, acceptance criteria and PR plan are in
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

5. **Reservation at approval.** When the customer approves an estimate, each part line's quantity is reserved in the same
   transaction as the approval. Declining, withdrawing, superseding, or ending the approval with `NotRepaired` releases the
   unconsumed reservations of that estimate. *(default; the alternative is reserving at repair start.)* Reserving at approval
   keeps the stock the customer was promised. The cost is that stock can be held for a repair that never starts; the release
   rules bound that.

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

12. **A shortfall blocks the repair.** `InRepair` needs every part line of the approved estimate to be fully reserved. A
    shortfall is shown on the work order and refused with `parts-not-reserved` (409). *(default; the alternative lets the repair
    start and records the shortfall.)*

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
