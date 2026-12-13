# SnapFix: session handoff (M7 closed; M8 in review; M6 pilot readiness open)

Written 2026-12-10, after M6 Part B PR 12 and #86 were merged; M7 closed the same day. **Live state beats this file:** check Git, CI and open PRs
first. Part B's PR-by-PR history, with each review's findings, is in the PRs and in this file's Git history (at
`edc29ea`). Working agreement: [`milestone-1-handoff.md`](milestone-1-handoff.md) §11. Roadmap: [plan section 7](plan.md)
(deviation D12).

## Operating constraints
- **$0 recurring provider or hosting cost.** Live AI and every live provider stay off. Credentials, data sharing, live calls
  and spending each need the owner's separate approval.
- **Preserve the Docker volumes `snapfix_pgdata`, `snapfix-demo_pgdata` and `snapfix-e2e_pgdata`.** Migrate none without
  approval. Never run a bare `docker compose down -v`. For E2E use `COMPOSE_PROJECT_NAME=snapfix-e2e`; destructive tests
  use disposable projects and volumes. Stop the E2E stack with `docker compose down`, never with `-v`.
  - *Incident, 2026-12-10:* M7 E2E runs used `down -v` and removed `snapfix-e2e_pgdata` and `snapfix-e2e_photos`. A
    read-only check the same day found `snapfix_pgdata` (created 2026-10-20) and `snapfix-demo_pgdata` (2026-12-03)
    intact, and both E2E volumes recreated at 21:50Z. Docker's event log no longer reached back that far, so creation
    dates are the only evidence. No `blobdata` volume exists; whether one existed before is unknown. Accepted by the owner,
    2026-12-10; no further investigation. The preservation rule applies strictly.
- **Preserve the parked local commits `7d18b60` on `m5-pr7-live-smoke` and `c9e3878` on `m6-handoff`.** Never pushed.
  Do not merge or publish them.
- Never change the owner's own firewall or network settings.
- Focused PRs. Merge only with the owner's approval and every check green on the final head, then verify `main`. Report
  any unresolved safety gap before a merge, even when the PR improves on `main`. The `main` ruleset requires six checks,
  Backup and restore and Upgrade included ([`github-settings.md`](github-settings.md)). Dependabot PRs stay separate.

## M5: real AI provider: offline work complete, live acceptance deferred (open)
PRs 1–6 are merged; the last is #68 (`b86ea02`). The Anthropic adapter and evaluation harness work offline only. The live smoke
test (PR 7) was cancelled before any provider request. It is parked unbuilt and unrun at `7d18b60` on `m5-pr7-live-smoke`. M5
stays open until a live evaluation is separately approved.

## M6: in-store counter intake, shop-hosted

**Status, 2026-12-10: the planned implementation is complete; the pilot is not ready.** Part A and Part B PRs 1–12 are
merged, and `main` CI passed on `da06e01`. That covers the code only. A real shop may rely on SnapFix once the
[pilot readiness checklist](#pilot-readiness-checklist) is done, and two of its decisions (tax presentation and
retention) can still add M6 work.

Design: ADR [0013](adr/0013-counter-channel.md) (counter), [0014](adr/0014-production-run-mode.md) (production mode),
[0015](adr/0015-backup-and-restore.md) (backups), [0016](adr/0016-https-on-the-shop-network.md) (HTTPS),
[0017](adr/0017-safe-upgrades.md) (upgrades), [0018](adr/0018-owner-recovery-and-session-revocation.md) (owner recovery),
[0019](adr/0019-owner-managed-accounts.md) (accounts), [0020](adr/0020-minimum-job-operations.md) (job operations),
[0021](adr/0021-shop-activation-and-list-limits.md) (shop activation, list limits),
[0022](adr/0022-photos-as-files-served-by-the-api.md) (photo store), [0023](adr/0023-sign-in-keys-and-sign-in-limits.md)
(sign-in keys and limits).

