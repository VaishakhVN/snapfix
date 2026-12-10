# ADR 0017: Safe upgrades on the shop's computer (Milestone 6, Part B, PR 4)

- Status: **Accepted**. The design and the owner's safeguards were approved on 2026-12-04; merged as `e790c34` (#80) on 2026-12-05.
- Date: 2026-12-04
- Builds on ADR 0014 (production run mode), ADR 0015 (backups and restore), ADR 0016 (HTTPS), ADR 0004 (profile preflight).
- **No new service, no provider, no recurring cost.** Recovery uses the existing encrypted backup and restore.

## Context
Until now, `docker compose up --build` both replaced the code and migrated the database. That gave no backup before the
migration, no way back, and no protection against an older version running on a newer database. The owner approved an
upgrade procedure with these safeguards:
1. Windows PowerShell 5.1 and bash.
2. No concurrent upgrades, and no backup or restore during one.
3. No customer data may change between the verified pre-upgrade backup and the migration. The API is not reopened for writes
   in that interval.
4. The intended version is pinned for the whole upgrade.
5. Ordinary production startup must not bypass the procedure on an existing installation.
6. Keys, certificates, configuration and customer data are kept.
7. Downgrades and incompatible database versions are refused.
8. Migration failures, failed health checks and interruptions are handled safely. An older API is never restarted on an
   incompatible or partly migrated database.
9. Where automatic recovery is unsafe, the installation is left in a documented, recoverable state with exact instructions.
10. Interruptions before, during and after the migration are tested, as are successful upgrades and every refusal.
11. Recovery uses the existing encrypted backup and restore, not a second system.

## Decisions

### 1. The API checks the database's version; `up` never migrates
- In production (whenever `ProductionGuard` applies), the API reads the migration history as the app's role before it
  builds the host. It compares the applied migrations with its own (`DatabaseVersionGate`) and starts only on **exactly** its
  own version. It refuses:
  - an empty database ("install with the upgrade script");
  - a database behind it ("run the upgrade script");
  - a database with a migration it does not know ("an older version must never run against it");
  - any other combination.
  It never migrates. The `admin` commands are behind the same check.
- In `docker-compose.prod.yml`, `migrate` is in the `tools` profile, and the API depends on PostgreSQL, not on the migrator.
  So `up`, a restart or a reboot never changes the schema. Only the upgrade script (and a restore, section 6) runs the
  migrator.
- Together these cover safeguards 5 and 7 for the API itself. An older API refuses a newer or partly upgraded database
  (safeguard 8), whatever starts it. The development stack is unchanged.

