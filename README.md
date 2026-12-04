# SnapFix

SaaS for independent electronics repair shops, built around an AI front desk that collects
problems and photos from customers and proposes appointments for staff to confirm.

**Status:** Milestone 4. Owners configure the shop; owners and staff read customers' messages and photos in an inbox, reply,
and confirm, change, reject or cancel appointments. A scripted assistant collects the problem and passes on requests; only
staff book. Customers are played in a simulator: no real channel and no real AI model is connected. Use invented data only.
Multi-tenant isolation is enforced by PostgreSQL row-level security, and CI covers unit,
integration and end-to-end tests.

## Stack

| Layer | Technology |
|---|---|
| API | ASP.NET Core (.NET 10), EF Core + Npgsql, ASP.NET Core Identity (cookie auth) |
| Web | React 19, TypeScript, Vite, TanStack Query, React Router |
| Database | PostgreSQL 17 with row-level security |
| Photos | Azure Blob Storage (Azurite locally), SkiaSharp |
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

Each shop also has a counter device, `counter@northside.test` and `counter@harbour.test`, with the same password. It reaches
the counter tablet only (ADR 0013).

Reset everything (including the database) with `docker compose down -v`.

### Try the assistant

The local stack has a scripted assistant (`Assistant__Provider: Fake`), which refuses to start without the simulator. It is off
in every shop. As the owner: add weekly hours and a service, then **Assistant** → **Turn the assistant on**. In the
**Simulator**, write as a customer, waiting for each answer: `Hello`, the device (`A Pixel 7 phone`), the problem (`It is
slow`), `No`, the service's name, and the number of a time. Then decide the request under **Requests** or in the conversation.
Any other answer, or `person`, hands over to staff. After staff let the assistant answer again, `Hello` starts over.

### Try the counter tablet

Sign in as a counter device: the page goes to `/counter`. As the owner, first add weekly hours and a service. A customer gives the
device and problem, answers three safety questions, chooses a time and leaves a name and phone number. Staff decide the request
under **Requests**, where it is listed by its `K-…` reference; the tablet shows the outcome. **Finish** starts over for the next
customer, and so do 3 minutes without a touch.

### Inner-loop development

Use the compose database and photo storage (Azurite) with a hot-reloading API and SPA (requires .NET SDK 10 and Node ≥ 22.22):

```bash
docker compose up -d postgres migrate azurite
dotnet run --project src/SnapFix.Api        # http://localhost:5080
cd web && npm install && npm run dev        # http://localhost:5173 (proxies /api)
```

## Run it in a shop (production mode)

`docker-compose.prod.yml` runs SnapFix on the shop's own computer (M6 Part B, [ADR 0014](docs/adr/0014-production-run-mode.md)).
It has no seeder, no simulator and no assistant provider, and its storage has an account and key of its own. The API refuses
to start in Production if any development setting is on, and names each one (`ProductionGuard`). The counter stays off until
the hazard wording has been reviewed ([pre-pilot review](docs/pre-pilot-review.md)).

```bash
cp .env.production.example .env.production   # replace every CHANGE_ME; keep the file private and backed up
docker compose -f docker-compose.prod.yml --env-file .env.production up -d --build --wait
```

Until the HTTPS PR, the API listens on this computer only: <http://localhost:8080>. Sign-ins survive restarts and upgrades,
because their keys are kept on the `dpkeys` volume.

### Accounts

There is no seeder. Create the shop and its first owner together, then add staff and counter devices. Type each password
when asked; it is hidden. A script can pipe it in on standard input (`-T`). A password is never an argument.

```bash
docker compose -f docker-compose.prod.yml --env-file .env.production run --rm api   admin create-shop --name "Northside Phone Repair" --time-zone America/Chicago --currency USD --locale en-US   --owner-email owner@example.com
# prints: Created shop <SHOP_ID> with its owner owner@example.com.
docker compose -f docker-compose.prod.yml --env-file .env.production run --rm api   admin add-staff --shop <SHOP_ID> --email staff@example.com
docker compose -f docker-compose.prod.yml --env-file .env.production run --rm api   admin add-counter-device --shop <SHOP_ID> --email counter@example.com
```

Exit codes:
- 0: created.
- 1: failed, and nothing was changed.
- 2: usage.
- 3: the account exists already. Nothing was changed, and **its password was not reset**.

Each command creates everything or nothing. Resetting a forgotten password, and managing staff and devices from the app, are
not built yet (see the session handoff).

### Production smoke test

`node scripts/production-smoke.mjs` (needs Docker and openssl) runs the production stack in a throwaway Compose project,
`snapfix-prod-smoke`, and removes its volumes afterwards. It checks:
- every refusal;
- the account commands, including a failed and a repeated run;
- a sign-in over HTTPS that still works after the API's container is recreated.

