# Milestone 2: acceptance audit

Written 2026-12-03, against `main` at `a720e88` (#45) plus the closeout PR that adds this file. Criteria are
from `plan.md` §2 (M2) and ADR 0004, "Acceptance tests". Evidence is named tests. Most were matched to
criteria by name and by earlier review; the bodies marked † were read again for this audit.

**Result:** every criterion has evidence. One known wording defect and the limits listed below remain.

## Results

| Check | Local | CI |
|---|---|---|
| Build, format | Clean; 0 warnings | Passed on `a720e88` (run 47134034607) |
| Backend unit / integration (real PostgreSQL) | 165 / 358 passed | Passed |
| Lint, typecheck, generated-type drift | Clean | Passed |
| Vitest | 273 passed | Passed |
| Playwright | 9 passed: 5 existing, 4 new | 5 on `a720e88`; the 4 new ones run in the closeout PR |

Local: Windows, Node 24.22.3, .NET SDK 10.0.402, Docker 29.10.1.

## Plan (§2, M2)

| Criterion | Result | Evidence |
|---|---|---|
| Build: profile, weekly hours, closures, services, capacity, `GET /api/availability` | Pass | #31–#42, #44, #45 |
| Demo: the owner configures hours and services in the UI and sees correct slots | Pass | `configuration.spec.ts`; the owner also reviewed the preview on the demo stack |
| Unit: DST in two zones, closures, capacity, services longer than the open time | Pass | `SlotGeneratorDstTests` (Chicago, London, Santiago, Lord Howe), `SlotGeneratorTests`, `SlotGeneratorOracleTests` |
| Integration: configuration endpoints and RLS | Pass | `ShopUpdateTests`, `WeeklyHoursTests`, `ClosureTests`, `ServiceTests`, `ServiceCurrencyTests`, `RowLevelSecurityTests`, `DatabaseRoleTests` |
| E2E: configure a service, then see it in the availability view | Pass | `configuration.spec.ts` |

## ADR 0004: authorization and tenancy

| Criterion | Result | Evidence |
|---|---|---|
| Owner writes; Staff 403 and anonymous 401, with data unchanged | Pass | One test of each per resource; Staff also in `configuration.spec.ts` |
| An owner of shop A cannot change shop B | Pass | `An_owner_changes_only_their_own_shop…`, `…replaces_only_their_own_week…`, `Another_shops_closure…`, `Another_shops_service…` |
| Staff can read; read-only UI | Pass | `RoleTests`, Vitest per screen, `configuration.spec.ts`. The seed is unchanged |
| Guard tests catch a removed protection | Pass | Re-run for this audit; see "Mutation checks" |
| RLS on every tenant table; cross-tenant references rejected | Pass | `Every_tenant_owned_table_has_forced_row_level_security_and_a_policy`; `The_database_rejects_…_for_another_shop` |
| Database checks reject each invalid single row | Pass | `The_database_rejects_invalid_single_rows` (hours, closures, services) † |

## ADR 0004: generator

| Criterion | Result | Evidence |
|---|---|---|
| Grid, break, midnight and closure examples | Pass | `Starts_stay_on_quarter_hours…`, `A_repair_cannot_span_a_break`, `A_repair_cannot_cross_midnight…`, `A_closure_keeps_its_exact_boundaries…` |
| Closures split, trim, cover, miss, overlap; all-day ends; deleting one of two | Pass | `A_partial_closure_removes_only_its_own_time` †, `Overlapping_closures_act_as_a_union…`, `An_all_day_closure_includes…` |
| Overlapping and touching periods rejected; 24:00 only as an end | Pass | `ConfigurationTests`, `WeeklyHoursTests` |
| Notice, horizon, two shops on different dates | Pass | `Minimum_notice_is_inclusive`, `The_horizon_is_thirty…`, `Today_follows_the_shop_not_utc` † |
| Capacity: peak, touching, above capacity | Pass | `Capacity_counts_the_peak…` † and its neighbours |
| All 12 rows of the DST table | Pass | `Hours_follow_the_local_clock_literally` †, `A_closure_applies_to_both_occurrences…` † |
| Skipped break, skipped midnight, separated windows, transitions, gaps, 23- and 25-hour dates | Pass | The rest of `SlotGeneratorDstTests` |

## ADR 0004: availability endpoint

| Criterion | Result | Evidence |
|---|---|---|
| Ranges: default, one missing, invalid, reversed, 14 and 15 dates, clipping at both ends | Pass | `Without_dates…`, `Incomplete_reversed_too_long…` †, `Valid_ranges_are_inclusive_and_clipped…` † |
| Ambiguity flags, including the Chicago regression | Pass | `A_repeated_start_is_ambiguous…` †, `Each_end_of_a_slot_says…` † |
| Identical 404s; closure reason absent | Pass | `Unknown_and_other_shop_services…`, `The_internal_closure_reason_never_appears` †, `configuration.spec.ts` |
| Invalid stored zone: logged 500, correctable; invalid supplied zone 400; one clock read | Pass | `Faulty_stored_configuration…`, `An_owner_can_correct…`, `Invalid_values_give_400…`, `The_clock_is_read_exactly_once…` |
| Time-zone change keeps hours and closures | Pass | `After_a_time_zone_change…` † |

## ADR 0004: prices and currency

| Criterion | Result | Evidence |
|---|---|---|
| Price kinds, rejected ranges, precision, bounds, malformed text | Pass | `ServiceRulesTests` † |
| Currency change blocked while priced (including free), allowed once cleared; locale allowed | Pass | `A_currency_change_is_refused…`, `Other_profile_settings_stay_editable…` † |
| Foreign key exists in the migrated database | Pass | `The_currency_key_exists_validated_and_without_cascades` † |
| Both commit orderings: one succeeds, the other 409 | Pass | `A_price_save_waits…`, `A_currency_change_waits…`, `Of_a_simultaneous_price_save…` † |
| Another shop can change currency; every service has a tenant | Pass | `Another_shop_can_change_currency…`, `An_unpriced_service_still_needs_an_existing_tenant` |

## ADR 0004: versions and reads

| Criterion | Result | Evidence |
|---|---|---|
| Updates and deletes: missing, invalid and stale versions | Pass | `Invalid_versions…` †, `Missing_or_malformed…` †, `Editing_/Deleting_with_a_missing_or_invalid_version…` †, `Two_tabs_with_the_same_version…` per resource |
| Deleted or out-of-tenant: 404 | Pass | `Editing_or_deleting_…_deleted_elsewhere_gives_404`, `Another_shops_…` |
| Missing schedule header: 500, not stale | Pass | `A_missing_header_is_a_logged_configuration_error…` |
| Competing saves; rollback; failed save restores both | Pass | `A_save_that_waited…`, `Of_many_simultaneous_saves…`, `A_save_that_fails…` |
| First save from an empty week; header for old and new shops; periods-only save advances the version | Pass | `A_new_shop_has_an_empty_week…`, `Migrating_gives_every_existing_shop…`, `Saving_replaces_the_whole_week…` † |
| One snapshot per GET; a write in a GET fails | Pass | `TenantReadIsolationTests` † |

## ADR 0004: frontend, E2E and preflight

| Criterion | Result | Evidence |
|---|---|---|
| Recovery table; forced choice; explicit save; second conflict | Pass | `HoursPage.test.tsx`, "stale week" † |
| Refetch does not advance a draft; lost response text; stale 409 not retried | Pass | "background refetch" and "already reflected" tests on all four screens |
| Side-by-side recovery; draft kept when deleted elsewhere | Pass | `ProfilePage`, `ClosuresPage`, `ServicesPage` tests |
| Time-zone warning † ; bookings limitation; offsets on ambiguous times | Pass | `ProfilePage.test.tsx`, `AvailabilityPage.test.tsx` |
| Preview decisions P1–P5 | Pass | `AvailabilityPage.test.tsx` † (43 tests); 21 of 21 mutations caught in #45 |
| E2E with isolated data | Pass | `configuration.spec.ts`: each test has its own shop; see below |
| Preflight cases | Pass | `ProfileUpgradeTests` |

## Mutation checks run for this audit

Each change was made temporarily, caught, and restored.

| Removed or broken | Caught by |
|---|---|
| Policy on a service write | `Every_state_changing_endpoint_is_classified_and_protected` |
| Write classification | The same |
| `AllowAnonymous` added to a configuration write | Both `EndpointGuardTests` rules |
| Tenant filter on availability | `Every_endpoint_is_tenant_scoped_or_a_named_platform_endpoint` |
| RLS on `services` | `Every_tenant_owned_table_has_forced_row_level_security_and_a_policy` |
| Generator ignores closures | Playwright: owner journey |
| Staff may write hours | Playwright: staff |
| Times converted to the browser's zone | Playwright: owner journey |
| A 404 not reported as a deleted service | Playwright: deleted service |

## How the E2E data is isolated

- Each writing test inserts its own shop, owner and staff member, so the seeded shops are never changed and
  tests can run in parallel or again. The shop goes in by SQL, because no onboarding endpoint exists. It
  duplicates what `ShopProvisioner` creates, so a new required column must be added in both places.
- The insert goes only to the Compose project named by `COMPOSE_PROJECT_NAME`. There is no default, and
  `snapfix` is refused. The accounts exist only there, so a test cannot sign in to another stack.
- Verified: with the variable unset or `snapfix`, the four writing tests fail before touching Docker.

## Known limits

- **Defect, deferred:** the services advisory says "no times can be offered" on clock-change dates when some
  can. Reasoned from the code; not yet checked against the generator (handoff, "Follow-ups").
- **Not tested in a real browser:** offsets and repeated hours, because no clock change falls in the current
  horizon and the stack uses the real clock. Vitest and the API tests cover them.
- **Chromium only**, and no screen-reader test. Roles and names are asserted in Vitest.
- **Not upgraded:** the preserved `snapfix_pgdata` volume is not migrated. The preflight and migrations ran
  only on test and fresh databases.
- **Capacity** has no visible effect until M4, as agreed.
- Branch protection is still not enforceable on this repository plan (`milestone-1-handoff.md` §7).
- M4 and M7 obligations are in ADR 0004.
