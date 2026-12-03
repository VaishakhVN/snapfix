# SnapFix: Milestone 1 handoff

Written 2026-12-02 for a fresh Claude chat that will work on Milestone 2. Verified against `main` at
`c1b252e`; this document was added afterwards. **Live state beats this file:** run §12 before trusting it.

| Read | For |
|---|---|
| [`plan.md`](plan.md) | The approved plan (source of truth for requirements) and recorded deviations |
| [`adr/`](adr) | Why the architecture is the way it is |
| [`../CLAUDE.md`](../CLAUDE.md) | Commands and rules that are easy to get wrong |
| [`session-handoff.md`](session-handoff.md) | History: the 2026-11-25 pause, with corrections |

## 1. Project goals

SnapFix is a multi-tenant SaaS for independent electronics repair shops. Its differentiator is an AI front
desk: customers message a shop, send photos, get safe preliminary troubleshooting and ask for an
appointment. Work orders, inventory, estimates, invoicing and a dashboard come later.

The owner is a solo developer with professional C#/.NET experience. SnapFix is an educational portfolio
project meant to be production quality, so explaining decisions matters as much as shipping.

Fixed product decisions:
- Not US-only. Time zone, currency and locale belong to each shop.
- Messaging is channel-agnostic; the first slice uses a **simulated** channel.
- **The AI proposes; staff decide.** It never invents availability, diagnoses, inventory or prices.
- AI model IDs are configuration, verified against the provider.
- Everything runs locally in Docker. Azure comes in Milestone 7.

## 2. Architecture

```
Browser (React SPA) ── one origin, cookie auth ──► SnapFix.Api (ASP.NET Core)
                                                    ├─ Modules/Identity
                                                    ├─ Modules/Shops
                                                    └─ Infrastructure (tenancy, persistence, web)
                                                          │ connects as snapfix_app
                                                          ▼
migrator image (one-shot, snapfix_migrator) ────────► PostgreSQL 17 with row-level security
```

A tenant request: the cookie's tenant claim → `TenantResolutionMiddleware` → `TenantUnitOfWorkFilter`
opens a transaction and runs `set_config('app.tenant_id', …, true)` → EF query filters and RLS both apply →
commit, or roll back on an error result.

## 3. Completed functionality

Sign in and out, session lookup, and a page showing the signed-in user's own shop. Two seeded development
shops. Endpoints: `GET /api/auth/antiforgery`, `POST /api/auth/login`, `POST /api/auth/logout`,
`GET /api/auth/me`, `GET /api/shop`, `/health/live`, `/health/ready`.

There is no scheduling, messaging, AI or work-order code yet, and nothing can be edited.

## 4. Technology and why

| Choice | Why | Trade-off |
|---|---|---|
| .NET 10 (LTS), ASP.NET Core | The developer's strength; long support | Upgrades are deliberate (Dependabot ignores newer majors) |
| Modular monolith, one project | No distributed-system cost for one developer | Boundaries fail in CI, not at compile time |
| PostgreSQL 17 + RLS | The database itself refuses cross-tenant rows | Every tenant request needs a transaction |
| EF Core, no MediatR or repositories | Less indirection | Endpoints use `AppDbContext` directly |
| ASP.NET Core Identity + cookies | No tokens readable by JavaScript | Password reset and MFA still to build |
| React 19, TypeScript 5.9, Vite, TanStack Query | Internal tool; no SSR needed | TypeScript majors blocked by tooling |
| Testcontainers, Playwright | RLS and cookies need real systems to test | Docker needed; slower |
| Node 24 in CI, Docker and locally | One major everywhere | `@types/node` deliberately stays on 22 for now |

## 5. Engineering decisions to preserve

1. The tenant setting is **transaction-local**. A session-level `SET` could leak through pooling.
2. Two database roles: the migrator owns tables; the app has DML only, with no `BYPASSRLS`.
3. `FORCE ROW LEVEL SECURITY` everywhere tenant-owned; a missing tenant means zero rows.
4. Migrations are a separate step, never run at app startup.
5. No `EnableRetryOnFailure`: it conflicts with explicit transactions.
6. `Maximum Pool Size` is explicit (20 locally); see ADR 0002 for the sizing rule.
7. The OpenAPI document is committed and TypeScript types are generated from it.
8. Antiforgery protects every mutation, including login. `Security:AllowAntiforgeryOverHttp` is local only.

