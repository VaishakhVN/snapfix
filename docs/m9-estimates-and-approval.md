# M9 proposal: estimates and customer approval

Status: **proposal for the owner's review. Nothing here is implemented.** It follows M8 ([ADR 0025](adr/0025-repair-lifecycle-and-technicians.md)),
whose diagnosis and outcome records M9 relies on. When the owner accepts it, the decisions here become ADR 0026 and the
build is split into the PRs in section 10. Open decisions are in section 11.

## 1. Purpose

After a diagnosis the shop tells the customer what the repair will cost, and the customer decides: approve, decline, or
ask for a new estimate. Today that choice happens at the counter and is not recorded. M9 records it as a versioned fact:
what was shown, when, on which counter device, and what the customer chose. Nothing is approved on the customer's behalf.

In scope:

- **Estimate lines.** Labour lines priced from a service's range, which is copied onto the line when the estimate is drafted.
  Parts and other work are typed text with an amount that staff enter. Parts stock and costs wait for M12.
- **Drafting by the technician, confirmation by the desk.** The assigned technician (or an owner) drafts lines while the
  work order is in diagnosis or repair. Staff confirm an estimate before it is shown, as they confirm every consequential
  action (the product guardrails in [CLAUDE.md](../CLAUDE.md)).
- **Approval on the counter device.** The customer approves or declines on the shop's counter tablet
  ([ADR 0013](adr/0013-counter-channel.md)). The record binds the decision to exactly the lines shown.
- **Re-quoting.** A new estimate replaces an open one, and the replaced one stays on record.
- **Operational view.** The work order list can filter for work waiting on an approval.

Out of scope for M9: messages about estimates to the customer (M10); invoices, payments and tax on invoices (M13); stock,
parts cost and reorder levels (M12); any price or line produced by a model. The AI never invents prices, so no model
ever writes an estimate line.

## 2. What M9 relies on from M8

- A **diagnosis note** exists before an estimate can be drafted (ADR 0025, decision 6). The technician writes it.
- The work order's **status does not change on approval.** Approval is recorded on the timeline; the technician still
  starts the repair explicitly. This keeps the M8 transitions the only way a status moves.
- The **technician rule** holds: a staff member who is not the assignee cannot draft or change lines. Whatever
  [ADR 0025's open question on self-assignment](adr/0025-repair-lifecycle-and-technicians.md) decides applies here too.
- Estimate events join the work order timeline as new event kinds, so the timeline stays the one history of the order.

## 3. Domain model (proposed)

All tables are tenant-owned, carry RLS (`EnableTenantRls`), and follow the M8 pattern of `version` columns and check
constraints.

- **`estimates`**: `id`, `tenant_id`, `work_order_id`, `number` (1, 2, … per work order), `status`
  (`Draft`, `Confirmed`, `Approved`, `Declined`, `Superseded`), `version`, `created_by_user_id`, `confirmed_by_user_id`
  and `confirmed_at` (both set once confirmed), `decided_at`, `currency`, `total_min`, `total_max`.
  A partial unique index allows at most one estimate per work order in `Draft` or `Confirmed`.
- **`estimate_lines`**: `id`, `tenant_id`, `estimate_id`, `position`, `kind` (`Labour`, `Other`), `description`
  (up to 200 characters), `service_id` (labour only, nullable, a reference to a service that may be archived),
  `quantity`, `unit_min`, `unit_max` (copied from the service or typed by staff), `currency`. Lines are immutable once the
  estimate is `Confirmed`: a database trigger refuses the change, as the M8 notes do.
- **`estimate_decisions`** (append-only, like `consent_events`): `id`, `tenant_id`, `estimate_id`, `decision`
  (`Approved` or `Declined`), `decided_at`, `counter_device_user_id`, `shown_digest` (SHA-256 over the canonical
  rendering of the lines and totals the customer saw). It holds no customer identity, name, address or message text.

Prices are **copied, never linked**: a later change to a service's price does not change a confirmed estimate. This is
the same rule offered slots and appointments already follow for their estimates.

## 4. Lifecycle

```
Draft ──confirm──► Confirmed ──approve──► Approved     (final)
  │                    │
  │                    └──decline──► Declined            (final)
  └──────────────────┬─────────────────┘
                     └──re-quote──► Superseded          (final; a new Draft is created)
```

- **Draft** lines can be added, changed and removed while the work order is `Diagnosing` or `InRepair`.
- **Confirm** needs at least one line, every line priced (min and max set, or equal), and the work order's `expectedVersion`.
- **Approve** and **Decline** are allowed only from `Confirmed`, and only through the counter device.
- **Re-quote** supersedes the open estimate (`Draft` or `Confirmed`) and starts a new `Draft`. A `Superseded` estimate is
  never edited again.
- Every change appends a timeline event: `EstimateDrafted`, `EstimateConfirmed`, `EstimateApproved`,
  `EstimateDeclined`, `EstimateSuperseded`. The event carries the estimate number and the totals, never line text.

## 5. Authorization

| Action | Who | Notes |
|---|---|---|
| Draft and change lines | The assigned technician, or an owner | The ADR 0025 technician rule; refused with `not-the-technician` otherwise |
| Confirm | Any owner or staff account (desk) | Staff confirm, as they confirm bookings |
| Approve or decline | The shop's counter device only (`/api/counter`) | No model runs here. The device records the decision; the customer is not signed in |
| Re-quote | Any owner or staff account | Creates a new draft for the technician |
| View | Every staff account of the shop | As notes are viewed (ADR 0025) |

The counter device reaches its own routes only, as ADR 0013 requires. It cannot draft, confirm or edit anything.

## 6. Concurrency and acceptance

- Each change carries the work order's `expectedVersion`, and each estimate has its own `version`. A stale change is
  refused with `stale-work-order` and writes nothing (ADR 0025, decision 7).
- **Approval is bound to what was shown.** The counter screen sends the digest of the lines it displayed. The server
  recomputes the digest from the stored lines inside the transaction. A mismatch is refused, so an approval can never
  cover lines the customer did not see. This is the same binding the review screens use (`RequestReview`).
- Lock order: the contact before the conversation, as CLAUDE.md requires, then the work order, then the estimate.
  Approval and decline take the same locks as a confirmation, so they cannot interleave.
- Approval writes the decision row, the estimate status and the timeline event in one transaction, at Read Committed
  under the work order's row lock (the pattern `ConfirmProposal` uses for bookings).

## 7. Privacy, retention and consent

- Estimates and decisions are **consent-like records**. `estimate_decisions` is append-only, enforced by a database
  trigger, and cannot be edited or deleted by the application role.
- Retention for estimates and decisions is the same open decision as M8's notes and collector names (ADR 0025, open
  question). M9 does not choose it; it must not ship before it is decided.