### 2. One operation at a time
The backup, restore and upgrade scripts take one lock **for the whole computer**: `%ProgramData%\SnapFix\operation.lock` on
Windows, and `/run/lock/snapfix-operation.lock` on Linux (`/tmp/snapfix-operation.lock` where `/run/lock` does not exist). An
earlier draft kept the lock next to the env file. Then an env file in another folder, or a second checkout, used against the
same installation, was not excluded (owner's review, 2026-12-04). One installation is one Docker engine's project, and its
images (`snapfix/*:local`) are shared by every project on that engine, so the computer is the right scope: a restore into a
new project is excluded from an upgrade too. The lock lasts as long as the script runs. bash uses `flock(1)`, and refuses to
run without it. PowerShell opens the file without sharing; on Linux .NET takes the same `flock`, so bash and PowerShell
exclude each other. Each opens the file read-only, so a lock file created by another account (a scheduled task's) still
works. The operating system releases the lock when the process ends, so a crash never leaves it held. A refused script
changes nothing and exits 1. The test runs the refused scripts from another checkout, and with a copy of the env file in
another folder.

### 3. Pinning the version
The upgrade script builds the new images as `snapfix/{api,migrator,backup}:upgrade-<time>` while SnapFix keeps running.
Compose reads the images' tag from `SNAPFIX_IMAGE_TAG` (default `local`), and the script names it on every call, so the
migrator and the tool are the pinned ones. It records their image IDs. It checks the migrator's ID before migrating, and the
running API's ID after starting it. `snapfix/*:local` is moved to the pinned images only once the database is at the new
version. A re-tag of `local` during an upgrade changes nothing (tested). The images that ran before are tagged
`before-upgrade-<time>`, for a rollback.

Two builds of the same source need not give the same image ID (they did not on CI's Linux runner), so the script never
decides from image IDs that a version is already running. Only the backup service builds the tool's image: four services
building one tag would race for it.

### 4. The procedure
Before any downtime, while SnapFix runs:
1. take the lock; build and pin;
2. read the database's version with the new tool (`version-status`), using the same comparison as the API:
   - `fresh`: an empty database, installed without a backup;
   - `current`: already at this version. The same procedure runs, with a migration that has nothing to do: a repeated run
     costs a backup and a restart, and changes no data;
   - `behind`: upgraded;
   - `newer` or `mismatch`: refused (safeguard 7);
3. run the profile preflight with the new API, and `backup check`.

Until step 4 the database's container is started as it is and never recreated (`up --no-recreate`, and `--no-deps` on every
`run`, since `compose run` recreates a dependency whose definition changed): an upgrade refused here never restarts the
database (M6 Part B PR 12, after B10's upgrade showed it).

Then:
4. stop the API and the photo store (since [ADR 0022](0022-photos-as-files-served-by-the-api.md), the API only; the
   upgrade from Azurite is described there). Then apply this version's definition of the database (`up postgres`, which
   recreates the container only if the definition changed) and wait until it is healthy;
5. `block-app`: `ALTER ROLE snapfix_app CONNECTION LIMIT 0`, and end its sessions. The migrator still connects. Like the
   backup's own database-wide limit, this outlives a crash;
6. take a backup with the existing tool (`backup create`), which writes, reads back and verifies it;
7. migrate with the pinned migrator;
8. check that the database is at the new version;
9. move `local` to the pinned images, `unblock-app`, and start the photo store and the API (`--wait`, bounded). Check that the
   API runs the pinned image.

**Health is checked by the scripts themselves** (PR 12). Compose before 5.6 can exit 0 from `up --wait` when its wait times
out, so its exit code is never taken alone. The scripts say "Installed", "Upgraded" or "the previous version runs again" only
once the container runs and Docker's own health check (the API's `GET /health/ready`) calls it healthy, within a further
minute. Otherwise the run fails as for any failed health check (section 5).

From step 4 to step 9 nothing can write customer data: the API is stopped, and the app's role cannot connect (safeguard 3).

### 5. Failure and interruption
Ctrl+C, a failed step and a failed health check all go through one recovery, which also finishes after a second Ctrl+C:
1. remove the migrator's container, and end the migrator's sessions, so that an unfinished migration rolls back;
2. read the database's version against the **previous** version's own migrations, from its image's `migrations.txt`:
   - **exactly the previous version's**: nothing in the database changed. Move `local` back, `unblock-app`, start the
     previous version as it was. Exit 1;
   - **the new version's**: the database was upgraded, but the new version is not running. Keep `local` on the new images,
     `unblock-app`, keep the API stopped. Exit 4, with instructions: fix the cause and run the upgrade again, or roll back;
   - **anything else** (part of the migration applied): keep the API stopped and the app's role blocked. Exit 4, with
     instructions: run the upgrade again to finish it, or roll back.

So the previous version starts only on a database at exactly its own version (safeguard 8). Each EF Core migration commits
on its own, so a failure in a later migration leaves the earlier ones applied: the third case. The test shows this.

Running the script again is the recovery from any state, including a power loss or a killed script. It unblocks the app's
role only with the API stopped, and the API refuses a partly upgraded database anyway.

A run that starts on a database an earlier upgrade already changed (part-way, or fully) takes a backup of that changed
database. If it stops too, its instructions say that its backup and image tags are **not** a way back, and point to the first
stopped upgrade's names. Only a run that starts with the database at exactly the previous version's own names its own. The
test stops a re-run after a partial migration and checks this.

**Rollback** (exit 4, or any later decision) uses the existing restore (safeguard 11):
1. move `local` back to the `before-upgrade-<time>` images;
2. restore the backup taken in step 6 into a new project;
3. switch `SNAPFIX_PROJECT` to it, and check out the previous version's files.
The script prints the image tag and the backup's name. README "Upgrades" has the steps.

### 6. Restore
A restore applies a backup of any earlier version known to this one. It then runs this version's migrator before `up`,
because the API no longer starts on an older database. The restore's own checks and its new-project rule are unchanged
(ADR 0015).

### 7. What an upgrade keeps (safeguard 6)
- The `dpkeys` volume (Data Protection keys), so sign-ins carry over.
- The TLS folder, the CA's disk, `.env.production`, and the database and photo volumes. The script never writes any of them.
  The test checks the sign-in, the certificate's fingerprint, the env file's and TLS files' hashes, and the shop's data.

### 8. Tests
`scripts/upgrade-test.mjs`, in CI as **Upgrade** (bash and PowerShell 7 on Linux; Windows PowerShell 5.1 locally on
Windows). It makes the "next version" from a copy of the repository with two extra SQL-only migrations. Each adds a column,
and fails or waits (`pg_sleep`) when the migrator's role carries a test setting. The test covers:
- a fresh install;
- a repeated run, which keeps the data and the sign-ins;
- `up` refusing;
- the lock refusing a backup, a restore and an upgrade, in both shells;
- interruptions before and after the backup, during the migration (every shell) and after it;
- a failing first migration, and a failing second migration (partial);
- the rollback, and finishing by a re-run;
- a health-check failure, and (through every shell) `up --wait` reporting success without a healthy service, for an
  installation, an upgrade and a restart of the previous version (a test-only `SNAPFIX_TEST_COMPOSE_WAIT=skip` drops the
  wait, as the Compose fault does);
- from the Azurite release, whose database is defined differently: refused upgrades leave the database's container as it
  was, and a successful one applies this version's definition;
- pinning while `local` is re-tagged;
- what is kept;
- the downgrade refusals.

`DatabaseVersionGate` has unit and integration tests, including a production host that refuses a database behind it.

## Consequences
- An upgrade means a minute or two of downtime, and needs a working backup destination.
- `docker compose up --build` no longer upgrades production: the API refuses and says why. The README's install step is the
  upgrade script.
- Images accumulate as `before-upgrade-<time>` until removed by hand (README).

## Limitations and open items
- **The real-shop upgrade drill is outstanding** until the pilot deployment. Once, on the shop's own computer: an upgrade,
  a deliberate failure, and a rollback.
- **Upgrade** is the sixth required check of the `main` ruleset (owner's approval, 2026-12-05).
- On Linux and macOS the scripts need `flock` (macOS does not ship it). Git Bash on Windows lacks it: use PowerShell there.
- **Privileged database access during maintenance.** A superuser session (`docker compose exec postgres psql`) is not kept out
  during an upgrade or a backup. Only the app's and migrator's roles are controlled, as in ADR 0015. Whoever can run Docker
  on the shop's computer can change the database at any time; the procedure protects against the app, not against them.
- **Downgrades are recognised by the database's migrations only.** Safeguard 7 is met for every downgrade that crosses a
  migration: the script and the API refuse it. Going back to an older build with the **same** migrations is not recognised,
  and that build is started. Its schema is the same, so no table or column is missing, but it may meet data written by the
  newer code (a new value in a text column, say). SnapFix has no release numbers to compare yet. **Accepted** by the owner
  on 2026-12-05 for now. Full protection against application-version downgrades is **outstanding until numbered releases are
  introduced**; no Git-dependent workaround is to be added.
- **Same-version runs cost downtime.** At the same version the script still stops SnapFix, takes a backup and restarts it (a
  minute or two): two builds of one source need not give the same image ID, so it never assumes nothing changed.
- **Rollback images are kept** as `before-upgrade-<time>` (about one set of images per upgrade) until removed by hand (README).
- A first installation that fails part-way through its migrations is then "behind", and the next run needs a working backup
  destination.
- The first upgrade from a version before this one cannot use that version's own recovery. It works because the script and
  its checks come from the new version, and the previous images are tagged as usual.