## 6. Testing, CI/CD and security

**Results on `c1b252e`** (local: Windows, Node 24.22.3, .NET SDK 10.0.402, Docker 29.10.1):

| Check | Local | CI (run 47018267761) |
|---|---|---|
| Format; Release build | Clean; 0 warnings | Clean; 0 warnings |
| Backend unit (5 architecture cases among them) | 28 / 28 | 28 / 28 |
| Backend integration (real PostgreSQL) | 31 / 31 | 31 / 31 |
| Lint, typecheck, generated-type drift | Clean | Clean |
| Vitest | 11 / 11 | Step passed |
| Playwright | 5 / 5: once on a clean clone, twice on the preserved database | 5 / 5 |
| `npm audit`; NuGet vulnerability check | 0; 0 | Not run in CI |

**CI** (`ci.yml`): Backend and Frontend in parallel, then E2E. Runs on pull requests and on `main`.
`cancel-in-progress` means a newer push cancels an older run on the same branch, so merge one at a time.
There is no deployment yet.

**Dependabot:** alerts and security updates are on. Newer majors of .NET packages and images, Node,
`@types/node`, PostgreSQL and TypeScript are ignored. Groups take minor and patch updates only.

**Security:** HttpOnly/Secure/SameSite=Strict cookie, antiforgery, lockout, per-IP login rate limit,
security headers, no `Server` header, non-root container, and a ProblemDetails error format. No real
secrets are committed, and none were found in the Git history by a pattern scan.

## 7. Milestone 1 acceptance criteria

Criteria are from `plan.md` §3.

| Criterion | Result | Evidence |
|---|---|---|
| **3.2** Demo 1: clean clone to running app | Pass | Fresh GitHub clone at `c1b252e`, 2 commands, empty database, 86 s; table owner `snapfix_migrator`, API connected as `snapfix_app` |
| Demo 2: Shop A sign-in, details, sign-out redirect | Pass | Playwright; also tested by hand by the owner |
| Demo 3: Shop B sees only Shop B | Pass | Playwright; also tested by hand |
| Demo 4: `psql` as `snapfix_app` | Pass | 0 rows → only Northside in a transaction → 0 after commit, on both databases |
| Demo 5: a PR shows all CI jobs green | Pass | #14, #15, #23 and #24, among others |
| **3.3** Tenant context rules | Pass | `TenantContextTests` |
| Module and infrastructure boundaries | Pass | `ArchitectureTests`; persistence is the documented exception |
| Handlers don't reference `HttpContext` | **Deferred (approved)** | Milestone 3, deviation D3 |
| Migrations apply; no pending model changes | Pass | `MigrationTests` |
| Health 200 / 200 / 503 | Pass (deviation D4) | `HealthTests`; 503 uses an unreachable database |
| Login, cookie flags, 401, lockout, 429 | Pass | `AuthTests` |
| Mutation without antiforgery token rejected | Pass | `AuthTests` (login and logout) |
| 401 when anonymous; own shop when signed in | Pass | `AuthTests`, `ShopTests` |
| RLS 1–2: fails closed; `WITH CHECK` | Pass | `RowLevelSecurityTests` |
| RLS 3: pool leak | Pass | One-connection pool, same backend PID. The test issues the same SQL as `TenantUnitOfWork` rather than calling it |
| RLS 4: 100 interleaved requests | Pass | `ShopTests` |
| RLS 5: role guard; RLS on every `tenant_id` table | Pass, one listed exemption | `DatabaseRoleTests`; `users` is exempt because login precedes the tenant |
| Frontend tests | Pass | 11 Vitest tests |
| E2E tests | Pass | 5 Playwright tests |
| CI runs every planned check on PRs | Pass | `ci.yml`; compose images are built by `up --build` |
| …and they are *required* | **Not enforceable** | GitHub returns 403 for branch protection on a free private repository |
| **3.4** Green locally and in CI, ≤ 15 min | Pass | Usually 3–4 min; slowest observed 11 m 11 s |
| ≤ 3 commands, documented | Pass | README; 2 commands |
| 0 compiler warnings, 0 lint errors | Pass | Table in §6 |
| Dev seed passwords only in two files | Pass (deviation D6) | `git grep`; test fixtures hold separate test-only values |
| ADRs 0001–0003 | Pass | `docs/adr` |

