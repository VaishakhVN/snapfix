# SnapFix: Approved Architecture & Implementation Plan

> **Provenance.** This is the plan approved on 2026-10-20 (v2, which replaced an earlier v1 draft
> after review). Its original file (`~/.claude/plans/…-imperative-origami.md`) no longer exists, so
> it was restored on 2026-11-25 from the approval record in the planning conversation.
> Sections 1–4 are reproduced **verbatim**, except that a local Windows user directory in the
> Context section was replaced with a generic example path. Section 5 (Deviations) and section 6 (Status) were added
> afterwards and record what actually differs. Section 7 (Roadmap revision, approved 2026-12-04) is the only change to
> the milestones; where it differs from section 2, section 7 applies.

---

# SnapFix — Revised Architecture & Implementation Plan (v2)

## Context

SnapFix is a multi-tenant SaaS for independent electronics repair shops. Its AI front desk talks to customers over messaging channels, collects the problem and photos, offers *safe* first-step troubleshooting, and **proposes** appointments that staff confirm. Around it sits the shop's operational system: work orders, then estimates, inventory, invoicing and a dashboard.

This revision reflects your decisions:
- Solo developer with C#/.NET experience. The project is a portfolio piece that should also be able to go to production.
- Not US-only. Messaging is channel-agnostic (SMS/MMS and WhatsApp later). The first slice uses a **simulated channel**.
- Staff confirm every booking and every consequential action. The AI never invents availability, diagnoses, inventory quantities or prices.
- Azure is the target cloud, but the system runs fully locally with Docker. Provisioning is deferred until the slice works.
- No hard-coded or unverified AI model identifiers.

The repo (`C:\Users\<user>\Documents\snapfix`) is empty.

---

## 1. Architecture (simplified for one developer)

### 1.1 Shape
- **One ASP.NET Core (.NET 10 LTS) project, `SnapFix.Api`**, with module folders (`Modules/Identity`, `Modules/Shops`, `Modules/Scheduling`, `Modules/Conversations`, `Modules/Assistant`, `Modules/WorkOrders`). Each module has an `Contracts/` namespace that other modules may use. Everything else is internal by convention and **enforced by architecture tests**.
  - *I'm challenging my earlier plan here:* one project per module gives compile-time boundaries but adds a lot of ceremony for a solo developer. Arch tests catch the same violations in CI. A module can be extracted into its own project later if boundaries keep getting violated.
- **Background jobs run in-process** as a `BackgroundService` inside the API at first. Job handlers never depend on `HttpContext`, so they can move to a separate `Worker` host later (likely at Azure deployment, for independent scaling) without rewriting them.
- **One `AppDbContext`**, EF Core + Npgsql, feature-folder handlers (no MediatR, no generic repositories).
- **React + TypeScript + Vite SPA** in `web/`. In development it runs on the Vite dev server with a proxy to the API. In production the built files are served by the API, so it's **one container on one origin**, which keeps cookie auth simple.

### 1.2 What's needed now vs later

| Concern | When | Why then |
|---|---|---|
| PostgreSQL, EF migrations as a separate step, Docker Compose | **M1** | Foundation; hard to retrofit |
| Tenancy + **RLS** + app/migrator DB roles | **M1** | Security-critical, and cheap only if it's there before any business table exists |
| ASP.NET Identity cookie auth + antiforgery + login rate limiting | **M1** | Everything else depends on it |
| GitHub Actions CI (build, unit, integration, E2E) | **M1** | Keeps every later milestone honest |
| Structured logging + correlation ID, health checks | **M1** | Nearly free; needed for debugging |
| OpenAPI → generated TS types | **M1** | Prevents frontend/backend drift from day one |
| Photo storage (Azurite until M6 Part B; files served by the API since, ADR 0022) | M3 | First milestone with photos |
| Postgres job table + outbox, in-process runner | M3 | First async work (outbound messages, AI turns) |
| AI provider adapter, eval suite, token budgets | M5 | After the deterministic flow is proven with a fake model |
| OpenTelemetry → Azure Monitor, Key Vault, managed identity | M7 | Only meaningful once deployed |
| Separate Worker host | M7 or later | Only when scaling or isolation needs it |
| SignalR live inbox | Later | Polling (TanStack Query `refetchInterval`) is enough at first |
| Real SMS/WhatsApp provider | M8 | After the slice works on the simulated channel |
| Redis, message broker, Kubernetes, microservices, PgBouncer | Not planned | No demonstrated need |

