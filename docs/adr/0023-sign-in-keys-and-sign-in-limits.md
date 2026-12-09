# ADR 0023: Sign-in keys encrypted at rest, and sign-in limits per account and installation

Status: Proposed (2026-12-08). Part of M6 Part B (PR 11). Settles two open items of the handoff: Data Protection keys
protected only by file permissions, and the sign-in limit that Docker Desktop shares across the whole shop (ADR 0016 §5).

## Decisions (the owner's, 2026-12-08)

1. Option A: the keys that exist in plain text are rotated during the upgrade. Everyone signs in again once.
2. The keys are encrypted with `ProtectKeysWithCertificate`, with a certificate of their own, never the HTTPS one.
3. Upgrade, rollback, renewal of the certificate and its loss are each safe and tested. No key stays in plain text in the
   active key ring.
4. The certificate and its password stay out of logs and backups, and are readable only by what needs them.
5. Full-disk encryption of the shop computer is a deployment requirement.
6. Sign-in attempts: 5 a minute for each normalised account, and 60 a minute across the installation. Lockout and the generic
   sign-in errors stay as they are. Invented addresses cannot create an unbounded number of limiter entries.
7. Exhausting the installation's limit can still block every sign-in in the shop for up to a minute. That is accepted and
   documented.

## 1. Sign-in keys (`Infrastructure/Web/SignInKeys`)

- The certificate: `signin-keys.pfx` in `SNAPFIX_TLS_DIR`, RSA 3072, self-signed, `keyEncipherment`, ten years, in a PFX
  encrypted with AES-256. The cert tool makes it (`signin-key`, never overwriting one) or replaces it (`signin-key-replace`),
  with mode 0400 and owned by the API's user. No CA is involved: nothing has to trust it, it only encrypts keys at rest.
- The password: `SNAPFIX_SIGNIN_KEY_PASSWORD` in `.env.production`, at least 20 characters. Compose refuses to run without
  it. Only the API and the cert tool receive it, in their environment. The tool reads it with `-passin env:` and prints
  neither it nor a key.
- The API: in production `ProductionGuard` requires `DataProtection:CertificatePath` (absolute) and
  `DataProtection:CertificatePassword`. The certificate is loaded at start; a wrong password or a missing or non-RSA
  certificate stops the API with a message that names the setting and never its value. Keys are written with
  `ProtectKeysWithCertificate` and read with `UnprotectKeysWithAnyCertificate` restricted to this certificate.
- At start, before the key ring is first read, `RemoveKeysNotProtectedBy` deletes every `key-*.xml` whose secret is not one
  encrypted element addressed to this certificate (matched by the certificate in its `KeyInfo`), or which holds a
  `masterKey` in plain text, or which is not readable XML. Those keys' sign-ins end. The count is logged; nothing of a key.
- Upgrade from a release without it: the upgrade script runs `signin-key` before anything stops (making the certificate,
  or checking that the password opens it), so a missing or wrong password stops the upgrade with nothing changed. At the
  new version's first start the plain keys are removed: a one-time sign-out.
- Rollback to a release without it: that release cannot decrypt the keys, so it signs everyone out and writes a plain key.
  Upgrading again removes it, and the encrypted keys from before the rollback serve again (their sign-ins still pass the
  security stamp check on every request). README's rollback restores into a new project, whose key volume is new anyway.
- Renewal, or a lost certificate or password: `signin-key-replace`, then a restart. Every key of the old certificate is
  removed at start; everyone signs in again once. Until then the API refuses to start, and a refused start removes no key:
  the certificate is loaded before anything reads or changes the key ring.
- Replacing is atomic: the new PFX is made and checked in a temporary folder inside the TLS folder, then renamed over the old
  one. A refused or failed replacement leaves the old file as it was and no temporary file.
- Backups still leave out the keys (ADR 0015), and the backup tool mounts neither the TLS folder nor the password.

What this protects: a copy of the `dpkeys` volume alone (a stray Docker export, a misdirected copy of the volume) is
useless without the certificate and its password. What it does not: anyone who can read both the TLS folder and
`.env.production` on the running computer, or the computer's memory, can still use the keys. That is why full-disk
encryption is required (README) and why both stay readable by the administrator only.

## 2. Sign-in limits (`RateLimitPolicies.Login`, `AccountSignInLimiter`)

- Installation: one fixed window of 60 attempts a minute for every device. The per-address window it replaces meant one
  shared bucket on Docker Desktop anyway (ADR 0016 §5), and forwarded headers stay untrusted.
- Account: 5 attempts a minute for each normalised address (Identity's `NormalizeEmail` of the trimmed input), whether or
  not an account has it, checked in the endpoint before anything is looked up. Addresses are mapped to one of 4096 buckets by
  HMAC-SHA256 with a key made at each start; no address is stored. Any number of invented addresses therefore holds at most
  4096 limiters, and an attacker who does not know the key cannot choose an address that shares an account's bucket. Two
  addresses may share a bucket by chance (1 in 4096 for a given pair), which at worst halves one account's allowance.
- Both refuse with the same empty 429, which the status code pages turn into the same problem details: nothing tells a
  limited account from a limited installation, or an existing account from none. The account limit sits beside Identity's
  lockout (5 failures), which is unchanged, as are the generic "Invalid email or password." answers.
- Accepted limitation: anyone on the shop's network can send 60 attempts a minute and keep every device from signing in
  until the window ends, repeatedly. The account limit means that this takes many addresses and cannot reveal passwords
  faster than before. Signed-in devices are not affected.

## Tests

- `SignInKeyTests`: keys written encrypted and readable after a restart; a plain key removed at start and its sign-ins
  ended; a new certificate removes the old one's keys; the rollback case; a wrong password refused without showing it; a file
  that names the certificate but holds a plain key is not protected; a start refused for a wrong password or a lost
  certificate leaves every key byte for byte, and sign-ins work again with the right certificate.
- `SignInLimitTests`: five attempts per account however the address is written, then even the right password refused; other
  accounts unaffected; unknown addresses limited the same way with the same answer; the installation's limit gives the same
  problem; one window for every client address (clients with distinct addresses; a per-address partition fails it);
  lockout still applies after the window; buckets bounded and keyed per start.
- Production smoke: the cert tool's `signin-key` (made once, checked, refusing a wrong or short password, mode 0400, never
  printing the password), the API refusing to start without the certificate or with a wrong password, no plain key on the
  volume, a refused replacement leaving the certificate unchanged with no temporary file, and the lost-password recovery
  (`signin-key` refuses, `signin-key-replace` recovers, earlier sign-ins end once).
- Upgrade test: the upgrade from the Azurite release (before this ADR) leaves no plain key on its volume.
