# SnapFix: session handoff (Milestone 6 in progress)

Written 2026-12-04. **Live state beats this file:** check Git, CI and open PRs first. Earlier versions are in Git history.
Working agreement: [`milestone-1-handoff.md`](milestone-1-handoff.md) §11.

## State

**Milestone 4 is closed** on `main` at `84d880b` (PR 5, #62). Evidence: [acceptance audit](milestone-4-audit.md). Design:
[ADR 0006](adr/0006-assistant-proposals-and-appointments.md). **The owner's manual M3 demo is deferred**, and no M4 demo by
the owner has taken place.

**The roadmap was revised on 2026-12-04** ([plan, section 7](plan.md), deviation D12). The owner's constraint is **$0
recurring provider or hosting cost**. The first production target is an in-store counter workflow on a shop-owned computer;
Azure left the numbered roadmap. Every obligation of the old M6 to M8 is mapped by subject in section 7.

**Milestone 5: offline work complete; live acceptance deferred.** The Anthropic adapter exists but is offline: live access is
off by default, and no inference is defensible yet (ADR 0011, section 4). **Provider credentials, external data sharing, live
calls and spending are separate decisions** by the owner, and none has been made. The cancelled live smoke test is parked,
unbuilt and unrun, on the local branch `m5-pr7-live-smoke` (commit `7d18b60`, never pushed): keep it, do not merge it.

**Milestone 6** (in-store counter intake, shop-hosted) is in progress. Design: [ADR 0013](adr/0013-counter-channel.md).

| M6 PR | Content | Status |
|---|---|---|
| 1 | Counter channel, backend: device role, one open session per device, server-enforced intake and safety, retry-safe request, outcomes, counter outbox ([ADR 0013](adr/0013-counter-channel.md)) | See the pull requests |
| 2 | Counter tablet UI and its one E2E story | Plan to be brought back |
| Part B | What a real shop needs before relying on it: production account setup, a tested restore, the items mapped in plan section 7 | Not started |

| M5 PR | Content | Status |
|---|---|---|
| 1 | Job lanes, hazards at ingestion ([ADR 0007](adr/0007-job-lanes-and-hazards-at-ingestion.md)) | Merged (#63, `1493c00`) |
| 2 | Model session: IDs, whole-round validation, input limits, deadline ([ADR 0008](adr/0008-model-session.md)) | Merged (#64, `8a0fa16`) |
| 3 | Usage ledger: reservations, settlement, recovery, metadata audit, owner usage endpoint ([ADR 0009](adr/0009-model-usage-ledger.md)) | Merged (#65, `154ec86`) |
| 4 | Photos for the model: exchange selection, RLS-checked reads, bounded preparation, observation gate ([ADR 0010](adr/0010-photos-for-the-model.md)) | Merged (#66, `25c58fe`) |
| 5 | Anthropic adapter, offline: live-access switch, background readiness, zero SDK retries, sanitized failures, bound analysis ([ADR 0011](adr/0011-anthropic-provider-adapter.md)) | Merged (#67, `2d46bd1`) |
| 6 | Evaluation harness, offline replay: versioned fixtures, two grades, thresholds, controls, model-reported hazards ([ADR 0012](adr/0012-evaluation-harness.md)) | Merged (#68, `b86ea02`) |
| 7 | First live smoke test | Cancelled by the owner; no provider request was sent. Parked locally (`7d18b60`) |

| M4 PR | Content | Status |
|---|---|---|
| 1 | ADR 0006; archiving; proposals, appointments, booking lock | Merged (#58) |
| 2 | Booking API, confirmations, handling state | Merged (#59) |
| 3 | Library, reply policy, hazards, intake log | Merged (#60) |
| 4 | Turn runner, shop switch | Merged (#61, `5ca49e3`) |
| 5 | Staff screens, demonstration script, E2E, audit | Merged (#62, `84d880b`) |

Migrations of M4: archived services through `ConversationHazard`. All ran on test and fresh databases only.

## Before a real provider

| Item | Why |
|---|---|
| ~~Runner isolation~~ | Done in M5 PR 1 (ADR 0007): turns have their own lane |
| **Qualified review of the hazard copy and terms** | Approved for the simulator only |
| Model ids | Configuration, verified against the provider. Never hard-coded |
| Intake per case | A conversation has no separate repairs yet |
| Photos for the assistant | `SendImages` is off (ADR 0011). Sending photos to a provider is a separate data-sharing decision |
| **A defensible input bound** | ADR 0011, section 4: only the model's context window is documented. Accept it, with allowances to match, or find a tighter documented bound. Until then every inference is denied before HTTP |
| Live access, key, prices, spend ceiling | Separate decisions (ADR 0011). The ceiling is zero |
| A live evaluation against the configured model | The harness exists (ADR 0012); live acceptance is pending: 100% hard-policy, ≥ 90% quality |

## Carried forward

Mapped by subject in [plan section 7](plan.md); in short:

| When | What |
|---|---|
| M7 (check-in) | Who may change closures (ADR 0004, obligation 10), with the audit trail |
| M6 Part B (before a shop relies on it) | Production account setup and a tested restore. Job cleanup, alerts, resolving a job by hand, health of a stuck runner; dead-lettered photo cleanups. Provisioned storage and its links on the shop computer; a vulnerability check of the storage image. Enforce `tenants.is_active` everywhere together. Lift the inbox's 5 pages and the limits of the request and appointment lists. Tax presentation of estimates. Retention, export and erasure decided for the pilot's country. Qualified review of the counter's hazard wording |
| Before the counter accepts photos | HEIC support |
| With live AI (deferred) | Retention of the model audit (ADR 0009); the M5 live acceptance |
| Hosted deployment (optional, unnumbered) | Managed identity, Key Vault, OIDC deployment, Azure Monitor |
| M8+ | **Delivery:** an explicit idempotency and reconciliation strategy for every real provider (accepted for the simulator). Provider authentication. Erasure, including job rows, intake, offers and model invocations, with an audited way around the append-only triggers |

The audit's "Known limits" lists what nobody has verified.

## Follow-ups

- **Services advisory on clock-change dates:** `hoursAdvisory` in `web/src/features/services/serviceDraft.ts` says "no times can
  be offered" when a service is longer than every weekly period. That looks false where a clock change lengthens open time:
  Chicago, 1 November 2026, hours 01:00–03:00, 150 minutes. Verify it against the slot engine before changing the wording.
- **OpenAPI schema for closure minutes:** `startMinute` and `endMinute` should be number or null. The client narrows the type.
- **Keyboard focus:** move it predictably when a confirmation opens and closes (closures, services, requests, appointments).
- The closures form keeps an error message after its field is corrected. The services form does not.
- No warning when leaving a page with unsaved changes.
- **Usage tile:** the owner's usage endpoint exists (ADR 0009); its UI tile is deferred.
- If E2E hits its limit while downloading Playwright's system packages, rerun it; cache them in a separate CI PR if it recurs.

## Rules to keep

- **Leave the Docker volumes `snapfix_pgdata` and `snapfix-demo_pgdata` as they are.** Neither is migrated without the owner's
  approval. Run the preflight before any upgrade (README). For demos use a new Compose project, and for E2E
  `COMPOSE_PROJECT_NAME=snapfix-e2e`. Never a bare `docker compose down -v`.
- Focused PRs. Merge only with the owner's approval and three green checks on the final commit, then verify `main`.
  Dependabot PRs are separate.
- Keep verification proportionate. Report what was not verified.

## To resume

> SnapFix Milestone 6 is in progress; check which of its PRs are merged. Read `CLAUDE.md`, `docs/session-handoff.md`, plan
> section 7 and ADRs 0006 to 0013, then compare them with the live Git, CI, PR and Docker state and report any differences. Do not start
> another PR, merge one, or make a provider, credential, data-sharing, live-call or spending decision until I approve it.
> The constraint is $0 recurring cost. Preserve the Docker volumes `snapfix_pgdata` and `snapfix-demo_pgdata`, and the parked
> local commit `7d18b60` on `m5-pr7-live-smoke`.