| PR | Content | Merged as |
|---|---|---|
| A1 | Counter backend ([#69](https://github.com/VaishakhVN/snapfix/pull/69)) | `187c301` |
| A2 | Counter tablet UI and the two-customer E2E story ([#70](https://github.com/VaishakhVN/snapfix/pull/70)) | `38d5b5c` |
| B1 | Production run mode, account setup, pre-pilot review record ([#71](https://github.com/VaishakhVN/snapfix/pull/71)) | `31eb364` |
| B2 | Encrypted backups and a tested restore ([#74](https://github.com/VaishakhVN/snapfix/pull/74)) | `822f79a` |
| B3 | HTTPS on the shop's network ([#76](https://github.com/VaishakhVN/snapfix/pull/76)) | `5b7b99b` |
| B4 | Safe upgrades ([#80](https://github.com/VaishakhVN/snapfix/pull/80)) | `e790c34` |
| B5 | Owner password recovery, immediate session revocation ([#81](https://github.com/VaishakhVN/snapfix/pull/81)) | `e82b9e7` |
| B6 | Owner-managed staff and device accounts ([#82](https://github.com/VaishakhVN/snapfix/pull/82)) | `05a4036` |
| B7 | Minimum job operations ([#85](https://github.com/VaishakhVN/snapfix/pull/85)) | `6b31a4c` |
| B8 | Shop activation and list limits ([#88](https://github.com/VaishakhVN/snapfix/pull/88)) | `780be4e` |
| B9 | No stale turns after a reactivation ([#91](https://github.com/VaishakhVN/snapfix/pull/91)) | `6713c65` |
| B10 | Photos as files served by the API ([#93](https://github.com/VaishakhVN/snapfix/pull/93)) | `7b56840` |
| B11 | Sign-in keys encrypted at rest; sign-in limits per account and installation ([#95](https://github.com/VaishakhVN/snapfix/pull/95)) | `8f2a3e9` |
| B12 | Upgrades check health themselves; a refusal leaves the database's container alone ([#102](https://github.com/VaishakhVN/snapfix/pull/102)) | `bd114d5` |
| Test | The Upgrade check proves the API's refusals without trusting `up --wait`, the cause of its intermittent failure ([#86](https://github.com/VaishakhVN/snapfix/pull/86)) | `da06e01` |
| Build | Advisory GHSA-47j5-f64q-w7xc: packages to 10.0.16 ([#99](https://github.com/VaishakhVN/snapfix/pull/99)); the NuGet audit off for the upgrade test's frozen Azurite-release fixture only ([#103](https://github.com/VaishakhVN/snapfix/pull/103)) | `9cfb0cf`, `9f33305` |

### Pilot readiness checklist
Nothing here is done yet. Items marked **Now** can be done without the pilot shop. The others need its computer, devices
or network.

**A. Owner decisions** (all **Now**)
- [ ] **A qualified review of all hazard wording** (ADR 0006, ADR 0013), including the [pre-pilot review](pre-pilot-review.md)'s
  items 1–3:
  - the customer-facing safety questions;
  - the "automated assistant" handoff text;
  - "Battery drains fast" being handed to staff.

  It needs a qualified reviewer, not the shop. Until it is done, `Counter:HazardWordingReviewed` stays unset and the counter
  cannot start outside Development and Testing.
- [ ] **Tax presentation of estimates** on the tablet, for the pilot's country. *Can add M6 work.*
- [ ] **Retention, export and erasure**: are they required before go-live in the pilot's country? If so, they are built in
  M6; otherwise in M8+. *Can add M6 work.*
- [ ] **Photo encryption at rest** (ADR 0022): is the required full-disk encryption enough?

**B. Deployment on the shop's own hardware**
- [ ] Full-disk encryption on the shop computer before installing (README). Checking that the chosen computer supports
  Device encryption or BitLocker is **Now**.
- [ ] The shop's CA on its actual tablets, phones and browsers, with the fingerprint check, and a note of which of them
  enforce the CA's name constraints (ADR 0016). A rehearsal on the owner's own devices of the same kinds is **Now**.
- [ ] `scripts/https/windows-firewall.ps1 -Apply`, run by the owner as administrator on the shop's Private network. So far
  it has run only in check mode and with `-WhatIf`. Then check that another network is refused and that Docker workloads
  still work.
- [ ] The router: a local DNS entry for `snapfix.home.arpa`, and a DHCP reservation.
- [ ] The client address SnapFix sees on the shop's computer and network (ADR 0016, ADR 0023).
- [ ] The **restore drill**, recorded by the owner (README "Backups"). A rehearsal in a disposable project is **Now**.
- [ ] The **upgrade drill**: one upgrade, one deliberate failure and one rollback, recorded (ADR 0017). A rehearsal in a
  disposable project is **Now**.
- [ ] The off-site copy (rotating disks) as the shop's routine, with `.env.production` kept apart from the backups.

**C. Deferred or accepted, not blocking the pilot**
- **Live AI:** the M5 criteria (plan section 7). Before it is enabled, revisit B9's in-flight model-call window and the
  model audit's retention (ADR 0009). Spending stays 0.
- **Upgrades** (ADR 0017):
  - full downgrade protection waits for numbered releases;
  - bash needs `flock`;
  - superuser database access is not kept out during maintenance;
  - a same-version run costs a minute or two of downtime;
  - `before-upgrade-<time>` images are removed by hand;
  - a refusal at the preparation stage (preflight, `backup check`, the sign-in key certificate) briefly recreates the API
    with the previous version's images (deferred by the owner, 2026-12-10).
- **Backups** (ADR 0015): restoring a backup made by an older *release* is untested until a second release exists.
- **Sign-in** (ADR 0023): using up the installation's 60 attempts a minute can block every sign-in for up to a minute,
  repeatedly.
- **Accounts** (ADR 0019):
  - an owner can learn that an email is in use somewhere in SnapFix, never where;
  - `account-*` log lines are not proof of a committed change;
  - staff and devices are disabled, never deleted or re-roled;
  - `admin add-staff` does not force a password change.
- **Photos** (ADR 0022): Azurite photos are not migrated. Keep the older-backup recovery path and the `blobdata` volumes.
  The counter takes no photos yet: decide counter photo intake and HEIC before it does.
- **Dependabot:**
  - [#73](https://github.com/VaishakhVN/snapfix/pull/73) stays separate.
  - [#97](https://github.com/VaishakhVN/snapfix/pull/97) moves the backup tool to the PostgreSQL 19 client while the server
    stays on 17. A newer `pg_dump`'s output is not guaranteed to load into an older server, so #97 waits for a plan to
    upgrade the database's major version.
  - The other Dependabot PRs each wait for the owner's approval.

## M7: check-in and work orders (closed)

**Status, 2026-12-10: closed.** All M7 PRs are merged, and `main` CI and CodeQL passed on `3553e9d`. Design: ADR
[0024](adr/0024-check-in-and-work-orders.md); closures: ADR [0006](adr/0006-assistant-proposals-and-appointments.md)
decision 10.

**Owner decisions:** at check-in, a work order links every photo in the same shop and conversation. The work-order page
says staff did not review each photo individually. There is no check-in time window. Intake acceptance and stale-revision
protection are unchanged (ADR 0024 decision 7).

| PR | Content | Merged as |
|---|---|---|
| Docs | Final M6 handoff with M7's state ([#110](https://github.com/VaishakhVN/snapfix/pull/110)) | `1e2c25d` |
| 1 | Check-in makes a work order, migration `WorkOrders` ([#105](https://github.com/VaishakhVN/snapfix/pull/105)), with the concurrency and photo-linking tests of [#108](https://github.com/VaishakhVN/snapfix/pull/108) | `a212d7c` |
| 2 | Work-order screens and the check-in button ([#106](https://github.com/VaishakhVN/snapfix/pull/106)) | `33b2e3c` |
| 3 | Counter request to work order, one Playwright spec ([#107](https://github.com/VaishakhVN/snapfix/pull/107)) | `7333c5a` |
| 4 | Closure changes owner-only and audited, migration `ClosureChanges` ([#109](https://github.com/VaishakhVN/snapfix/pull/109)) | `3553e9d` |

**Verification.** Each PR was merged at a head that passed every check (the six required ones, plus CodeQL and Analyze),
up to date with `main`; `main`'s CI and CodeQL passed after each merge. Each squash merge left `main` with exactly the
tested tree.
- Mutation checks (#108): removing the conversation lock fails both concurrency tests; removing the other-conversation
  photo filter is caught. Cross-shop isolation is tested, not mutation-checked.
- #109's lock order (schedule header `FOR SHARE`, then the closure row) was read from the code, not tested under
  concurrency.

**Migrations.** `WorkOrders` (`20261210205701`) reached `main` before `ClosureChanges` (`20261210213038`), as
`DatabaseVersionGate` requires: a database's migrations must be exactly the first ones of the version it runs. The two were
generated independently, so before merging #109, `ClosureChanges`' Designer target model was rebuilt to equal the combined
snapshot (it lacked the work-order tables). The model has no pending changes, and
`DatabaseVersionGateTests.A_database_one_version_behind_is_current_once_migrated` migrates a database at `WorkOrders` to
the latest and finds it current. CI's Upgrade check passed on the combined chain.

**Photos and retention (for M8+).** A work order links existing `message_photos` rows (`ON DELETE RESTRICT`) and shows them
through the conversation's photo route; it never builds a path. The clean-up job deletes a file only when no
`message_photos` row exists, and nothing deletes those rows, so M7 changes neither clean-up nor retention. Whatever
retention, export or erasure is built later must decide what happens to a photo linked to a work order:
- the restriction refuses deleting such a `message_photos` row, so erasure must remove or anonymise the
  `work_order_photos` link first, deliberately and audited;
- the file must go only through the clean-up job, after its row is gone;
- an export of a customer's data should include the work orders and their linked photos.

## M8: repair lifecycle and technicians (in review)

**Status, 2026-12-12: built and verified; four stacked PRs are open, none merged.** Design: ADR
[0025](adr/0025-repair-lifecycle-and-technicians.md). Roadmap: [roadmap.md](roadmap.md).

| Branch | PR | Content | Base |
|---|---|---|---|
| `m8-design-and-roadmap` (`1a29f71`) | [#112](https://github.com/VaishakhVN/snapfix/pull/112) | ADR 0025 and the roadmap | `main` |
| `m8-pr1-lifecycle-backend` (`ed8649b`, `48e9d58`, `ab9d099`) | [#113](https://github.com/VaishakhVN/snapfix/pull/113) | Lifecycle, assignment, notes, collection and closure; migration `WorkOrderLifecycle`; OpenAPI snapshot | `m8-design-and-roadmap` |
| `m8-pr2-web-lifecycle` (`83354c6`) | [#114](https://github.com/VaishakhVN/snapfix/pull/114) | Work-order screens, the lifecycle Playwright story, this handoff | `m8-pr1-lifecycle-backend` |
| `m9-proposal` (`733fa63`) | [#115](https://github.com/VaishakhVN/snapfix/pull/115) | The M9 proposal; not implemented | `m8-design-and-roadmap` |

**Verification, 2026-12-12.**
- Backend: `dotnet build SnapFix.slnx` with warnings as errors, 0 warnings. Unit tests 571 of 571. Integration 900 passed,
  1 skipped, 0 failed. `dotnet format --verify-no-changes` is clean.
- Web: lint and typecheck are clean; `npm test` passes 454 tests.
- E2E: the full Playwright suite against the `snapfix-e2e` stack: 31 passed, 0 failed, on 2026-12-12. The lifecycle story is in
  `work-order.spec.ts`: intake, assignment, diagnosis, repair, collection and closure, with a colleague refused.

**Decision open before any merge (owner).** Any staff account can assign itself. `AssignAsync` ignores the owner flag,
so a staff member can make themselves the technician and then write diagnosis and repair notes. ADR 0025 decision 6
makes assignment open to all staff; its consequence (a) says an unassigned staff member cannot diagnose or repair. The
owner chooses between owners-only assignment and amending consequence (a). No test covers the gap yet. M8 PR 1 is not
merged until this is decided.

**Known limits.**
- Notes and collector names are personal data. Retention and erasure are open (ADR 0025).
- The append-only tables' TRUNCATE clause is checked structurally (`pg_trigger`), because the application role has no
  TRUNCATE grant, so a refusal test cannot show it.
- `WorkOrderLifecycle` (`20261213004515`) follows `ClosureChanges` in timestamp order, as `DatabaseVersionGate` requires.
  Its Down drops the tables before the trigger functions they use (fixed in `48e9d58`).
- Existing work orders get their check-in event on upgrade. `ProfileUpgradeTests` covers this with a legacy row.
- Docs conflict, not resolved here: `README.md` (line 560) tears the E2E stack down with `down -v`, but CLAUDE.md forbids
  `-v` there. This work follows CLAUDE.md. The owner should align the README.

**M9.** Proposed on branch `m9-proposal` ([#115](https://github.com/VaishakhVN/snapfix/pull/115)), not on this branch:
`docs/m9-estimates-and-approval.md`. Nothing is implemented. Section 11 lists eight decisions the owner makes first.

## Remaining roadmap (plan section 7)
| Milestone | State | What remains |
|---|---|---|
| M1–M4 | Closed | |
| M5, real AI provider | Offline work complete; live acceptance deferred | A live evaluation against a real model. It needs spending, which the $0 constraint rules out until the owner decides otherwise |
| M6, in-store counter intake | Implementation complete; pilot not ready | The checklist above |
| M7, check-in → work order | Closed | |
| Hosted deployment | Optional, not numbered | It has a recurring cost, so it waits for the owner |
| M8, repair lifecycle and technicians | In review: four stacked PRs, unmerged | The owner's self-assignment decision, then the merges in stack order |
| M9 to M15 | Not started | M9 is proposed on branch `m9-proposal` ([#115](https://github.com/VaishakhVN/snapfix/pull/115)). M10 to M15 are high level in [roadmap.md](roadmap.md); each needs its own approval. M10 needs the owner's approval first: a real messaging channel costs the shop money |

## Next action
**Recommended:**
1. The owner makes the decisions in checklist A, tax presentation and retention first: only they can add M6 work.
2. Book the qualified hazard-wording review now, since it has the longest lead time.
3. Alongside, rehearse the restore and upgrade drills in a disposable project.

Also open: Dependabot's one low-severity alert on `main`, not yet reviewed.

M8 is built and in review. In order: the owner decides self-assignment; the four PRs are reviewed and merged in stack
order, each with the owner's approval; the owner answers the eight M9 decisions before M9 starts.

## Minor development issues
- **Intermittent bookings test: test synchronization, not a UI race; fixed in #83 (merged as `ffda2cf`).** `bookings.test.tsx` › "lose
  their acceptance when a poll brings other terms" failed once on CI (#82). Repeated 300 times per route, it failed 45–111
  of 600 locally. Every failure still showed the old terms with acceptance checked, and 50 ms later the new terms with
  acceptance cleared: the screen never showed new terms with an old acceptance. React Query hands results to components
  in a `setTimeout(0)` batch that `act` does not wait for. `refetchAndRender` (`web/src/test/queries.ts`) waits for that
  batch through the same notify manager. **Lesson:** after a refetch in a test, use `refetchAndRender` or `findBy`, not
  `act(() => refetchQueries(...))` followed by a synchronous DOM assertion. Other test files still use that pattern
  (listed in #83); none has failed on CI.
- **Three intermittent backend failures: causes found, fixed in #78 (merged as `4dc13a9`).** Each fix is evidenced and
  mutation-checked in the PR.
  - **Counter "race"** (`CounterTests.A_late_confirmation…`, `Pending 0`; seen on #74 and on `main` at `5b7b99b`). It was
    not a race. The test read `jobs` by kind alone, and `jobs` has no row-level security, so it read other tests'
    deliveries. Beside `ConfirmationTests`, which holds its deliveries back on purpose, it failed 5 of 5 times. The
    earlier explanation here was wrong: `Sent` is written in the same transaction that finishes the job.
  - **Lock timeout** (`ConfirmationTests.If_the_message_cannot_be_saved…`). `CREATE TRIGGER` on the shared `messages`
    table, during the parallel run, waited behind other tests' open writes. A temporary 40-second writer reproduced CI's
    exact error. The fault trigger is now installed once, before any test, and armed by a row.
  - **"Ada" audit marker** (`TurnTests.The_audit_holds_metadata_only`). Random hex IDs can contain `ada`. The marker is
    now "Ruth", and the test refuses hex-only markers.
  - **Lesson for new tests:** filter `jobs` by tenant, subject or a per-test kind, and never run DDL on a shared table
    during the run.
- **Frozen-release fixtures meet new advisories.** On 2026-12-10, GHSA-47j5-f64q-w7xc made NU1902 an error in every
  build. The upgrade test's Azurite-release fixture cannot be updated, so its build alone runs without the NuGet audit
  ([#103](https://github.com/VaishakhVN/snapfix/pull/103)). `dotnet ef migrations bundle` hides the compiler's errors: add
  `--verbose` while diagnosing.