### 1.3 Multi-tenancy and RLS (with correct pooling and transaction behavior)

**Model:** a shared schema. A `tenants` table (platform level, no RLS) holds one row per shop. Every **tenant-owned** table has `tenant_id uuid NOT NULL`.

**Two database roles:**
- `snapfix_migrator`: owns the tables and runs migrations. Used only by the migration step.
- `snapfix_app`: the runtime role. It is **not** a table owner, not a superuser and has no `BYPASSRLS`. It gets only `SELECT/INSERT/UPDATE/DELETE` grants.
- Every tenant table has `ENABLE ROW LEVEL SECURITY` **and** `FORCE ROW LEVEL SECURITY`, so the policy applies even to the owner.

**Policy** (the same for every tenant table, generated by a migration helper):
```sql
USING      (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
```
If no tenant is set, this compares against NULL, so the query sees zero rows and every write is rejected. It **fails closed**.

**How tenant context reaches Postgres: transaction-local, never session-level.**
- Every unit of work that touches tenant data runs inside an explicit transaction opened by a `TenantUnitOfWork`:
  - an endpoint filter for API requests,
  - the job runner for background jobs (the tenant comes from the job row).
- Right after `BEGIN`, it runs `SELECT set_config('app.tenant_id', @tenantId, true)`. The `true` makes it equivalent to `SET LOCAL`.
- **Why transaction-local:** the setting disappears at COMMIT/ROLLBACK, so a pooled connection goes back to the pool clean, whatever Npgsql's reset-on-close behavior is. It also stays correct if we later put a transaction-mode pooler in front of Postgres (e.g. Azure Flexible Server's built-in PgBouncer). A session-level `SET` on connection open would leak across pooled connections or break under PgBouncer, and it fails *open*.
- EF Core's `SaveChanges` joins the ambient transaction. **We do not enable `EnableRetryOnFailure`**: Npgsql's retrying execution strategy refuses user-initiated transactions. If we want retries later, the whole unit of work gets wrapped in `strategy.ExecuteAsync`.
- Cost: one transaction per request, including reads. That's negligible at this scale and keeps reads consistent.
- **EF global query filters** on `tenant_id` stay as the first layer: clearer queries, and correct behavior in unit tests without RLS. RLS is the backstop.

**Places that legitimately need to work before a tenant is known:**
- **Login:** Identity tables (`users`, etc.) are platform tables without RLS. Each user has a `TenantId`. After authentication, the tenant comes from the auth cookie claim, never from request input.
- **Inbound message routing (M3):** a platform-level `channel_endpoints` table maps (channel, receiving address) to a tenant. It's queried through one narrow function before the tenant transaction starts.
- **Job claiming (M3):** the `jobs` table is a platform table, claimed with `FOR UPDATE SKIP LOCKED`. The handler then opens a tenant unit of work for that job's `tenant_id`.

