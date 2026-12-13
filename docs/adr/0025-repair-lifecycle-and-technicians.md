# ADR 0025: Repair lifecycle and technician management (Milestone 8)

- Status: **Accepted.** The owner authorised M8 on 2026-12-12. The same day the owner decided that assignment and
  reassignment are owner-only (decisions 5 and 6, and consequence (a)).
- Date: 2026-12-12

## Context

M7 makes a work order in `Intake` at check-in (ADR 0024). M8 turns it into the repair record: who works on it, what was found
and done, when the device goes back to the customer, and when the record is closed. Estimates and customer approval are M9,
messages are M10, parts are M12 and payments are M13 (see [`docs/roadmap.md`](../roadmap.md)). M8 builds none of them.

Staff are the shop's existing accounts (ADR 0019). M8 adds no people records: a technician is an owner or staff account.

## Decisions

1. **Statuses and permitted transitions.** Six statuses, stored as text: `Intake`, `Diagnosing`, `InRepair`,
   `ReadyForCollection`, `Collected`, `Closed`. A transition not in this table is refused with `409 transition-not-allowed`
   and writes nothing.

   | From | To | Who may | Also required |
   |---|---|---|---|
   | Intake | Diagnosing | technician | an assignee |
   | Diagnosing | InRepair | technician | a Diagnosis note in this phase |
   | Diagnosing | ReadyForCollection | technician | a Diagnosis note in this phase; an outcome |
   | InRepair | ReadyForCollection | technician | a Repair note in this phase; an outcome |
   | ReadyForCollection | InRepair (reopen) | technician | clears the outcome |
   | Intake | ReadyForCollection | desk | outcome `NotRepaired`; a General note in this phase (the reason) |
   | ReadyForCollection | Collected | desk | the collector's name |
   | Collected | Closed | desk | nothing |

   **Technician** means the assignee or an owner. **Desk** means any owner or staff account. A counter device is refused
   everywhere (ADR 0013; the default policy admits owners and staff only).

2. **Outcome.** `Repaired` or `NotRepaired`. Set when the work enters `ReadyForCollection`, cleared on reopen, and never set
   while a work order is `Intake`, `Diagnosing` or `InRepair` (a database check). Outcomes are reporting input for M14.

3. **Phases.** Each entry into a status starts a phase, which begins at the work order version that entered it
   (`status_version`). A prerequisite note must be written within the current phase, so each repair records its own repair
   note, and reopened work needs a new one.

4. **Notes: append-only and typed.** A kind is allowed only in its status: Diagnosis while `Diagnosing`, Repair while
   `InRepair`, General in any status except `Closed`. A body is 1 to 2000 characters after trimming. Only a technician writes
   Diagnosis and Repair notes; any owner or staff account writes General notes. Notes are personal data (they can name
   customers, devices and people). **They never appear in logs, events, URLs or problem details.**

5. **Assignment through the existing accounts.** The assignee must be an owner or staff account of the same shop that is not
   disabled (ADR 0019), does not hold a temporary password, and is not a counter device. The check takes a `FOR SHARE` lock on
   that account's row, so a concurrent disable waits for, or is waited for by, the assignment. Assignment is allowed in
   `Intake`, `Diagnosing`, `InRepair` and `ReadyForCollection`, and refused once the device is collected (`409
   work-order-finished`). Unassigning (no assignee) follows the same rule. **Only an owner may assign, reassign or unassign**: a staff account is refused
   `403 assignment-requires-owner`, itself included, and nothing is written. Each change is an event.

6. **Who may do what.** Technician-only: the transitions marked "technician" in decision 1, and Diagnosis and Repair notes.
   An owner may do everything. A staff member who is not the assignee is refused with `403 not-the-technician`. Desk actions
   (General notes, and the transitions marked "desk") are open to every owner and staff account. Assignment is owner-only
   (decision 5).

