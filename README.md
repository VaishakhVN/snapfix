# SnapFix

SaaS for independent electronics repair shops, built around an AI front desk that collects
problems and photos from customers and proposes appointments for staff to confirm.

**Status:** Milestone 1, a walking skeleton. You can sign in and see your own shop.
Multi-tenant isolation is enforced by PostgreSQL row-level security, and CI covers unit,
integration and end-to-end tests.

## Stack

| Layer | Technology |
|---|---|
| API | ASP.NET Core (.NET 10), EF Core + Npgsql, ASP.NET Core Identity (cookie auth) |
| Web | React 19, TypeScript, Vite, TanStack Query, React Router |
| Database | PostgreSQL 17 with row-level security |
| Tests | xUnit v3, Testcontainers, NetArchTest, Vitest + Testing Library + MSW, Playwright |
| Delivery | Docker (multi-stage), docker compose, GitHub Actions |

## Run it locally

Requires Docker Desktop.

```bash
cp .env.example .env
docker compose up --build
```

Open http://localhost:8080 and sign in with a seeded owner. The password for both is
`SEED_OWNER_PASSWORD` from `.env`.

| Shop | Email | Region |
|---|---|---|
| Northside Phone Repair | `owner@northside.test` | America/Chicago, USD |
| Harbour Device Clinic | `owner@harbour.test` | Europe/London, GBP |

Reset everything (including the database) with `docker compose down -v`.

### Inner-loop development

Use the compose database with a hot-reloading API and SPA (requires .NET SDK 10 and Node ≥ 22.22):

```bash
docker compose up -d postgres migrate
dotnet run --project src/SnapFix.Api        # http://localhost:5080
cd web && npm install && npm run dev        # http://localhost:5173 (proxies /api)
```

## Tests

```bash
dotnet test SnapFix.slnx                    # unit + integration (needs Docker for Testcontainers)
cd web && npm test                          # frontend unit tests
docker compose up -d --build --wait && cd web && npm run e2e   # end-to-end (Playwright)
```

| Suite | What it proves |
|---|---|
| `tests/SnapFix.UnitTests` | Tenant context rules, domain validation, EF tenant guards, module boundaries (architecture tests) |
| `tests/SnapFix.IntegrationTests` | Real PostgreSQL: RLS policies, pooled-connection isolation, DB role privileges, auth/cookies/antiforgery/lockout/rate limiting, health, OpenAPI contract |
| `web/src/**/*.test.tsx` | Login form behaviour, route guard, API client (antiforgery header, retry, problem details) |
| `web/e2e` | The real stack in a browser: sign in/out, tenant separation, cookie flags |

## Changing the API contract

`web/openapi/snapfix.v1.json` is the committed contract, and the TypeScript types are generated
from it. After an intended API change:

```bash
UPDATE_OPENAPI_SNAPSHOT=1 dotnet test --filter OpenApiContractTests
cd web && npm run gen:api
```

## Database migrations

```bash
dotnet ef migrations add <Name> --project src/SnapFix.Api --output-dir Infrastructure/Persistence/Migrations
```

A table with a `tenant_id` column **must** call `migrationBuilder.EnableTenantRls("<table>")` in
its migration. `DatabaseRoleTests` fails if one doesn't. Migrations run as a separate step (the
`migrate` service / EF bundle), never at app startup.

### Preflight for existing data

Before deploying tighter currency or time-zone rules to a database with shops, run the read-only check
**before** the migration. It inspects every shop under its own tenant and exits with 1 on any problem:

```bash
docker compose run --rm --build preflight
```

## Architecture

- [ADR 0001: Modular monolith](docs/adr/0001-modular-monolith.md)
- [ADR 0002: Tenancy with PostgreSQL row-level security](docs/adr/0002-tenancy-rls.md)
- [ADR 0003: Cookie authentication and antiforgery](docs/adr/0003-cookie-auth.md)
