# SnapFix: session handoff (Milestone 2 complete)

Written 2026-12-03. **Live state beats this file:** check Git, CI and open PRs first.
Earlier versions of this file (the 2026-11-25 pause) are in Git history. Milestone 1 evidence and the
working agreement: [`milestone-1-handoff.md`](milestone-1-handoff.md).

## Verified state

`main` at **`babcba7`** (#46, E2E tests and audit). CI run 47138377765: backend, frontend and E2E passed. The PR
that changed this line is documentation only.

| Step | Content | PRs |
|---|---|---|
| 0 | [ADR 0004](adr/0004-shop-configuration-and-availability.md), accepted: the source of truth for M2 | #30 |
| 1 | `ManageShopConfiguration` policy and endpoint guards | #31 |
| 2 | Pure slot generator (NodaTime) | #32 |
| 3 | Editable profile, versions, read isolation, preflight | #33, #36 |
| 4 | Weekly hours, closures, services and prices | #34, #35, #37 |
| 5 | `GET /api/availability` | #38 |
| 6 | UI: profile, weekly hours, closures, services, availability preview | #39–#42, #44, #45 |
| 7 | E2E tests with isolated data; [acceptance audit](milestone-2-audit.md) | #46 |

## Remaining Milestone 2 work

None. The follow-ups below were set aside. Milestone 3 is in design: its scope was approved on 2026-12-03 and
ADR 0005 is under review. No M3 code exists.

## Follow-ups

- **Services advisory on clock-change dates:** `hoursAdvisory` in
  `web/src/features/services/serviceDraft.ts` says "no times can be offered" when a service is longer than
  every weekly period. That looks false where a clock change lengthens open time: Chicago, 1 November
  2026, hours 01:00–03:00, 150 minutes. Verify that example against the slot engine before changing the
  wording. Keep the fix outside the preview slice.
- **OpenAPI schema for closure minutes:** `startMinute` and `endMinute` should be number or null. The
  contract also says string, but the server sends and accepts only numbers. The client narrows the type
  in `web/src/api/client.ts`; remove that once the contract is right.
- **Keyboard focus:** move it predictably when a delete confirmation opens and closes (closures, services).
- The closures form keeps an error message after its field is corrected. The services form does not.
- No warning when leaving a page with unsaved changes.

## Rules to keep

- **Leave the Docker volume `snapfix_pgdata` as it is:** it is not migrated. Run the preflight before any
  upgrade (README). For demos use `docker compose -p snapfix-demo`, and for E2E
  `COMPOSE_PROJECT_NAME=snapfix-e2e` (README). Each has its own volume.
- Focused PRs. Merge only with the owner's approval and three green checks on the final commit, then verify
  `main`. Dependabot PRs (#18, #26–#29) are separate.
- Show that guard tests catch a removed protection. Report what was not verified.
- M4 and M7 obligations are listed in ADR 0004.

## To resume

> SnapFix Milestone 2 is complete. Read `CLAUDE.md`, `docs/session-handoff.md`, `docs/milestone-2-audit.md`
> and `docs/adr/0004-shop-configuration-and-availability.md`, then compare them with the live Git, CI and PR
> state before doing anything. Do not start Milestone 3 until I approve.
