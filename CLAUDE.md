# SnapFix: notes for AI coding agents

Read README.md and docs/adr/ first. These are the rules that are easy to get wrong.
Current state and what remains: docs/session-handoff.md. Working agreement: docs/milestone-1-handoff.md §11.
Requirements: docs/plan.md.

## Commands
- Build: `dotnet build SnapFix.slnx` (warnings are errors)
- Format check: `dotnet format SnapFix.slnx --verify-no-changes`
- Backend tests: `dotnet test SnapFix.slnx` (integration tests need Docker running)
- Frontend (in `web/`): `npm run lint`, `npm run typecheck`, `npm test`
- E2E: set `COMPOSE_PROJECT_NAME=snapfix-e2e`, then `docker compose up -d --build --wait` and
  `cd web && npm run e2e` (README). Tests that write use `createDisposableShop`, never a seeded shop.
  Stop it with `docker compose down`, never `-v`: the volumes listed in docs/session-handoff.md are preserved.
- Frontend tooling needs Node >= 22.22. On older Node, run it in `node:24` via Docker.

## Working efficiently (owner's request)
- Read only the files a change needs; search before reading whole files.
- During development run targeted tests (`--filter`); keep tool output short (tail, grep for results).
- No redundant audits or polling: wait on one background watch, not repeated checks.
- Keep progress reports brief. The full required CI checks are the final verification.
- None of this lowers security standards, acceptance criteria or test coverage.

## Architecture rules (enforced by tests)
- One API project; modules live in `src/SnapFix.Api/Modules/<Name>`. A module may use another
  module only through its `Contracts` namespace (`ArchitectureTests`).
- `Modules/*/Domain` types must not reference ASP.NET Core, EF Core or Npgsql.
- `Infrastructure` must not reference modules, except `Infrastructure.Persistence` (AppDbContext is
  the persistence composition root).
- No MediatR, no AutoMapper, no generic repositories. Endpoints are minimal APIs with `TypedResults`.

## Tenancy (security-critical)
- Tenant-owned entities implement `ITenantOwned`. Their tables need `EnableTenantRls` in the
  migration; `DatabaseRoleTests` fails otherwise. Platform tables (tenants, users) have no RLS.
- Tenant-scoped endpoints must go through `TenantUnitOfWorkFilter`, added with `.RequireTenant()` (or
  `TenantUnitOfWork` in jobs). It sets `app.tenant_id` with `set_config(..., true)` (transaction-local). Never use a
  session-level `SET`.
- The tenant comes only from three trusted sources, never from request input: the auth cookie claim, a job row, and
  `ChannelEndpointDirectory` for inbound messages. Until providers are authenticated (M8), `IngestInboundMessage`
  only compares the directory's tenant with the cookie's. Nothing else may use `channel_endpoints`
  (`InboundMessageArchitectureTests`).
- Photos (ADR 0022) are files in `Photos:Root`, which has no RLS. Build a path only through `PhotoStore`, from the shop's and
  photo's IDs, after an RLS-protected lookup of its `message_photos` row. Files are written once (never overwritten) and
  private to the API's user. Photos reach browsers only through the API; never publish the folder or log a path.
- Photos are deleted only by their cleanup job. Storing a message must hold its jobs back (`TryHoldBackAsync`).
- Job lanes (ADR 0007): whatever may wait for a model registers in `JobLane.Assistant`; deliveries stay in the delivery lane.
- Every route that accepts photos calls `LimitPhotoRequests()`. `SendSimulatorMessage` must not bind anything from its body.
- It alone uses `RequireTenantWithOwnTransaction()`; `EndpointGuardTests` names it.
- Every lock takes the contact before the conversation. A channel is called with no transaction open, only after checking
  the opt-out and, last, `JobLease.IsHeldAsync`. Ask the channel before setting Blocked, Failed or Cancelled. An
  attempt is recorded (`TryBeginAttemptAsync`) and committed before the hand-over, so that a withdrawal stops it or sees it.
