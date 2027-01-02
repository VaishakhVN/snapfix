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
| Photos | Files on a Docker volume, served only by the API ([ADR 0022](docs/adr/0022-photos-as-files-served-by-the-api.md)); SkiaSharp |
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

Stop the stack with `docker compose down`. That keeps its database and photo volumes. Never run `down -v` on the everyday
stack: it deletes both volumes.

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

Use the compose database with a hot-reloading API and SPA (requires .NET SDK 10 and Node ≥ 22.22):

```bash
docker compose up -d postgres migrate
dotnet run --project src/SnapFix.Api        # http://localhost:5080; photos in %LOCALAPPDATA%\SnapFix\photos (or ~/.local/share)
cd web && npm install && npm run dev        # http://localhost:5173 (proxies /api)
```

## Run it in a shop (production mode)

`docker-compose.prod.yml` runs SnapFix on the shop's own computer (M6 Part B, [ADR 0014](docs/adr/0014-production-run-mode.md)).
It has no seeder, no simulator and no assistant provider, and its storage has an account and key of its own. The API refuses
to start in Production if any development setting is on, and names each one (`ProductionGuard`). The counter stays off until
the hazard wording has been reviewed ([pre-pilot review](docs/pre-pilot-review.md)).

```bash
cp .env.production.example .env.production   # replace every CHANGE_ME; keep the file private, and a copy apart from the backups
# make the certificates first: "HTTPS on the shop's network" below. The API refuses to start without them.
scripts/upgrade/upgrade.sh        # Windows: powershell -NoProfile -ExecutionPolicy Bypass -File scripts\upgrade\upgrade.ps1
```

The upgrade script installs SnapFix on a new computer, and later upgrades it ("Upgrades" below). After that,
`docker compose -f docker-compose.prod.yml --env-file .env.production up -d` starts it. `up` never creates or changes the
database's tables: the API starts only on a database at exactly its own version.

Devices use `https://snapfix.home.arpa` (or `https://<SNAPFIX_LAN_IP>`). The computer itself also has
<http://localhost:8080>, which no other device can reach. Sign-ins survive restarts, upgrades and HTTPS certificate renewals,
because their keys are kept on the `dpkeys` volume, encrypted ("Sign-in keys" below).

**Full-disk encryption is required.** Turn on BitLocker (Windows: Settings, Privacy & security, Device encryption, or
BitLocker in Control Panel) or LUKS (Linux) on the shop computer's disk before installing, and keep its recovery key with the
backup keys. The database, the photos and `.env.production` are stored as files on that disk; disk encryption is what
protects them if the computer is stolen.

### HTTPS on the shop's network

SnapFix serves HTTPS itself, with a certificate from the shop's **own certificate authority (CA)**
([ADR 0016](docs/adr/0016-https-on-the-shop-network.md)). Nothing is exposed to the internet, and nothing costs money.
Each device trusts the shop's CA once. **Never click through a browser's certificate warning**: a warning means the device
does not trust the CA yet, or something is impersonating SnapFix. Stop, and check the steps below.

**What to keep where.**
- The **CA disk**: a USB disk used only for this, kept unplugged and locked away. It holds the CA's private key. Whoever has
  that key can make certificates that the shop's devices trust (see "The CA's limits" below). It is never in a backup.
- `SNAPFIX_TLS_DIR` on the shop computer: the server's key and certificate, and the CA's public certificate `ca.crt`.
  Keep the folder readable by the administrator only. The cert tool writes the keys with mode 0400; never commit or e-mail
  them. It also holds `signin-keys.pfx`, the sign-in key certificate ("Sign-in keys" below).

**1. A fixed address.** Give the shop computer a fixed private address: a DHCP reservation on the router (best), or a static
address. Put it in `SNAPFIX_LAN_IP`. Keep `SNAPFIX_HOSTNAME=snapfix.home.arpa` unless you need another name. Never forward a
port to SnapFix on the router, and turn off UPnP if the router allows it.

