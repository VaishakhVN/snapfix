# M9: estimates, customer approval and the repair authority

Status: **accepted by the owner on 2026-12-12.** The binding record is [ADR 0026](adr/0026-estimates-and-customer-approval.md).
This document summarises the milestone, its build plan and its gates. Where the two differ, the ADR governs. M9 follows M8
([ADR 0025](adr/0025-repair-lifecycle-and-technicians.md)), whose statuses, outcomes and technician rule it relies on.

## 1. Purpose

After a diagnosis the shop tells the customer what the repair will cost, and the customer decides: approve or decline. M9
records that decision as a versioned fact: the exact terms shown, the counter device they were shown on, and what the
customer chose. It also records what authority an approved estimate gives the shop. Unapproved amounts, superseded approvals
and additional work are not authorised.

In scope:

- **Estimates.** A whole, versioned quote of labour and other lines, with explicit pricing terms, a price limit and a validity
  (ADR 0026, decisions 1 to 8).
- **Drafting by the technician, confirmation by the desk.** Any owner or staff account confirms (owner decision 1).
- **Approval on the counter device.** Staff start a session for one customer on one counter device. The device shows exactly
  that estimate, and only the device can record the decision (decisions 9 to 11).
- **Re-quoting and revisions.** A new estimate supersedes the open one and keeps its history. A revision follows a decline or
  additional work (decisions 6 and 12).
- **No-charge work and devices returned without repair**, as explicit paths (decisions 5 and 12).
- **Operational view.** A work order filter for work waiting on an approval.

Out of scope: messages about estimates (M10), invoices, payments and tax on invoices (M13), stock and parts cost (M12). No
model writes a price or a line.

## 2. Owner decisions, and where they are recorded

| Decision (2026-12-12) | ADR 0026 |
|---|---|
| Any owner or staff account may confirm | Decision 9 |
| Manually priced lines allowed; valid amounts required before confirmation | Decision 2 |
| One open estimate per work order; a re-quote supersedes it, history kept | Decision 6 |
| Approval does not change the repair status | Decision 12 |
| Retention is pre-pilot; no period invented | Decisions 13 and 14 |
| Staff start a per-customer session on a counter device; staff never approve | Decisions 9, 10 and 14 |
| Tax explicit and configurable; no default; pilot gate | Decisions 3, 4 and 14 |
| Explicit validity; expired, superseded or changed estimates cannot be approved | Decisions 7 and 8 |

## 3. What the owner's requirements added to the first proposal

- **Pricing terms** are a shop setting with no default, and each estimate records the version it was confirmed under
  (decision 3). A change after confirmation makes the estimate unapprovable (decision 8).
- **The price limit** is the estimate's maximum payable amount. The approval covers it, and a future charge must not exceed it
  (decisions 4 and 12).
- **Authority.** The work order's only authority is its approved estimate. Starting repair, or closing as repaired, needs one
  (decision 12). This is how approved estimates constrain paid repair work.
- **Binding.** The approval is bound to the digest of what the device showed: currency, price limit and tax treatment included
  (decision 11).
- **Session isolation.** The counter session reuses ADR 0013's rules, including the timeouts and the lookup by ID and device
  (decision 10).

## 4. Defaults the owner's list did not cover

These are stated in ADR 0026 and can change before the pilot:

- **No-charge work still needs the customer's approval** at the counter (decision 5).
- **A valid-until window of at most 30 days** (`Estimates:MaxValidityDays`, decision 7).
- **An approval is not revoked when its validity ends.** Validity limits only the time to approve (decision 7).
- **Reasons for no-charge work:** `Warranty`, `Goodwill`, `Other` (decision 5).
- **Money in decimal with two places,** the currency taken from the shop profile, and the rounding rule in decision 3. The
  code has no minor-unit representation, because services store three decimal places (decisions 2 and 3).
- **A new digest encoding** in the Estimates module. No digest exists in the code, and `RequestReview` compares a string the
  browser builds, so it is not reused (decision 11).

## 5. Build plan

Each PR is reviewed on its own. None is merged into `main` without the owner. The PRs stack on the M8 chain until M8 is merged.

1. **PR 1, backend core** (branch `m9-pr1-estimates-backend`, from the M8 web branch). The `Estimates` module, its migration,
   RLS, append-only triggers, the staff routes, the pricing-terms routes, the timeline events, and the withdrawal of an open
   estimate when a work order is ready. The authority gate (`IRepairAuthority`) is not wired here: it comes with the approval
   path in PR 2, with the M8 test changes it needs. Tests for AC1 to AC4, AC8, AC10 and AC11.
2. **PR 2, counter** (branch `m9-pr2-counter`, from PR 1). The approval sessions, the device routes, the decision, and the
   tests for AC5 to AC7, AC9 and AC12. It also wires the authority gate (`IRepairAuthority`) and makes the M8 test changes that
   gate needs, with the policy tests that keep staff out of the decision.
3. **PR 3, web and Playwright** (branch `m9-pr3-web`, from PR 2). The estimate panel on the work order, the pricing-terms form
   for the owner, the counter approval screen, the waiting filter, and the two stories in AC13.

## 6. Pilot gates

The build may continue without these. The pilot may not start without them.

1. **Retention.** The owner chooses the period and the jurisdiction for estimates, decisions, and M8's notes and collector
   names (ADR 0025). Nothing is deleted in M9, and no period is set in code.
2. **Tax.** The owner records the pilot tax decision: jurisdiction, rule, mode and rate. Until it is recorded,
   `Estimates:TaxDecisionRecorded` stays false outside Development and Testing, and confirmation is refused there.
3. **The retention flag.** `Estimates:RetentionDecisionRecorded` is set only once retention is decided and in place.
4. **Currency.** The owner confirms that the pilot shop's currency has two decimal places. The code rounds to two places (ADR 0026,
   decision 3).
5. **The counter.** `Counter:HazardWordingReviewed` is set, and production creation of device accounts (M6 Part B) exists. Until
   both do, the approval routes cannot run in production (ADR 0026, decision 14).
6. **Residual risk.** The record holds the counter device, not the person. The technical control stops staff accounts from
   recording a decision. The rest is the counter procedure (ADR 0026, decision 14). The owner has accepted the device model.

## 7. Risks

- **Price drift.** Lines are copied when drafted, and a confirmed estimate is immutable, so a later service price change cannot
  change what the customer approved.
- **Stale approvals.** An approval is bound to one estimate's digest, and a new approval supersedes the previous authority, so an
  old approval cannot authorise new work.
- **Device used by someone other than the customer.** See section 6, item 4.
- **Timeline growth.** Each estimate action adds one event, and the number of estimates per work order is small.
