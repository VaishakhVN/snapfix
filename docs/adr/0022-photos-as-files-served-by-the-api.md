# ADR 0022: Photos as files, served by the API

Status: Proposed (2026-12-07). Part of M6 Part B (PR 10). Replaces the photo storage and the links of ADR 0005, and settles
the open question in ADR 0015 §5 (which store a shop keeps photos in).

## Decisions (the owner's, 2026-12-07)

1. Option B: photos are files on a Docker volume on the shop's computer. No recurring cost, and no extra service.
2. Photos reach staff only through the authenticated HTTPS API. The store is never published.
3. Azurite leaves every active configuration.
4. Existing dev and demo photos are not migrated. Their volumes stay as they were, and a missing photo is shown as
   unavailable.
5. An existing installation upgrades safely. Older Azurite-format backups keep a documented recovery path; no backup data is
   silently discarded and no rollback point is invalidated.
6. Encryption at rest, tax presentation, HEIC and counter photo intake stay outside this PR.

## The store (`Infrastructure/Storage/PhotoStore`)

- One folder, `Photos:Root`: `/var/lib/snapfix/photos` on the `photos` volume in Compose. In Development it defaults to the
  user's local application data folder. Production refuses to start without an absolute path (`ProductionGuard`).
- A photo's file is `ROOT/{shop ID}/{photo ID}`, built only from the two GUIDs (never empty), and checked to stay inside the
  root. No name from a request reaches a path. The folder has no row-level security: a path is built only after an
  RLS-protected lookup of the photo's `message_photos` row, as before.
- A file is written once: to `.<random>.partial` with `CreateNew` and write-through, flushed to disk, then moved into place
  without overwriting. A file that exists is never replaced, and a failed write leaves no partial file behind.
- Files are mode 0600 and folders 0700, owned by the API's user (`APP_UID`, 1654). The images create both mount points with
  that owner, so a new volume belongs to the API whichever container mounts it first.
- At startup the API prepares the folder: it creates it, marks an empty one with `.snapfix-photo-store`, refuses a folder
  that holds anything else, proves it can write and remove a file, and removes partial files older than an hour.
- Reading is bounded by the largest stored photo; a larger file is refused unread. Deleting is still only the cleanup job's.
- Paths are never logged, and storage exceptions never name one.

## Serving

- `GET /api/conversations/{id}/photos/{photoId}` replaces the link endpoint. It looks the row up under RLS (the conversation
  and the photo must match), then reads the file and returns its bytes with the stored content type (JPEG, PNG or WebP
  only), `X-Content-Type-Options: nosniff` and `Cache-Control: no-store`. A missing row or file answers 404 "Photo not
  available."
- The file is read inside the request's tenant transaction. It is a local file of at most the upload limit, so the
  transaction stays short.
- The Content-Security-Policy allows images from the API only (`img-src 'self'`).
- The inbox loads each photo from that path when staff choose to show it; a failure shows "Photo n is not available." with
  "Try again".
- Signed links, the storage options, `Azure.Storage.Blobs` and Azurite are gone. Upload limits, tenant isolation and the
  photo rules of ADR 0010 are unchanged.

## Backups (amends ADR 0015)

- The manifest records `photo_store=files-v1`, and no storage account. A backup's photo section is the folder's files,
  without partial files. `check` and `create` require the folder's marker, or an empty folder of a database without photos
  (an upgraded installation before the API first starts).
- A restore writes only names the store uses (the marker, or two GUIDs), into an empty folder, then gives every file the
  folder's owner.
- An older backup (`photo_store` an Azurite image) restores only if its database records no photos. Its Azurite files are
  then checked but not written, and the restore says so. One that records photos is refused before anything is created: it
  restores with the release that made it (README "Older backups").

## Upgrading from Azurite (amends ADR 0017)

- The upgrade script recognises an installation from before this ADR by its Azurite container. If that installation records
  any photo, it refuses before anything stops: photos are not migrated. Production made none (its simulator is off, and
  the counter takes no photos).
- Otherwise it takes the pre-upgrade backup with the previous release's own tool, through
  `docker-compose.legacy-azurite.yml`, so that the backup stays in that release's format and that release can restore it.
- If the upgrade fails while the database is still the previous release's, the previous release starts again with its
  Azurite store through the same file.
- Once this version runs, the Azurite container is removed. Its `blobdata` volume is kept as the rollback point. Rolling back
  past this ADR starts from the previous release's own files (README "Rolling back").
- This PR adds no database migration, so the previous release can run on the same database.

## Accepted limitations

- Photos are not encrypted at rest (a separate decision). The volume is readable by whoever administers the computer.
- Dev and demo photos stored in Azurite are not moved; those conversations show their photos as unavailable.
- Rolling back past this ADR needs the previous release's files, and the `STORAGE_*` values kept in the env file.

## Tests

- Integration: serving (owner and staff, sign-in, another shop, the wrong conversation or photo, a missing file, an
  oversized file, no caching), path containment, private modes, preparing the folder, partial-file cleanup, no overwrite, no
  path in logs, the CSP, and the production guard.
- Backup and restore test: photos served by the API after a restore, owned by the API's user alone; refusal of another
  store and of an older Azurite backup that records photos; an older Azurite backup without photos restored with none of
  its files written.
- Upgrade test: from the last Azurite release, built from git, a refusal with photos and a recovery through every shell, a
  successful upgrade that keeps the Azurite volume, and a rollback with that release's own restore.
- End-to-end: a photo served by the API, shown in the page, and absent from the logs.