**2. The firewall.** HTTPS is published on `SNAPFIX_LAN_IP` only; the database is not published, and photos reach devices only through the API.
- **Windows.** Use `scripts\https\windows-firewall.ps1`. It never changes anything unless run with `-Apply`, as
  administrator.
  - **Why it is needed.** Docker Desktop's backend forwards every port that any container publishes. When Windows asks
    whether to allow Docker Desktop on a network and someone accepts, Windows adds inbound rules for it, often on the
    *Public* profile and from **any address** (the rule names start with `TCP Query User` and `UDP Query User`). They
    admit every published port from every network the computer joins, whatever a port rule for SnapFix says.
  - **What `-Apply` changes.**
    1. Each of Docker Desktop's inbound allow rules is limited to the *Private* profile and the local subnet.
    2. It adds one rule, *SnapFix HTTPS (shop network)*: TCP on `SNAPFIX_HTTPS_PORT`, to `SNAPFIX_LAN_IP` only, from the
       local subnet, on the Private profile.

    It refuses, changing nothing, unless the shop's network is *Private*. Set that only on the shop's own network, never
    on public Wi-Fi.
  - **Other Docker workloads on this computer.** Step 1 applies to everything Docker Desktop publishes, not only SnapFix.
    Afterwards, any other container you publish is reachable only from the local subnet of a Private network: not from
    Public or Domain networks, not from other subnets (another VLAN or a VPN), and not from the internet. Connections from
    this computer itself (`localhost`) are not affected. If another workload must be reachable from elsewhere, give it a
    narrow rule of its own, for its port only. Do not widen Docker's rules again.
  - **Review first.** Run the check, then the same with `-Apply -WhatIf`. Neither changes anything. Together they list
    every rule that would change, its current profile and addresses, and the exact command that restores it. **Save that
    output** (for example `> firewall-before.txt`) before applying.

    ```powershell
    powershell -NoProfile -ExecutionPolicy Bypass -File scripts\https\windows-firewall.ps1
    powershell -NoProfile -ExecutionPolicy Bypass -File scripts\https\windows-firewall.ps1 -Apply -WhatIf > firewall-before.txt
    ```
  - **Apply**, in a PowerShell window opened *as administrator*, then run the check again: it should end with *The
    firewall admits SnapFix from the shop network only.* Then open SnapFix on this computer and on a tablet. This
    change has not yet been tried on a shop computer: if SnapFix or another Docker workload stops working, reverse it as
    below.

    ```powershell
    powershell -NoProfile -ExecutionPolicy Bypass -File scripts\https\windows-firewall.ps1 -Apply
    ```
  - **Reverse it**, as administrator.
    1. Remove the SnapFix rule: `Remove-NetFirewallRule -DisplayName 'SnapFix HTTPS (shop network)'`.
    2. Restore each Docker rule with its *To restore it* line from the saved output, for example
       `Set-NetFirewallRule -Name '<its name>' -Profile Public -RemoteAddress 'Any'`.

    Without the saved output, *Windows Defender Firewall with Advanced Security*, *Inbound Rules*, *Docker Desktop
    Backend*, lets you set *Advanced: Profiles* and *Scope: Remote IP address* by hand. Removing Docker's rules instead
    makes Windows ask again the next time Docker Desktop listens.
  - **Run the check after every Docker Desktop update**, and whenever Windows asks about Docker Desktop: either can bring
    back a wide rule.
**3. Make the CA, once.** Plug in the CA disk, and set `SNAPFIX_CA_DIR` in `.env.production` to a folder on it (for example
`F:/SnapFixCA`). Then:

```bash
docker compose -f docker-compose.prod.yml --env-file .env.production --profile tools build
docker compose -f docker-compose.prod.yml --env-file .env.production run --rm cert init-ca   # prints the CA's fingerprints
docker compose -f docker-compose.prod.yml --env-file .env.production run --rm cert issue     # installs the certificate
```

**Write down the SHA-256 and SHA-1 fingerprints** that `init-ca` prints, on paper. Then comment out `SNAPFIX_CA_DIR`, unplug
the CA disk and put it away. `init-ca` never overwrites a CA, and every command refuses without the disk.

**4. Start SnapFix**, as above. It refuses to start if the certificate is missing, expired, not yet valid, for another name or
address, not signed by the shop's CA, or does not match its key; each refusal names the setting.

