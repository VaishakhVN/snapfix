# SnapFix: session handoff (M7 and M8 closed; M9 merged; M12 in draft PRs; M6 pilot readiness open)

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

## M8: repair lifecycle and technicians (closed)

**Status, 2026-12-23: merged to `main`.** Design: ADR
[0025](adr/0025-repair-lifecycle-and-technicians.md). Roadmap: [roadmap.md](roadmap.md).

| Branch | PR | Merge commit on `main` | Content |
|---|---|---|---|
| `m8-design-and-roadmap` | [#112](https://github.com/VaishakhVN/snapfix/pull/112) | `39f4a61` | ADR 0025, the roadmap, the README `down -v` correction |
| `m8-pr1-lifecycle-backend` | [#113](https://github.com/VaishakhVN/snapfix/pull/113) | `4e1ec18` | Lifecycle, owner-only assignment, notes, collection and closure; migration `WorkOrderLifecycle` |
| `m8-pr2-web-lifecycle` | [#114](https://github.com/VaishakhVN/snapfix/pull/114) | `6ed2190` | Work-order screens and the lifecycle Playwright story |

Main's CI and CodeQL passed on `6ed2190` before M9 began.

**Verification, 2026-12-12.**
- Backend: `dotnet build SnapFix.slnx` with warnings as errors, 0 warnings. Unit tests 571 of 571. Integration 900 passed,
  1 skipped, 0 failed. `dotnet format --verify-no-changes` is clean.
- Web: lint and typecheck are clean; `npm test` passes 454 tests.
- E2E: the full Playwright suite against the `snapfix-e2e` stack: 31 passed, 0 failed, on 2026-12-12. The lifecycle story is in
  `work-order.spec.ts`: intake, assignment, diagnosis, repair, collection and closure, with a colleague refused.

**Resolved: assignment is owner-only.** A staff member cannot assign themselves, and the backend refuses it before any write
(`AssignmentAuthorizationTests`). ADR 0025 records the decision.

**Known limits.**
- Notes and collector names are personal data. Retention and erasure are open (ADR 0025).
- The append-only tables' TRUNCATE clause is checked structurally (`pg_trigger`), because the application role has no
  TRUNCATE grant, so a refusal test cannot show it.
- `WorkOrderLifecycle` (`20261213004515`) follows `ClosureChanges` in timestamp order, as `DatabaseVersionGate` requires.
  Its Down drops the tables before the trigger functions they use (fixed in `48e9d58`).
- Existing work orders get their check-in event on upgrade. `ProfileUpgradeTests` covers this with a legacy row.
- The README's E2E teardown used `down -v`, which CLAUDE.md forbids on protected projects. PR 112 corrected it.

## M9: estimates, customer approval and repair authority (merged; pilot gates open)

**Status, 2026-12-23: merged to `main`**, under ADR [0026](adr/0026-estimates-and-customer-approval.md), accepted by the
owner on 2026-12-12. The proposal is [`m9-estimates-and-approval.md`](m9-estimates-and-approval.md).

| Branch | PR | Merge commit on `main` | Content |
|---|---|---|---|
| `m9-proposal` | [#115](https://github.com/VaishakhVN/snapfix/pull/115) | `941111b` | The ADR and proposal (docs only) |
| `m9-pr1-estimates-backend` | [#116](https://github.com/VaishakhVN/snapfix/pull/116) | `ba3abee` | Estimate backend core: drafts, confirmation, one open estimate, migration `M9EstimatesCore` |
| `m9-pr2-counter` + `m9-pr3-web` | [#118](https://github.com/VaishakhVN/snapfix/pull/118) | `4684fae` | Counter approval, repair authority, estimate and approval screens, the end-to-end story; consolidated |
| `m9-pr2-counter` | [#117](https://github.com/VaishakhVN/snapfix/pull/117) | not merged | Closed as superseded; its commits are in #118 |

#117 was closed rather than merged so that one squash commit carries backend and frontend together, which keeps main green
at every step (#117's end-to-end story needed #118's approval steps).

**Verification.**
- Build: 0 warnings, 0 errors. Format is clean.
- Backend, local on `ed9e576`: unit 746 of 746; integration 966 passed, 1 Windows-only skip. CI on `#118`'s head `572e445`
  passed every check, including the full Playwright suite.
- Web: lint and typecheck clean.
- Mutation checks on the approval path: removing the request digest check and removing the repair authority gate are caught.
  Removing the submission check was missed until a new test was added (`A_new_submission_with_the_same_decision…`).

**Security review, resolved before merge.**
- The decision and the close read the clock before their locks. An expired session could be decided after waiting behind a
  lock. The clock is now read after the session lock is held (`ed9e576`).
- Replay is keyed by the submission; a new submission on a decided session is refused as not open (new test).
- A session's expiry cannot be extended in the database: the trigger refuses it with SQLSTATE 42501 (new theory).
- Closing a repair completes the approved estimate; the end-to-end story asserts this.

**Open, not security findings (owner decisions).**
- AC13(b) in ADR 0026: the story asks that an approval supersede a declined estimate. A declined estimate is final, so the
  first estimate stays Declined. The E2E story asserts the implemented behaviour and marks the deviation.
- The counter screen does not show the estimate ID, the estimate version or the pricing version (ADR section 11 read
  literally). The owner decides whether customer-facing screens show them.
- The counter device list shows each counter account's login email to owners and staff. Previously staff could not see
  counter-account emails. The owner decides whether to show ID only, or a display name.
- `taxRateBasisPoints` is typed `number | string` in the client because `JsonSerializerDefaults.Web` reads numbers from
  strings. This is pre-existing and global, and it was not changed here.

**Pilot gates (not complete; do not mark done).** Retention period and jurisdiction; the pilot tax decision; the currency's
minor unit; the counter prerequisites `Counter:HazardWordingReviewed` and the M6 Part B device accounts; written acceptance
of the counter procedure (ADR 0026, decision 6).

**Known limits.**
- Approval session expiry is tested by the database guard, not by a clock-driven test. Expiry at decision time is covered by
  the code fix only, because the integration tests use the real clock.
- No E2E test covers a return with no repair, or a revised estimate after a decline, beyond the decline-then-approve story.

**Decisions of 2026-12-23 (ADR 0026, last section).** Declined estimates are immutable records. Internal estimate IDs and
versions come off the counter screen, and staff see a device's display name rather than its login email. Both are **not yet
on `main`**: follow-up PRs make them. Outstanding before the pilot: a deterministic expiry test, including expiry while a
request waits for a lock (the API's `TimeProvider` makes it possible), and a database guard on declined estimates.

**Technical debt, separate from M9.** `taxRateBasisPoints` is typed `number | string` in the client. The server's
`JsonSerializerDefaults.Web` reads numbers from strings, globally, and 23 integer properties already opt out with
`[JsonNumberHandling(Strict)]`. Normalising it is its own change.

## M12: inventory and spare parts (backend in draft PRs; nothing merged)

**Status, 2027-01-01.** ADR [0027](adr/0027-inventory-and-spare-parts.md) is accepted (D1 to D17). Its section "As built in PR 3"
(B1 to B13) is the authority on current behaviour. Plan: [`m12-inventory-and-spare-parts.md`](m12-inventory-and-spare-parts.md).

| PR | Branch | State | Content |
|---|---|---|---|
| [#125](https://github.com/VaishakhVN/snapfix/pull/125) | `docs/m12-inventory-proposal` | Draft | The ADR, the plan and this handoff (docs only) |
| [#127](https://github.com/VaishakhVN/snapfix/pull/127) (PR 2) | `m12-pr2-inventory-core` | Draft, CI green | Parts, balances, the append-only ledger |
| [#128](https://github.com/VaishakhVN/snapfix/pull/128) (PR 3) | `m12-pr3-estimate-parts` | Draft, CI green | Reserving, fills, uses, returns, waivers, the repair gate |
| [#129](https://github.com/VaishakhVN/snapfix/pull/129) (PR 4a) | `m12-pr4a-stock-screens` | Draft, waiting for the owner's review; CI is on the PR | One-time IDs for stock changes, retry of a failed fill, the Stock pages |
| PR 4b, PR 5 | none | Not started | Repair flow screens; stories, property test, margins. PR 4b waits for the owner's review of 4a |

**How it works, in short.** An approval reserves what is in stock and records the rest as a shortfall. Anything that adds or frees
stock also writes a fill job in the same transaction, and the job later reserves for the oldest approval that waits. A repair does not
start or resume while an approved unit is not reserved, used or waived.

**Four choices approved by the owner, 2027-01-01 (B1 to B4).** A `Repaired` return straight from diagnosis needs its parts, but a running
repair may finish without them. Unused reservations go back on `NotRepaired` or at closing, not at ready for collection. A returned unit
may be reserved again for the same repair if it is next in line. The limits are 1,000,000 units on hand per part and 1,000,000 per
unit cost.

**Before M12 merges.**
- The counter screen must show each part line's SKU, which the digest binds. Only the API returns it today (PR 4b).
- The estimate editor must keep a part line a part line, and the timeline must name the part events (PR 4b).
- A receipt, count or write-off must be recorded once even if its answer is lost (ADR 0027, C1, PR 4a).
- An approval that is refused, for example because a part was archived, leaves the counter device on the same estimate (PR 4b).
- PR 2 alone lacks fixes that only PR 3 has: limits on receipts and counts, refusal of text the database cannot store, and restoring an
  archived part. Do not merge PR 2 without PR 3.
- #125 and #127 both add a section at the end of ADR 0026, so the second to merge has a conflict there. Keep both sections.

**Known limits.** A fill job that fails 5 times is dead, and its shortfall waits for the next change of that part's stock, or from PR 4a on for
the owner to retry it. Staff learn that a revision omits used parts at the approval, not at the confirmation.

## Remaining roadmap (plan section 7)
| Milestone | State | What remains |
|---|---|---|
| M1–M4 | Closed | |
| M5, real AI provider | Offline work complete; live acceptance deferred | A live evaluation against a real model. It needs spending, which the $0 constraint rules out until the owner decides otherwise |
| M6, in-store counter intake | Implementation complete; pilot not ready | The checklist above |
| M7, check-in → work order | Closed | |
| Hosted deployment | Optional, not numbered | It has a recurring cost, so it waits for the owner |
| M8, repair lifecycle and technicians | Closed (merged) | Nothing |
| M9, estimates and customer approval | Merged to `main` in #115, #116, #118 | The pilot gates above, and the owner decisions listed under M9 |
| M10 to M15 | Not started, except M12 | Each needs its own approval. M10 needs the owner's approval first: a real messaging channel costs the shop money. M12 (inventory) is in draft PRs: see its section above |

## Next action
**Recommended:**
1. The owner makes the decisions in checklist A, tax presentation and retention first: only they can add M6 work.
2. Book the qualified hazard-wording review now, since it has the longest lead time.
3. Alongside, rehearse the restore and upgrade drills in a disposable project.

Also open: Dependabot's one low-severity alert on `main`, not yet reviewed.

M8 and M9 are merged. The owner decides the M9 items listed above; the pilot gates stay open until they are met. Nothing
else is started without the owner's approval.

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
