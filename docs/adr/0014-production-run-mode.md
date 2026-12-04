# ADR 0014: Production run mode and account setup (Milestone 6, Part B, PR 1)

- Status: **Accepted**. Approved on 2026-12-04 as the first M6 Part B PR.
- Date: 2026-12-04
- Builds on ADRs 0003 (cookies), 0005 (storage), 0011 (live access) and 0013 (counter). Follows plan section 7.
- **No model, no provider, no spending, no hosting.** The shop runs it on its own computer.

## Context
Until now SnapFix ran only as the local development stack. That stack has:
- a seeder with a published password;
- the simulator, which can write as any customer;
- a scripted assistant;
- Azurite's published key;
- cookies that are lost when the container is replaced.

A real shop needs none of these, and must not get any of them by mistake. It also needs accounts without the seeder.

## Decisions

### 1. Production refuses development settings
Outside Development and Testing, `ProductionGuard` stops the API at startup if any of these holds:
- `Seed:Enabled`, `Simulator:Enabled`, `Security:AllowAntiforgeryOverHttp`, `Storage:AllowHttpLinks` or
  `Assistant:Anthropic:LiveAccess` is on. A value that is not a boolean counts as on.
- `Assistant:Provider` is set to anything. No assistant provider, scripted or live, may answer customers here until M5's live
  acceptance is approved.
- `AllowedHosts` is empty or holds `*`.
- `DataProtection:KeysPath` is not an absolute path.
- `Storage:AccountKey` is Azurite's published key.

It lists every problem at once, by setting name, never by value. The counter keeps its own gate, which is not relaxed:
`Counter:HazardWordingReviewed` (ADR 0013). The production stack also sets `Counter__Enabled: "false"`.

### 2. The production stack
`docker-compose.prod.yml` (project `snapfix-prod`) has:
- PostgreSQL, the migrator, Azurite and the API, with no published port except the API's on `127.0.0.1`;
- passwords and a storage key from `.env.production`, which is git-ignored;
- Azurite with an account of the shop's own (`AZURITE_ACCOUNTS`).

Which store a shop keeps photos in is still open. Photo links need HTTPS, and nothing in production stores photos yet: the
simulator is off and the counter takes none.

### 3. Sign-ins survive restarts
Data Protection keys are kept in `DataProtection:KeysPath`, on the `dpkeys` volume. A cookie issued before the API's container
is recreated still works after it. The keys are protected by the volume's file permissions, not encrypted: anyone with the
volume could sign cookies. Encrypting them at rest belongs with the backup work.

### 4. Accounts without the seeder
`SnapFix.Api admin` has three commands:
- `create-shop` creates the shop and its first owner in one transaction.
- `add-staff` and `add-counter-device` add an account and its single role in one transaction.

Rules:
- **All or nothing.** A refused password or a database error leaves no shop and no account. Input is validated before any
  password is asked for.
- **Never a silent reset.** If the email exists, the command changes nothing and asks for no password:
  - `create-shop` exits with 3;
  - `add-staff` and `add-counter-device` exit with 3 for the same account in the same shop, and with 1 otherwise.
- **The password** is entered hidden and twice at a terminal, or as one line on standard input. It is never an argument or
  environment variable, never printed and never logged.

`ShopProvisioner` moves from `Development` to `Operations`, because production now uses it.

### 5. Proof
- Unit tests: `ProductionGuardTests` and `PasswordReaderTests`.
- Integration tests:
  - `AdminCommandsTests`;
  - `ProductionModeTests`, where a sign-in works on a new instance with the same keys, and not with other keys.
- The integration tests' Azurite now has its own account, so the API can run there in Production.
- CI job **Production smoke** (`scripts/production-smoke.mjs`) runs the production stack in a throwaway project and checks:
  - every refusal;
  - that there are no seeded accounts;
  - the account commands, including a failed and a repeated run;
  - a sign-in over HTTPS that is reused after the API's container is recreated.

  The HTTPS is a throwaway certificate, for the test only.

## Consequences
- These are outstanding, in later Part B PRs:
  - owner password recovery;
  - owner-managed staff and device accounts in the app;
  - HTTPS on the shop's network;
  - backups with a tested restore;
  - the photo store;
  - minimum operations.
- The everyday and demo stacks are unchanged: they run in Development, where the guard does not apply.