7. **Concurrency.** Every change names the version the person saw (`expectedVersion`). The server locks the work order's
   row (`FOR UPDATE`) inside the request's transaction, compares the version, and refuses a mismatch with `409
   stale-work-order` (with `currentVersion`), writing nothing. Every successful change, notes included, adds exactly one to
   `version` and writes exactly one event with that version. Lock order: the work order's row, then the assignee's account
   row (`FOR SHARE`). No lock is taken that ADR 0024 does not already order.

8. **Audit.** `work_order_events` holds one row per version: kind (`CheckedIn`, `TechnicianAssigned`, `NoteAdded`,
   `StatusChanged`), the statuses before and after, the technician before and after, the outcome, the note's ID, the actor and
   the time. It holds **no free text**. It is append-only, enforced by a trigger as `consent_events` is. The check-in writes
   its `CheckedIn` event (version 1). The migration writes that event for each existing work order.

9. **Collection.** At the handover the collector's name (1 to 100 characters) and the time are recorded on the work order.
   The name is personal data. Its retention and erasure are open (see Consequences).

10. **Reads and operational views.** `GET /api/work-orders` takes `status` (one or more values), and at most one of
    `technicianId`, `unassigned=true` or `assignedToMe=true`. It returns newest check-in first, at most 200, with `hasMore`.
    `GET /api/work-orders/{id}` adds the version, the technician, the outcome, the collection, the notes, the event timeline and
    what this caller may do now: `availableTransitions`, `canAssign`, `canAddNote` and `notesNeeded`. `GET /api/technicians`
    lists the accounts that may be assigned. All of these need owner or staff.

11. **Endpoints.** `POST /api/work-orders/{id}/assignment`, `POST /api/work-orders/{id}/notes` and
    `POST /api/work-orders/{id}/transitions`. Each is `ClassifyWrite(Other)`, requires the tenant and the antiforgery header,
    and is named in the endpoint guard's exemptions (`AssignWorkOrder`, `AddWorkOrderNote`, `TransitionWorkOrder`). Each returns
    the work order's state, including its new version. A note returns `201` with the note.

12. **Errors** (RFC 7807 with URN types): `stale-work-order` (409), `transition-not-allowed` (409), `prerequisite-missing`
    (409, names the missing note kind), `note-not-allowed` (409), `work-order-finished` (409), `work-order-closed` (409),
    `not-the-technician` (403), `assignment-requires-owner` (403) and `technician-not-assignable` (400 validation). An unknown or other-shop work order is a
    `404`. Problem details never repeat note text, names or addresses.

13. **Tenant isolation.** The new tables have row-level security (`EnableTenantRls`), and `DatabaseRoleTests` covers them. Every
    lookup is by the caller's tenant, and an assignee is looked up only within the shop.

## Non-goals in M8

Estimates and approval (M9), customer messages and notifications (M10), parts (M12), invoices and payments (M13), reports
(M14), erasure and export (see Consequences), and any change to the check-in other than its event.

## Acceptance criteria (M8)

Each criterion is checked by an automated test unless it says otherwise.

- **AC1 Transitions.** Every row of decision 1 works. Every other from-to pair is refused, and the version and events are unchanged.
- **AC2 Concurrency.** A change with a stale version is refused with `stale-work-order` and writes nothing. Eight simultaneous
  identical transitions, and simultaneous assignment and transition attempts with the same version, produce exactly one success.
- **AC3 Assignment.** Only an owner assigns, reassigns or unassigns. A staff account, itself included, is refused
  `403 assignment-requires-owner` with nothing written, and a staff caller's detail shows `canAssign` false. An owner can assign
  an owner or staff account of this shop. A counter device, a disabled account, a temporary password account, an unknown ID and
  another shop's account are each refused, and nothing is written.
- **AC4 Technician-only.** A staff member who is not the assignee is refused `not-the-technician` for each technician-only
  action and each Diagnosis or Repair note. The assignee and an owner are allowed. A counter device is refused by the policy.
- **AC5 Prerequisites.** Each prerequisite note must be in the current phase. Reopening requires a new Repair note, and a
  missing note is refused `prerequisite-missing` with no write.
- **AC6 Collection and closure.** Collection needs a valid collector's name and records the time. `Closed` is final: notes,
  assignment and transitions are refused.
- **AC7 Audit.** Every change adds exactly one event with the new version, in the same transaction. The events and notes tables
  refuse `UPDATE`, `DELETE` and `TRUNCATE` (a database test). The check-in writes its `CheckedIn` event.
- **AC8 Privacy.** Note text and collector names never appear in a log line, an event, a URL or a problem detail (tests assert
  this for a note and for a collector's name).
- **AC9 Tenant isolation.** Another shop's work order is a `404` on every new route. RLS covers the new tables (`DatabaseRoleTests`).
- **AC10 Views.** The filters return the right rows, newest first. Combining `technicianId`, `unassigned` and `assignedToMe` is a
  `400`. The detail's `availableTransitions`, `canAssign` and `canAddNote` match what the server then allows; `canAssign` is true
  only for an owner, and only while the status accepts assignment.
- **AC11 Schema.** The migration keeps existing work orders in `Intake` at version 1 and gives each one a `CheckedIn` event. The
  database checks refuse an invalid status, an outcome before finish, and a collected record without a name.
- **AC12 Contract.** The OpenAPI snapshot and generated types are refreshed. The endpoint guard lists the three new writes.
- **AC13 Web.** Staff see the views, assign, write notes, and see only the actions the server offers. A stale version shows a
  refresh message, and nothing is written by the screen itself.
- **AC14 End to end.** One Playwright story runs from counter intake through collection and closure, with two staff accounts, and
  checks the timeline and a refusal to a non-assigned staff member.

## Consequences

- One migration (`WorkOrderLifecycle`) adds columns to `work_orders` (`version`, `status_version`, `last_changed_at`,
  `technician_user_id`, `outcome`, `collected_by_name`, `collected_at`), replaces its status check, and creates
  `work_order_notes` and `work_order_events`, both with row-level security and append-only triggers.
- **Personal data.** Notes and collector names are personal data. Erasure and retention are **not built in M8**. The pre-pilot
  review's retention decision and ADR 0005's erasure obligation still apply. This is recorded in the roadmap for M8 and M15.
- **Owner decisions.** (a) Decided 2026-12-12: assignment, reassignment and unassignment are owner-only, and the backend enforces
  it. A staff member who is not assigned cannot diagnose or repair, and cannot make themselves the assignee; the owner can
  reassign. (b) Desk staff, not only technicians, may return an unrepaired device and collect and close. (c) Collection records
  the collector's name only; no identity check is recorded. (d) Each phase needs its own note. Items (b) to (d) are cheap to
  change before the pilot.
- A two-connection test set covers the version guard (AC2). ADR 0024's lock order is unchanged.
