# SnapFix: session handoff (Milestone 6 in progress)

Written 2026-12-04 (after M6 PR 1 merged). **Live state beats this file:** check Git, CI and open PRs first. Earlier versions are in Git
history. Working agreement: [`milestone-1-handoff.md`](milestone-1-handoff.md) §11. Roadmap: [plan section 7](plan.md)
(deviation D12).

## Operating constraints
- **$0 recurring provider or hosting cost.** Live AI and every live provider stay off. Credentials, data sharing, live calls
  and spending each need the owner's separate approval.
- **Preserve the Docker volumes `snapfix_pgdata` and `snapfix-demo_pgdata`.** Migrate neither without approval. Never run a
  bare `docker compose down -v`. For E2E use `COMPOSE_PROJECT_NAME=snapfix-e2e`.
- **Preserve the parked local commit `7d18b60` on `m5-pr7-live-smoke`.** It was never pushed. Do not merge it.
- Focused PRs. Merge only with the owner's approval and all three checks green on the final head, then verify `main`.
  Dependabot PRs stay separate.

## M5: real AI provider: offline work complete, live acceptance deferred (open)
PRs 1–6 are merged; the last is #68 (`b86ea02`). The Anthropic adapter and evaluation harness work offline only. The live smoke
test (PR 7) was cancelled before any provider request. It is parked unbuilt and unrun at `7d18b60` on `m5-pr7-live-smoke`. M5
stays open until a live evaluation is separately approved.

## M6: in-store counter intake, shop-hosted
Design: [ADR 0013](adr/0013-counter-channel.md).

| M6 PR | Content | Status |
|---|---|---|
| 1 | Counter backend, [#69](https://github.com/VaishakhVN/snapfix/pull/69) | **Merged** as `187c301`. All three checks passed on the PR head and on `main` |
| 2 | Counter tablet UI and the two-customer E2E story, [#70](https://github.com/VaishakhVN/snapfix/pull/70), branch `m6-pr2-counter-tablet` | **Open for review** (see below). Do not merge without the owner |
| Part B | What a real shop needs: production and device account setup, a tested restore, the items in plan section 7 | Not started |

### PR 2: what it adds
- **Route.** `/counter` is for a counter device only. A counter device that opens a staff page goes to `/counter` before any
  staff page calls the server. Owners and staff who open `/counter` are told it is for the tablet.
- **Screens.**
  1. Start.
  2. Device and problem.
  3. Three yes/no safety questions, with no default answer.
  4. Either the server's fixed handoff text, or a service and then a time.
  5. Name and phone.
  6. "Request sent", with the outcome; a confirmed booking shows what staff booked, not what was asked for.
  7. Finish closes the session and returns to Start.
- **One customer at a time.**
  - Each customer gets a fresh flow, which is discarded on Finish, on timeout or when the session ends.
  - The session ID is kept in memory only; nothing is stored, nothing goes into the URL, and the inputs are never
    autocompleted.
  - A poll that answers after Finish is dropped.
- **Requests.** One submission ID per chosen time: a retry after a failure sends the same. A taken time fetches the times again
  for the customer to choose. A 404 shows a neutral "This session has ended" screen.
- **Idle.**
  - After 3 minutes without a touch or a key, the tablet closes the session and returns to Start, with a warning 30 seconds
    before. The Start screen never times out.
  - Polling every 15 s is not a touch.
  - The server does not extend a session when it is read.
- **Seed and stacks.**
  - `DevSeeder` adds `counter@northside.test` and `counter@harbour.test`, with the owners' password, also to shops seeded
    earlier.
  - `docker-compose.yml` sets `Counter__Enabled` for the local stack, because `appsettings.Development.json` is not in the image.
  - E2E disposable shops get a counter account.

### PR 2 verification (local, 2026-12-04)
- Web: lint, typecheck, 419 unit tests including 26 counter tests.
- Backend: `dotnet format --verify-no-changes` and the build pass. The backend tests were not run locally; the only backend
  change is the Development seeder.
- E2E on `snapfix-e2e`: all 19 tests pass, and the counter story passed three more times. The story:
  1. Customer 1 asks for a time.
  2. Staff book another one.
  3. The tablet shows the booked time, checked against the appointment.
  4. Finish.
  5. Customer 2 sees none of customer 1's details.
  6. With no touch, polls do not move the server's idle expiry, the tablet closes the session and returns to Start, and the
     closed session reads 404.
- Neither preserved volume was used.

### Open questions for the owner
- **The handoff text names an "automated assistant"** ("This automated assistant is passing your message to the shop's
  staff"). At the counter no assistant runs. The text is approved wording (`Handoffs.BeforeModel`), so this PR shows it
  unchanged. Rewording is the owner's decision, with the hazard-wording review (M6 Part B).
- **The three safety questions** are worded from the API's descriptions. They are part of that review too.
- The idle timeout (3 minutes) and the poll interval (15 seconds) are client constants in `web/src/features/counter/counter.ts`.

## Next action
1. The owner reviews PR 2. Merge only with the owner's approval and all three checks green on the final head; then verify
   `main`.
2. Then propose M6 Part B for approval.

## Carried forward
Mapped by subject in plan section 7:

| When | What |
|---|---|
| M6 Part B | Production and device account setup; a tested restore. Job cleanup and alerts; resolving a job by hand. Storage on the shop computer. Enforce `tenants.is_active`. Lift the list limits. Tax presentation of estimates. Retention, export and erasure for the pilot's country. A qualified review of the hazard wording |
| M7 (check-in) | Who may change closures (ADR 0004, obligation 10) |
| Before the counter accepts photos | HEIC support |
| With live AI (deferred) | The M5 live acceptance; retention of the model audit (ADR 0009) |
| Hosted deployment (optional) | Managed identity, Key Vault, OIDC, Azure Monitor |
| M8+ | Provider authentication, idempotency and reconciliation for every real provider; erasure across append-only tables |