Milestone 1 meets its criteria except for one approved deferral and one platform limitation.

## 8. Technical debt and known limitations

**Security and correctness**
1. **Roles are not enforced.** `Owner` and `Staff` exist, but no endpoint has a role policy. Decide before Milestone 2 adds editing.
2. **No test proves that every tenant endpoint uses `TenantUnitOfWorkFilter`.** Forgetting it fails closed (no rows), but as a confusing bug.
3. **Foreign keys bypass RLS.** PostgreSQL's referential checks ignore policies, so a tenant row could reference another tenant's row unless keys include `tenant_id`. No such reference exists yet.
4. **Login timing for locked accounts** (from reading the code, not measured): a locked account is refused before its password is hashed, so it may answer faster than an unknown email. ADR 0003's timing claim covers unknown emails only.
5. Anyone who knows an email can lock that account (a trade-off of lockout).
6. Password reset, MFA and email confirmation do not exist.

**Operations (Milestone 7):** forwarded headers, persisted Data Protection keys, `AllowedHosts`; E2E covers
only the Development configuration; actions are pinned by tag and images by tag, not digest.

**CI and tooling**
7. Required checks cannot be enforced; merge only green PRs.
8. The Playwright browser is not cached. One download took 7 m 51 s of the 15-minute E2E job limit.
9. `upload-artifact@v7` has never run: the step only runs when E2E fails.
10. `npm audit` and the NuGet check are not CI steps; Dependabot covers this asynchronously.
11. README's inner-loop commands (`dotnet run` + `npm run dev`) have not been verified.
12. The grouping change (#24) can only be confirmed by future Dependabot runs.

**Open dependency items**
- **#18** Testcontainers 4.17 + xUnit 4: fails with `CS0618` at `IntegrationFixture.cs:24`. The build stops there, so xUnit 4 is **untested**. Review separately.
- **#22** dev tooling, opened before #24. It passes CI but mixes the jest-dom 8 and jsdom 31 majors with routine updates. Not reviewed.
- **Alert #2** (`cross-spawn`, critical, development-only): **resolved**. Fixed on `main` by #23 (7.1.2; `npm audit` clean); GitHub closed the alert on 2026-12-03 at 02:31 UTC.

## 9. Milestone 2

### 9.1 Requirements (from `plan.md` §2; do not extend without approval)

- **Build:** shop profile (time zone, currency, locale), weekly business hours plus closures, services with duration and price range, a simple capacity model (N concurrent bench slots), and `GET /api/availability`.
- **Demo:** the owner configures hours and services in the UI, and the availability view shows correct slots.
- **Tests:** slot generation units, including DST transitions in two time zones, closures, capacity, and services longer than the remaining open time; integration tests for the configuration endpoints and RLS; E2E: configure a service, then see it in the availability view.
- `plan.md` §1.4 also applies: NodaTime for scheduling, money as `decimal` + currency code.

### 9.2 Questions to settle first (the plan does not answer these)

1. **What does capacity limit?** Appointments arrive in Milestone 4, so nothing occupies a bench yet. Recommendation: make the slot generator a pure function that takes occupied intervals; pass none in production and test it with synthetic ones.
2. Can `Staff` edit configuration, or only `Owner`? Recommendation: Owner edits, Staff reads.
3. Slot granularity, minimum notice, and how far ahead availability is shown.
4. The plan's tests imply a repair must finish before closing; confirm that. Can hours cross midnight, or have several intervals per day (lunch)?
5. What happens to hours in a DST gap or overlap?
6. Can currency change once services have prices? Is the price range optional?
7. What happens when two people edit the same settings at once?

### 9.3 Proposed implementation plan (**a proposal, not approved**)

Each step is one small PR with its own tests. Explain, get approval, implement, review.

| Step | Content | Proof |
|---|---|---|
| 0 | Settle §9.2; record decisions in an ADR | Approved ADR |
| 1 | Guardrails: role policies; a test that every tenant endpoint has the filter | Test fails when a filter is removed |
| 2 | Pure slot generator in `Modules/Scheduling/Domain` with NodaTime, no database | DST, closure, capacity and duration unit tests |
| 3 | Edit the shop profile (`PUT`, validation, antiforgery, role policy) | Integration tests, cross-tenant test |
| 4 | Hours, closures, services, capacity: tables with `EnableTenantRls` and keys that include `tenant_id` | RLS, role-guard and cross-tenant reference tests |
| 5 | `GET /api/availability` | Integration tests; contract and types regenerated |
| 6 | Configuration and availability UI | Vitest |
| 7 | E2E and milestone audit | Playwright; acceptance table like §7 |

Why the generator comes before tables: it holds the hard logic, and as a pure function it can be tested
exhaustively without a database. Why guardrails come first: Milestone 2 adds the first writes.

### 9.4 Traps

- `ArchitectureTests.Expected_modules_exist` lists `Identity` and `Shops`; a new module must be added there.
- Scheduling may use Shops only through `Shops.Contracts`. Today that namespace holds only `ShopResponse`.
- `Domain` types may not reference EF Core, ASP.NET Core or Npgsql. Adding NodaTime there is a decision to record.
- After an API change: `UPDATE_OPENAPI_SNAPSHOT=1`, then `npm run gen:api`.
- E2E tests share one seeded database and run in parallel. Tests that write need isolated data.

## 10. Interview-relevant knowledge

- **How do you stop tenant leaks?** Two independent layers (EF filters, RLS), a fail-closed policy, an unprivileged role, and tests that bypass the application.
- **Why transaction-local?** Connections are pooled; sessions outlive requests. Transaction scope also suits PgBouncer.
- **How do you know the tests work?** Mutation checks: removing the RLS policy failed 6 tests; a deliberate cross-module reference failed the architecture test.
- **A production bug found early:** pool size 100 equals `max_connections` 100; 100 concurrent requests returned 500s.
- **Why both integration and E2E?** In-memory tests ran over HTTPS; only E2E exposed antiforgery failing over HTTP.
- **Why not microservices or JWT?** See ADRs 0001 and 0003; know when each would be right.
- **Supply chain:** check publisher, provenance, integrity and the actual diff. `cross-spawn` 7.1.2 was preferred over the minimum fix because 7.1.0 had a regression.
- **Triage by reachability:** a critical development-only alert was fixed promptly, without treating it as a production incident.
- **Green isn't proof:** skipped steps, stale base branches and stopped builds all look reassuring.

Mistakes worth being able to discuss: a cause stated without evidence (#4), the wrong advisory ID recorded
for #16, xUnit 4 declared cleared when it had never run, and a background script whose child process
outlived its stop. Each was found by re-checking a claim against its source, and corrected in the record.

## 11. Working agreement

- One Claude chat per milestone. Explain the reasoning; involve the owner in decisions.
- Get approval before commits, pushes, merges, new dependencies and settings changes.
- Small PRs, green on an up-to-date branch, merged individually in the foreground; confirm `main` before the next. No autonomous merge scripts.
- Separate verified facts from assumptions, and say what was not checked.
- No scope beyond the approved milestone. Never run `docker compose down -v` on the main stack.

## 12. Starting a fresh chat

Open a new chat in this repository and paste:

> We are starting SnapFix Milestone 2. Read `CLAUDE.md`, `docs/milestone-1-handoff.md`, `docs/plan.md` and
> `docs/adr/` in full. Then do a read-only check that the live state matches the handoff (Git, CI, open PRs,
> Dependabot alerts, Docker) and report any differences. Do not write code yet. Walk me through the open
> questions in §9.2 one at a time, with your recommendation and the trade-offs, so we can agree the
> Milestone 2 design before implementing anything.

Read-only checks:

```bash
git status --short --branch
git log --oneline -5
gh run list --workflow ci.yml --branch main --limit 3
gh pr list --state open
gh api repos/VaishakhVN/snapfix/dependabot/alerts --jq '.[] | "\(.number) \(.state) \(.security_advisory.severity)"'
node --version
docker volume ls
```

Expect: a clean `main`, green CI, #18 and possibly #22 (or its replacement) open, Node 24, and the volume
`snapfix_pgdata`. In Git Bash, do not put a leading `/` on `gh api` paths.
