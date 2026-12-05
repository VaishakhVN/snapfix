# ADR 0003: Cookie authentication with antiforgery, same-origin SPA

- Status: Accepted
- Date: 2026-10-20

## Context
Staff sign in to a browser SPA. We want no tokens readable by JavaScript, protection against
CSRF and credential stuffing, and as few moving parts as possible.

## Decision
- **ASP.NET Core Identity** with its cookie scheme. The SPA is served by the API in production
  and proxied by Vite in development, so the browser only ever talks to **one origin**.
- **Auth cookie** `snapfix.auth`:
  - `HttpOnly`: JavaScript cannot read it, so XSS cannot steal the session.
  - `Secure`: HTTPS only. Browsers make an exception for `http://localhost`, which keeps local
    development working.
  - `SameSite=Strict`: never sent on cross-site requests. This is the primary CSRF defence.
  - 8-hour sliding expiry.
  - API semantics: 401/403 status codes instead of login redirects.
- **Antiforgery token** on every state-changing request, **including login** (to prevent login
  CSRF). The SPA fetches `GET /api/auth/antiforgery` and sends `X-XSRF-TOKEN`. Tokens are bound
  to the signed-in identity, so the SPA refreshes them after login and logout. A stale token gets
  `type: urn:snapfix:problem:antiforgery`, and the client refreshes and retries once.
- **Brute-force protection**, in two layers:
  - Identity lockout: 5 failures lock the account for 15 minutes;
  - a fixed-window rate limit per IP on `/api/auth/login`: 10/min by default, configurable.

  "Unknown email", "wrong password" and "locked out" all return the same 401. A dummy password
  hash is computed for unknown emails, so response timing doesn't reveal which accounts exist.
- Passwords are at least 12 characters (Identity's hashing: PBKDF2).
- The tenant is put into the cookie as a claim at sign-in (see ADR 0002).

### Plain-HTTP local stack
ASP.NET Core antiforgery refuses to issue a `Secure` cookie on a plain-HTTP request. The local
compose stack runs on `http://localhost:8080`, so `Security:AllowAntiforgeryOverHttp=true` is
set in local configuration only (`appsettings.Development.json`, `docker-compose.yml`). The
default is `false`. The Playwright suite found this gap; the in-memory tests ran over HTTPS and
had missed it.

## Alternatives considered
- **JWT in localStorage:** readable by any injected script, and revocation needs extra
  machinery.
- **External identity provider** (Entra External ID, Auth0, Keycloak): a better fit once SSO or
  enterprise customers matter. It is more cost and setup than M1 needs.

## Follow-ups
- **M7 (Azure):** configure forwarded headers so TLS terminated at the ingress is seen as HTTPS
  (otherwise `Secure`-only antiforgery fails, and the rate limiter sees the proxy's IP). Persist
  Data Protection keys (Blob Storage + Key Vault) so cookies survive restarts and scale-out.
- Later: MFA for owners, account email confirmation, session management UI. Password reset on the shop's computer, one's
  own password change and immediate revocation: ADR 0018 (M6 Part B, PR 5).