- No customer name, address, phone number or message text goes into a line, an event, a log or a URL. Logs carry IDs.
- The counter device records that a decision was made on it, not who the customer is. A shop that needs a staff member
  present for each approval can require that as a policy (section 11, decision 6).

## 8. Counter flow

1. Staff open the work order on a staff device and press **Send for approval**. The estimate is `Confirmed`.
2. The counter tablet lists the work orders waiting for approval for that shop, read-only.
3. The customer reads the lines and totals on screen. Approve and Decline are separate buttons.
4. Approve asks for one confirmation on screen with the total. The device sends the digest it displayed.
5. The screen shows the outcome; the work order's timeline records it. The technician then starts the repair as in M8.

If the lines changed since the screen loaded, the server refuses the approval with `stale-work-order`, and the screen
shows the new lines and asks the customer again.

## 9. Acceptance criteria (proposed)

- **AC1.** A draft can be changed only by the assigned technician or an owner, and only in `Diagnosing` or `InRepair`.
- **AC2.** An estimate cannot be confirmed without a line, or with a line that has no price.
- **AC3.** A confirmed estimate's lines cannot change, at the database as well as in the API.
- **AC4.** Changing a service's price does not change any existing estimate.
- **AC5.** Approval succeeds only from `Confirmed`, only from the counter device, and only when the digest matches the stored lines.
- **AC6.** Two approvals or an approval and a re-quote at one version: exactly one succeeds; the rest are refused and write nothing.
- **AC7.** `estimate_decisions` refuses every update, delete and truncate. The application role has no TRUNCATE grant, so
  the tests check the trigger's TRUNCATE clause structurally, as M8's `pg_trigger` test does, rather than by a refusal.
- **AC8.** At most one open estimate per work order, enforced by the database.
- **AC9.** Tenant isolation: another shop's counter device, technician or estimate cannot read or change it.
- **AC10.** The timeline and the lists never show line text or customer details beyond what M8 shows.
- **AC11.** Upgrade: existing work orders have no estimates and nothing changes for them (a migration test).
- **AC12.** Playwright: technician drafts after a diagnosis, the desk confirms, the counter device approves, the owner sees
  the approval on the timeline, and the technician starts the repair. A decline and a re-quote are covered by a second test.

## 10. Build plan (after acceptance)

1. **ADR 0026** accepted, with the owner's answers to section 11.
2. **PR 1, backend:** tables, RLS, append-only decisions, the new timeline kinds, the staff endpoints (draft, confirm,
   re-quote) with the authorization in section 5, and the unit and integration tests for AC1–AC4, AC6–AC8 and AC11.
3. **PR 2, counter:** the counter endpoints (list waiting, read one, approve, decline) under the ADR 0013 policy, with the
   tests for AC5, AC9 and AC10, and the counter screen.
4. **PR 3, staff web and Playwright:** the estimate panel on the work order, the filter for waiting work, and the AC12
   story. Each PR is reviewed on its own and none is merged into `main` without the owner.

Estimated size: PR 1 about the size of M8 PR 1; PR 2 and PR 3 smaller.

## 11. Decisions the owner needs to make first

1. **Who may confirm an estimate:** any staff account (proposed), or owners only?
2. **Unpriced work:** staff enter an amount for each line (proposed), or confirmation is blocked until the service is priced?
3. **Re-quote:** a new draft supersedes the open estimate (proposed), or both may stay open?
4. **Approval and status:** approval leaves the work order's status unchanged (proposed), or moves it to `InRepair`?
5. **Retention** of estimates and decisions, with M8's notes and collector names (ADR 0025 open question).
6. **Counter approval:** may the device record a decision alone (proposed), or must a staff member be present and sign in
   to the counter for each approval?
7. **Tax presentation** of estimates, which is a pre-pilot item in the roadmap: tax-inclusive or tax-exclusive totals, and
   which country's rule applies.
8. **Expiry:** should an approval request expire? Proposed: no. A stale estimate is re-quoted instead.

## 12. Risks

- **Price drift.** Prices are copied (section 3), so drift cannot change what the customer approved. The copy happens at
  drafting, so a price change between drafting and confirmation is visible to staff only through the draft's own lines.
- **A device used by someone other than the customer.** The record states the device, not the person. Decision 6 is the
  control the owner chooses.
- **Timeline growth.** Each estimate action adds one event. This is bounded by the number of estimates per order, which is small.
