# ADR 0016: HTTPS on the shop's network (Milestone 6, Part B, PR 3)

- Status: **Proposed**. The owner approved the design on 2026-12-04; the implementation awaits review.
- Date: 2026-12-04
- Builds on ADR 0014 (production run mode), ADR 0003 (cookie sign-in) and ADR 0015 (backups).
- **No public exposure, no provider, no recurring cost.** Live AI stays off. Photo storage for production is not part of
  this decision.

## Context
Staff phones, the counter tablet and other computers in the shop must reach SnapFix on the shop computer. Sign-in cookies are
`Secure`, so plain HTTP cannot work, and it would expose passwords and customer data on the shop's Wi-Fi anyway. A public
certificate authority cannot issue a certificate for a private name or address, and a public name would need DNS, a provider
and, often, a cost. The owner decided:
1. Kestrel serves HTTPS itself: no reverse proxy.
2. A shop-specific private CA, its private key kept offline.
3. The name `snapfix.home.arpa` by default (RFC 8375 reserves `home.arpa` for home and small networks). The name and the
   computer's fixed private address are configurable.
4. Devices may use the name or the address; the certificate is valid for both.
5. No particular tablet or router is assumed. Windows, iPadOS and Android are documented, with a fallback to the fixed
   address when the router cannot provide the name.

## Decisions

