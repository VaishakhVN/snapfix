# SnapFix: session handoff (Milestone 6 in progress)

Written 2026-12-04 (M6 Part A and Part B PR 1 merged). **Live state beats this file:** check Git, CI and open PRs first. Earlier versions are in Git
history. Working agreement: [`milestone-1-handoff.md`](milestone-1-handoff.md) §11. Roadmap: [plan section 7](plan.md)
(deviation D12).

## Operating constraints
- **$0 recurring provider or hosting cost.** Live AI and every live provider stay off. Credentials, data sharing, live calls
  and spending each need the owner's separate approval.
- **Preserve the Docker volumes `snapfix_pgdata` and `snapfix-demo_pgdata`.** Migrate neither without approval. Never run a
  bare `docker compose down -v`. For E2E use `COMPOSE_PROJECT_NAME=snapfix-e2e`.
- **Preserve the parked local commit `7d18b60` on `m5-pr7-live-smoke`.** It was never pushed. Do not merge it.
- Focused PRs. Merge only with the owner's approval and all four checks green on the final head, then verify `main`.
  Dependabot PRs stay separate.

## M5: real AI provider: offline work complete, live acceptance deferred (open)
PRs 1–6 are merged; the last is #68 (`b86ea02`). The Anthropic adapter and evaluation harness work offline only. The live smoke
test (PR 7) was cancelled before any provider request. It is parked unbuilt and unrun at `7d18b60` on `m5-pr7-live-smoke`. M5
stays open until a live evaluation is separately approved.

## M6: in-store counter intake, shop-hosted
Design: [ADR 0013](adr/0013-counter-channel.md) (counter), [ADR 0014](adr/0014-production-run-mode.md) (production mode).

| M6 PR | Content | Status |
|---|---|---|
| A1 | Counter backend, [#69](https://github.com/VaishakhVN/snapfix/pull/69) | **Merged** as `187c301` |
| A2 | Counter tablet UI and the two-customer E2E story, [#70](https://github.com/VaishakhVN/snapfix/pull/70) | **Merged** as `38d5b5c`. Part A is complete |
| B1 | Production run mode, account setup, pre-pilot review record, [#71](https://github.com/VaishakhVN/snapfix/pull/71) (branch `m6b-pr1-production-mode`) | **Merged** as `31eb364` |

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
- Backups of the database, photos, keys and `.env.production`, and a **tested restore** (CI and drilled).
- The photo store on the shop's computer: Azurite is an emulator. Photo links need HTTPS.
- Data Protection keys encrypted at rest. Today they are protected by the volume's file permissions only.
- Minimum operations: job alerts, resolving a job by hand, enforcing `tenants.is_active`, the list limits.
- The upgrade procedure: preflight before migrations, and mixed versions.
- The [pre-pilot review](pre-pilot-review.md), including tax presentation and the retention decision.

## Next action
1. **Publication** (approved 2026-12-04). The pre-publication audit found no secret, credential or private key in the history,
   tracked files, CI logs or PRs. The owner accepted that the Gmail address in older commits stays visible: the history,
   PRs and CI history are kept, not rewritten. New commits use the GitHub no-reply address. License: MIT. After this PR
   merges, the repository is made public and [`github-settings.md`](github-settings.md) is applied: a ruleset on `main` with
   the four required checks, and the free security features. Until then `main` has no required checks, so "all four checks
   green on the final head" is checked by hand before every merge: Frontend, Backend, End-to-end and Production smoke.
2. **The next Part B PR, backups and a tested restore**, was approved on 2026-12-04 with the owner's decisions (age with a
   recipient key, a configurable destination, 7 daily and 4 weekly, brief downtime, no Data Protection keys in backups,
   Windows scheduling first).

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
