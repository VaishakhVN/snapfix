# SnapFix: roadmap for the remaining product (approved 2026-12-12)

Status: **approved by the owner, 2026-12-12.** M8 is decided in [ADR 0025](adr/0025-repair-lifecycle-and-technicians.md) and
built in its PRs. M9 is accepted in [ADR 0026](adr/0026-estimates-and-customer-approval.md); its build is in PRs stacked on M8,
and its proposal is [`m9-estimates-and-approval.md`](m9-estimates-and-approval.md). M10 to M15 are high level, as agreed. The build
order below is the approved local-first order.
Requirements and the approved scope stay in [`plan.md`](plan.md); the repository's current state is in
[`session-handoff.md`](session-handoff.md).

## Principles

1. **Local first.** Each milestone works on the shop's own computer with no recurring cost (owner constraint). A paid
   provider comes only after its local predecessor works and the owner approves its cost (the same rule as M5).
2. **Dependency order, not numbering.** The labels M8 to M15 are kept as proposed. The build order (below) differs where a
   dependency or a cost decision requires it.
3. **Privacy and data management arrive with the data.** Each milestone that stores personal data names the obligation it
   creates: retention, export and erasure, and the audit it needs. These are not postponed to M15.
4. **Staff confirm.** The assistant proposes and never invents availability, diagnoses, inventory or prices (plan §1.5).

## Dependencies

```
M7 work orders ──► M8 repair lifecycle ──► M9 estimates & approval ──► M12 inventory & parts
                        │                          │                           │
                        │                          └──────────────┬────────────┘
                        │                                         ▼
                        │                              M13 invoicing & payments
                        │                                         │
                        ▼                                         ▼
                   M14 analytics ◄──────────── (M8–M13 data) ─────┘
                        
M10 messaging & notifications ◄── needs a paid channel, owner-approved; uses M8 and M9 events
M11 live AI ◄── needs M10 (channel) and the deferred M5 criteria; needs an owner spend decision
M15 commercial readiness ◄── everything above; hosting is optional and paid
```

## Milestones

| Milestone | What it delivers | Depends on | Owner decision or cost | Privacy and data obligations created here |
|---|---|---|---|---|
| **M8 Repair lifecycle and technicians** | Status transitions, technician assignment from existing accounts, diagnosis and repair notes, collection and closure, operational views, audited and versioned changes | M7 work orders | None. Local | Notes and collector names are personal data. Retention and erasure are open (ADR 0025) |
| **M9 Estimates and customer approval** | Estimate lines (labour from services; parts as text until M12), staff confirmation, customer approval on the counter tablet, decline and re-quote | M8 diagnosis and outcome; services (M2) | Tax presentation of estimates (pre-pilot item). Local | Approvals are consent-like records: append-only, with the decided retention period |
| **M12 Inventory and spare parts** | Stock items, goods receipt, parts used on a work order, reorder levels, stock movements | M8, M9 (parts lines) | None. Local | Supplier and stock data; the movement history is append-only |
| **M13 Invoicing and payments** | Invoices from approved estimates and used parts, numbering, tax, recording of payments (cash and card taken at the shop's terminal), balances | M9, M12, M8 closure | Pilot country's tax and retention rules; whether a payment provider is used (cost). Local first: payments are recorded by staff, with no provider | No card numbers stored (the terminal or provider keeps them). Invoices are kept under the decided retention rule |
| **M14 Analytics and reporting** | Turnaround, technician workload, outcomes, revenue, stock value, from the data above | M8 to M13 | None. Local | Reports are aggregated. No customer identifiers in exports by default. Retention applies to the underlying data |
| **M10 Messaging and notifications** | Customer messages and status notices (ready for collection, estimate waiting) over a real channel, with opt-outs; staff replies | M8 and M9 events; M3 messaging; M8 (remote approval after M10) | A real channel costs the shop money; owner approval first | Provider authentication before routing; idempotency and reconciliation; opt-out languages and legal review; message retention and erasure across the message tables (ADR 0005) |
| **M11 Live AI integration** | The assistant answers live customers, with live evaluation against the configured real model | M10 channel; deferred M5 criteria (hard-policy 100%, quality 90%, images, spend ceiling above zero) | An AI provider's cost, and a spend ceiling chosen by the owner | Retention of the model audit (ADR 0009); no customer text in the audit; the live-AI consent position |
| **M15 Commercial readiness** | Multi-shop onboarding, documentation and support, accessibility, performance, security review, hosted deployment (optional), subject export and erasure across all tables | All of the above | Hosting cost (optional); pricing and terms | The complete export and erasure coverage, with a test per table. Coverage grows with each milestone above; M15 finishes it |

## Build order

1. **M8** (designed; PRs in review).
2. **M9**, proposed in [`m9-estimates-and-approval.md`](m9-estimates-and-approval.md) with eight decisions for the owner.
3. **M12**, before M13, because invoices need the parts used.
4. **M13**, with payments recorded by staff and no provider.
5. **M14**, from local data.
6. **M10**, only when the owner approves a channel and its cost. Notices in the meantime are printed slips and the counter
   tablet's status screen.
7. **M11**, only after M10 and the deferred M5 criteria, and with the owner's spend decision.
8. **M15.**

This order puts the complete in-shop workflow (intake, check-in, repair, estimate, parts, payment, reports) before every
paid integration, which matches the owner's constraint. The owner may move M10 or M11 earlier at a recurring cost.

## Decisions needed from the owner (none blocks M8)

- **Retention and erasure** for repair records, notes and collector names (pre-pilot review). This is needed before the pilot
  stores M8's records for real customers.
- **Tax presentation** of estimates (M9) and the pilot country's invoice and retention rules (M13). The test defaults use
  Europe/Berlin and EUR, but the pilot's country is not recorded. I have not verified any country's rules.
- **Real channel and AI costs** (M10, M11), when those milestones come.
- **Hosting** (M15): the shop computer stays the first production target.

## Items carried forward from plan §7, and where they now sit

| Carried item | Now |
|---|---|
| Retention, export and erasure, including job rows, intake, offers and model invocations (ADR 0005, 0009) | Obligation per milestone above; complete in M15 |
| Provider authentication, idempotency and reconciliation for each real provider; opt-out languages and legal review | M10 (formerly "M8+") |
| Real SMS or WhatsApp provider | M10 (formerly "M8+") |
| The M5 live acceptance and the retention of the model audit | M11 (formerly "With live AI") |
| Who may change closures; the closure audit | Done in M7 (ADR 0006) |
| Hosted deployment: managed identity, Key Vault, OIDC, Azure Monitor | M15, optional |
| Pilot gates owned by the shop (the upgrade drill, the restore drill, HTTPS verification on the shop's devices) | Before the pilot, not part of any milestone; see [`session-handoff.md`](session-handoff.md) |