**5. Each device trusts the CA.** Copy `ca.crt` (from `SNAPFIX_TLS_DIR`; it holds no secret) to the device by USB, AirDrop or
an e-mail to yourself. Before trusting it, **compare its fingerprint with the one on paper**; if it differs, do not install
it. Install it only on the shop's own devices, never on a customer's.
- **Windows** (Edge, Chrome): open `ca.crt`, *Details*: the *Thumbprint* is the SHA-1 fingerprint. Then *General*,
  *Install Certificate*, *Current User*, *Place all certificates in the following store*, *Trusted Root Certification
  Authorities*. Firefox keeps its own list: *Settings*, *Privacy & Security*, *View Certificates*, *Authorities*,
  *Import*, and tick only *Trust this CA to identify websites*.
- **iPadOS / iOS**: open the file and allow the profile, then *Settings*, *General*, *VPN & Device Management*, the profile,
  *Install*. Its *More Details* shows both fingerprints. Then **also** *Settings*, *General*, *About*, *Certificate Trust
  Settings*, and turn on full trust for the shop's CA. Without this step Safari still warns.
- **Android**: *Settings*, *Security* (or *Security & privacy*), *More security settings* or *Encryption & credentials*,
  *Install a certificate*, *CA certificate* (the names vary by maker). Check the fingerprint under *Trusted credentials*,
  *User*. Chrome trusts it; other apps may not, by Android's design.

**6. The name.** Devices reach SnapFix by name if the router's DNS maps `snapfix.home.arpa` to `SNAPFIX_LAN_IP` (often
called *local DNS*, *DNS host override* or *static DNS*). If the router cannot, use the address: `https://192.168.1.50`
(your `SNAPFIX_LAN_IP`) works the same, and the certificate covers it. A Windows computer can instead add
`192.168.1.50 snapfix.home.arpa` to `C:\Windows\System32\drivers\etc\hosts` (as administrator). Bookmark the address on
each device.

**7. Renew, yearly.** The certificate lasts 397 days. `run --rm cert status` shows its names and expiry and exits 3 within
30 days of it; the API also logs a warning then. To renew: plug in the CA disk, set `SNAPFIX_CA_DIR`, then

```bash
docker compose -f docker-compose.prod.yml --env-file .env.production run --rm cert issue
docker compose -f docker-compose.prod.yml --env-file .env.production up -d --force-recreate api
```

and unplug the disk and comment out `SNAPFIX_CA_DIR` again. Devices need nothing, and nobody is signed out. The CA itself
lasts 5 years; replace it before then as below.

**If the CA disk is lost or stolen** (or the CA is due for replacement). There is no way to revoke the old CA, so replace it:
1. On every device, remove the old CA: Windows `certmgr.msc`, *Trusted Root Certification Authorities*; iPadOS the profile
   under *VPN & Device Management*; Android *Trusted credentials*, *User*.
2. On a new CA disk: `init-ca`, `issue`, and recreate the API container as above.
3. Install the new CA on each device, checking its new fingerprint.
4. Wipe the old CA disk if you find it.

If the shop computer itself was compromised, also change every password, and treat the CA as compromised if its disk was
plugged in.

**The CA's limits.** The CA is restricted (name constraints) to `snapfix.home.arpa` and the shop's address, and the cert
tool issues nothing else. But a thief does not use our tool, and not every device or app enforces those restrictions on an
installed CA. **On such a device, whoever has the CA key can impersonate any website.** That is why the key stays on an
offline disk, the CA goes only on the shop's devices, and a lost disk means replacing the CA.

**Sign-in limits** ([ADR 0023](docs/adr/0023-sign-in-keys-and-sign-in-limits.md)). Each account gets 5 sign-in attempts a
minute, and the whole installation 60 a minute; after 5 wrong passwords an account is also locked for a while. **Limitation:**
whoever uses up the installation's 60 attempts (a device guessing many addresses, for example) keeps every device in the shop
from signing in until the minute ends, and can do so again. Devices already signed in are not affected. On Docker Desktop
every device reaches SnapFix from one address, so no limit can be kept per device (ADR 0016 §5).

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

