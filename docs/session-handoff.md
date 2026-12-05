# SnapFix: session handoff (Milestone 6 in progress)

Written 2026-12-04 (M6 Part A and Part B PRs 1–2 merged; the repository is public; Part B PR 3 implemented, in review). **Live state beats this file:** check Git, CI and open PRs first. Earlier versions are in Git
history. Working agreement: [`milestone-1-handoff.md`](milestone-1-handoff.md) §11. Roadmap: [plan section 7](plan.md)
(deviation D12).

## Operating constraints
- **$0 recurring provider or hosting cost.** Live AI and every live provider stay off. Credentials, data sharing, live calls
  and spending each need the owner's separate approval.
- **Preserve the Docker volumes `snapfix_pgdata` and `snapfix-demo_pgdata`.** Migrate neither without approval. Never run a
  bare `docker compose down -v`. For E2E use `COMPOSE_PROJECT_NAME=snapfix-e2e`.
- **Preserve the parked local commit `7d18b60` on `m5-pr7-live-smoke`.** It was never pushed. Do not merge it.
- Focused PRs. Merge only with the owner's approval and every check green on the final head, then verify `main`. The
  `main` ruleset requires five checks, Backup and restore included (see [`github-settings.md`](github-settings.md)).
  Dependabot PRs stay separate.

## M5: real AI provider: offline work complete, live acceptance deferred (open)
PRs 1–6 are merged; the last is #68 (`b86ea02`). The Anthropic adapter and evaluation harness work offline only. The live smoke
test (PR 7) was cancelled before any provider request. It is parked unbuilt and unrun at `7d18b60` on `m5-pr7-live-smoke`. M5
stays open until a live evaluation is separately approved.

## M6: in-store counter intake, shop-hosted
Design: [ADR 0013](adr/0013-counter-channel.md) (counter), [ADR 0014](adr/0014-production-run-mode.md) (production mode),
[ADR 0015](adr/0015-backup-and-restore.md) (backups), [ADR 0016](adr/0016-https-on-the-shop-network.md) (HTTPS).

