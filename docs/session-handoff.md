# SnapFix: session handoff (Milestone 2)

Written 2026-12-03. **Live state beats this file:** check Git, CI and open PRs first.
Earlier versions of this file (the 2026-11-25 pause) are in Git history. Milestone 1 evidence and the
working agreement: [`milestone-1-handoff.md`](milestone-1-handoff.md).

## Verified state

`main` at **`4e976ee`** (#42, services and pricing). CI run 47115103937: backend, frontend and E2E passed.

| Step | Content | PRs |
|---|---|---|
| 0 | [ADR 0004](adr/0004-shop-configuration-and-availability.md), accepted: the source of truth for M2 | #30 |
| 1 | `ManageShopConfiguration` policy and endpoint guards | #31 |
| 2 | Pure slot generator (NodaTime) | #32 |
| 3 | Editable profile, versions, read isolation, preflight | #33, #36 |
| 4 | Weekly hours, closures, services and prices | #34, #35, #37 |
| 5 | `GET /api/availability` | #38 |
| 6 | UI: profile, weekly hours, closures, services and pricing | #39, #40, #41, #42 |

## Remaining Milestone 2 work

1. **Next: Step 6, availability preview** (the last UI slice), in two PRs. The design is agreed: ADR 0004 §5,
   P1–P5. PR 1 adds the API's ambiguity flags and records the decisions. PR 2 is the screen, not started.
2. **Step 7:** committed Playwright tests for the configuration screens (configure a service, then see it in
   the availability view; isolated data), then the M2 acceptance audit.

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
  upgrade (README). For demos use `docker compose -p snapfix-demo`, which has its own volume.
- Focused PRs. Merge only with the owner's approval and three green checks on the final commit, then verify
  `main`. Dependabot PRs (#18, #26–#29) are separate.
- Show that guard tests catch a removed protection. Report what was not verified.
- M4 and M7 obligations are listed in ADR 0004.

## To resume

> Continue SnapFix Milestone 2. Read `CLAUDE.md`, `docs/session-handoff.md` and
> `docs/adr/0004-shop-configuration-and-availability.md`, then compare them with the live Git, CI and PR
> state before doing anything.