Each command creates everything or nothing. After that, the owner manages staff and counter devices in the app
([ADR 0019](docs/adr/0019-owner-managed-accounts.md)): **Accounts** lists them, adds one, disables or re-enables one, and
resets its password. Disabling signs the account out on every device at once; re-enabling lets it sign in again but revives
no old sign-in. A staff member must choose their own password at the first sign-in after the owner set one, and sees
nothing else until then; a counter device keeps the password the owner set. Owners themselves are managed only here, on
the shop's computer.

Each of these changes writes a security log line (`account-created`, `account-disabled`, `account-enabled`,
`password-reset-by-owner`) with IDs only. The line is written just before the change is saved, so it shows what the owner
did, not that it was saved: the account list is the record.

### Background tasks

SnapFix delivers replies and cleans up photos in the background. When a task fails after every attempt, the owner's home
page shows an alert, and **Background tasks** lists the failed tasks with no customer data
([ADR 0020](docs/adr/0020-minimum-job-operations.md)). A photo clean-up or a stock fill can be retried. A reply that could not be delivered
is never resent from there: deal with the customer yourself, for example in the inbox, then mark it handled. The page also
says when tasks are running late or a runner seems stuck; SnapFix keeps running either way, so restart it on the shop's
computer if that lasts. Each action is logged (`job-retried-by-owner`, `job-marked-handled-by-owner`) with IDs only, after it
was saved. Finished tasks are deleted after 30 days, and failed ones 90 days after the owner dealt with them.

**An owner who forgot their password** gets a new one on the shop's computer
([ADR 0018](docs/adr/0018-owner-recovery-and-session-revocation.md)). Type the new password when asked; it is hidden, and is
never an argument:

```bash
docker compose -f docker-compose.prod.yml --env-file .env.production run --rm api   admin reset-password --email owner@example.com
```

It works for owner accounts only. It clears a lockout from failed sign-ins, and ends every sign-in of that account on every
device at once; other accounts stay signed in. A refused password, or two entries that differ, change nothing (exit code 1).
Whoever can run Docker on the shop's computer can do this, so keep that computer's account to the owner.

**Deactivating a shop** stops it completely, on the shop's computer only
([ADR 0021](docs/adr/0021-shop-activation-and-list-limits.md)):

```bash
docker compose -f docker-compose.prod.yml --env-file .env.production run --rm api   admin deactivate-shop --shop <SHOP_ID>
docker compose -f docker-compose.prod.yml --env-file .env.production run --rm api   admin activate-shop --shop <SHOP_ID>
```

Deactivating ends every sign-in of the shop's accounts, withdraws every reply that was still waiting to be sent, and from then
on stores no customer message except an opt-out, calls no model and sends nothing. Reactivating lets the accounts sign in
again; it revives no earlier sign-in and sends none of the withdrawn replies. One reply already being handed over at that
moment can still go out.

**Limits.** A shop can have 200 active services, 500 upcoming closures (the list shows those and the last 90 days) and 50
staff and device accounts. The inbox and every conversation load all their pages, a page at a time.

**Changing your own password**: signed-in owners and staff use "Change password" in the app. It needs the current password;
wrong entries count toward the account's lockout (5 failures lock it for 15 minutes), and each account may try 5 times in 15
minutes. Changing it signs you out everywhere else.

### Sign-in keys

The keys that protect sign-in cookies and antiforgery tokens ([ADR 0023](docs/adr/0023-sign-in-keys-and-sign-in-limits.md)) are
kept on the `dpkeys` volume, encrypted with a certificate of their own: `signin-keys.pfx` in `SNAPFIX_TLS_DIR`. It is not the
HTTPS certificate and needs no CA. Its password is `SNAPFIX_SIGNIN_KEY_PASSWORD` in `.env.production` (at least 20 characters,
for example from `openssl rand -base64 32`). The API refuses to start without the certificate, or with a wrong password, and
never prints the password.

- **Making it.** The upgrade script makes it when there is none (a new installation, or the upgrade from a version without
  it), and otherwise checks that the password opens it, before anything stops. By hand:
  `docker compose -f docker-compose.prod.yml --env-file .env.production run --rm cert signin-key`.
