# ADR 0019: Owner-managed staff and device accounts (Milestone 6, Part B, PR 6)

- Status: **Accepted**. The owner approved the scope and its safeguards on 2026-12-05; merged as `05a4036` (#82) on 2026-12-05.
  The owner accepted the limitations below for now.
- Date: 2026-12-05
- Builds on ADR 0003 (cookie authentication), ADR 0013 (counter devices), ADR 0014 (`admin` commands) and ADR 0018 (session
  revocation by security stamp, security logs).
- **No new service, no provider, no recurring cost.** No email is sent.

## Context
Staff and counter device accounts could only be created on the shop's computer (`admin add-staff`,
`admin add-counter-device`), and nothing could disable one or reset its password. B5 (ADR 0018) gave owners a recovery on the
shop's computer and made every request check the security stamp. This PR lets the owner manage the shop's other accounts in
the app.

The owner's decisions (2026-12-05):
1. Owners can list, create, disable, re-enable and reset passwords for Staff and Counter accounts of their own shop.
2. Owner accounts stay managed only by the local `admin` commands.
3. Tenant isolation, authorization and protection against privilege escalation are enforced on the server.
4. Disabling ends existing sessions at once. Re-enabling revives none of them.
5. Disabling is independent of Identity's temporary lockout.
6. Staff must change a temporary password the owner set, enforced on the server. Counter devices are exempt.
7. A disabled counter device's open sessions stay visible to staff.
8. B5's security logging and session revocation are reused.

## Decisions

### 1. Two columns on `users`
- `disabled_at` (timestamptz, null): set by the owner. Identity's `LockoutEnd` stays for failed sign-ins only, so neither
  can undo the other: an expiring lockout never re-enables a disabled account, and enabling never clears a lockout.
- `must_change_password` (boolean, default false): the account's password is a temporary one the owner set.
- `users` is a platform table without row-level security (ADR 0002). Every query below filters by the shop from the cookie.

### 2. A disabled account is refused everywhere
`ShopSignInManager` replaces Identity's sign-in manager:
- `CanSignInAsync` is false for a disabled account, so sign-in answers the same 401 as a wrong password, and the current
  password check of a password change refuses it.
- `ValidateSecurityStampAsync`, which runs on every signed-in request (ADR 0018), rejects a disabled account even if its
  stamp is unchanged. Disabling also replaces the stamp, so either check alone ends the account's sign-ins; a test disables
  a row directly, without a new stamp, to keep the second one honest.
Enabling clears `disabled_at` and replaces the stamp again, so the cookies issued before the account was disabled stay
dead. The person signs in afresh.

### 3. `/api/accounts`: the owner's policy, the owner's shop, staff and devices only
- The group requires `ManageShopConfiguration` (owners only) and `RequireTenant()`; every write is
  `ClassifyWrite(WriteKind.Configuration)` and needs the antiforgery header, like every `/api` write.
- `GET /api/accounts` lists the shop's accounts whose one role is `Staff` or `Counter`, with whether each is disabled,
  locked out, or must change its password. Owners, other shops' accounts, and accounts with any other mix of roles are
  never listed.
- `POST /api/accounts` takes an email, a role and a first password. The role must be exactly `Staff` or `Counter`
  (case-sensitive): `Owner`, a list of roles, or anything else is refused. The account is created in the request's
  transaction with its role, so a failure leaves neither. A staff account starts with `must_change_password`; a device does
  not. Emails are unique across SnapFix, so an email in use anywhere gets the same 409 "This email cannot be used for a new
  account", with no shop named (see limitations).
- `POST /api/accounts/{id}/disable`, `/enable` and `/password` find the account by ID **and** the cookie's shop **and**
  exactly one role, Staff or Counter. Anything else, an owner of the same shop included, is 404, the same as an unknown ID.
- Each change, if it changes anything, writes the new values and a new security stamp in one `UserManager.UpdateAsync`,
  checked against the concurrency stamp read at the start. A change made by someone else in between makes it 409, and
  nothing is written. Disable and enable are idempotent: repeating one writes nothing and logs nothing.
- A reset validates the password against Identity's rules first (a refusal writes nothing), then sets the hash, clears the
  lockout, sets `must_change_password` for staff only, and replaces the stamp. A disabled account stays disabled.

