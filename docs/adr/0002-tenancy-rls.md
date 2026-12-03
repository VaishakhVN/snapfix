# ADR 0002: Multi-tenancy with a shared schema and PostgreSQL row-level security

- Status: Accepted
- Date: 2026-10-20

## Context
Every shop's customers, conversations, photos and invoices must be invisible to every other
shop. A single missing `WHERE tenant_id = …` must not become a data breach.

## Decision
**Shared database, shared schema, a `tenant_id` column on tenant-owned tables, with two
independent layers of enforcement:**

1. **Application layer.** EF Core global query filters on every `ITenantOwned` entity, plus a
   `SaveChanges` guard that rejects inserts for another tenant and changes to `tenant_id`.
2. **Database layer.** Row-level security on every tenant-owned table:
   ```sql
   ALTER TABLE t ENABLE ROW LEVEL SECURITY;
   ALTER TABLE t FORCE ROW LEVEL SECURITY;
   CREATE POLICY tenant_isolation ON t
     USING      (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
     WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
   ```
   With no tenant set, the predicate compares against NULL: zero rows are visible and every
   write is rejected. **It fails closed.**

### Roles
| Role | Used by | Privileges |
|---|---|---|
| `snapfix_migrator` | migration step only | owns schema and tables |
| `snapfix_app` | the running API | DML only; not owner, not superuser, `NOBYPASSRLS` |

RLS does not apply to superusers or `BYPASSRLS` roles, and without `FORCE` it does not apply to
table owners. `DatabaseRoleTests` checks all of this, and fails if any table with a `tenant_id`
column lacks an enabled, forced policy (the explicit allow-list holds `users`, see below).

### Passing the tenant to PostgreSQL: transaction-local, never session-level
`TenantUnitOfWork` opens a transaction and immediately runs
`SELECT set_config('app.tenant_id', @tenant, true)`. The third argument makes it equivalent to
`SET LOCAL`, so it is discarded at COMMIT or ROLLBACK.

- **Connection pooling:** Npgsql returns connections to a pool. A session-level `SET` could leak
  one tenant's context into the next request on that physical connection. A transaction-local
  setting cannot. `RowLevelSecurityTests.Tenant_setting_does_not_leak_through_a_pooled_connection`
  proves this with a one-connection pool and the same backend PID.
- **Transaction-mode poolers** (e.g. PgBouncer, built into Azure Flexible Server) hand out a
  backend per transaction, so session state is unreliable there by definition.
  Transaction-local state is exactly the right granularity.
- **Every tenant-scoped request is one transaction**, including reads. The cost is negligible at
  this scale.
  *Correction (2026-12-02):* this ADR originally added that reads become consistent. That was wrong:
  no isolation level is set, and under PostgreSQL's default, Read Committed, each statement sees its
  own snapshot. Since Milestone 2 step 3, each tenant GET uses one read-only Repeatable Read
  transaction, as [ADR 0004](0004-shop-configuration-and-availability.md) specifies.
- **No `EnableRetryOnFailure`.** Npgsql's retrying execution strategy rejects user-initiated
  transactions. If retries are needed later, wrap the whole unit of work in
  `strategy.ExecuteAsync`.

### Where the tenant comes from
Only from trusted state: the `snapfix:tenant_id` claim in the authenticated cookie (requests) or a
job row (background work, from M3). Never from a route, query string, body or header.

### Platform-level tables (no RLS)
`tenants` and the Identity tables (`users`, `roles`, …) are read before a tenant is known (for
example, finding a user at login). `users` has a `tenant_id` but is deliberately not under RLS.
From M3, `channel_endpoints` (routing inbound messages to a shop) and `jobs` will follow the same
pattern: narrow, explicit queries.

### Connection pool sizing
Npgsql's default pool (100) equals PostgreSQL's default `max_connections` (100, with 3 reserved
for superusers). Under load that produces "too many clients" errors instead of queuing: our
100-request concurrency test hit exactly this. Every connection string sets
`Maximum Pool Size` (20 locally). In production the rule is
`replicas × pool size < max_connections − headroom`.

## Alternatives considered
- **Database per tenant:** the strongest isolation, but migrations × N, a connection pool per
  tenant and costly onboarding. Overkill for many small shops.
- **Schema per tenant:** the same operational costs, and EF Core model caching complications.
- **Application filters only:** a single forgotten filter or raw SQL query leaks data.

## Consequences
- A bug in application code cannot read or write another shop's rows through `snapfix_app`.
- Every new tenant-owned table needs one line (`EnableTenantRls`) in its migration, and CI
  enforces it.
- Cross-tenant platform operations (support tooling, analytics) will need a separate, audited role.