- Only `ConfirmProposal` creates an appointment, at Read Committed, under the booking lock (contact, conversation, schedule
  header, profile, service). Whatever edits hours or closures must lock the header. Services are archived, never deleted.
- Customer addresses and message text never go into URLs, logs or exceptions.
- `consent_events` is append-only (database trigger).
- Do not enable `EnableRetryOnFailure`: it conflicts with the explicit transactions.
- Connection strings set `Maximum Pool Size` well below PostgreSQL `max_connections`.

## API conventions
- Errors are RFC 7807 ProblemDetails. State-changing endpoints require the antiforgery header;
  a token in a form does not count.
- Every state-changing `/api` endpoint calls `.ClassifyWrite(...)`. Configuration writes require the
  `ManageShopConfiguration` policy (`EndpointGuardTests`).
- After an API change, refresh `web/openapi/snapfix.v1.json` and run `npm run gen:api`
  (see README). CI fails if they drift.

## Product guardrails (from the approved plan)
- The AI must never invent availability, diagnoses, inventory or prices. Staff confirm bookings
  and every consequential action.
- A model's reply is a template and references. `ReplyComposer` resolves, checks and renders it; never send a model's own text.
  `Handoffs.BeforeModel` runs before any model, and its copy is approved wording: do not edit it without the owner.
- Turns: classify hazards before anything can discard one. Judge and write only in the job's completion, except a hazard,
  which `TurnTrigger` ends at ingestion through `TurnEndings` (ADR 0007). Compare the turn's
  binding (period, consent, switch version), never just the current mode. Store only offers that the reply presents.
- `intake_revisions` is append-only. Read values through `EffectiveIntake`, so that staff corrections win.
- `users` has no RLS: name a person only through `IStaffDirectory`, which checks the shop.
- Both review screens use `RequestReview`. Its acceptance is bound to exactly what is shown; keep it so.
- AI model ids are configuration, verified against the provider. Never hard-code them.
- The model is called only through `ModelSession` (ADR 0008): one per attempt, a whole round validated before any tool runs, a
  rejected round ends the turn with the Policy handoff, and a retry resends the same request.
- Every actual call, a retry too, is reserved through `ModelLedger` before it is made and settled after (ADR 0009). A bound that
  is not defensible is denied. Lock order: shop day, shop month, platform month, invocations. Counters equal the sum of their
  invocations' charges. The audit holds metadata only: never customer text, arguments, results, errors or request hashes.
  Real spending stays off (`PlatformMonthlyMicros` 0) until the owner decides otherwise.
- A turn's photos (ADR 0010) are checked under RLS against their message and conversation before storage is read, with no
  transaction open during reads or decoding. The model gets only prepared bytes and a media type: never an ID or a
  path. All selected photos or no model call. `PhotoObservation` only when the model received them. Decoding shares
  `PhotoDecodeGate` with ingestion.
- Anthropic (ADR 0011): nothing leaves the process unless `Assistant:Anthropic:LiveAccess` is set, whatever else is configured;
  `LiveAccessGate` stays directly above the network. SDK retries stay zero. Keep the explicit key, base URL and telemetry off.
  Failures reach the session only through `AnthropicErrors.Sanitize`. No inference without a defensible bound (section 4).
- Evals (ADR 0012): fixtures are versioned; never tune a prompt on `heldout` cases. Keep model behaviour and application
  enforcement graded apart, and incomplete evidence never a pass. CI runs offline replay only: no credential, no provider
  request. A model-reported hazard (`hand_off` with `hazard`) ends through `TurnEndings` with the approved text.
- Counter (ADR 0013): a `Counter` account reaches `/api/counter` only; the default policy admits owners and staff only.
  A session is found by its ID and the signed-in device, never by its reference. No model runs on counter messages.
- Backups (ADR 0015): encrypted with age to public keys only; plaintext only in the tool's tmpfs. A restore goes only into a
  new project and checks the whole backup first. Retention runs only after a verified backup. No Data Protection keys or
  `.env.production` in a backup. The host scripts always reopen the database and restart SnapFix.