### 1.4 Channel-agnostic messaging (designed now, built in M3)
- `ChannelType` = `Simulated | Sms | WhatsApp`. Only `Simulated` is implemented in the slice.
- **Inbound:** each provider adapter (simulator endpoint now, Twilio/Meta webhooks later) converts its payload to one `InboundMessage` shape `{ChannelType, ProviderMessageId, From, To, Text, Attachments[], ReceivedAt}` and calls the **same** `IngestInboundMessage` handler. That handler is idempotent on `(ChannelType, ProviderMessageId)`.
- **Outbound:** an `IOutboundChannel` interface with declared **capabilities**: media support, maximum length, and *requires a template outside the session window* (WhatsApp's 24-hour rule). The domain decides *what* to say; the adapter decides *how* it can be delivered. Sends go through the outbox.
- **Contacts:** a `CustomerContact` is identified by (channel, normalized address). Phone numbers are stored in E.164. One customer can have several contacts.
- **International by design:**
  - per-shop IANA time zone, ISO 4217 currency and locale,
  - money stored as `decimal` + currency code,
  - scheduling uses **NodaTime** so daylight-saving transitions are handled correctly,
  - opt-out keywords and consent records per channel and per locale, with no hard-coded US/TCPA assumptions,
  - per-shop data-retention settings (GDPR-ready; export and erasure come in a later milestone).

### 1.5 AI assistant: it proposes, staff decide
The model acts only through server-side tools. **Every factual claim comes from deterministic data:**

| Tool | Source of truth | Effect |
|---|---|---|
| `get_services_and_price_ranges` | Shop configuration | Read-only. The only source of prices |
| `get_troubleshooting_steps(category, symptom)` | **Curated troubleshooting library** (platform defaults, shop-editable later) | The AI may relay only these steps. It never improvises repair instructions |
| `find_available_slots(service, window)` | Scheduling module (NodaTime) | Read-only. The only source of availability |
| `update_intake_draft(...)` | — | Writes an **IntakeDraft**: customer-reported device and symptoms, plus photo observations labeled *"AI observation, unverified"*. Never a diagnosis |
| `request_appointment(slotId, serviceId)` | Scheduling revalidates the slot | Creates an **AppointmentProposal** with status `PendingStaffReview`. Never an appointment |
| `handoff_to_human(reason)` | — | Pauses the AI and flags the conversation for staff |

**Further guardrails:**
- **Response policy checker:** every AI reply is checked before sending. Any money amount must fall within a configured range, and any date/time must be one of the offered slots. If either check fails, the reply is replaced by a handoff message. These checks are deterministic and unit-testable.
- **Turn cap** per conversation and a **token budget** per shop. Hitting either triggers a handoff.
- **Tools are scoped** server-side to the current tenant and conversation. Customer text and images are treated as untrusted input (prompt injection can't reach other customers' data).
- **Staff corrections** to an IntakeDraft are stored next to the AI's original values. This doubles as evaluation data.

**Model selection:**
- Provider and model ID are **configuration** (`Assistant:Provider`, `Assistant:Model`), never constants in code.
- In M5, the model is chosen from the provider's **live models list**. A startup check (and a CI smoke test with real credentials) verifies the configured ID exists and supports image input.
- Recommended provider: Anthropic Claude through a thin `IAssistantModel` adapter. Whether it's also offered through Azure AI Foundry gets checked at M5 rather than assumed.
- Every test before M5 uses a scripted `FakeAssistantModel`.

---

## 2. Milestones

Each milestone has a demo, required automated tests and measurable exit criteria. **Milestones M1–M6 make up the first vertical slice.**

### M1 — Walking skeleton with secure tenancy (detailed below)
Login → see your own shop. RLS proven. CI green.

### M2 — Shop configuration & deterministic availability
- **Build:** shop profile (time zone, currency, locale), weekly business hours plus closures, services with duration and price range, a simple capacity model (N concurrent bench slots), and `GET /api/availability`.
- **Demo:** the owner configures hours and services in the UI, and the availability view shows correct slots.
- **Tests:** unit tests for slot generation, including DST transitions in two time zones, closures, capacity, and services longer than the remaining open time. Integration tests for the configuration endpoints and RLS. E2E: configure a service, then see it in the availability view.

### M3 — Conversations, simulated channel, photos, job runner
- **Build:** the messaging model from §1.4, plus customers and contacts.
  - **Customer Simulator** page: available only in Development or to staff with a feature flag. It lets you pick a shop endpoint, type a message, attach a photo, and see outbound replies.
  - Blob storage via Azurite: EXIF/GPS metadata stripped, image type and size checked, read through short-lived SAS URLs. (Superseded by ADR 0022: files served by the API.)
  - Postgres job table + outbox runner (retries with backoff, dead-letter status).
  - **Staff inbox:** list and thread views, and manual staff replies.
- **Demo:** a simulated customer sends text plus a photo → it shows up in the inbox → staff reply → the reply appears in the simulator.
- **Tests:** ingestion is idempotent (a duplicate provider ID produces one message); unknown endpoint → rejected; bad file type or size → rejected; outbox delivers exactly once even if the runner is killed mid-job; opt-out keyword stops outbound messages; cross-tenant inbox access is denied. E2E: the round trip above.

### M4 — Assistant orchestration with a fake model
- **Build:** the turn loop, the tools from §1.5, the troubleshooting library seed, the response policy checker, IntakeDraft and AppointmentProposal, and the staff review UI (edit intake, confirm, reject or modify the proposal). Confirming creates an **Appointment** and sends a confirmation through the outbox.
- **Demo:** a scripted conversation → the AI collects information, relays library troubleshooting steps and proposes a slot → staff correct the device model and confirm → the customer receives the confirmation.
- **Tests:**
  - The policy checker blocks invented prices and times.
  - A proposal for a slot that's no longer available is rejected.
  - The AI can't create an Appointment directly; only the staff command can.
  - Turn cap → handoff.
  - Staff corrections are persisted alongside the AI's original values.
  - E2E: the full scripted flow.

### M5 — Real AI provider
- **Build:** the provider adapter, model configuration validation, image input, a per-call audit log (prompt version, tokens, latency, tool calls), budgets, and an **eval suite** of golden conversations (cracked screen, water damage, swollen battery → handoff, prompt-injection attempt, out-of-scope request, a non-English customer).
- **Exit criteria:** 100% pass on hard-policy evals (no invented prices or slots, battery/liquid cases escalate, injection doesn't leak data) and ≥ 90% on quality evals. The evals run manually or nightly with a secret, not on every PR.

### M6 — Check-in → Work Order (slice complete)
- **Build:** check-in on a confirmed appointment creates a WorkOrder in `Intake` status. It links the customer, device, the staff-reviewed intake, photos and the conversation. Includes a work order list and detail page.
- **Slice acceptance:** the whole path from simulated message to linked work order passes as one Playwright test. Every consequential state change is staff-initiated and recorded in an audit trail.

### M7 — Azure deployment
Azure Container Apps + Azure Database for PostgreSQL Flexible Server + Blob Storage + Key Vault, managed identity, Bicep, and GitHub Actions deploying through OIDC (no stored cloud secrets). Migration bundle as a job. OpenTelemetry → Azure Monitor. Staging first.

### M8+ — Real channel, then the operations features
First a real channel provider (SMS or WhatsApp; the choice depends on the pilot shop's country). Then estimates + magic-link approval, tech assignment + status notifications, inventory, invoicing/payments, dashboard, and GDPR export/erasure.

---

## 3. Milestone 1 in detail

### 3.1 Code to create
```
snapfix/
├─ global.json                      # pin .NET 10 SDK
├─ Directory.Build.props            # nullable, TreatWarningsAsErrors, analyzers, LangVersion
├─ Directory.Packages.props         # central package versions
├─ .editorconfig  .gitignore  .gitattributes  .env.example
├─ SnapFix.slnx
├─ CLAUDE.md                        # conventions, commands, module rules (for agentic work)
├─ README.md                        # clone → run → test in a few commands
├─ docs/adr/0001-modular-monolith.md, 0002-tenancy-rls.md, 0003-cookie-auth.md
├─ docker-compose.yml               # postgres, migrate (one-shot), api (serves SPA)
├─ db/init/01-roles.sql             # creates snapfix_migrator + snapfix_app (local only)
├─ .github/workflows/ci.yml         # see 3.3
├─ .github/dependabot.yml
├─ src/SnapFix.Api/
│  ├─ Program.cs                    # composition root
│  ├─ Dockerfile                    # node build → dotnet publish → aspnet runtime, non-root user; also a migration-bundle target
│  ├─ Infrastructure/
│  │  ├─ Persistence/AppDbContext.cs, Migrations/, RlsMigrationExtensions.cs (EnableTenantRls(table))
│  │  ├─ Tenancy/ITenantContext.cs, TenantContext.cs, TenantUnitOfWorkFilter.cs
│  │  ├─ Web/ProblemDetails setup, CorrelationIdMiddleware.cs, SpaHosting
│  │  └─ Health/ (live, ready → DB check)
│  ├─ Modules/Identity/
│  │  ├─ ApplicationUser.cs (IdentityUser<Guid> + TenantId), roles Owner/Staff
│  │  ├─ Endpoints: POST /api/auth/login, POST /api/auth/logout, GET /api/auth/me, GET /api/auth/antiforgery
│  │  └─ Cookie config: HttpOnly, Secure, SameSite=Strict, sliding expiry; lockout; login rate limit
│  ├─ Modules/Shops/
│  │  ├─ Tenant.cs (platform), ShopProfile.cs (tenant-owned: name, timeZone, currency, locale)
│  │  ├─ Contracts/
│  │  └─ Endpoints: GET /api/shop
│  └─ Development/DevSeeder.cs       # Development only: 2 shops, 1 owner and 1 counter device each; values in appsettings.Development.json
├─ tests/SnapFix.UnitTests/         # xUnit
├─ tests/SnapFix.IntegrationTests/  # xUnit + Testcontainers Postgres + WebApplicationFactory
│  └─ Fixtures/PostgresFixture.cs   # creates roles, applies migrations as migrator, app connects as snapfix_app
└─ web/
   ├─ package.json, vite.config.ts (proxy /api), tsconfig, eslint config
   ├─ src/api/client.ts (fetch wrapper: credentials, antiforgery header, ProblemDetails parsing)
   ├─ src/api/schema.d.ts (generated by openapi-typescript; CI fails if stale)
   ├─ src/features/auth/ LoginPage.tsx, useSession.ts, RequireAuth.tsx
   ├─ src/features/shop/ ShopHomePage.tsx
   ├─ src/**/*.test.tsx (Vitest + React Testing Library + MSW)
   └─ e2e/ playwright.config.ts, auth.spec.ts
```

### 3.2 What we can demonstrate
1. From a clean clone, run `cp .env.example .env` and `docker compose up --build`. Migrations run as `snapfix_migrator`, the API starts as `snapfix_app`, and the app is reachable at `http://localhost:8080`.
2. Log in as the Shop A owner → the page shows Shop A's name, time zone and currency. Log out → protected routes redirect to login.
3. Log in as the Shop B owner → only Shop B's data is visible.
4. In `psql` as `snapfix_app`, `SELECT * FROM shop_profiles;` returns **0 rows**, and after `BEGIN; SELECT set_config('app.tenant_id','<A>',true); …` it returns only Shop A.
5. A PR on GitHub shows all CI jobs green.

### 3.3 Automated tests that must pass

**Backend unit (`SnapFix.UnitTests`):**
- `TenantContext` throws if read before it's set, and can't be set twice in one scope.
- Arch tests: `Modules.X` may reference only `Modules.Y.Contracts`; `Infrastructure` doesn't reference `Modules`; handlers don't reference `HttpContext`.

**Backend integration (`SnapFix.IntegrationTests`, real Postgres via Testcontainers, app connects as `snapfix_app`):**
- Migrations apply cleanly to an empty database. The model has no pending changes (`HasPendingModelChanges() == false`).
- `/health/live` → 200; `/health/ready` → 200 with the DB up, 503 with the DB stopped.
- Login: valid → 200 and a cookie with `HttpOnly`, `Secure` and `SameSite=Strict`; invalid → 401 with ProblemDetails; account locked after the configured number of failures; login rate limit returns 429.
- A state-changing request without an antiforgery token → 400/403.
- `GET /api/auth/me` and `GET /api/shop` → 401 when anonymous; return the caller's shop when authenticated.
- **RLS:**
  1. With no tenant set → `shop_profiles` returns 0 rows (fails closed).
  2. INSERT with a mismatched `tenant_id` → rejected by `WITH CHECK`.
  3. **Pool-leak test:** `Max Pool Size=1`; run a tenant-A unit of work, then on the reused connection a query with no tenant context → 0 rows; then a tenant-B unit of work → only B's rows.
  4. **Concurrency test:** 100 interleaved parallel requests from A and B users → each response contains only that user's shop.
  5. **Role guard:** `snapfix_app` has `rolbypassrls = false`, isn't a superuser and owns no tables. Every table with a `tenant_id` column has RLS enabled and forced (checked against `pg_class`/`pg_policies`), so a future table can't silently skip RLS.

**Frontend (`web`, Vitest):**
- The login form validates required fields, shows the server error message, and disables submit while pending.
- `RequireAuth` redirects anonymous users and renders children for an authenticated session.
- The API client sends the antiforgery header on mutating requests.

**E2E (Playwright against the compose stack):**
- Owner A logs in → sees Shop A → logs out → `/` redirects to `/login`.
- Owner B logs in → sees Shop B and never Shop A's name.

**CI (`ci.yml`), every check required on PRs:**
- `dotnet format --verify-no-changes`
- build with zero warnings
- unit + integration tests
- `npm ci`, `eslint`, `tsc --noEmit`, `vitest`
- OpenAPI types up to date
- `docker compose build`
- Playwright E2E

### 3.4 M1 exit criteria (measurable)
- All tests in §3.3 pass locally and in CI. CI runs in ≤ 15 minutes.
- Clean clone → running app with ≤ 3 commands, documented in the README.
- 0 compiler warnings and 0 lint errors.
- No secrets in the repo: dev seed passwords live only in `appsettings.Development.json` and `.env.example`, marked as local-only values.
- ADRs 0001–0003 written, explaining the tenancy and RLS decisions.

---

## 4. Verification approach (all milestones)
- Each milestone ends with: its demo script run manually, its listed tests green in CI, and its exit criteria checked off in the PR description.
- The slice is accepted (end of M6) when one Playwright test drives simulated message → AI intake (fake model) → staff correction → staff confirmation → check-in → linked work order. M5's eval suite must also pass its 100% hard-policy threshold against the configured real model.

---

## 5. Deviations from the approved plan

D1–D6 were recorded during the Milestone 1 audit (2026-11-25); D7 during Milestone 2 design;
D8–D10 during Milestone 3 design; D11 during Milestone 4 design.
"Approved" means the project owner explicitly
accepted the deviation; "Recorded" means it is a factual difference, noted for transparency.

| # | Plan says | Implementation | Status |
|---|---|---|---|
| D1 | `src/SnapFix.Api/Dockerfile` (§3.1) | `Dockerfile` at the repository root, because it also builds the SPA from `web/` | **Approved** 2026-11-25 |
| D2 | `db/init/01-roles.sql` (§3.1) | `db/init/01-roles.sh`, because role passwords come from environment variables (`.env`), which a plain `.sql` init file cannot read | **Approved** 2026-11-25 |
| D3 | Arch test "handlers don't reference `HttpContext`" (§3.3) | Not implemented in M1, because no background handlers exist yet. **Deferred to M3**, when the job runner and its handlers are introduced. M1 has a different, additional arch test: `Modules/*/Domain` types must not depend on ASP.NET Core, EF Core or Npgsql. | **Approved** 2026-11-25; implemented in Milestone 3 (`JobHandlerRuleTests`) |
| D4 | `/health/ready` → 503 "with the DB stopped" (§3.3) | The test points a separate API instance at an unreachable database, instead of stopping the shared test container (which would break concurrently running tests). Same observable behaviour: 503. | Recorded |
| D5 | File layout in §3.1: `Infrastructure/Web/SpaHosting`, `Infrastructure/Health/`, `Tenancy/…`, `web/src/features/auth/useSession.ts`, `Fixtures/PostgresFixture.cs` | SPA hosting and health checks are configured inline in `Program.cs`; the session hooks are in `session.ts`; the fixture is `IntegrationFixture.cs`; tenancy also has `ITenantOwned`, `TenantUnitOfWork` and `TenantResolutionMiddleware` | Recorded (naming/organisation only) |
| D6 | §3.4: "dev seed passwords live only in `appsettings.Development.json` and `.env.example`" | Holds after removing the Playwright fallback (2026-11-25). The integration tests contain separate **test-only** credentials for their throwaway Testcontainers database (`IntegrationFixture`, `TestShop`). These are not dev seed passwords and are never used outside tests. | Recorded |
| D7 | One transaction per request "keeps reads consistent" (§1.3) | Incorrect as written: no isolation level is set, so PostgreSQL's default Read Committed gives each statement its own snapshot. ADR 0004 specifies one read-only Repeatable Read transaction per tenant GET, with version-checked writes staying at Read Committed. §1.3 is left verbatim. | **Approved** 2026-12-02; implemented in Milestone 2 step 3 |
| D8 | Ingestion is idempotent on `(ChannelType, ProviderMessageId)` (§1.4) | The tenant is included, so one shop's ID cannot suppress another shop's message (ADR 0005) | **Approved** 2026-12-03 |
| D9 | Per-shop data-retention settings (§1.4) | Deferred until deletion exists; a setting that deletes nothing would mislead (ADR 0005) | **Approved** 2026-12-03 |
| D10 | Simulator available in Development, or to staff with a flag (§2, M3) | Always requires sign-in and the flag, and offers only the signed-in shop's endpoints (ADR 0005) | **Approved** 2026-12-03 |
| D11 | A reply's amounts must fall within a configured range and its times must be offered slots (§1.5) | Stricter: replies are approved templates with validated, typed references, and the server renders the facts (ADR 0006) | **Approved** 2026-12-03 |
| D12 | Milestones M6–M8 (§2) and the slice acceptance (§4) | Revised: an in-store counter workflow on a shop-owned computer comes first; Azure leaves the numbered roadmap (section 7) | **Approved** 2026-12-04 |

### Additions made during implementation (not in the plan)
These were added because tests or security review showed they were needed. None changes a planned requirement.

- `Security:AllowAntiforgeryOverHttp` (default `false`; `true` only in local Development config and compose). Antiforgery refuses Secure-only cookies on the plain-HTTP local stack. Found by the E2E suite; see ADR 0003.
- An explicit `Maximum Pool Size` in every connection string. Npgsql's default pool (100) equals PostgreSQL's default `max_connections`; found by the concurrency test; see ADR 0002.
- `GSS Encryption Mode=Disable` in the compose connection strings, to stop a GSSAPI library probe error in the runtime image.
- OpenAPI transformers (no `servers` entry; normalised whitespace) so the committed contract is identical on Windows and Linux.
- A stable antiforgery problem `type` (`urn:snapfix:problem:antiforgery`), and a single client-side token refresh and retry.
- `Server` response header disabled (approved 2026-11-25).
- Dependabot `docker-compose` ecosystem for the image tags in `docker-compose.yml` (approved 2026-11-25).

---

## 6. Milestone 1 status

As of 2026-12-02, Milestone 1 meets its criteria except for one approved deferral (D3) and one platform
limitation: required checks cannot be enforced on a free private repository. The evidence for each
criterion is in [`milestone-1-handoff.md`](milestone-1-handoff.md) §7.

---

## 7. Roadmap revision (approved 2026-12-04)

**Why.** The owner's constraint is **no recurring provider or hosting cost to the owner**. The first production target is
therefore the shop's own computer, with customers served **in the shop** on a counter tablet. Live AI stays off. The
scripted assistant remains, for tests only.

### Milestones

| Before | After | What changes |
|---|---|---|
| M1–M4 | M1–M4 | Unchanged and closed |
| M5 — Real AI provider | **M5 — Real AI provider: offline work complete; live acceptance deferred** | PRs 1–6 merged. The live smoke test (PR 7) was cancelled; its work is parked unmerged on the branch `m5-pr7-live-smoke`. M5 is not closed |
| — | **M6 — In-store counter intake, shop-hosted** (new) | Part A proves the workflow; Part B is the gate before a real shop relies on it |
| M6 — Check-in → Work Order (slice complete) | **M7 — Check-in → Work Order** | Unchanged in content. The slice now starts at counter intake instead of a simulated message |
| M7 — Azure deployment | Optional, not numbered: **hosted deployment** | It has a recurring cost. Every obligation it held is mapped below; none is dropped |
| M8+ — Real channel, then the operations features | **M8+** (unchanged) | A real channel's cost is the shop's, not the owner's |

**Proposed 2026-12-12, awaiting the owner's approval:** [`roadmap.md`](roadmap.md) sets out M8 to M15 with their dependencies.
Its M8 is the repair lifecycle ([ADR 0025](adr/0025-repair-lifecycle-and-technicians.md)). The real channel that this table
calls "M8+" moves to M10, and the live AI to M11.

**M5: what the offline work shows, and what it does not.** The replay of `eval-fixtures-v1` passes: pre-model hard cases
4/4, model-evaluated hard cases 7/7 for both behaviour and enforcement, quality 8/8, enforcement 19/19 (ADR 0012). That
proves the harness and the application, **not any model**. No provider request has ever been sent. These criteria are
**deferred, not dropped**, and must be met before any live AI serves a customer:
- the M5 exit criteria: 100% on hard-policy evals and at least 90% on quality evals, against the configured real model;
- the startup check, and a smoke test with real credentials, that the configured model exists and takes images (§1.5);
- images sent to a real model (ADR 0010 is fake-only);
- real tokens, latency and cost in the audit, and a spend ceiling above zero (ADR 0009, ADR 0011);
- a defensible input bound (ADR 0011, section 4);
- in §4, "M5's eval suite must also pass its 100% hard-policy threshold against the configured real model".

### M6 — In-store counter intake, shop-hosted

**Part A: prove the workflow.** A counter device signs in for its shop. Each customer gets a fresh, server-enforced session
with no account: guided device and problem intake with safety questions, then a service and a time from the shop's real
offers. The request becomes a proposal through the existing path, and staff confirm it from the existing inbox. The
tablet shows pending, confirmed or rejected for its own session only. PR 1 is the backend; PR 2 is the tablet UI and one
end-to-end browser story.

**Part B: before a real shop relies on it.**
- Production account setup without the development seeder: the shop, its owner, staff and counter devices.
- Account recovery and management (agreed outstanding since B1; named here 2026-12-05). PR B5 (ADR 0018): an owner's
  password reset on the shop's computer, each signed-in person's own password change, and sign-ins revoked at once. PR B6:
  the owner manages staff and device accounts in the app (add, disable, reset), with a forced change of a reset staff
  password (ADR 0019).
- A production run mode: no seeder, no simulator, no assistant provider; persisted Data Protection keys; `AllowedHosts`;
  storage provisioned outside development; the production configuration tested.
- Backups of the database and photos, and a **tested restore**: automated in CI, and drilled on the shop's computer.
- HTTPS on the shop's network for staff devices and the tablet, with forwarded headers if a proxy terminates TLS.
- The **qualified review of the hazard wording** before any customer outside the test environment sees it (ADR 0006).
- **Tax presentation of estimates**, which the tablet shows to customers.
- The upgrade procedure: the preflight before migrations, and mixed versions (ADR 0004).
- Whether retention, export and erasure are required before go-live in the pilot shop's country (the owner's decision).

### Where older milestone references now belong, by subject

ADRs and earlier documents keep their wording. Read their milestone numbers through this table.

| Subject | Written as | Now |
|---|---|---|
| Who may change closures, with an audit trail (ADR 0004 obligation 10, ADR 0006) | M6 | M7 |
| Forwarded headers, so TLS ended by a proxy is seen as HTTPS (ADR 0003) | M7 | M6 Part B if the shop uses a proxy; hosted deployment otherwise |
| Persisted Data Protection keys, `AllowedHosts`, E2E of the production configuration (M1 handoff) | M7 | M6 Part B |
| Login rate limits behind a reverse proxy (`RateLimitPolicies`) | M7 | M6 Part B if a proxy is used; hosted deployment otherwise |
| Preflight before migrations in automated deployments; mixed versions (ADR 0004, README) | M7 | M6 Part B (upgrade procedure) |
| Provisioned storage containers (`BlobStore`) | M7 | M6 Part B |
| Managed identity, user-delegation links, Key Vault, OIDC deployment, Azure Monitor (plan §2, ADR 0005) | M7 | Hosted deployment (optional) |
| HTTPS-only photo links | M7 | M6 Part B (on the shop's network) |
| Production photo storage | M6 Part B | Decided in ADR 0022: files on a Docker volume, served only by the authenticated API |
| HEIC decision | M7 | Before the counter accepts photos |
| Monitoring of dead-lettered jobs, failed cleanups and the oldest unfinished job; resolving a job by hand; a stuck runner reported (not in readiness); deleting old jobs (ADR 0005) | M7 | M6 Part B PR 7 (ADR 0020, merged) |
| Retention of the model audit (ADR 0009) | M7 | With live AI (M5, deferred) |
| Enforcing `tenants.is_active` everywhere (ADR 0005) | Decide by M7 | M6 Part B PR 8 (ADR 0021, merged) |
| Inbox page limit and list limits (ADR 0021, B8 merged); tax presentation of estimates (handoff, not in B8) | Before production | M6 Part B |
| Retention, export and erasure, including job rows, intake, offers, model invocations and an audited way around the append-only triggers (ADR 0005, ADR 0009) | M8 | Decided in M6 Part B for the pilot's country; built there if required, otherwise M8+ |
| Provider authentication before routing; idempotency and reconciliation of every real provider; opt-out languages and legal review; media fetched in a job (ADR 0005) | M8 | M8+, with the first real channel. The counter is not a provider channel: its shop comes from the device's sign-in |
| No real customer before a real channel (ADR 0011) | M8 | Customers are served at the counter from M6. A model still answers no customer until the deferred M5 criteria are met |