It uses a throwaway certificate. CI runs it as **Production smoke**.

## Tests

```bash
dotnet test SnapFix.slnx                    # unit + integration (needs Docker for Testcontainers)
(cd web && npm test)                        # frontend unit tests

# End-to-end (Playwright), on a stack and database of its own. It uses ports 8080, 5432 and 10000.
export COMPOSE_PROJECT_NAME=snapfix-e2e     # PowerShell: $env:COMPOSE_PROJECT_NAME = "snapfix-e2e"
docker compose up -d --build --wait
(cd web && npm run e2e)
docker compose -p snapfix-e2e down -v       # deletes only the snapfix-e2e database and photos
unset COMPOSE_PROJECT_NAME                  # PowerShell: Remove-Item Env:COMPOSE_PROJECT_NAME
```

Tests that write create their own shop in the project named by `COMPOSE_PROJECT_NAME`. They refuse to run
without it, and on `snapfix`, so they never change the everyday database. Name the
project in `down -v`, as above: a bare one can delete the everyday database.

| Suite | What it proves |
|---|---|
| `tests/SnapFix.UnitTests` | Tenant context rules, domain validation, EF tenant guards, slot generation, photo cleaning, hazard and reply rules, module boundaries (architecture tests) |
| `tests/SnapFix.IntegrationTests` | Real PostgreSQL and Azurite: RLS policies, pooled-connection isolation, DB role privileges, auth/cookies/antiforgery/lockout/rate limiting, messages, photos, opt-out, jobs and delivery (including killed processes), bookings and their races, assistant turns, health, OpenAPI contract |
| `web/src/**/*.test.tsx` | Every screen, including polling, lost answers and conflicts; route guard; API client (antiforgery header, retry, problem details) |
| `web/e2e` | The real stack in a browser: sign in/out, tenant separation, cookie flags, configuring a shop and seeing its availability, the customer-to-staff round trip with photos, opt-out, the assistant from first message to confirmed appointment |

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

### Upgrading an existing database

Starting the stack applies migrations, so check existing data first. In this order:

1. Update the code, but do not start the stack.
2. Run the preflight. It starts only PostgreSQL, reads each shop under its own tenant and changes nothing:
   ```bash
   docker compose run --rm --build preflight
   ```
3. **If it fails or is inconclusive (exit code 1), stop.** Do not start the new version. Correct the
   reported data, or find out why the database has migrations but no shops, and run it again.
4. Only after `Preflight passed.`, start the new version: `docker compose up --build`.

A **confirmed fresh database** also passes: the report says `Fresh database: True`, which means neither
the migration history nor the `tenants` table exists yet. A database that was migrated but has no shops
is not fresh and is reported as inconclusive. A first run from a clean clone needs no preflight.

Nothing enforces this order yet; automated deployments must (Milestone 7).

## Architecture

- [ADR 0001: Modular monolith](docs/adr/0001-modular-monolith.md)
- [ADR 0002: Tenancy with PostgreSQL row-level security](docs/adr/0002-tenancy-rls.md)
- [ADR 0003: Cookie authentication and antiforgery](docs/adr/0003-cookie-auth.md)
- [ADR 0004: Shop configuration and availability](docs/adr/0004-shop-configuration-and-availability.md)
- [ADR 0005: Conversations, photos and jobs](docs/adr/0005-conversations-jobs-and-photos.md)
- [ADR 0006: Assistant, proposals and appointments](docs/adr/0006-assistant-proposals-and-appointments.md)
- [ADR 0007: Job lanes and hazards at ingestion](docs/adr/0007-job-lanes-and-hazards-at-ingestion.md)
- [ADR 0008: The model session](docs/adr/0008-model-session.md)
- [ADR 0009: The model usage ledger](docs/adr/0009-model-usage-ledger.md)
- [ADR 0010: Photos for the model](docs/adr/0010-photos-for-the-model.md)
- [ADR 0011: The Anthropic provider adapter](docs/adr/0011-anthropic-provider-adapter.md)
- [ADR 0012: The evaluation harness, offline](docs/adr/0012-evaluation-harness.md)
- [ADR 0013: The counter channel](docs/adr/0013-counter-channel.md)
- [ADR 0014: Production run mode and account setup](docs/adr/0014-production-run-mode.md)

## Security and license

Report a vulnerability privately, as described in [SECURITY.md](SECURITY.md). SnapFix is released under the
[MIT License](LICENSE). Its dependencies are under permissive licenses (MIT, Apache-2.0, BSD); some build tools that are
never shipped use MPL-2.0 or CC-BY-4.0.
