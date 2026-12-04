# ADR 0013: The counter channel (Milestone 6, PR 1)

- Status: **Accepted**. Approved on 2026-12-04 as M6 PR 1, backend only, with the owner's five refinements.
- Date: 2026-12-04
- Builds on ADRs 0002, 0003, 0005, 0006 and 0007. Follows the roadmap revision (plan section 7, deviation D12).
- **No model, no provider, no spending.** The counter never calls an assistant. Live access stays off.

## Context
The owner's constraint is $0 recurring provider or hosting cost. So the first production target is a shop-hosted, in-store
workflow: a customer at the counter types their problem on a shop-owned tablet. The tablet asks for a time, and staff confirm
in the existing screens. Remote channels (SMS, WhatsApp) and public hosting stay out.

The tablet is shared by one customer after another. So the main risks are:
- one customer seeing another's request;
- a counter account reaching staff data;
- an unsafe device being booked without staff seeing it.

## Decisions

### 1. A counter device is an account with the role `Counter`, and nothing else
- A device signs in like staff, with the shop's cookie (ADR 0003). Its tenant comes from that cookie claim, which is a trusted
  source. The counter has no channel endpoint and never reads `channel_endpoints`.
- **The default authorization policy now admits owners and staff only**, and never an account that also holds `Counter`.
  Before this, every plain `RequireAuthorization()` admitted anyone signed in, which would have let a device read the inbox,
  photo links and bookings. Two new policies:
  - `SignedIn` admits any signed-in account, for `/auth/me` and logout only.
  - `CounterDevice` admits `Counter` without Owner or Staff, for `/api/counter` only.
- Tests:
  - `EndpointGuardTests` checks that exactly the counter routes use `CounterDevice`.
  - `CounterTests` sends a device to every other `/api` route, photo links included, and expects 403 from each.
- Creating device accounts in production is M6 Part B. Tests use `TestShop.AddCounterDeviceAsync`; the development seeder adds
  one device per demo shop, and E2E disposable shops get one too.

### 2. Sessions: one open per device, found only by device and ID
- `counter_sessions` has RLS. A unique index on `(tenant_id, device_user_id)` where `closed_at IS NULL` allows one open
  session per device.
- **Starting a session**:
  - takes a transaction-scoped advisory lock for the device;
  - closes every open session of the device (`Replaced`);
  - inserts the new one.
  It all happens in one transaction.
- **Every customer-data route** looks the session up by its ID *and* the signed-in device. It must also be open and not
  expired.
  - Otherwise the answer is 404, the same as for a session that does not exist. Another device of the same shop, or another
    shop, learns nothing.
  - Writes lock the session row first.
- **Expiry is the server's**: 10 minutes without a change by the device, 30 minutes in all (`Counter:IdleTimeout`,
  `Counter:AbsoluteTimeout`).
  - Reading the status does not extend it.
  - Expiry follows from the stored times, so a session that ended can never become readable again, also after the tablet
    restarts.
- **The display reference** (`K-` and eight characters) is for people. No route accepts it. It is the counter contact's
  address, so staff see it in the inbox and the request list.
- **Lock order**: the device's start lock, then the session, then the contact and the conversation (as everywhere), then
  any booking lock. Nothing else locks a session.

### 3. Intake and safety, on the server
- Each session has a customer, contact and conversation of its own, created with the intake. A session nobody used leaves
  nothing in the inbox.
- The intake is stored in three forms:
  - an inbound message on channel `Counter`, so staff read it in the conversation;
  - intake values with the new author `Customer` (database check: Device and Symptoms only), read through
    `EffectiveIntake`, so staff corrections still win;
  - a completion time on the session.
- **All three safety answers are required** (urgent signs, battery problem, liquid contact). There is no default for a safety
  question. Then `ICustomerIntake.Screen` checks the answers and the typed text:
  - The most severe hazard wins: Urgent, then Battery, then Liquid.
  - If the text check runs out of time, the outcome is never "safe". It is the hazard the customer reported, if any, and
    otherwise the general text with reason `UncheckedHazard` (as in ADR 0007).
- **A handoff calls staff at once** (`HandToStaff`, `ReportHazard`). Nothing can be offered or requested then, and no model
  is called. Counter messages bypass ingestion's listeners, so no assistant turn exists for them.
- **The fixed text is shown once**: one text per session, the most severe. It is returned by the intake and by the session's
  status, and is never also queued as a message. Recording the intake again returns the session as it is.
- **Wording review.** The hazard texts are approved for the simulator only (ADR 0006). The counter starts outside Development
  and Testing only if `Counter:HazardWordingReviewed` is set; otherwise startup fails. Setting it is the owner's
  decision, after a qualified review.

### 4. Times and a retry-safe request
- Times come from the existing offer path. A draft is offered under the conversation's lock, and only offers that still hold
  are returned, at most six from a date. Offers belong to the session's conversation, so another session's offer cannot be
  requested.
- **A request names an offer and the device's `submissionId`**, with the customer's name and phone. The name and phone go
  into a message to staff, never into a URL, log or exception. The request uses the existing `SlotOffers` checks (scope,
  current terms and price, the time still free) and creates a proposal only. **Staff alone book** (ADR 0006).
- Under the session's lock:
  - The same `submissionId` again returns the original proposal and reference.
  - A different one is a conflict.
  - A time that can no longer be requested is `slot-unavailable`, and nothing is written, so the customer chooses again.

### 5. Outcomes and closing
- The session's status reports Pending, Confirmed, Rejected, Cancelled (after confirmation) or Withdrawn. It shows what the
  customer asked for and, once confirmed, **the appointment as booked**: its service, time and estimate, which staff may
  have changed.
- Closing a session ends it for the device. The shop's request or booking stays.

### 6. The counter's outbox end
- The confirmation goes through the ordinary outbox: the contact's channel is `Counter`. `CounterChannel` records the
  hand-over in `counter_deliveries` (RLS) at once. So the job ends `Sent` after one attempt, and nothing retries for a
  customer who has gone.
- The device never shows messages, only its own open session's outcome. So a message that arrives after the session closed
  never reaches the next customer.

## Consequences
- The checks on `customer_contacts` and `messages` accept `Counter`. A counter address must match `^K-[0-9A-Z]{8}$`, and an
  E.164 address stays required for `Simulated`. `channel_endpoints` stays Simulated-only.
- `ISlotDrafts.RequestAsync` and `ISlotFacts.ReadProposalOutcomeAsync` are new contracts. `BookingTerms.From` replaces a
  private mapper.
- The staff intake panel labels a customer's value as typed at the counter, unverified.
- Left for PR 2: the tablet UI and its one E2E story. Left for M6 Part B: device account setup, production account setup, a
  tested restore, and the items mapped in plan section 7.
