# ADR 0015: Backups and a tested restore (Milestone 6, Part B, PR 2)

- Status: **Proposed**. The scope and the owner's decisions were approved on 2026-12-04; the implementation awaits review.
- Date: 2026-12-04
- Builds on ADR 0014 (production run mode), ADR 0005 (photos), ADR 0002 (RLS). Follows plan section 7.
- **No cloud storage, no provider, no recurring cost.** Backups go to a disk the shop already has.

## Context
A shop that relies on SnapFix cannot lose its database. Backups must also not become a new way to leak customer data, and a
restore must never make things worse. The owner decided:
1. age encryption, to public keys, so that scheduled backups never need the private key.
2. A configurable destination, such as an external or USB disk; no paid storage.
3. Configurable retention, 7 daily and 4 weekly by default. A failed backup never deletes the last usable one.
4. Brief scheduled downtime. Nothing else may change the database or the photos during a backup, and SnapFix must come back
   if a backup fails.
5. No Data Protection keys in backups. This does **not** settle encryption at rest for the running keys: that stays open.
6. Windows Task Scheduler first; the implementation stays portable, with Linux scheduling documented.

## Decisions

### 1. Where the work happens
- A **backup tool** image (Dockerfile target `backup`): PostgreSQL 17's `pg_dump` and `pg_restore`, `age` from Debian's own
  packages, GNU tar, and the list of migrations this version knows. Its script is `scripts/backup/snapfix-backup.sh`.
- **Host scripts** do only what must happen outside a container: stop and start services, mount files, and remove a failed
  restore. They come in pairs that behave the same:
  - `backup.ps1` and `restore.ps1` for Windows PowerShell 5.1 and PowerShell 7;
  - `backup.sh` and `restore.sh` for Linux.
- Compose services `backup`, `restore-check` and `restore` are in the `tools` profile, so `up` never starts them.

### 2. A backup
1. **Before any downtime**, `check` refuses if:
   - the recipients are not age public keys (a private key is refused and never printed);
   - the destination lacks its marker file. An unconnected disk is therefore never mistaken for an empty folder; the marker
     is made once with `init-destination`;
   - the destination is not writable;
   - there is not twice the data's size free.
2. The host script stops the **API and the photo store**. The tool then sets the database's `CONNECTION LIMIT 0`, ends every
   session of a non-superuser role, and fails if any other session remains. The app and migrator roles are not superusers,
   so nothing else can change the database until the backup ends. Nothing else can change the photos, because the photo
   store is stopped.
3. `pg_dump` (custom format) as the superuser, so that forced RLS hides nothing. The dump is checked with `pg_restore --list`.
4. A **manifest** records:
   - the format;
   - the time;
   - the latest migration;
   - the PostgreSQL major version;
   - the photo store's image;
   - the storage account name (never the key);
   - the tables with forced RLS;
   - the number of triggers.

   SHA-256 sums cover the dump and every photo-store file.
5. One tar stream holds the manifest, the sums, the dump and the photo store's files. It is encrypted with `age` to every
   recipient as it is written, to `NAME.partial`. The file is read back and its hash compared with what was written. Only
   then is it renamed, and its `NAME.sha256` written. A backup without its `.sha256` is never counted as complete.
6. The database is reopened, and the host script **always** restarts the photo store, reopens the database and restarts the
   API, on success, on failure and on Ctrl+C. The connection limit outlives a crash, so the host script runs `unlock` before
   starting the API.
7. **Retention** runs only after a complete, verified backup, so a failed run deletes nothing.
   - It keeps:
     - the newest backup of each of the last 7 days that have one;
     - the newest of each of the last 4 ISO weeks that have one;
     - the newest backup of all.
   - It looks only at names of the form `snapfix-YYYYMMDDTHHMMSSZ.age` that have their `.sha256`. It never touches anything
     else in the folder.

Plaintext exists only in the tool's `/work`. That is a tmpfs of mode 0700: in memory only, gone when the container exits.
The photo files are read from the stopped store's volume straight into the encrypted stream.

### 3. A restore
- **Into a new project, never an existing one.** The host script refuses a project that has any container or volume, and
  any development project. A failed restore can therefore never damage a usable installation.
- **Checked whole before anything is created.** `restore-check verify` runs with no volume mounted. It decrypts the whole file
  and checks every entry against the sums, and the sums against the entries, so nothing may be missing or extra. It also
  refuses:
  - a wrong key;
  - a damaged or truncated file (age authenticates every chunk and the end);
  - unknown entry types or unsafe names;
  - another format;
  - a database version this software does not know (a backup from a newer SnapFix), or none recorded. A backup records the
    newest applied migration from `__ef_migrations_history`, and refuses to start if that is not a version it knows;
  - a newer PostgreSQL major version;
  - another photo store;
  - another storage account name.
