# ADR 0018: Owner password recovery and immediate session revocation (Milestone 6, Part B, PR 5)

- Status: **Accepted**. The owner approved the design and its safeguards on 2026-12-05; merged as `e82b9e7` (#81) on 2026-12-05.
- Date: 2026-12-05
- Builds on ADR 0003 (cookie authentication), ADR 0013 (counter devices), ADR 0014 (production run mode and `admin`).
- **No new service, no provider, no recurring cost.** No email is sent.

## Context
Until now a forgotten owner password could not be reset: the `admin` commands deliberately never set a password on an
existing account. Nobody could change their own password either. A sign-in also outlived a password change by up to 30
minutes, Identity's default interval for checking the security stamp. ADR 0003 listed password reset and session handling as
follow-ups. The handoff listed "owner password recovery" and "owner-managed staff and device accounts" as outstanding in
Part B; plan section 7 now names both. This ADR covers the first. Staff and device management is the next PR (B6).

The owner's decisions and safeguards (2026-12-05):
1. Recovery on the shop's computer is enough: no printed recovery codes, no email.
2. Sign-ins are revoked at once, by checking the security stamp.
3. Signed-in people can change their own password with their current one.
4. Account events go to structured security logs. No separate audit table for now.
5. B5 and B6 are separate PRs.
6. A recovery password is never an argument, and never appears in logs or output.
7. A reset is atomic. It clears lockouts and ends every sign-in of the account. A failed reset changes nothing.
8. Revocation applies to every authenticated endpoint.
9. Password changes keep antiforgery protection, rate limiting and lockout.
10. Other accounts and shops are unaffected, and this is tested.
11. Security events carry no credentials, session tokens or unnecessary personal data.
12. The shared address-based rate limit under Docker Desktop (ADR 0016) is accounted for without weakening authentication.

## Decisions

### 1. `admin reset-password --email OWNER_EMAIL`, on the shop's computer
- Runs like the other `admin` commands, in a one-off container of the API's image, behind `ProductionGuard` and
  `DatabaseVersionGate`. Whoever can run it can run Docker on the shop's computer, which already gives them the database as
  a superuser (ADR 0017, limitations). It adds no weaker way in.
- **Owners only.** No account, or one that is not exactly an owner's, gets the same refusal, before a password is asked for.
  Staff and counter devices are managed by the owner in the app (B6).
- The password is read hidden and typed twice at a terminal, or piped in as one line (`IPasswordReader`, unchanged). It is
  checked against Identity's password rules before anything is written.
- **One update.** The new hash, a cleared lockout (`LockoutEnd`, `AccessFailedCount`) and a new security stamp are written in a
  single `UserManager.UpdateAsync`, checked against the concurrency stamp read at the start. A refused password, two entries
  that differ, or a change to the account in between (a failed sign-in, say) write nothing: the old password still works,
  and every sign-in continues. The test makes such a change while the password is being "typed".
- Output names the account and its shop, for the operator who typed them. It never prints the password.

### 2. Every request checks the security stamp
`SecurityStampValidatorOptions.ValidationInterval` is zero. The cookie handler compares the cookie's stamp with the account's
on every signed-in request, before authorization. So a new stamp ends every other sign-in at its next request, on every route:
the session itself, staff routes, owner routes, the counter's routes and writes. A rejected cookie is cleared, and the
request is answered 401.

- **Cost.** One lookup of the account (by primary key) and its roles per signed-in request, and a renewed cookie on each
  response. That is small for one shop's traffic. A cache would bring back a window in which a revoked sign-in still works.
- The claims are rebuilt from the database on each request, so a role change takes effect at once too (B6 relies on this).

### 3. `POST /api/auth/password`: changing one's own password
- **Owners and staff** (the default policy), **not counter devices**. A customer stands at the counter's tablet, and B6
  decided that devices never change their own password interactively.
- Antiforgery header required, like every write (`AntiforgeryValidationFilter` on `/api`).
- The current password is checked with `CheckPasswordSignInAsync(lockoutOnFailure: true)`: a wrong one counts toward the
  account's lockout (5 failures, 15 minutes, as at sign-in), and a locked-out account is refused. The refusal is the same
  for both: "The current password is not correct, or the account is locked for a while."
- `UserManager.ChangePasswordAsync` validates the new password, and writes the hash and a new security stamp in one update.
  A refused new password, or the same password again, writes nothing (validation problem on `newPassword`; Identity's
  messages describe the rule, never the password).
- On success, this sign-in is renewed with the new stamp (`RefreshSignInAsync`), and every other sign-in of the account ends.
- It is a platform endpoint (no tenant transaction): it touches only the signed-in account's own row in `users`, which has no
  row-level security, found by the cookie's user ID.

### 4. A rate limit per account, not per address
`RateLimitPolicies.PasswordChange`: 5 requests per account in 15 minutes (`RateLimiting:PasswordChange`). The partition is
the account's ID from the authenticated cookie, which a device cannot forge. On Docker Desktop every device shares one client
address (ADR 0016), so an address limit would let one person use up every device's allowance. Authorization runs first, so
an unauthenticated request never reaches the limiter. The sign-in limit and its open concern are unchanged.

### 5. Security events in the logs
`SecurityEvents` writes to the `SnapFix.Security` category, with an event name and the account's and shop's IDs only:
`password-reset-by-admin`, `password-changed`, `password-change-refused`. Never an email, a password, a cookie, a token or a
security stamp. Tests read every log line of a change and a reset for the email, the passwords and the cookie.

## Tests
- `PasswordTests` (integration): a change ends every other sign-in of the account on the session, staff and owner routes
  and a write, keeps this one, and leaves another account of the shop and another shop's owner signed in; a counter device is
  refused; without the antiforgery header, a refused new password, or the same password, nothing changes and no sign-in
  ends; wrong current passwords lock the account and then hit the per-account limit, while another account behind the same
  address is not limited; the security log holds IDs only.
- `AdminCommandsTests` (integration): a reset unlocks a locked-out owner, ends both of their sign-ins on every kind of
  route, and leaves staff, the counter device and another shop's owner signed in with unchanged rows; a refused or missing
  password, a non-owner and an unknown email change nothing; a concurrent change makes the reset write nothing; the log
  holds IDs only.
- `EndpointGuardTests`: `ChangePassword` is a named write exemption and a named platform endpoint.
- Production smoke: the real command, in the production stack over HTTPS, ends the owner's earlier sign-in, keeps staff
  signed in, refuses a staff account, and prints neither the password nor the email in its security log line.
- Web: the "Change password" page checks its fields, sends the request, and shows the server's rules, refusals and 429.

## Consequences
- An owner who forgot their password needs the shop's computer. Nobody can recover an account remotely.
- Every signed-in request reads the account from the database.

## Limitations and open items
- No forced change of a temporary password here: B6 adds it for staff passwords the owner sets ([ADR 0019](0019-owner-managed-accounts.md)).
- Logs go to the container's console, like every other log; their retention is the shop's Docker log settings.
- An attacker holding a stolen cookie can lock the owner out for 15 minutes by guessing the current password five times. The
  same is true of the sign-in page today; the cookie itself would have to be stolen first.
- The shared sign-in rate limit under Docker Desktop stays an open operational concern (handoff).
