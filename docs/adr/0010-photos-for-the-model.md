# ADR 0010: Photos for the model (Milestone 5, PR 4)

- Status: **Accepted**. Approved on 2026-12-04 as M5 PR 4, with the owner's refinements.
- Date: 2026-12-04
- Builds on ADR 0005 (photos), ADR 0008 (the model session) and ADR 0009 (the usage ledger).
- **Fake-only.** No provider, credential, live call, external photo sharing or spending is decided here. Every test uses
  synthetic photos and the fake model.

## Context
Customers send up to three cleaned photos with a message (ADR 0005). Until now a turn told the model only how many photos a
message had, and nothing could produce the `PhotoObservation` intake field. A photo is often followed by a clarifying text
("it's the screen"). That second message supersedes the photo's own turn, so the photo must reach the turn that survives.

## Decisions

### 1. Which photos a turn sends
- **The customer's current exchange.** These are the customer messages whose turns share the turn's conversation, handling
  period and consent sequence, up to and including the turn's own message, and that come after the last turn that
  **replied**.
  - A replied turn presented everything before it, so those photos are not sent again.
  - A discarded or waiting turn presented nothing, so its photos carry over to the turn that survives.
  - Leaving the period (staff took over and handed back, or a STOP and a START) starts a new exchange. Messages that got no
    turn (the switch was off) are never part of one.
- **At most three photos.** If more qualify, the newest messages win, and within a message its first photos. They are sent
  oldest first. Example: messages with photos [B0 B1 B2] then [C0] send B0, B1, C0.
- They are chosen in the turn's first transaction, after the existing checks (hazard, binding, freshness, turn limit).

### 2. Storage stays on the application side
- **The check comes before the read.** `ITurnPhotos.PrepareAsync` runs with no transaction open. It opens one short
  read-only transaction, under the shop's row-level security, and checks that every selected photo still belongs to its
  expected message and that message to the turn's conversation. Only then does it close the transaction and read the files.
  - Another conversation of the same shop finds nothing.
  - So does another shop, even with every ID right.
- Files are read one at a time, through the storage client, with nothing open. A file is read only up to the stored limit
  (20 MiB), and dropped once its image is prepared.
- **The model receives only bytes and a media type.** No database ID, blob name or link is part of the request. No link is
  created for a turn.

### 3. Preparation and its limits
| Limit | Value |
|---|---|
| Images per attempt | 3 |
| Output size | At most 1568 pixels on the longer side and 1,150,000 pixels, never enlarged |
| Encoded bytes per image | 1 MiB (1,048,576) |
| Encoded bytes per attempt | 3 MiB (3,145,728) |

- Each photo is scaled down, flattened onto white and re-encoded as JPEG. The quality is 85, then 70, then 55, until the
  image fits its byte limit. A photo that fits at none is unusable.
- **Peak decode memory.** Preparing takes the decode slot that ingestion uses (ADR 0005, section 7), so at most one photo is
  decoded at a time per API instance, whatever the number of turns and photo requests. JPEG is decoded at a reduced scale
  where the codec allows it. The measurement is below.
- **Prepared once per attempt.** The same images go with every round and every retry of the attempt. Only the session holds
  them, and they are released when the attempt ends. A retry of the job prepares them again.

### 4. All or none
- If a selected photo's row or file is gone, or it cannot be prepared within the limits, the turn makes **no model call**.
  It ends with the normal guarded handoff and the general text (`HandoffReason.PhotoUnavailable`). A turn never sees part
  of its photos.
- Once the images are prepared, ordinary cleanup of the files does not interrupt the attempt.

### 5. Photo observations
- `record_intake` with `PhotoObservation` is valid only when the model received the turn's images. Otherwise the round is
  rejected, and the turn ends with the Policy handoff (ADR 0008).
- The observation stays labelled "AI observation, unverified". A staff correction still wins (`EffectiveIntake`).
- The existing intake checks apply. No diagnosis, price or availability comes from a photo.

### 6. Budget and audit
- Every call that includes images, a retry too, reserves and is charged for them (ADR 0009).
  - The fake counts **1,600 tokens per image** in its own accounting. That constant is the fake's alone; it says nothing
    about any real model.
  - A real adapter must bound its image input defensibly, or its calls are denied.
- `model_invocations` records only `image_count` and `image_bytes` (the prepared bytes together) for each call. The
  settle-only trigger covers both, like the rest of the reservation.
- `TurnProtocol.Version` is now `2026-12-04.2`.

## Memory, measured 2026-12-04
`tests/SnapFix.PhotoMemory/measure-prepare.sh` runs the production preparer and storage client in the real runtime image,
limited to 2 GiB with no swap.
- **Load:** both assistant slots prepare three stored 39.9-megapixel photos at the same time, while one request of three
  photos is ingested. Three rounds per stored format.
- **Pass:** every request succeeds, nothing is killed, and the peak (cgroup `memory.peak`) is at most 1.5 GiB.

| Stored format | Prepared image | Round (2 turns + 1 photo request) | Peak |
|---|---|---|---|
| JPEG | 928 × 1238, 520 KiB | 10 to 11 s | 912 MiB |
| PNG | 928 × 1238, 363 KiB | 12 s | 752 MiB |
| WebP, lossy | 928 × 1238, 538 KiB | 25 to 26 s | 837 MiB |

Every request succeeded and nothing was killed. Passed.
- Stored photos are always Skia's own baseline JPEG, PNG or lossy WebP (ADR 0005), so a sender's costlier encodings
  (progressive JPEG, interlaced PNG, lossless WebP) never reach preparation. These three formats are every stored kind.
- The photos are generated, 39.9 megapixels, stored on their side and rotated upright at ingestion, as in ADR 0005.
- Limitations, as in ADR 0005: Docker Desktop on Windows, `memory.peak` includes page cache, the host is not run in CI.
- A round's time is spent mostly waiting for the one decode slot. **Preparing counts against the attempt's 60-second
  deadline** (`TurnLimits.ModelWork`, now from the attempt's start), so a turn that waits too long has no time left for a
  model call and retries, staying under the lane's 75-second handler timeout.

## Consequences
- A photo request can wait for a turn's decode, and a turn for a photo request's, because they share the one slot.
- Images are re-prepared on every attempt of a job: CPU is traded for holding no image between attempts.
- A real adapter needs its own defensible image bound and an approved data-sharing decision before any photo leaves the
  system.

## Not decided here
Provider, credentials, sending photos outside the system, live calls, spending, and a real model's image token count.
