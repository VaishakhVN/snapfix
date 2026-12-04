# ADR 0004: Shop configuration and deterministic availability (Milestone 2)

- Status: **Accepted**
- Implementation: built in Milestone 2 (#31–#45). Evidence: [`milestone-2-audit.md`](../milestone-2-audit.md).
- Date: 2026-12-02

## Context
Milestone 2 adds the first business writes and the first scheduling logic (`plan.md` §2). Owners
configure hours, closures, services and capacity, and SnapFix calculates when a service could be
performed. The AI will later offer only these slots, so **a wrong slot is an invented
availability**. Appointments do not exist until Milestone 4.

The seven design questions in `milestone-1-handoff.md` §9.2 were agreed on 2026-12-02. Sections 1–8
record them. Section 9 records further details approved with this ADR.

## Decision

### 1. Module ownership
- **Shops** owns all configuration: profile, capacity, weekly hours, closures and services.
- **Scheduling** owns the slot generator and `GET /api/availability`. It reads configuration only
  through `Shops.Contracts`, under the boundaries of ADR 0001.
- The generator is a pure function in `Modules/Scheduling/Domain`: no database, no clock, no HTTP.

### 2. Who may read and write
| Capability | Owner | Staff | Anonymous |
|---|---|---|---|
| Read own shop's configuration and availability | Yes | Yes | 401 |
| Change configuration, including closures | Yes | 403 | 401 |

- The server enforces a named policy, `ManageShopConfiguration`. Its name is in `Identity.Contracts`,
  because other modules may not use `Identity`'s internals. The UI only reflects it.
- PostgreSQL knows the tenant, not the role, so roles have one enforcement layer. A **guard test**
  compensates: every POST, PUT, PATCH or DELETE endpoint under `/api` must be explicitly classified,
  as must any endpoint that declares no methods (such as the `/api/{**rest}` 404). HEAD and OPTIONS
  are outside the classification.
- A configuration write must require that specific policy, directly or through its route group, and
  must not allow anonymous access. Other writes need a named exemption.
- Tenant isolation is a separate check: every tenant endpoint must use `TenantUnitOfWorkFilter`.
- Accepted for M2: Staff cannot record an emergency closure. Revisit when customer appointment
  requests arrive.

### 3. Capacity
- Capacity is the number of benches that can be occupied **at the same time**: one positive whole
  number per shop. It is not total customer turnaround.
- A service's duration is the time it occupies one bench.
- The generator receives occupied intervals. A slot fits when the **peak** number of simultaneous
  occupied benches during it is below capacity. Counting overlaps would be wrong: bookings at
  10:00–10:30 and 10:30–11:00 overlap a 10:00–11:00 slot, but use one bench at a time.
- Intervals are half-open, `[start, end)`. Benches are interchangeable and unassigned.
- Production passes an **empty list** in M2. Unit tests use synthetic bookings. The UI must say that
  availability reflects hours, closures and services, and does not account for bookings.
- Lowering capacity cancels nothing. No appointments or manual bench blocking in M2.

### 4. Hours and closures
**Weekly hours**
- Zero to four periods per weekday, to the minute. A weekday with none is closed.
- Periods may not overlap or touch within a weekday. A touching pair is rejected with advice to
  combine it.
- 24:00 is valid only as an end. Periods do not cross midnight and are never joined across it.
- The week is validated and saved as a whole, and applies to all future dates immediately.

**Closures**
- Either all-day, an inclusive range of up to 366 local dates, or partial, on one local date with
  start and end to the minute (24:00 only as the end).
- Entered boundaries are preserved. Closures only remove time, and their **union** is subtracted.
- Records may overlap and stay independent: deleting one leaves the others effective. They may fall
  outside current hours.
- The optional reason is internal and never in the availability response.
- On create and update, dates and both minute fields must be sent; both minutes null means all day. The
  reason may be omitted or null, and either on a full update removes it. It is one line. The calendar's
  two extreme dates are refused.

**Fit:** a repair must lie within one uninterrupted open period, after closures, on one shop-local
date. Ending exactly at closing is allowed. A service too long for every period is allowed, with an
advisory warning. Changing hours or closures cancels nothing.

**Enforcement:** the domain validates overlapping and touching periods across rows. Database checks
enforce single-row rules: valid weekday, minutes in range (opens 0–1439, closes 1–1440), and opening
before closing.

The week's rules live once, in `Shops.Contracts.WeeklyHoursRules`. Shops applies them when saving and
Scheduling to its own input, so the dependency stays Scheduling → `Shops.Contracts`. The API sends
weekdays as ISO numbers (1 is Monday) and times as minutes after local midnight.

### 5. Slots
| Parameter | M2 value (application-wide) |
|---|---|
| Start spacing | Local quarter hours |
| Minimum notice | 2 elapsed hours, inclusive: `start >= now + 2h` |
| Horizon | 30 shop-local dates, including today |

These are generator parameters, not shop settings. Durations are positive whole minutes; the slot's
end uses the actual duration.

`GET /api/availability?serviceId=…&from=…&to=…`
- `from` and `to` are inclusive shop-local dates. Neither given: 7 dates from today. Only one: 400.
- Invalid or reversed dates, or more than 14 dates: 400. A valid range is then clipped to the
  horizon; the response states the bookable window.
- An unknown service and another shop's service give the same 404.
- Each slot has its start and end with UTC offset, and the response names the shop's time zone. The
  UI shows the server's local times, with offsets where the clock is ambiguous.
- The injected clock is read once per request.

#### Availability preview (agreed 2026-12-03)
The API flags and the screen at `/availability` implement P1–P5.

**P1. Ambiguous times.** Each slot has `startIsAmbiguous` and `endIsAmbiguous`. The server sets each
independently with NodaTime: true when that local time happens twice in the shop's zone, even if only
one occurrence is offered. The preview shows the server's offset beside each flagged time. Comparing the
offered slots is not enough: with Chicago hours of 01:30–03:00 on 1 November 2026, a 90-minute repair
fits only at the second 01:30.

**P2. Dates.** Previous and Next cover the 30-date horizon, seven shop-local dates at a time.
- The first request, a service change and a wholly expired page omit both dates, so the server determines
  today. Refresh, Previous and Next send explicit dates.
- Next starts the day after the response's `to` and ends at most at `bookableTo`. Previous is disabled
  when no valid earlier page remains, and Next on the last page. Both are disabled while loading and
  after a failure.
- The latest response's bookable window applies. After the shop's date rolls over, expired dates are
  dropped from a partly valid page, and a wholly expired page reloads with both dates omitted.

**P3. Freshness.** Availability is recalculated when the preview opens or reopens and a service is chosen,
when the service changes, and on Previous, Next or Refresh. Refresh keeps the service and dates, under P2's
rollover rules. There is no polling, automatic retry or "last updated" time.
- Slots are hidden as soon as a request starts: "Calculating times…".
- Only the latest request may update the screen, even if two ask for the same service and dates.
- If it fails, slots stay hidden and an error with "Try again" is shown.
- The page says "These times don't update automatically. Refresh to recalculate."

**P4. Display.** After a successful response, every requested date within the latest bookable window is
shown.
- Slots are grouped by shop-local start date, in the server's order, including in a repeated hour.
- Start and end are plain text with the server's clock values, never converted. The end's date is shown
  when it differs from the start's.
- Each empty date says "No times available", without guessing why. If the whole page is empty, the date
  range stays visible and the message appears once. Loading and errors never use it.
- The shop's time zone, the bookable window and the bookings limitation are shown.

**P5. Service choice.** Each opening reloads the service list and requires an explicit choice, even with
one service. No availability request is sent before it.
- The selector shows name and duration in the Services page's order, uses ids, and is disabled while the
  list loads. A list failure offers "Try again".
- An empty list says "No services have been added yet.", with a link to Services for the Owner.
- If the latest request gives the service 404: hide slots, clear the choice, reload the list and say "This
  service no longer exists." Prompt for another only if services remain. If that reload fails, "Try again"
  retries the list. A late 404 never clears a newer choice.
- A `shop-configuration` 500 keeps the choice, hides slots, explains that the configuration prevents
  calculation and offers "Try again".

### 6. Local time and DST
- The core **NodaTime** package is approved, including in `Domain`. No Npgsql or JSON plugins.
- `DateTimeZoneProviders.Tzdb` is the source for both shop-zone validation and scheduling.
  An unknown zone is a visible configuration error, never a fallback to UTC.
- Hours and closures apply **literally to the local clock**. An instant is open when its local time
  is inside a period and outside every closure. Skipped local times contribute no instants; repeated
  local times follow the rule on both occurrences.
- 24:00 is the next local date's boundary, not 24 elapsed hours after the start of the date.
- Duration, notice and capacity use elapsed time. The whole half-open repair interval must be open.
- Both valid occurrences of a repeated quarter hour are offered, sorted by instant.

A period can therefore split on a rollback night: 00:00–01:30 in Chicago becomes
00:00–01:30 and a second 01:00–01:30, and no repair may span the two.

Conversely, periods on the **same date** join when a clock jump skips the entire break between them,
because no closed instant separates them. With Chicago hours of 01:00–02:00 and 03:00–04:00, a
30-minute repair may start at 01:45 on the spring-change date, but not on an ordinary Sunday. Periods
on different dates never join, even when midnight is skipped.

### 7. Currency and prices
| Minimum | Maximum | Meaning |
|---|---|---|
| Empty | Empty | Price on request |
| 0 | 0 | Genuinely free |
| Equal, above 0 | Equal | Fixed price |
| Lower | Higher | Bounded range |

One-sided, reversed and negative ranges are rejected. Empty never means zero.

- An actual currency change is refused with 409 while any service has a price, including 0–0.
  Locale changes are independent.
- **Composite foreign key** `(tenant_id, price_currency)` → `shop_profiles (tenant_id, currency)`,
  with a unique index on the shop side and no update cascade. An unpriced service has no
  `price_currency`, so this key does not check it; a separate required key ties every service to its
  tenant. Keys include `tenant_id` because referential checks bypass RLS.
- The foreign key is raw SQL in the migration, because EF Core treats a referenced key as immutable.
  EF's pending-model check cannot see it, so integration tests must.
- A price write includes the currency the Owner saw. The server compares it with the shop's currency
  and binds the write to that verified value. A change during the save becomes an actionable 409.
- Amounts are `numeric(12,3)` and decimal strings on the API. The original string, the currency's
  precision and the storage bounds are validated before saving; nothing is rounded. Responses use
  the currency's display precision.
- Database checks require minimum, maximum and currency to be all present or all absent, with
  non-negative, ordered bounds.
- On create and update, both price fields must be sent: both null means price on request, and "0" to "0"
  means free. The currency the Owner saw is required with prices and left out without them. Service
  names are one line of at most 200 characters. The API takes only strict decimal strings;
  locale-aware price entry is the UI's job (Step 6).
- Supported currencies are a documented, dated list based on ISO 4217.
- Services are permanently deleted after confirmation. Nothing references them in M2. *(Since M4 they are archived and
  their price is cleared: ADR 0006.)*

### 8. Simultaneous edits and consistent reads
**Versions.** Integer versions on the profile (including capacity), the weekly schedule, each service
and each closure. Updates carry the version in the body; deletes use `?version=`.

| Situation | Response |
|---|---|
| Version missing or invalid | 400 |
| Stale version, existing resource in this shop | 409 `urn:snapfix:problem:stale-edit` |
| Deleted or out-of-tenant resource | 404; the UI keeps the draft visible for copying |
| Currency conflict | 409 with a distinct problem type (§9) |

**Weekly schedule.** Every shop has a header row holding the version: existing shops, new shops, and
shops with an empty week. A save validates the whole week, then in one Read Committed transaction:
1. `UPDATE` the header, incrementing the version where it equals the one seen;
2. zero rows updated: look for the current shop's header. If it exists with a different version,
   return 409 `stale-edit`; if it is missing, return 500 `shop-configuration`;
3. otherwise replace all periods and commit.

Step 1 locks the header. A competing save waits, re-evaluates its condition after the first commits,
and gets 409. If the first rolls back, the second succeeds. A failed save rolls back both the
version and the periods.

**Reads.** One read-only **Repeatable Read** transaction per tenant GET. A transaction alone is not
enough: PostgreSQL's default, Read Committed, gives each statement its own snapshot, so a response
could combine old periods with a new version and defeat the stale check. This corrects ADR 0002.

**Recovery from a stale week**
- The draft is kept together with the **exact data and version it was based on**. A background
  refetch must never advance the draft's version. A stale 409 is never retried automatically.
- The UI compares original, latest and draft per weekday, using sorted opening and closing times.

| Weekday | Result |
|---|---|
| Unchanged everywhere | Keep |
| Only latest changed | Latest |
| Only draft changed | Draft |
| Both changed to the same times | Keep |
| Both changed differently | The Owner must choose; nothing is preselected |

- Saving is always explicit, and the server validates the complete week again.
- After review, the comparison baseline and its version **advance together** to the reviewed latest
  data. Otherwise, an accepted change from another tab would look like the Owner's own edit in a
  second conflict.
- If a response was lost and the latest schedule equals the draft, the UI says "Your changes are
  already reflected in the saved schedule."
- Profile, service and closure edits use a simpler side-by-side recovery.
- Accepted for M2: versions do not prevent duplicate creation.

### Migration and preflight
- Schedule headers for existing shops are inserted **before** RLS is enabled on that table. With RLS
  forced and no tenant set, the insert would be rejected.
- Before currency or time-zone validation is tightened, a read-only **preflight** must pass. It
  enumerates the expected tenants from `tenants` (a platform table without RLS, including inactive
  shops), then checks each profile under its own transaction-local tenant context.
- It reports the expected and inspected counts, missing profiles and invalid values, and fails if
  any differ. An empty RLS-filtered query cannot establish that the checks passed.
- **Confirmed fresh database:** before any migration runs, the preflight reads the PostgreSQL catalog
  (which RLS does not filter). The database is fresh only if neither `__ef_migrations_history` nor
  `tenants` exists. This does not depend on any row count. If either table exists and no tenants are
  found, the result is **inconclusive** and the preflight fails.
- Every new tenant-owned table implements `ITenantOwned` and calls `EnableTenantRls`.

## 9. Further approved details
| # | Detail |
|---|---|
| A | Routes: `GET/PUT /api/shop`, `GET/PUT /api/shop/hours`; `GET/POST /api/shop/services` and `/closures`, with `PUT/DELETE` on `/{id}` |
| B | Every shop starts with capacity 1 and, if it has no hours, an empty week. This invents no opening hours |
| C | M2 product limits: 100 benches, 1,440-minute services, 200-character closure reasons. 1,440 minutes is a deliberate cap, even on a 25-hour local date |
| D | Two currency problem types, because they need different recovery: `urn:snapfix:problem:currency-in-use` (change blocked by prices) and `urn:snapfix:problem:currency-changed` (a price write saw another currency) |
| E | Check order within an authenticated, authorized request: 400 input, 404 resource, 409 stale, 409 currency. Anonymous and Staff writes get 401 and 403 first (§2) |
| F | A missing schedule header, or an invalid **stored** zone that prevents availability calculation, is a logged 500 ProblemDetails of type `urn:snapfix:problem:shop-configuration`. An invalid zone **supplied** by the Owner is a 400. Reading and updating the profile still work with an invalid stored zone, so the Owner can correct it |
| G | A preflight that finds zero tenants is inconclusive unless the database is confirmed fresh, as defined above |
| H | Changing the shop's time zone is allowed. Before saving, the UI warns that weekly hours keep their wall-clock times, closures keep their local dates and times, and availability is recalculated in the new zone |

## Milestone 4 obligations
Requirements and decisions that M4 must address before appointments can be confirmed. Answered in
[ADR 0006](0006-assistant-proposals-and-appointments.md), section 6. Closures stay **Owner-only for M4** (obligation 10):

1. **Revalidate capacity transactionally** when staff confirm, and **prevent double booking** under
   concurrent confirmations (requirement).
2. Revalidate the slot at booking time, including notice, hours and closures (requirement).
3. Define slot identity. Slots are calculated and have no database id.
4. Decide whether notice should count opening hours.
5. Decide how to flag appointments affected by changes to hours, closures, capacity or time zone.
6. Decide what a booked appointment keeps if time-zone rules later change: its instant or local time.
7. Archive services before appointments reference them (requirement).
8. Snapshot price and currency in historical records (requirement).
9. The AI gives **no numeric quote** for an unpriced service (requirement).
10. Revisit Staff emergency closures when customer appointment requests arrive.

Also recorded: settle **tax presentation** before any customer-facing price (M4 or M5), and verify
**role-change propagation** through the auth cookie when user management arrives.

**Milestone 7 obligations:**
- Automated deployments must run the preflight before migrations and stop when it fails or is
  inconclusive.
- Plan for mixed versions: after the weekly-hours migration, an older app version could create a shop
  without a schedule header. Accepted for M2, because shops are created only in development and tests.

## Acceptance tests
Run as their features are built. The authorization and tenant guard tests must also be shown to catch
a removed protection. DST cases use 2026 dates because those rules are settled history. Counts are
for 30-minute services, with no notice limit or bookings.

### Authorization and tenancy
- Every configuration write: Owner succeeds; Staff get 403 **with the data unchanged**; anonymous
  gets 401. Valid antiforgery tokens are sent where required.
- An Owner of Shop A cannot change Shop B's data.
- Staff can read; the read-only UI is tested with fixtures. The development seed stays as it is.
- Role guards cover endpoints: the guard tests catch a removed policy, classification or tenant
  filter, and `AllowAnonymous` added to a configuration write.
- RLS covers every tenant-owned table; cross-tenant references are rejected.
- Database checks reject each invalid single row: weekday, minute bounds, opening not before closing,
  and partial, negative or reversed prices.

### Generator
- 09:10–10:05, 20 minutes: first start 09:15, last 09:45.
- 09:00–12:00 and 13:00–17:00: 90 minutes may start at 10:30, not 10:45; five hours never fits.
- Friday closing 24:00, 30 minutes: 23:30 is allowed and 23:45 is not, even if Saturday opens 00:00.
- 09:00–17:00 with a 12:10–13:05 closure, 30 minutes: last start before it 11:30, first after 13:15,
  last of the day 16:30.
- Closures that split, trim, cover, miss and overlap; the first and last date of an all-day range;
  deleting one of two overlapping closures.
- Overlapping and touching periods rejected; 24:00 accepted only as an end.
- Notice just before, at and just after the cutoff; first and last horizon dates; two shops on
  different local dates at the same instant.
- Capacity: peak versus overlap count, touching bookings, capacity 1 and above, and more bookings
  than capacity.

| DST case | Hours | Expected |
|---|---|---|
| Chicago gap, 8 Mar | 01:00–04:00 | 7 starts: 01:00–01:45, then 03:00–03:30 |
| Chicago rollback, 1 Nov | 01:00–03:00 | 11 starts; 01:00–01:45 twice, sorted by instant |
| Chicago rollback | **01:30–03:00** | 6 starts; **second 01:00 unavailable** |
| Chicago rollback | 00:00–01:30 | 6 starts, including the second 01:00 |
| Chicago rollback | 01:15–01:45 | 2 starts: both 01:15 |
| London gap, 29 Mar | 01:30–04:00 | 7 starts from 02:00 |
| London rollback, 25 Oct | 00:00–03:00 | 15 starts |
| London rollback | **00:00–03:00, closed 01:00–01:30** | **9 starts, including the first 01:30** |
| Santiago, no midnight, 6 Sep | 00:00–03:00 | 7 starts from 01:00 |
| Santiago, repeated 23:00 hour, 4 Apr | 22:00–24:00 | 11 starts |
| Lord Howe half-hour gap, 4 Oct | 01:00–04:00 | 9 starts; 01:45, then 02:30 |
| Lord Howe half-hour rollback, 5 Apr | 01:00–03:00 | 9 starts; 01:30 and 01:45 twice |

Also: a skipped break joining same-date periods, paired with an ordinary Sunday where it does not; no
joining across a skipped midnight; exact instants across separated rollback windows; a repair and a
notice period crossing a transition; boundaries wholly inside a gap; and 24:00 on 23-hour and 25-hour
dates.

### Availability endpoint
- Default range, one date missing, invalid, reversed, 14 and 15 dates, and clipping at both ends.
- Unknown and other-shop services give the same 404; the closure reason is absent.
- Ambiguity flags: only the second 01:30 bookable (Chicago, 01:30–03:00, 90 minutes: start true, 03:00 end
  false); only the end ambiguous; both occurrences; one left by notice; a half-hour rollback; false on a
  spring change and an ordinary date. Swapped flags, and flags inferred from repeated slots, must fail.
- An invalid stored zone gives a logged 500, and the Owner can still correct it; an invalid supplied
  zone gives 400. The clock is read once.
- After a time-zone change, weekly hours and closures are unchanged and availability is recalculated
  in the new zone.

### Prices and currency
- Every row of the table in §7; each rejected range; JPY, USD and KWD precision; storage bounds;
  `"49,90"`, exponents and excess precision rejected; response precision.
- Currency change blocked while priced (including 0–0), allowed once cleared; locale change allowed.
- The foreign key exists in the migrated database.
- **Both commit orderings** of a currency change and a price save, in independent PostgreSQL
  transactions: exactly one succeeds and the other gets the actionable 409.
- Another shop can change currency successfully; every service has a tenant, priced or not.

### Versions and reads
- Update for every resource: missing, invalid and stale versions.
- Delete for services and closures only: missing, invalid and stale versions.
- Update and delete of a deleted or out-of-tenant service or closure: 404.
- Saving a week with an existing header at another version gives 409 `stale-edit`; with the current
  shop's header missing, it gives 500 `shop-configuration`.
- Two independent schedule saves: one wins; if the first rolls back, the second succeeds.
- A failed save leaves periods and version unchanged; first save from an empty week; header present
  for existing and new shops.
- Saving only changed periods still increments the header.
- A commit between a GET's statements does not change its response; a write in a tenant GET fails.

### Frontend (Vitest)
- Every row of the recovery table; the Owner must choose on a conflict; saving is explicit.
- **A second conflict after accepting a change from another tab**: original Monday 09:00–17:00; the
  other tab saves 10:00–17:00 and the Owner accepts it; the other tab then saves 11:00–17:00. Monday
  must count as changed only by the other tab.
- A refetch during editing does not advance the draft's version; a lost response shows the agreed
  text; a stale 409 is not retried.
- Side-by-side recovery; a service or closure deleted elsewhere keeps the draft visible for copying.
- The time-zone warning appears before saving; the bookings limitation is shown; ambiguous times show
  offsets.

### E2E (Playwright)
- The Owner configures hours and a service, then sees it in the availability view (the plan's
  demo). Tests that write use isolated data.

### Preflight
- Reports counts, a missing profile, an invalid zone and an invalid currency; fails if the tenant
  context is never set. Zero tenants passes only on a confirmed fresh database.

## Alternatives considered
| Alternative | Why not |
|---|---|
| Appointments or manual bench blocks in M2 | Brings M4 design forward or adds an unplanned feature |
| Staff edit closures | No audit trail until M6 |
| Per-shop spacing, notice and horizon | Unrequested settings; parameters allow it later |
| Restricting hours to multiples of 15 minutes | Cannot express a real 09:10 opening |
| Periods crossing midnight | Complicates weekday ownership, overlap and DST |
| First-occurrence or lenient DST mapping | The literal local-clock rule is the same for hours and closures |
| Database exclusion constraint for overlaps | Needs `btree_gist`; whole-week versioned saves suffice |
| Currency per service, or converting prices | No need; conversion would invent prices |
| Last save wins, edit locks, unreviewed merging | Silent loss, abandoned locks, unreviewed combinations |
| `xmin` or `If-Match` as the version | A week spans many rows; body versions fit lists and generated types |

## Consequences
- The hard logic is testable without a database, and M4 only supplies occupied intervals.
- In the M2 demo, capacity can be saved but has no visible effect on slots.
- Owners must enter closures about a month ahead to keep the horizon accurate.
- Zone-rule and currency-list updates arrive through releases.
- The foreign key and the transaction modes are outside EF's model, so their tests must be kept.
- The M2 code must not rely on an isolation level that has not been set explicitly.