- HTTPS (ADR 0016): Kestrel serves it with a certificate from the shop's own CA; `TlsCertificateCheck` refuses to start on a
  missing, expired, mismatched or foreign one. Publish HTTPS on `SNAPFIX_LAN_IP` only, plain HTTP on 127.0.0.1 only, and
  never the database or storage. The CA key lives only on its disk: never in a backup, a log or the repo. Never trust
  forwarded headers; on Docker Desktop every device shares one client address. Never tell anyone to bypass a certificate warning.
- Accounts (ADR 0018, 0019): only `admin reset-password` sets an owner's password, never from an argument. Owners manage only
  their own shop's Staff and Counter accounts (`/api/accounts`), never an owner; a disabled account is refused at sign-in and
  on every request (`ShopSignInManager`); a temporary staff password admits only the session and the password change. The security stamp is checked on every request (`ValidationInterval` zero): do not cache it. Password
  changes are rate limited per account, never per address. Security events log IDs only.
- Jobs (ADR 0020): `/api/jobs` is owner-only and platform-scoped: name the shop from the cookie in every statement. Only a
  photo clean-up or a stock fill is retried by hand; any other dead job is only marked handled, never resent. Each action is one conditional
  UPDATE, logged after it commits. Retention never touches unfinished, leased or unresolved dead jobs. A stuck runner never
  fails readiness.
- Shops (ADR 0021): only `admin deactivate-shop`/`activate-shop` change `is_active`. Deactivating replaces every stamp and
  withdraws queued replies in one transaction, after advancing the switch's version (turns hold it `FOR SHARE`); the shop
  row is locked `FOR NO KEY UPDATE`. Reactivating revives no turn, sign-in or reply. An inactive shop is checked uncached at sign-in,
  on every request, at ingestion (opt-outs only), in turns (after the hazard check) and before every hand-over. List limits
  are counted under `ListLimits.LockAsync`. Inbox paging polls only the newest page and fills gaps; never refetch every page.
- Stock (ADR 0027): a balance changes only with its movement, under `StockBalanceLock`; `stock_movements` is append-only. Parts are
  locked last (after the work order, sessions, estimate and terms), all of them in one `PartOrder` sort. Only an approval and
  `StockFillJob` reserve; whatever frees or adds stock enqueues a `StockFill` job in its own transaction. A use takes only units
  reserved for its work order, within what was approved over all its revisions; a return names the use it reverses; an owner's waiver
  opens the repair gate and nothing else: no stock, and nothing is used against it. Repair does not start with a shortfall. Costs are
  for owners: never in a work order, estimate, counter or other staff response. Keep four decimals; round only what is shown.
  A receipt, count or write-off carries its form's one-time `submissionId`: under the part's lock a repeat is answered before any
  rule, and the same ID with anything different is refused. The web form keeps the ID and its fields until an answer arrives.
- Sign-in keys and limits (ADR 0023): in production the Data Protection keys are encrypted with their own certificate
  (`signin-keys.pfx`, never the HTTPS one); at start the API removes any key not encrypted to it. Never log, back up or
  commit the certificate or `SNAPFIX_SIGNIN_KEY_PASSWORD`. Sign-ins are limited per normalised account (bounded, keyed
  buckets; never a per-address dictionary) and per installation, with one identical 429. Keep lockout and generic errors.
- Photo store (ADR 0022): no Azurite in an active configuration. Backups record `files-v1`; an older Azurite backup restores
  only without photos, otherwise with its own release. An upgrade from Azurite refuses an installation with photos, backs up
  with the previous release's tool, and keeps the `blobdata` volume (`docker-compose.legacy-azurite.yml` is for going back only).
- Upgrades (ADR 0017): in production `up` never migrates, and the API starts only on a database at exactly its own version
  (`DatabaseVersionGate`). Only the upgrade script migrates: lock, pinned images, backup with the app's role kept out, then
  migrate. Never restart an older version unless the database is at exactly its version. Backup, restore and upgrade share
  one lock. The scripts say a version runs only once Docker's health check calls it healthy, never on `up --wait`'s exit code
  alone; before the API stops, nothing recreates the database (`up --no-recreate`, `run --no-deps`).