- **Upgrading from a version without it** signs everyone out once: at its first start the API removes every key that is not
  encrypted to the certificate, so that no key stays in plain text. Everyone signs in again with their password.
- **Renewing it, or after losing it or its password:** `... run --rm cert signin-key-replace` (with the password you want in
  `.env.production`), then restart the API. Everyone signs in again once; the old keys are removed. The certificate lasts ten
  years.
- **Rolling back** to a version without it: that version cannot read the encrypted keys, so everyone signs in again and it
  writes a key in plain text. Upgrading again removes that key at once.
- **Where it is kept.** Never in a backup, a log or the repository: neither the certificate nor the password. Keep
  `.env.production` readable by the administrator only, as for the database passwords. The password reaches only the API and
  the cert tool, in their environment.

### Backups

Each backup is one encrypted file on a disk the shop already has, such as a USB disk ([ADR 0015](docs/adr/0015-backup-and-restore.md)). A backup holds:
- the database;
- the photos (files of the `photos` volume, which only the API reads and serves);
- a manifest and checksums.

Backups are encrypted with [age](https://age-encryption.org) to **public keys**. The shop's computer never needs the private
key to take a backup, only to restore one. Data Protection keys and `.env.production` are **not** in a backup. Keep
`.env.production` safe separately. After a restore, everyone signs in again with their password.

**1. Make the backup keys (once).** Do it straight onto removable media, not the shop's computer. Make two, kept in different
places: either one can restore every backup.

```bash
docker compose -f docker-compose.prod.yml --env-file .env.production run --rm --no-deps -v E:/SnapFixKey1:/out restore-check keygen /out
# prints the public key, age1...; the private key is E:/SnapFixKey1/snapfix-backup-identity.txt
```

> **Losing every private key loses every backup: no one can decrypt them.** Keep each key on its own USB stick (or printed)
> in a different place, away from the backup disk. Anyone with a private key and a backup can read the shop's customer data.
> To replace a key: make a new one, change `SNAPFIX_BACKUP_RECIPIENTS`, take a backup, then delete the old backups only when
> the old key is retired.

**2. Set up the destination (once per disk).** In `.env.production`, set:
- `SNAPFIX_BACKUP_DIR`, the folder on the backup disk;
- `SNAPFIX_BACKUP_RECIPIENTS`, both public keys separated by a space.

Then mark the folder. A backup refuses any folder without this mark, so an unconnected disk is never mistaken for an empty
one:

```bash
docker compose -f docker-compose.prod.yml --env-file .env.production --profile tools build backup
docker compose -f docker-compose.prod.yml --env-file .env.production run --rm backup init-destination
```

**3. Take a backup.** SnapFix stops for a moment, and always starts again.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\backup\backup.ps1     # Windows
```
```bash
scripts/backup/backup.sh                                                          # Linux
```

Exit codes:
- 0: done.
- 1: the backup failed. Earlier backups are untouched and SnapFix is running.
- 2: not configured.
- 3: SnapFix did not come back up. Act now: the message says how.

Retention keeps:
- the newest backup of each of the last 7 days that have one;
- the newest of each of the last 4 weeks that have one;
- always the newest of all.

`SNAPFIX_BACKUP_KEEP_DAILY` and `SNAPFIX_BACKUP_KEEP_WEEKLY` change the 7 and the 4. Old backups are deleted only after a new
one has been written and read back.

**4. Schedule it.**

On **Windows**, use Task Scheduler. Run it as the user who runs Docker Desktop, after closing time. In the task's settings, tick
"Run task as soon as possible after a scheduled start is missed".

```powershell
schtasks /Create /TN "SnapFix\Backup" /SC DAILY /ST 21:30 /TR "cmd /c powershell -NoProfile -ExecutionPolicy Bypass -File C:\SnapFix\scripts\backup\backup.ps1 >> C:\SnapFix\backup.log 2>&1"
```

Also add a task **at log on**. If the computer lost power during a backup, it reopens the database and starts SnapFix:

```powershell
schtasks /Create /TN "SnapFix\Start" /SC ONLOGON /TR "cmd /c cd /d C:\SnapFix && docker compose -f docker-compose.prod.yml --env-file .env.production run --rm backup unlock && docker compose -f docker-compose.prod.yml --env-file .env.production up -d"
```

On **Linux**, use cron, as a user that may run Docker:

```bash
30 21 * * * cd /opt/snapfix && scripts/backup/backup.sh >> /var/log/snapfix-backup.log 2>&1
@reboot     cd /opt/snapfix && sleep 60 && docker compose -f docker-compose.prod.yml --env-file .env.production run --rm backup unlock && docker compose -f docker-compose.prod.yml --env-file .env.production up -d
```

A systemd timer works as well. Check the log, and that new files appear on the disk.

**5. Restore.** A restore always goes into a **new** Compose project; it never writes into an existing installation. The whole
backup is decrypted and checked first, and nothing is created if any check fails. A restore that fails or is interrupted
removes what it created.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\backup\restore.ps1 -Backup E:\SnapFixBackups\snapfix-20261204T213000Z.age -Identity F:\snapfix-backup-identity.txt -Project snapfix-restored-1 -HttpPort 8081 -HttpsPort 8444
```
```bash
scripts/backup/restore.sh --backup /media/usb/snapfix-backups/snapfix-20261204T213000Z.age --identity /media/key/snapfix-backup-identity.txt --project snapfix-restored-1 --http-port 8081 --https-port 8444
```

Check the restored installation on its ports (`https://snapfix.home.arpa:8444` from a device). Then put it into use:
1. stop the old installation: `docker compose -f docker-compose.prod.yml --env-file .env.production stop`;
2. set `SNAPFIX_PROJECT=snapfix-restored-1` in `.env.production`, and remove `SNAPFIX_HTTP_PORT` and `SNAPFIX_HTTPS_PORT` if you set them
   for the check;
3. start it: `docker compose -f docker-compose.prod.yml --env-file .env.production up -d --wait`.

The old installation's volumes stay until you remove them on purpose. On a new computer, restore straight into
`snapfix-prod`.

A restore refuses:
- a wrong key;
- a damaged, truncated or altered backup;
- a backup from a newer SnapFix (restore with that version or a later one);
- a backup with another photo store;
- an older backup that keeps photos in Azurite (see "Older backups" below);
- an existing project.

**Older backups.** Until ADR 0022, photos were kept in Azurite, and backups hold Azurite's files. Such a backup restores into
this version only if it records no photos; then Azurite's files are left out and the restore says so. A backup that records
photos is refused, and nothing is created. It is not lost: restore it with the release that made it. Check out that
release's files (`git checkout <its tag>`), build its images with its upgrade script or `docker compose -f
docker-compose.prod.yml --env-file .env.production --profile tools build`, keep `STORAGE_ACCOUNT_NAME`, `STORAGE_ACCOUNT_KEY`
and `STORAGE_PUBLIC_ENDPOINT` in the env file, and restore with that release's `restore.ps1` or `restore.sh`. Never delete
an older installation's `<project>_blobdata` volume while its backups may be needed.

**6. Drill it.** Before the shop relies on SnapFix, and then every few months:
1. restore the latest backup into a new project, beside the running one;
2. sign in on its port, and compare a few bookings and services;
3. remove it with `docker compose -p snapfix-restored-1 -f docker-compose.prod.yml --env-file .env.production --profile tools down -v`.

Write down the date and the result.

**Tested.** `node scripts/backup-restore-test.mjs` (needs Docker and openssl) runs all of this in throwaway projects, with
every refusal, failure and interruption. CI runs it as **Backup and restore**.

### Upgrades

An upgrade replaces SnapFix with the version in this folder, and brings the database up to it
([ADR 0017](docs/adr/0017-safe-upgrades.md)). Backups must work first ("Backups" above). Never upgrade with `docker compose up
--build`: the new API refuses to start on the old database, and says so.

1. Read the release notes. Make sure the backup disk is connected.
2. Get the new version: `git pull` in the SnapFix folder (or unpack the new release over it). Keep `.env.production`.
3. Run the upgrade script, at a quiet time. SnapFix is down for a minute or two.
   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File scripts\upgrade\upgrade.ps1
   ```
   ```bash
   scripts/upgrade/upgrade.sh     # needs flock (util-linux; on macOS: brew install flock)
   ```

While SnapFix keeps running, the script builds the new version and pins it for the whole upgrade. It also:
- reads the database's version;
- checks the stored shop profiles (the preflight);
- checks the backup destination and the key.

Then it stops the API. It closes the database to the app, takes a backup and reads it back, upgrades the database, and
starts the new version. No customer data can change between the backup and the upgrade. Sign-ins, the HTTPS certificate,
`.env.production` and all data are kept.

**Photos before files** (ADR 0022). An installation from before ADR 0022 kept photos in Azurite. The upgrade to files
moves no photo: it refuses, before stopping anything, an installation that still records photos (production made none:
its simulator is off and the counter takes no photos). Without photos, it takes the backup with the previous version's own
tool, so that the backup stays in that version's format and that version can restore it. Once the new version runs, it
removes the old Azurite container and keeps its `<project>_blobdata` volume. If the upgrade fails before the migration, the
previous version starts again with its Azurite store (`docker-compose.legacy-azurite.yml`). Keep `STORAGE_ACCOUNT_NAME`,
`STORAGE_ACCOUNT_KEY` and `STORAGE_PUBLIC_ENDPOINT` in `.env.production` until no rollback past this version is needed.

| Exit code | Meaning |
|---|---|
| 0 | Upgraded or installed, and SnapFix answers its health check. Run again at the same version, it takes a backup and restarts SnapFix; nothing else changes. |
| 1 | Refused or failed **before the database changed**: the previous version runs again, as it was. Fix what it printed, and run it again. |
| 2 | `.env.production` was not found. |
| 4 | **Stopped for attention: SnapFix is NOT running.** It printed what happened and what to do. |

It refuses, without stopping anything:
- a database from a **newer** SnapFix (a downgrade);
- a database whose version it does not recognise;
- a failed preflight;
- a backup destination that does not work;
- another backup, restore or upgrade running at the same time.

Only one backup, restore or upgrade runs at a time **on this computer**: the scripts share one lock file for the whole
computer (`%ProgramData%\SnapFix\operation.lock` on Windows, `/run/lock/snapfix-operation.lock` on Linux), whichever folder
they run from and whichever env file they use. A scheduled backup that starts during an upgrade is refused and logs it.

**When an upgrade stops (exit code 4).** The script never starts the previous version on a database it cannot run on. It
leaves one of two states, and prints which:
- *The database was upgraded, but the new version did not start* (for example a missing certificate). Fix the cause it
  printed, then run the upgrade script again. It takes a new backup and starts the new version.
- *The upgrade stopped part-way through the database's upgrade.* SnapFix stays stopped, and the database stays closed to it.
  Run the upgrade script again to finish, or roll back (below).

**Write down the two names an upgrade prints when it stops**: the previous version's images (`before-upgrade-<time>`) and
the backup it took (`snapfix-<time>.age`). They are the way back. If you run the upgrade again and it stops again, it says
so when its own backup is not a way back: its backup then holds a partly or fully upgraded database. Roll back with the
names from the **first** upgrade that stopped. (Its backup is also the first one taken after that upgrade's `<time>`.)

If the computer loses power or the script is killed during an upgrade, run the upgrade script again. It finds the state the
upgrade was left in, and either finishes or starts the previous version again.

**Rolling back** to the version from before an upgrade. The script printed both names: the previous version's images
(`before-upgrade-<time>`) and the backup it took (`snapfix-<time>.age`).
1. Leave the upgraded installation stopped: `docker compose -f docker-compose.prod.yml --env-file .env.production stop`.
2. Make the previous images current. With `<time>` as printed:
   ```powershell
   foreach ($i in 'api', 'migrator', 'backup') { docker tag "snapfix/${i}:before-upgrade-<time>" "snapfix/${i}:local" }
   ```
   ```bash
   for i in api migrator backup; do docker tag "snapfix/$i:before-upgrade-<time>" "snapfix/$i:local"; done
   ```
3. Restore that backup into a new project ("Backups", step 5), check it, and put it into use as described there.
4. Go back to the previous version's files too (`git checkout <previous tag>`). Otherwise the next upgrade upgrades again.
   Rolling back past ADR 0022 (photos in Azurite), do this **first**, before step 3, and restore with that version's scripts:
   its files bring back its Azurite store, which the backup from before the upgrade needs.

Everyone signs in again after a rollback, as after any restore. The previous version's images stay until you remove them:
`docker image rm snapfix/api:before-upgrade-<time>` (and `migrator`, `backup`), once the new version has run well for a while.

**Tested.** `node scripts/upgrade-test.mjs` (needs Docker and git) installs and upgrades in a throwaway project, to a copy of
this version with two more migrations. It checks every refusal, failures and interruptions before, during and after the
migration, a health check that fails, a migration that fails part-way, the rollback, and what an upgrade keeps. CI runs it as
**Upgrade**. Before a pilot, an upgrade is drilled once on the shop's own computer (outstanding).

### Production smoke test

`node scripts/production-smoke.mjs` (needs Docker and openssl) runs the production stack in a throwaway Compose project,
`snapfix-prod-smoke`, and removes its volumes afterwards. It checks:
- every refusal;
- the account commands, including a failed and a repeated run;
- a sign-in over HTTPS that still works after the API's container is recreated.

It also runs the cert tool and the HTTPS checks, as a device on the shop's network would: trusting only the shop's CA, by
name and by address; refused without the CA, under another name or Host, over plain HTTP or TLS 1.0 and 1.1, and to the
database; and a renewal that keeps sign-ins. It publishes HTTPS on this computer's private address for
the run (or `SNAPFIX_TEST_LAN_IP`). CI runs it as **Production smoke**.

## Tests

```bash
dotnet test SnapFix.slnx                    # unit + integration (needs Docker for Testcontainers)
(cd web && npm test)                        # frontend unit tests

# End-to-end (Playwright), on a stack and database of its own. It uses ports 8080 and 5432.
export COMPOSE_PROJECT_NAME=snapfix-e2e     # PowerShell: $env:COMPOSE_PROJECT_NAME = "snapfix-e2e"
docker compose up -d --build --wait
(cd web && npm run e2e)
docker compose -p snapfix-e2e down         # keeps the snapfix-e2e volumes; never add -v
unset COMPOSE_PROJECT_NAME                  # PowerShell: Remove-Item Env:COMPOSE_PROJECT_NAME
```

Tests that write create their own shop in the project named by `COMPOSE_PROJECT_NAME`. They refuse to run
without it, and on `snapfix`, so they never change the everyday database. Stop it with
`docker compose down` and no `-v`, as above: `-v` deletes the volumes. Nothing needs a reset, because each test run makes its
own shop.

| Suite | What it proves |
|---|---|
| `tests/SnapFix.UnitTests` | Tenant context rules, domain validation, EF tenant guards, slot generation, photo cleaning, hazard and reply rules, module boundaries (architecture tests) |
| `tests/SnapFix.IntegrationTests` | Real PostgreSQL and a temporary photo folder: RLS policies, pooled-connection isolation, DB role privileges, auth/cookies/antiforgery/lockout/rate limiting, messages, photos, opt-out, jobs and delivery (including killed processes), bookings and their races, assistant turns, health, OpenAPI contract |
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
`migrate` service / EF bundle), never at app startup. In production only the upgrade script runs it.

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

Nothing enforces this order in the development stack. In production, the upgrade script runs the preflight, takes a backup
and then migrates, and `up` never migrates ("Upgrades" above).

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
- [ADR 0015: Backups and a tested restore](docs/adr/0015-backup-and-restore.md)

## Security and license

Report a vulnerability privately, as described in [SECURITY.md](SECURITY.md). SnapFix is released under the
[MIT License](LICENSE). Its dependencies are under permissive licenses (MIT, Apache-2.0, BSD); some build tools that are
never shipped use MPL-2.0 or CC-BY-4.0.