| M6 PR | Content | Status |
|---|---|---|
| A1 | Counter backend, [#69](https://github.com/VaishakhVN/snapfix/pull/69) | **Merged** as `187c301` |
| A2 | Counter tablet UI and the two-customer E2E story, [#70](https://github.com/VaishakhVN/snapfix/pull/70) | **Merged** as `38d5b5c`. Part A is complete |
| B1 | Production run mode, account setup, pre-pilot review record, [#71](https://github.com/VaishakhVN/snapfix/pull/71) (branch `m6b-pr1-production-mode`) | **Merged** as `31eb364` |
| B2 | Encrypted backups and a tested restore, [#74](https://github.com/VaishakhVN/snapfix/pull/74) | **Merged** as `822f79a` |
| B3 | HTTPS on the shop's network (branch `m6b-pr3-https`) | **In review**. Design approved 2026-12-04; do not merge without the owner's approval |

### Part B PR 1: what it adds
- **`ProductionGuard`.** Outside Development and Testing, the API refuses to start, naming each setting, if any of these
  holds:
  - the seeder, simulator, http antiforgery, http photo links or live AI access is on;
  - any assistant provider is set;
  - `AllowedHosts` is `*`;
  - persisted keys are missing;
  - Azurite's published key is used.

  The counter keeps its own `HazardWordingReviewed` gate.
- **`docker-compose.prod.yml`** (project `snapfix-prod`). Production environment, no published port except the API's on
  `127.0.0.1`, secrets in `.env.production` (git-ignored), Azurite with the shop's own account, Data Protection keys on the
  `dpkeys` volume, and the counter off.
- **`admin` commands**: `create-shop` (shop and first owner together), `add-staff` and `add-counter-device`.
  - Each is all or nothing.
  - An existing account changes nothing and is never given a new password (exit 3).
  - Passwords are hidden at a terminal, or piped in; never arguments, never printed.
- **`docs/pre-pilot-review.md`**: the three agreed items (safety questions, "automated assistant" handoff text, "Battery
  drains fast" handoff), plus the items already waiting. Wording and detector are unchanged.
- **CI job "Production smoke"** (`scripts/production-smoke.mjs`) runs the production stack in the throwaway project
  `snapfix-prod-smoke` with random secrets, and removes its volumes. It checks:
  - every refusal;
  - that there are no seeded accounts;
  - the account commands, including a failed and a repeated run;
  - a sign-in over HTTPS (a throwaway certificate) that is reused after the API's container is recreated.
- **The integration tests' Azurite has its own account**, so that the API can run in Production in tests. `ShopProvisioner`
  moved to `SnapFix.Api.Operations`.

### Part B outstanding (later PRs, each needs approval)
- **Owner password recovery.** Today a forgotten owner password cannot be reset. The admin commands deliberately never reset
  one.
- **Owner-managed staff and device accounts** in the app (add, disable, reset). Today only the admin commands add them, and
  nothing removes them.
- HTTPS on the shop's network: built in B3 (ADR 0016). What remains after it needs the shop's hardware:
  - installing the CA on the shop's actual iPad or Android devices, and which of them enforce the CA's name constraints;
  - the client address Kestrel sees on the shop's own computer. On Docker Desktop it is the bridge gateway for every
    device (measured), so the sign-in rate limit is one bucket for the whole shop;
  - the firewall on the shop's real network (`scripts/https/windows-firewall.ps1 -Apply`, run by the owner as
    administrator), and the router's local DNS for `snapfix.home.arpa`.
- **Backups and a tested restore**: built in B2 (open, ADR 0015). What remains after it:
  - the **restore drill on the shop's computer**, which the owner runs and records (README "Backups");
  - restoring a backup made by an older **release**. The test restores a backup from the previous database version (one
    migration back) and checks that the migrator upgrades it and keeps every row. B2 introduces the backup format, so no
    earlier release can make a backup;
  - an off-site copy (rotating disks) is the shop's routine; `.env.production` is kept apart from the backups by hand.
- The photo store on the shop's computer: Azurite is an emulator. Photo links need HTTPS. Backups record the store's image
  and refuse another (ADR 0015); they do not make Azurite the permanent store.
- Data Protection keys encrypted at rest. Today they are protected by the volume's file permissions only. Backups
  deliberately leave them out (owner's decision, ADR 0015); that does not settle this item for the running keys.
- Minimum operations: job alerts, resolving a job by hand, enforcing `tenants.is_active`, the list limits.
- The upgrade procedure: preflight before migrations, and mixed versions.
- The [pre-pilot review](pre-pilot-review.md), including tax presentation and the retention decision.

## Next action
1. **Publication: done** on 2026-12-04. The repository is public with its full history (the owner accepted that the Gmail
   address in older commits stays visible). New commits use the GitHub no-reply address. License: MIT. The settings in
   [`github-settings.md`](github-settings.md) are applied and read back:
   - squash-only merges;
   - the `main` ruleset with the required checks (five since B2); a direct push to `main` was refused (GH013);
   - Dependabot alerts and security updates, secret scanning with push protection, private vulnerability reporting, CodeQL
     default setup;
   - fork workflows need approval; Actions have a read-only token.
2. **Part B PR 2: merged** as `822f79a` (#74), at the exact head `0361528` with all five required checks green, after the
   owner's conditions were met (`main` CI on `822f79a`: all five checks passed). **Backup and restore** is the ruleset's fifth required check
   (owner's approval, 2026-12-04). The review rounds found and fixed:
   - Linux: the tool now runs under `tini` (a minimal init that forwards signals), so Ctrl+C ends it;
   - backups recorded an empty database version, because the tool read EF Core's default history table, not
     `__ef_migrations_history`. The newer-version refusal was therefore off for real backups. A backup now refuses to start
     without a known version, and a restore refuses a backup without one;
   - Windows PowerShell 5.1 ended an interrupted restore with exit code 0;
   - test passwords sometimes lacked a digit.

   Verified for the owner's conditions:
   - a backup from the previous database version is migrated on restore, keeping every row;
   - Ctrl+C during a backup and during a restore works through bash, PowerShell 7 and Windows PowerShell 5.1 (locally:
     24/24);
   - the photos-left-out mutation is caught by the restored-photo comparison itself.
3. **Part B PR 3, HTTPS on the shop's network: in review** (design approved 2026-12-04). Kestrel serves HTTPS with a
   certificate from the shop's own CA (cert tool `scripts/https/snapfix-cert.sh`); the API refuses a missing, expired,
   mismatched or foreign certificate; HTTPS is published on `SNAPFIX_LAN_IP` only. `docker-compose.prod-smoke.yml` is gone:
   the smoke test uses the real certificate path. **Do not merge without the owner's approval.** Production photo storage
   stays a separate decision.

## Minor development issues
- **Intermittent backend failure: a counter test reads the job before it completes (test race, to fix separately).**
  On PR #74, CI run 47445025451 (head `0361528`), `CounterTests.A_late_confirmation_after_the_device_moved_on_is_recorded_and_never_shown_to_the_next_customer`
  expected the delivery job to be `Succeeded 1` but read `Pending 0` (`CounterTests.cs:460`). A rerun of the same head
  passed. The test waits until the message is `Sent`, then reads the job at once. The handler sets `Sent` in its own
  transaction, and the runner completes the job row only after the handler returns, so the read can come too early.
  Delivery's own rule is unaffected: the attempt is recorded on the message (`DeliveryAttemptedAt`) and committed before
  the hand-over. Fix by waiting for the job's final state as well; do not loosen what the test asserts.
- **Intermittent backend failure: a DDL statement waits on a lock (to investigate separately).** On PR #74, CI run
  47439293507 (head `de94131`), the integration test
  `ConfirmationTests.If_the_message_cannot_be_saved_nothing_is_booked` failed once with `Npgsql.NpgsqlException: Exception
  while reading from stream` (inner `TimeoutException`) after 30 s. A rerun of the same head passed. The PR changes no .NET
  code, and the test had not failed in the earlier CI history searched (the last 15 failed runs).
  - **What the test does.** As the migrator it runs `CREATE FUNCTION` and `CREATE TRIGGER ... ON messages` in
    `AsMigratorAsync` (`ConfirmationTests.cs:205`, the statement at `:512`). Its `finally` drops them again.
  - **Likely cause, unconfirmed.** `CREATE TRIGGER` takes a SHARE ROW EXCLUSIVE lock on `messages`. The integration tests
    share one database and run in parallel, so any open transaction that has touched `messages` (another test, or a job
    runner holding a transaction) makes it wait. The wait outlasts Npgsql's 30-second command timeout. If the timeout hit
    the `finally`'s `DROP`, a trigger could be left behind for that tenant. It is scoped to one tenant, so other tests stay
    unaffected.
  - **Investigate, without weakening the test or simply raising the timeout.** Log `pg_locks` and `pg_stat_activity` when
    it times out. Look for a transaction held open longer than it should be. Consider a fault-injection point that needs
    no DDL on a shared table during the run, for example a per-test table or a seam in the code.

## Carried forward
Mapped by subject in plan section 7:

| When | What |
|---|---|
| M6 Part B | The list under "Part B outstanding" above |
| M7 (check-in) | Who may change closures (ADR 0004, obligation 10) |
| Before the counter accepts photos | HEIC support |
| With live AI (deferred) | The M5 live acceptance; retention of the model audit (ADR 0009) |
| Hosted deployment (optional) | Managed identity, Key Vault, OIDC, Azure Monitor |
| M8+ | Provider authentication, idempotency and reconciliation for every real provider; erasure across append-only tables |