- Then the script:
  1. starts a fresh database;
  2. runs `apply`. Apply refuses unless the file's hash equals the one verify checked and the target is empty. It decrypts
     again, writes the photos, and restores the dump with `pg_restore --single-transaction --exit-on-error`;
  3. compares the result with the manifest: the app role neither superuser nor `BYPASSRLS`, the same forced-RLS tables, the
     same triggers, the same database version;
  4. runs the migrator, which upgrades a backup from an older version;
  5. starts the project.

  If anything fails or is interrupted after the project was created, the script removes it with its volumes. They are the
  restore's own, because the project did not exist before.
- Database roles and their passwords are not in a backup. The fresh database creates them from `.env.production`, and the
  dump brings back ownership, grants, default privileges, policies and triggers.
- Data Protection keys are not in a backup (decision 5). After a restore everyone signs in again: passwords still work, old
  cookies do not. Nothing else uses those keys.
- To use a restore: set `SNAPFIX_PROJECT` in `.env.production` to the restored project, stop the old installation, start
  the new one. The old one's volumes stay until the owner removes them on purpose.

### 4. Keys
- `keygen` writes an identity (private key) into a folder it is given, never overwriting one, and prints only its public key.
- The README tells the shop to make it straight onto removable media and keep it off the shop's computer. It also recommends
  a **second recipient** kept somewhere else, so that losing one key does not lose the backups.
- **Losing every private key loses every backup.** No one can decrypt them, the owner included. Replacing a key means
  generating a new one, changing the recipients, taking a new backup, and deleting the old backups only when the old key is
  being retired.

### 5. The photo store
*Settled by [ADR 0022](0022-photos-as-files-served-by-the-api.md): photos are files (`photo_store=files-v1`), the storage
account is no longer recorded, and older Azurite backups restore only without photos. The rest of this section describes
the Azurite store as it was.*
Which store a shop keeps photos in is still open (M6 Part B). This PR does **not** settle that Azurite is the permanent store.
- A backup's photo section is the current store's own data directory, and the manifest names the store's exact image. A
  restore refuses a backup made with another store, so a future change cannot silently mix formats.
- The store must be stopped during a backup, and `check` requires the store's own data file, so a wrong mount is refused.
- Changing the store later needs a migration path for existing photos and their backups, decided in that PR.
- Nothing in production stores photos yet (ADR 0014). The test checks the photo section at the byte level, through the store's
  own API.

## Proof
CI job **Backup and restore** (`scripts/backup-restore-test.mjs`) runs the production stack in throwaway projects and drives
the real host scripts: bash and PowerShell 7 on Linux. Locally on Windows it drives Windows PowerShell 5.1. It checks:
- refusals before downtime (no destination, a private key as recipient);
- retention against an independent implementation, over 2026-W53;
- during a backup: the API and the photo store stopped, and the app and migrator roles refused;
- after a killed or failed backup: the database open, SnapFix running, earlier backups unchanged;
- a killed write leaves only its partial file, which the next backup removes;
- that a backup holds only ciphertext;
- Ctrl+C during a backup and during a restore, through every shell. On Linux it is SIGINT to the script's process group.
  On Windows it is a real console Ctrl+C event (`scripts/lib/WindowsCtrlC.cs`), which reaches the script and its
  docker.exe children. An interrupted backup exits 1, deletes nothing and leaves SnapFix running. An interrupted restore
  exits 1 and removes what it created, and the running installation is unchanged;
- every restore refusal, each leaving nothing behind: wrong key, corruption, truncation, a newer version, no recorded
  version, another format, another storage account, a tampered photo, an existing project;
- a failed or interrupted restore removing what it created;
- a backup from the **previous database version**. An installation is migrated to the second-newest migration only and
  given a shop, staff, services and a photo. It is backed up, then restored by this version, whose migrator brings it to
  the newest migration. Checked afterwards: every row as before; roles, grants, RLS, policies, triggers and functions as in
  an installation made by this version; sign-in with the original passwords; the photo byte for byte;
- a full restore: an equal fingerprint of every table's rows, ownership, grants, default privileges, RLS, policies,
  triggers, functions, roles and sequences; the photos byte for byte; sign-in with the original passwords; old cookies
  refused; RLS holding for the app role; the append-only triggers refusing;
- the running installation unchanged throughout.

## Consequences
- Backups need a few minutes of downtime, scheduled at closing time.
- These stay open:
  - restoring a backup made by an older **release**. The test covers an older database version, backed up by this
    version's tool. This PR introduces the backup format, so no older release can make a backup. Every later release keeps
    the previous-version check, and a change of format needs a new ADR;
  - encryption at rest of the running Data Protection keys;
  - the production photo store;
  - the restore drill on the shop's computer (README), which the owner runs and records;
  - an off-site copy (rotating disks) is the shop's routine, outside the software.
