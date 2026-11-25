# ADR 0001: Modular monolith in a single API project

- Status: Accepted
- Date: 2026-10-20

## Context
SnapFix has one developer, one business domain (running a repair shop), and parts that need
strong consistency (bookings, estimates, inventory). Independent deployment and scaling of parts
of the system is not a current need.

## Decision
- One deployable ASP.NET Core application (`SnapFix.Api`) that also serves the built SPA.
- Business capabilities are **modules**: folders under `Modules/` (Identity and Shops today;
  Scheduling, Conversations, Assistant and WorkOrders later). Each module exposes a `Contracts`
  namespace, and everything else is treated as internal.
- Boundaries are enforced by **architecture tests** (NetArchTest) rather than separate projects:
  - a module may only use another module's `Contracts`;
  - `Domain` types are framework-free;
  - `Infrastructure` does not depend on modules, except the persistence composition root.
- One `AppDbContext`. Modules contribute mappings through `IEntityTypeConfiguration<T>`.
- Endpoints are minimal APIs with `TypedResults` (so the OpenAPI document is accurate), with no
  mediator, mapper or generic repository layers. MediatR and AutoMapper also moved to commercial
  licences in 2025.
- Background work (from M3) runs as hosted services in the same process. Handlers must not depend
  on `HttpContext`, so they can move to a separate worker host later without rewrites.

## Consequences
- Simple to build, run, debug and deploy, with no network calls between modules.
- Boundaries are only as strong as the tests. Violations fail CI but are not compile errors.
  If they keep happening, extract modules into projects.
- A single database and DbContext keeps cross-module transactions possible. That is a
  convenience to use sparingly; prefer events between modules once the outbox exists (M3).
