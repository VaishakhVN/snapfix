# SnapFix: session handoff (Milestone 6 in progress)

Written 2026-12-04 (M6 Part A and Part B PR 1 merged; the repository is public; Part B PR 2 open). **Live state beats this file:** check Git, CI and open PRs first. Earlier versions are in Git
history. Working agreement: [`milestone-1-handoff.md`](milestone-1-handoff.md) §11. Roadmap: [plan section 7](plan.md)
(deviation D12).

## Operating constraints
- **$0 recurring provider or hosting cost.** Live AI and every live provider stay off. Credentials, data sharing, live calls
  and spending each need the owner's separate approval.
- **Preserve the Docker volumes `snapfix_pgdata` and `snapfix-demo_pgdata`.** Migrate neither without approval. Never run a
  bare `docker compose down -v`. For E2E use `COMPOSE_PROJECT_NAME=snapfix-e2e`.
- **Preserve the parked local commit `7d18b60` on `m5-pr7-live-smoke`.** It was never pushed. Do not merge it.
- Focused PRs. Merge only with the owner's approval and every check green on the final head, then verify `main`. The
  `main` ruleset requires four checks (see [`github-settings.md`](github-settings.md)).
  Dependabot PRs stay separate.

## M5: real AI provider: offline work complete, live acceptance deferred (open)
PRs 1–6 are merged; the last is #68 (`b86ea02`). The Anthropic adapter and evaluation harness work offline only. The live smoke
test (PR 7) was cancelled before any provider request. It is parked unbuilt and unrun at `7d18b60` on `m5-pr7-live-smoke`. M5
stays open until a live evaluation is separately approved.

## M6: in-store counter intake, shop-hosted
Design: [ADR 0013](adr/0013-counter-channel.md) (counter), [ADR 0014](adr/0014-production-run-mode.md) (production mode),
[ADR 0015](adr/0015-backup-and-restore.md) (backups).

| M6 PR | Content | Status |
|---|---|---|
| A1 | Counter backend, [#69](https://github.com/VaishakhVN/snapfix/pull/69) | **Merged** as `187c301` |
| A2 | Counter tablet UI and the two-customer E2E story, [#70](https://github.com/VaishakhVN/snapfix/pull/70) | **Merged** as `38d5b5c`. Part A is complete |
| B1 | Production run mode, account setup, pre-pilot review record, [#71](https://github.com/VaishakhVN/snapfix/pull/71) (branch `m6b-pr1-production-mode`) | **Merged** as `31eb364` |
| B2 | Backups and a tested restore, branch `m6b-pr2-backup-restore` | **Open for review**. Do not merge without the owner |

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
- HTTPS on the shop's network for staff devices and the tablet. Until then, production listens on `127.0.0.1` only.
- **Backups and a tested restore**: built in B2 (open, ADR 0015). What remains after it:
  - the **restore drill on the shop's computer**, which the owner runs and records (README "Backups");
  - restoring a backup from an **older** version: the migrator upgrades it, but this is not exercised until there is an older
    release;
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
   - the `main` ruleset with the four required checks; a direct push to `main` was refused (GH013);
   - Dependabot alerts and security updates, secret scanning with push protection, private vulnerability reporting, CodeQL
     default setup;
   - fork workflows need approval; Actions have a read-only token.
2. **The owner reviews Part B PR 2** (backups and a tested restore). Merge only with approval and every check green on the
   final head, including the new **Backup and restore** check. Once it has been stable and green on `main`, add it to the
   ruleset's required checks (`github-settings.md` §2) with the owner's approval.

## Minor development issues
- **`KEEP_SMOKE_STACK=1` loses the smoke certificate.** With it, `scripts/production-smoke.mjs` keeps the stack running but
  still deletes its working directory, which holds the bind-mounted throwaway certificate. A kept stack then cannot restart
  its API with HTTPS. Only local debugging uses the option; CI never sets it. Fix: keep the working directory too when the
  stack is kept, and print its path.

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
