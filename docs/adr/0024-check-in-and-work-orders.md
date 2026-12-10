# ADR 0024: Check-in and work orders (Milestone 7, PR 1)

- Status: **Accepted for review** with M7 PR 1. The owner authorised the M7 design and its implementation on 2026-12-10,
  with each PR left open for review.
- Date: 2026-12-10

## Context

Plan section 7 (approved 2026-12-04) moves the check-in slice to M7: a customer comes to the counter, staff confirm an
appointment (ADR 0006), and a **check-in on a confirmed appointment creates a work order in `Intake` status**. The work
order links the customer, the device, the intake as staff reviewed it, the photos and the conversation. Every consequential
change is staff-initiated and recorded. ADR 0006 (row 10) left closure changes for an audit trail in this milestone; that
is a separate PR (see Consequences).

## Decisions

1. **A new module, `WorkOrders`.** It reaches other modules only through their Contracts, as the architecture tests require:
   `Scheduling.Contracts.IAppointmentCheckIn`, `Conversations.Contracts.ICheckInConversations` and `IBookingConversations`,
   `Assistant.Contracts.ICheckInIntake`, and `Identity.Contracts.IStaffDirectory`. The contracts carry primitives, never
   another module's domain types. Cross-module foreign keys are declared in `Infrastructure/Persistence`, as
   `AssistantReferencesConfiguration` does.
2. **Who may check in:** owners and staff, through the default policy. The counter role is refused (ADR 0013). The
   endpoint is a state-changing `/api` route: antiforgery header, `ClassifyWrite`, `RequireTenant`.
3. **The check-in is the staff review of the intake.** The request names `reviewedThrough`, the highest intake revision the
   staff saw (`0` when none). The server refuses with `intake-changed` when a later revision exists, and with
   `device-missing` when no device is recorded. Revisions are append-only, so the work order copies nothing: its intake is
   read as it counted at `reviewedThrough` (`EffectiveIntake` over the revisions up to it). Staff corrections made before
   that point win, as everywhere else. The customer's text is not stored a second time.
4. **Locks, in order:** the appointment's row, shared (`FOR SHARE`); then the contact and the conversation through
   `IConversationLock`. Cancelling updates the appointment first and withdraws the confirmation second (which takes the
   conversation lock), so both take the appointment first, and no cycle is possible. The intake check and the insert run
   under the conversation lock, which every intake write takes as well. The row lock makes a cancellation wait for the
   check-in or come before it: a check-in never names a cancelled appointment.
5. **Idempotent.** Under the locks, an existing work order for the appointment answers: the same `reviewedThrough` gives
   `200` with that work order; any other gives `409 already-checked-in` with its ID. The unique index
   `(tenant_id, appointment_id)` is the backstop.
6. **Refused:** an unknown appointment (`404`) and a cancelled one (`409 appointment-cancelled`). **No time window:** staff
   may check in at any time. This is a reversible default; the owner may ask for a window later.
7. **Photos:** check-in links every photo present in the same conversation and tenant at that moment, in the order sent
   (message sequence, then position), with its dimensions. This is not an individual staff review of each photo. No time
   window applies. Photos of another conversation or another shop are never linked, and photos that arrive later are not
   linked. **Open decision for the owner:** a repeat visit by the same customer links every
   photo of the conversation, including those from an earlier visit. A per-visit rule (only photos sent since the previous
   check-in) is possible but not built here.
8. **Audit:** the work order records who checked in and when, and its links never change. Check-in sends no message to the
   customer. The status stays `Intake`; later statuses are a later decision.
9. **Reads:** `GET /api/work-orders` (newest first, at most 200, with `hasMore`) and `GET /api/work-orders/{id}`. The detail
   shows the intake as reviewed, the linked photos (by their existing API URLs, never a file path) and the staff member's
   email from the directory. Customer addresses appear in responses only, never in URLs, logs or problem details.

## Consequences

- Migration `WorkOrders`: tables `work_orders` and `work_order_photos`, both under row-level security, with check
  constraints, the unique index and the foreign keys above. Work orders are only created, so the module has no update or
  delete path.
- Guard tests cover the new endpoints, and `DatabaseRoleTests` covers the new tables.
- **Not in PR 1:** the work-order pages (PR 2), the Playwright story from counter intake to a linked work order (PR 3),
  and the closure audit trail, which is its own PR: an append-only table of closure changes, written in the same
  transaction as each change, and recorded in the same way as appointment cancellation (who and when).