### 4. A temporary password must be changed first, on the server
- The claims factory adds `snapfix:must_change_password` while the flag is set. Claims are rebuilt on every request
  (ADR 0018), so the flag takes effect, and lifts, at once.
- The default policy (owners and staff) and the owner's policy refuse a principal with the claim: 403 on every staff and
  owner route.
- Only two routes admit it: `GET /api/auth/me` and logout (`SignedIn`), and `POST /api/auth/password`, which now uses a
  policy of its own, `OwnPassword` (owners and staff, flag allowed). `EndpointGuardTests` names exactly these.
- The password change clears the flag in the same update as the new hash and stamp. The session response carries
  `mustChangePassword`, and the web app sends the person to "Change password", with the rest of the navigation hidden, until
  it is false. The page decides nothing: the server refuses the other routes either way.
- Counter devices are never flagged, and cannot use the password change (ADR 0018).
- Accounts created by `admin add-staff` are not flagged: their first password was typed by whoever runs the shop's computer.

### 5. A disabled device's open counter session stays
Disabling touches only the account. Counter sessions belong to the shop, not to the device's sign-in, so an open session and
its request stay in the staff inbox. The device itself is signed out at its next request.

### 6. Security events
`SecurityEvents.AccountChange` logs `account-created`, `account-disabled`, `account-enabled` and
`password-reset-by-owner`, with the owner's, the account's and the shop's IDs only: never an email, a password, a cookie, a
token or a stamp. A test reads every log line of each change for them.

**These four events are not proof that a change was committed.** Each is written after the account's update, but inside
the request's transaction, which commits only when the response is complete. A commit that then fails leaves the event
without the change. Read them as "the owner made this change and SnapFix wrote it", and take the account's row as the
record of what holds: `disabled_at`, `must_change_password`, the lockout and the security stamp. This differs from
ADR 0018's `password-reset-by-admin` and `password-changed`, which are logged after an update that has already committed.

## Tests
- `AccountTests` (integration): the list holds only this shop's staff and devices; staff, devices and anonymous requests are
  refused every route; another shop's accounts and every owner are 404 with their rows unchanged; no other role can be
  created; bad input and an email in use create nothing and name no shop; new staff reach only the session and the password
  change until they change it, and an owner flagged by hand is held the same way; a new device keeps its password;
  disabling ends every sign-in at once and enabling revives none; a row disabled without a new stamp is still refused;
  disabling and lockout are independent both ways; a staff reset ends sign-ins, unlocks and flags, a device reset does not
  flag; a refused reset changes nothing; a disabled device's open session stays in the inbox; concurrent disables, resets
  and enables never leave a half-applied account; concurrent creates of one email make exactly one; logs hold IDs only.
- `EndpointGuardTests`: only the session, logout and the password change admit a person with a temporary password.
- Web (unit): the accounts page lists, creates, disables, resets and shows the server's refusals; staff get no link and
  no request; a temporary password sends the person to the change, and the navigation returns after it.
- E2E (Playwright, `accounts.spec.ts`): the owner adds a staff member, who must choose a password before anything else and
  cannot reach accounts; disabling signs a staff member out at once and enabling revives no old session; a reset signs
  the staff member out and requires a new password; a disabled counter device is signed out and refused; changing one's own
  password ends the other sign-in and keeps this one.

## Consequences
- The owner can lock a staff member or a lost tablet out from any signed-in device, at once.
- A staff member whose password the owner reset sees only "Change password" until they choose their own.

## Limitations and open items
- **Email-in-use oracle, owners only.** Emails are unique across SnapFix, so an owner learns that an email is in use
  somewhere, but never where. A shop-hosted install normally has one shop.
- The `account-*` log lines are written before the request's transaction commits, so they are not proof of a committed
  change (see 6). Logging after the commit would need a hook in the tenant transaction; not done.
- Staff and devices cannot be deleted, renamed or have their role changed; removing someone is disabling them.
- `admin add-staff` does not flag the new account; the owner may reset it in the app to force a change.
- The sign-in rate limit shared by every device under Docker Desktop stays an open concern (ADR 0016, handoff).
