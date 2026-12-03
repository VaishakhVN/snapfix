# SnapFix: session handoff (Milestone 2)

Written 2026-12-03. **Live state beats this file:** check Git, CI and open PRs first.
Earlier versions of this file (the 2026-11-25 pause) are in Git history. Milestone 1 evidence and the
working agreement: [`milestone-1-handoff.md`](milestone-1-handoff.md).

## Verified state

`main` at **`49e3be3`** (#41). CI run 47061960815: backend, frontend and E2E passed.

| Step | Content | PRs |
|---|---|---|
| 0 | [ADR 0004](adr/0004-shop-configuration-and-availability.md), accepted: the source of truth for M2 | #30 |
| 1 | `ManageShopConfiguration` policy and endpoint guards | #31 |
| 2 | Pure slot generator (NodaTime) | #32 |
| 3 | Editable profile, versions, read isolation, preflight | #33, #36 |
| 4 | Weekly hours, closures, services and prices | #34, #35, #37 |
| 5 | `GET /api/availability` | #38 |
| 6 | UI: profile, weekly hours, closures | #39, #40, #41 |

## Remaining Milestone 2 work

1. **Step 6, services and pricing screen:** PR #42, open for the owner's review.
2. **Step 6, availability screen:** not started. Show server-provided shop-local times, with offsets where
   the clock is ambiguous, and say that bookings are not accounted for.
3. **Step 7:** committed Playwright tests for the configuration screens (configure a service, then see it in
   the availability view; isolated data), then the M2 acceptance audit.

## Follow-ups

- **OpenAPI schema for closure minutes:** `startMinute` and `endMinute` should be number or null. The
  contract also says string, but the server sends and accepts only numbers. The client narrows the type
  in `web/src/api/client.ts`; remove that once the contract is right.
- **Keyboard focus:** move it predictably when a delete confirmation opens and closes (closures, services).
- The closures form keeps an error message after its field is corrected. The services form does not.
- No warning when leaving a page with unsaved changes.

## Rules to keep

- **Leave the Docker volume `snapfix_pgdata` as it is:** it is not migrated. Run the preflight before any
  upgrade (README). For demos use `docker compose -p snapfix-demo`, which has its own volume.
- Focused PRs. Merge only with the owner's approval and three green checks on the final commit, then verify
  `main`. Dependabot PRs (#18, #26–#29) are separate.
- Show that guard tests catch a removed protection. Report what was not verified.
- M4 and M7 obligations are listed in ADR 0004.

## To resume

> Continue SnapFix Milestone 2. Read `CLAUDE.md`, `docs/session-handoff.md` and
> `docs/adr/0004-shop-configuration-and-availability.md`, then compare them with the live Git, CI and PR
> state before doing anything.