### 1. The certificates
The **cert tool** (`scripts/https/snapfix-cert.sh`, Compose service `cert`, in the backup tool's image) has three commands:
- `init-ca` makes the shop's CA, **on the CA disk only**. It refuses unless `SNAPFIX_CA_DIR` is set, and never overwrites an
  existing CA.
- `issue` makes a new server key and certificate signed by the CA, and installs them with the CA's public certificate in
  `SNAPFIX_TLS_DIR`. Every run makes a new key.
- `status` shows the CA's fingerprints, the certificate's names and its expiry. It needs no CA disk. It exits 3 within 30 days
  of the expiry, so a scheduled check can warn.

| | CA | Server certificate |
|---|---|---|
| Key | ECDSA P-256 | ECDSA P-256, new on every `issue` |
| Validity | 5 years | 397 days (the most that Apple accepts) |
| Basic constraints | critical, CA, path length 0 | not a CA |
| Key usage | certificate and CRL signing | digital signature; extended: server authentication |
| Names | name constraints, critical: only the shop's name and its one address | SAN: the name and the address |

`issue` verifies the new certificate against the CA with `openssl verify -x509_strict` before it installs anything, and
refuses a CA key that is not the CA certificate's. A request for any other name or address fails at that step
("permitted subtree violation"), so the tool cannot issue outside the shop's names.

The host name must be lower-case DNS with a dot. The address must be a private (10/8, 172.16/12, 192.168/16) or loopback IPv4
address. Public addresses are refused by the tool and by the API.

### 2. The trust model, and what the name constraints do not do
A device that installs the shop's CA certificate trusts **whatever the CA's private key signs**, as far as that device's
software enforces the CA's constraints. The cert tool's own checks protect against mistakes, not against a stolen key: a
thief does not use our tool.
- The CA carries critical **name constraints** for exactly the shop's name and address. Where they are enforced, a stolen key
  cannot impersonate a bank or any other site.
- **They are not enforced everywhere.** RFC 5280 makes constraints in a trust anchor optional to enforce, and clients differ:
  - some current browsers enforce constraints on a root they trust, but support has varied between browsers, operating
    systems and versions, and we have not verified it on the shop's devices;
  - older systems, apps that use their own TLS code, and some enterprise tools may ignore them.
  SnapFix does not claim that the constraints contain a stolen key. On a device that ignores them, **a stolen CA key can
  impersonate any website** to that device.
- So the key is protected as if it could, and devices are limited:
  - The CA key exists only on the CA disk (a USB disk kept offline and locked away), mode 0400. It is never on the shop
    computer's own disk, never in a backup, and never printed. The disk is connected only to run `init-ca` or `issue`.
  - Install the CA only on the shop's own devices, only for SnapFix. Never on a customer's device.
  - Remove the CA from a device when it leaves the shop.
- Pinning or a public certificate would avoid a private CA, but they need a public name or a provider, which the owner ruled
  out.

### 3. What the API refuses
In Production, `ProductionGuard` adds `TlsCertificateCheck`. The API **refuses to start** if:
- the HTTPS endpoint is missing or is not `https://`;
- the host name or the address is missing or malformed, or the address is not private;
- `AllowedHosts` does not include both;
- the certificate, its key or the CA certificate is missing or unreadable, or the key is not the certificate's;
- the certificate is not valid yet, or has expired;
- it is a CA certificate, or lacks the server-authentication usage;
- its names do not include the configured name and address;
- it does not chain, in exactly one step, to the configured CA (self-signed, or another CA).

Each problem names its setting, never a path's contents or a key. Within 30 days of the expiry the API starts but logs a
warning. Only TLS 1.2 and 1.3 are accepted.

### 4. Exposure
- HTTPS is published **only on the configured LAN address** (`SNAPFIX_LAN_IP:SNAPFIX_HTTPS_PORT`). Plain HTTP stays on
  `127.0.0.1` for the computer's own health checks and administration. Nothing else is published: not the database, not the
  photo store.
- **No router port forwarding, no UPnP, no public DNS.** SnapFix is for the shop's own network.
- `AllowedHosts` admits only `localhost`, the name and the address, so a request for another host is refused.
- **The firewall** must admit the HTTPS port from the local subnet on a Private network only.
  - On Windows, **Docker Desktop's installer adds inbound allow rules for its backend, on the Public profile, from any
    address**. Its backend forwards every published port, so those rules admit SnapFix from any network the computer joins,
    whatever a port rule says. `scripts/https/windows-firewall.ps1` checks this; with `-Apply` (as administrator) it limits
    Docker's rules to the Private profile and the local subnet, and adds a SnapFix rule for the port alone. It refuses
    unless the shop's network is Private. Docker Desktop may restore its rules on update: run the check after each update.
  - That limit applies to **every** port Docker Desktop publishes on the computer, not only SnapFix's. Other workloads
    become reachable from the local subnet of a Private network only. The script prints each rule's current values and
    the command that restores them before it changes anything, and `-Apply -WhatIf` changes nothing. The README gives the
    review and reversal steps.
  - On Linux, Docker writes its own iptables rules, ahead of ufw. The documented setup uses the `DOCKER-USER` chain to admit
    the HTTPS port from the local subnet only.

### 5. The client's address
Per-device rate limiting by IP address would need the device's real address. **Measured on Docker Desktop for Windows**
(2026-12-04): connections from the host and from another device's address both reach Kestrel from the Docker bridge's
gateway (`::ffff:172.17.0.1`). Docker Desktop's port forwarding replaces the source address. So:
- every device shares one sign-in rate-limit bucket on Docker Desktop (10 attempts a minute by default; since ADR 0023, 60 a
  minute for the installation and 5 for each account). Together with the
  per-account lockout it still slows password guessing, but one device's failures can delay another's sign-in for up to a
  minute;
- SnapFix does not trust `X-Forwarded-For` or similar headers, because no proxy sets them and a device could forge them;
- on Linux with Docker Engine, published ports normally keep the source address. That must be confirmed on the shop's own
  computer before anything relies on it.

### 6. Renewal
- `status` warns 30 days ahead, and the API logs a warning. Renewal: connect the CA disk, set `SNAPFIX_CA_DIR`, run `issue`,
  disconnect the disk, unset `SNAPFIX_CA_DIR`, and recreate the API container.
- The CA does not change, so devices need nothing. **Sign-ins survive**: cookies are protected by the Data Protection keys
  on the `dpkeys` volume, not by the TLS key (tested).
- The CA lasts 5 years. Replacing it is the same as recovering from a compromise, below, but planned.

### 7. A lost or stolen CA key
There is no revocation: a private CA without an online revocation service cannot revoke reliably, and devices would not check.
Recovery is replacement:
1. Remove the old CA from every device (each platform's steps are in the README).
2. On a new CA disk, run `init-ca`, then `issue`, then recreate the API container.
3. Install the new CA on each device, checking its fingerprint.
4. Destroy the old CA disk's contents.

A lost server key (the shop computer) is recovered by `issue` alone. If the computer itself was compromised, also change
every password and treat the CA as compromised if its disk was connected.

### 8. Backups and restores
The TLS folder and the CA are **not** in backups. A restore onto a new computer runs `issue` with the existing CA disk (no
device changes), or a new CA if the old one is lost. A restore beside the running installation takes its own HTTPS port
(`-HttpsPort` / `--https-port`).

## Consequences
- Each device must install and trust the shop's CA once. The README gives the steps and the fingerprint check; a browser
  warning is never to be clicked through.
- Photos are not served to devices yet: production photo storage remains a separate decision.
- Tested by `scripts/production-smoke.mjs` (CI **Production smoke**): the cert tool, each refusal, a device that trusts only
  the CA (by name and by address), refusals for an untrusted CA, another name, another Host, plain HTTP, the database and the
  photo store, TLS 1.0 and 1.1, secure cookies, and renewal with a restart that keeps sign-ins.
- Not tested without shop hardware: installing the CA on a real iPad or Android device, which clients enforce the name
  constraints, the client address on the shop's own computer, the firewall rules on a real network, and the router's DNS.
