# SnapFix: session handoff (Milestone 3 in progress)

Written 2026-12-03. **Live state beats this file:** check Git, CI and open PRs first.
Earlier versions of this file (the 2026-11-25 pause) are in Git history. Milestone 1 evidence and the
working agreement: [`milestone-1-handoff.md`](milestone-1-handoff.md).

## Verified state

The last code merge is **`6f8cd5f`** (#51, inbound messages). Its CI run 47186540812 passed on its first attempt: backend (230 unit,
444 integration), frontend (273 Vitest) and E2E (9 Playwright).

Before its merge, E2E on #49 hit its 15-minute limit while downloading Playwright's system packages, and passed
unchanged on a rerun. If that recurs, cache or preinstall them in a separate CI PR.

## Milestone 3

Scope and design are approved: [ADR 0005](adr/0005-conversations-jobs-and-photos.md) is the source of truth.
**Each PR needs the owner's approval to start and to merge.**

| PR | Content | Status |
|---|---|---|
| 1 | ADR 0005 | Merged (#48) |
| 2 | Job runner, D3 architecture test | Merged (#49) |
| 3 | Inbound messages, routing, opt-out records | Merged (#51) |
| 4 | Photos and Azurite | In review; see the open PRs |
| 5 | Inbox API, outbound delivery, simulated channel | Not started |
| 6 | Staff inbox UI | Not started |
| 7 | Customer Simulator UI | Not started |
| 8 | E2E tests and acceptance audit | Not started |

PR 4 adds the first job handler (photo cleanup) and the photo link route. Its memory measurement lowered both photo limits
from two to one (ADR 0005, section 7). Its migration is `MessagePhotos`.

Not verified by PR 4: photos from a real phone, the Azurite image's own vulnerabilities, deployed storage (M7), and memory
through the real upload route (PR 5).

`tests/SnapFix.PhotoMemory` (the measurement's host) is outside the solution, CI and the images, so nothing checks that it
still compiles. Build it by hand before relying on it, and first of all for PR 5's measurement.

Not covered by PR 2's tests: a real process receiving a shutdown signal.

Nothing calls `IngestInboundMessage` in a running API until PR 5.

Carried forward; ADR 0005 has the details:

| When | What |
|---|---|
| PR 5 | Unique delivery key; token check just before hand-over; channel timeout; process kill around the delivery; order of simultaneous replies. Simulator route outside `TenantUnitOfWorkFilter`, as a guarded exception; 404 and 401; opt-out applied to replies. Upload route: `LimitPhotoRequests()`, antiforgery checked before the body is read, no ordinary form binding; repeat the memory measurement through it |
| M7 | Job cleanup, alerts, resolving a job by hand, health of a stuck runner. Managed identity, a provisioned container and https links for storage; a vulnerability check of the Azurite image (deferred from PR 4); dead-lettered photo cleanups |
| Before production | Enforce `tenants.is_active` everywhere together |
| M8 | Erasure, including job rows, with an audited way around the append-only trigger on `consent_events` |

## Milestone 2 (complete)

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

Nothing remains. The follow-ups below were set aside and are not part of Milestone 3.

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

- **Leave the Docker volumes `snapfix_pgdata` and `snapfix-demo_pgdata` as they are.** `snapfix_pgdata` is not
  migrated, and neither is migrated for Milestone 3 without the owner's approval. Run the preflight before any
  upgrade (README). For M3 demos use a new Compose project, and for E2E `COMPOSE_PROJECT_NAME=snapfix-e2e`.
- Focused PRs. Merge only with the owner's approval and three green checks on the final commit, then verify
  `main`. Dependabot PRs (#18, #26–#29) are separate.
- Show that guard tests catch a removed protection. Report what was not verified.
- Later obligations are listed in ADR 0004 (M4, M7) and ADR 0005 (M4, M7, M8).

## To resume

> SnapFix Milestone 3 is in progress. Read `CLAUDE.md`, `docs/session-handoff.md` and
> `docs/adr/0005-conversations-jobs-and-photos.md`, then compare them with the live Git, CI, PR and Docker state
> and report any differences. The handoff's baseline is `6f8cd5f`; `main` may be ahead of it. Do not start or merge a
> PR until I approve it. Preserve the Docker volumes `snapfix_pgdata` and `snapfix-demo_pgdata`.
