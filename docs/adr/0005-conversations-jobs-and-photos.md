# ADR 0005: Conversations, simulated channel, photos and jobs (Milestone 3)

- Status: **Accepted**. Decisions 1–9 and the details in section 10 were approved on 2026-12-03.
- Date: 2026-12-03

## Context
Milestone 3 (`plan.md` §1.4, §2) adds the first customer data, the first background work and the first
files. Three things are new risks: an inbound message arrives **before its shop is known**, a reply can be
**sent twice** if the process dies, and photos carry **hidden location data**.

## Approved decisions

| # | Decision |
|---|---|
| 1 | The simulator always requires sign-in and offers only the signed-in shop's endpoints. It is behind a flag: on locally, off elsewhere |
| 2 | An inbound message is a duplicate by **tenant**, channel and provider ID (plan deviation D8) |
| 3 | Retention settings are deferred until deletion exists (plan deviation D9) |
| 4 | Photos: up to 3 per message, 10 MB and 40 megapixels each; JPEG, PNG or WebP; re-encoded, rotation kept. HEIC gets a clear error. Staff replies are text only |
| 5 | Photos are viewed through 5-minute SAS links, issued only after a tenant-checked lookup |
| 6 | Opt-out is per contact and channel. Whole message `STOP`, `STOPALL` or `UNSUBSCRIBE`; `START` reverses it. Not `CANCEL`. English list, used for every locale for now. No automatic replies |
| 7 | 5 delivery attempts with increasing delays, then Failed. Replies in a conversation stay in order. No retry button |
| 8 | One ongoing conversation per contact, newest activity first, polled every 5 seconds. Each new contact creates a customer. No unread counts, assignment, closing, search, customer editing or merging |
| 9 | Dependencies in section 9 |

## 1. Ownership
- A new **Conversations** module owns endpoints, customers, contacts, conversations, messages, photos,
  consent and the simulator.
- `Infrastructure/Jobs` owns the job table and runner, and knows no module. Modules register handlers.
- `Infrastructure/Storage` wraps blob storage.
- Owner and Staff may both use the inbox and simulator. Anonymous requests get 401. Writes are
  `WriteKind.Other` with named exemptions in `EndpointGuardTests`.

| Table | Kind | Notes |
|---|---|---|
| `channel_endpoints` | Platform | Unique (channel, address), with its `tenant_id` |
| `jobs` | Platform | IDs, status and timing only; never message text or addresses |
| `customers`, `customer_contacts` | Tenant | Contact unique (tenant, channel, address) |
| `conversations`, `messages`, `message_photos` | Tenant | Keys and references include `tenant_id` |
| `consent_events` | Tenant | Append-only: contact, change, message, locale, time |
| `simulated_deliveries` | Tenant | Unique (tenant, message) |

The two platform tables are added to the allow-list in `DatabaseRoleTests`, with their reasons. All tenant
tables implement `ITenantOwned` and call `EnableTenantRls`.

## 2. Finding the shop
- One narrow function reads `channel_endpoints` by exact (channel, address) and returns the tenant ID. Nothing
  else may use that table to choose a tenant. This is the third trusted source, after the cookie claim and the
  job row. `CLAUDE.md` is updated when the function is built (PR 3).
- For the simulator the tenant still comes from the cookie. The looked-up tenant must match it. An unknown
  endpoint and another shop's endpoint give the same 404, and nothing is stored.
- Webhooks must authenticate the provider **before** the lookup (M8).
- The migration gives every existing shop a simulated endpoint, `sim-<tenant id>`. `ShopProvisioner` and the
  E2E shop SQL add one too.

## 3. Inbound messages
`IngestInboundMessage` is the only way in. In one transaction:
1. return the existing message if the (tenant, channel, provider ID) exists;
2. insert the customer and contact if new, then **lock the contact**;
3. find or create the conversation;
4. insert the message. If a simultaneous duplicate won, roll this attempt back and return the winner;
5. apply an opt-out keyword.

- The first version of a duplicate wins, even if the content differs. A replayed `STOP` therefore cannot undo
  a later `START`.
- Locks are always taken contact first, then conversation.
- Addresses must already be E.164 (`+` and up to 15 digits). Formatting is rejected, not guessed.
- A message needs text (up to 4,000 characters) or a photo.

Agreed on 2026-12-03, before PR 3:
- **Tenant.** Ingestion requires the cookie's tenant and compares it with the endpoint's. Taking the tenant from the
  endpoint alone waits for provider authentication (M8).
- **Channels.** Only `Simulated` is accepted, and the database refuses others, until M8.
- **Addresses.** A contact's has 2 to 15 digits, not starting with 0. A shop's endpoint address is an opaque string.
- **Values.** Text is counted in UTF-16 units and stored as sent. Blank text, NUL and broken surrogate pairs are refused.
  Provider IDs have 1 to 200 characters and are case-sensitive.
- **Duplicates.** A result never carries content. If another contact sent the first message, the result says only that
  it is a duplicate: no message ID either. A reused provider ID therefore cannot lead to another customer's message.
- **Transaction.** Ingestion opens its own, because losing to a simultaneous duplicate must undo everything. PR 5's
  simulator route cannot run inside `TenantUnitOfWorkFilter`, and needs a guarded, named exception.
- **Inactive shops** are treated like any other, because nothing enforces `tenants.is_active` yet. **This must be
  settled before production** (see "Obligations for later"). *Settled by ADR 0021.*

## 4. Opt-out
- The text is trimmed and compared without case, culture-independently. `Please stop` does not match.
- The keyword message is stored and shown like any other.
- **Default.** A contact with no consent events is **not opted out**: the shop may reply. That is not a record of consent
  to anything else, such as marketing.
- An event is stored only when the state changes, so `START` without an earlier opt-out stores none. The newest event by
  sequence number is the current state. Its locale is the shop's at the time.
- A database trigger refuses updates and deletes of events. Erasure needs an audited way around it (M8).
- A reply to an opted-out contact is refused with 409 `urn:snapfix:problem:contact-opted-out`.
- The runner checks again immediately before handing a message over. A `STOP` committed **before** that check
  always blocks it. One committed after it may be too late; a provider call cannot be recalled.

## 5. Replies and delivery
**Saving.** The client sends a message ID with the text (up to 2,000 characters). Repeating the ID with the same
text returns the original; with different text it is a 409. This check comes before the opt-out check. The
request locks the contact, then the conversation, and inserts the message and its job in one transaction.

**Statuses.** Queued, Sent, Failed, Blocked. M4 adds Cancelled, and the check below also records that an attempt begins
(ADR 0006, section 4a).

**Delivering**, with the message ID as the idempotency key:
1. Tenant transaction: check opt-out. Commit.
2. Hand over through `IOutboundChannel`. The simulator inserts into `simulated_deliveries` in a separate
   transaction, and a repeated message ID does nothing.
3. Tenant transaction: set the status **and** finish the job, only if the lease is still ours.

If the process dies after step 2, the retry must not report a delivered message as Blocked or Failed. Before
setting either status, the handler asks the channel whether the message was already handed over; if so, it is
Sent.

**Exactly once** holds for the simulator, because its unique key rejects repeats. A real provider gives this
only if it supports an idempotency key or lookup (M8).

`IOutboundChannel` declares media support, maximum length and whether a template is needed outside a session.

**Approved for PR 5:**
- **Client ID.** It has its own column, unique per shop, and is not the message's key. The same ID with other text or in
  another conversation is a 409 (`urn:snapfix:problem:reply-id-reused`).
- **Check before handing over.** One short transaction reads the opt-out state and then, last, the job's lease. It is
  committed before the channel is called. The channel gets 10 seconds.
- **Accepted gap.** If a process stalls between that check and the hand-over for longer than its lease, another runner can
  mark the reply Blocked or Failed, and the stalled process can then still deliver it. The unique key prevents a second
  delivery, not this wrong status. **It must be solved before a real provider is used: see M8 under "Obligations for
  later".**

## 6. Jobs
| Parameter | Value |
|---|---|
| Poll interval | 1 second |
| Concurrency | One job at a time per lane loop; several processes are safe. Lanes: [ADR 0007](0007-job-lanes-and-hazards-at-ingestion.md) |
| Lease / handler timeout | 60 seconds / 30 seconds (delivery lane; the assistant lane has its own, ADR 0007) |
| Attempts | 5, counted when claimed, so a crash counts |
| Delays | 10 s, 30 s, 2 min, 10 min |

- Claiming uses `FOR UPDATE SKIP LOCKED` in a short transaction, and writes a new lease token. Database time
  decides every lease.
- An expired lease can be claimed again. A runner whose token is stale may not change the job or message.
- The handler runs in its own scope, with the tenant from the job row, through `TenantUnitOfWork`.
- A job whose last attempt failed or whose last lease expired is **dead-lettered**. The handler sets the
  message's final status in the same transaction.
- **Order:** a job may carry an ordering key (the conversation) and gets a sequence number while the conversation
  is locked. It can be claimed only when no earlier unfinished job has the same key.
- A retry can hold back later replies for about 13 minutes, plus handler and lease time.
- `HttpContext` is not allowed in handlers: this adds the architecture test deferred as D3. It sees direct
  references. PR 4, with the first handler, also checks what handlers receive through their constructors,
  recursively. PR 3 adds a rule for `IngestInboundMessage`, which is not a job handler.

Agreed on 2026-12-03, when PR 2 was reviewed:
- **Failing dead-letter step.** It is retried after 1 to 10 minutes, longer for an older job, without limit. Giving up
  would let later replies overtake one whose outcome is unknown. Each start and each failure is logged as an error with
  the job's ID and age. It holds back only its own conversation, and recovers by itself once the cause is gone.
- **Graceful shutdown.** The job is handed over at once, and an attempt that the shutdown cancelled does not count.
  Errors, timeouts and crashes count. A dead-letter claim returns nothing.
- **Handlers that ignore cancellation.** Their final writes cannot start after the timeout, and an error is logged while
  one is overdue. The runner does not abandon them: their effects could then run beside the next attempt's.
  They block their loop: since ADR 0007, only one loop of their own lane, never the delivery lane. PR 5 must add the unique delivery key, a token
  check immediately before handing over, and a channel timeout.
- **Safe timing.** The API refuses to start unless the poll interval is 100 ms to 1 minute, the timeout 100 ms to 5
  minutes, and the lease at least twice the timeout and at most 15 minutes.
- A process claims only the kinds it has handlers for. Finished jobs are kept (see "Obligations for later").

## 7. Photos
**Checking.** Actual bytes decide the type, never the name or declared type. Dimensions are read before
decoding. Any failure rejects the whole message.

**Cleaning.** The image is decoded, rotated upright, converted to sRGB and re-encoded in the same format; only
that result is stored. Animations keep their first frame. Original bytes and file names are never stored.

**Load.** A 40-megapixel image needs about 160 MB decoded; rotating or re-encoding may need more at its peak.
- At most **one photo request** runs at a time per API instance, and 10 more wait. Queued requests wait before their
  body is read, before any image decoding and before the tenant transaction opens, so they hold no decoded image
  and no database connection. Further requests are refused with 429.
- At most **one photo decode** is active in total per API instance, whatever the number of photos. A message's
  photos are processed one at a time, and each image is released before the next is decoded. A process-wide limit
  enforces this. A decode counts as active until its re-encoded result is complete.
- Both limits were two until PR 4's memory measurement (below) lowered them, as agreed beforehand.

**Memory, measured 2026-12-03 (PR 4).** `tests/SnapFix.PhotoMemory` runs the production request limits, processor and
storage client in the real runtime image, limited to 2 GiB with no swap. It sends two simultaneous requests of three
photos each, three rounds per format, every photo 7296 × 5472 (39.9 megapixels), 9.6 to 10.0 MiB and stored on its side.
Pass: every request succeeds, nothing is killed, and the peak (cgroup `memory.peak`) is at most 1.5 GiB (1536 MiB).

| Format | Peak, two active | Peak, one active |
|---|---|---|
| JPEG | 1284 MiB | 731 MiB |
| JPEG, progressive | **1681 MiB: failed** | 889 MiB |
| PNG | 1215 MiB | 692 MiB |
| WebP, lossy | 1389 MiB | 868 MiB |
| WebP, lossless | 1175 MiB | 699 MiB |

Every request succeeded and nothing was killed, at either limit. Progressive JPEGs keep every coefficient while decoding.
They were not in the agreed list, but any sender can choose them, so the limit became one.

**Measured again 2026-12-03 (PR 5), through `POST /api/simulator/messages`** with sign-in, antiforgery, database and
storage (`measure-api.sh`). Same container limit, rounds, number of photos and pass rule; newly generated photos of the same
dimensions, 9.6 to 9.9 MiB. The API container was restarted for each format and ran with Development settings.

| Format | Peak, one active |
|---|---|
| JPEG | 740 MiB |
| JPEG, progressive | 962 MiB |
| PNG | 793 MiB |
| WebP, lossy | 873 MiB |
| WebP, lossless | 705 MiB |

Every request returned 201, and nothing was killed or restarted. Passed.

Limitations:
- The measuring host is not shipped, built or run in CI.
- Docker Desktop on Windows (16 processors, 8 GB). Not a production size, and the garbage collector adapts to both.
- `memory.peak` includes page cache. Each format had a new container, so long-run growth was not measured.
- Generated images, not phone photos. Interlaced PNG was not measured, and it cannot be proved that no file costs more.
- Decoding time was not limited. One slow upload or decode holds back every other photo request of the instance, for up
  to the two minutes below plus any native decode. One request of three photos took 4 to 19 seconds here.

**Approved for PR 4:**
- The limits run after authorization, so anonymous requests take no slot, and before the body is read. A photo request is
  cancelled two minutes after admission (408). A native decode cannot be interrupted, so it ends late.
- 10 MB is 10,485,760 bytes, and 40 megapixels 40,000,000 pixels. The whole body may have 32 MiB.
- JPEG and WebP are stored at quality 90, so lossless WebP becomes lossy. A photo above 20 MiB once re-encoded is refused.
- Storage settings are required at startup. Readiness does not depend on storage. If an upload fails, no message is stored.
- http links need an explicit setting (local only, off by default).
- A `STOP` beside a photo opts out.
- PNG orientation is read by the application, because Skia ignores it.
- Metadata is tested with constructed files only. **Photos from a real phone are not verified.**

**Storage.** One private container; names are random IDs under the tenant ID. Storage has no RLS, so a name
is used only after an RLS-protected lookup of its `message_photos` row.

*Storage and links superseded by [ADR 0022](0022-photos-as-files-served-by-the-api.md): photos are files served by the
API, and there are no links.*

**Links.** A separate endpoint returns one read-only link for one photo, valid 5 minutes, HTTPS-only except
locally. The client reuses it, so polling does not download photos again. Links are never logged. **Anyone holding
a link can use it until it expires** (accepted).

- `img-src` in the Content Security Policy must allow the configured storage origin; the current policy would
  block the photos. No other directive changes.
- The API and browser reach Azurite at different addresses. PR 4 must prove that links work from the browser.
- Local storage uses Azurite's published development key. Deployed storage uses managed identity (M7).

**Unreferenced files.** Storage and PostgreSQL cannot commit together. Before uploading, a separate transaction
commits a cleanup job for one hour later. It deletes the file if no `message_photos` row refers to it, and
otherwise does nothing. The request must finish, or be cancelled, well within that hour.

- Every attempt has random file names of its own, uploads never overwrite, and only the cleanup job deletes. A duplicate
  that loses therefore cannot touch the winner's photos.
- The transaction that stores a message first locks its cleanup jobs, and refuses if any has ever been due. A locked job
  cannot be claimed, and a job claimed first makes the message fail, so cleanup never deletes a photo during ingestion.
- A cleanup that fails five times is dead-lettered: the error is logged and the file stays (M7).

**Link scope.** A link names one blob (`sr=b`) and grants only reading (`sp=r`). Tests try it against Azurite for another
blob, listing, writing and deleting. Links and the account key do not appear in logs at any level: the storage SDK's own
logging is off, its exceptions are not passed on, and Azurite runs with `--silent`.

**Approved for PR 5.** The upload route reads the multipart body itself, part by part and in memory, and stops at the first
part that breaks a limit. It has no form binding, which would read the body before any endpoint filter and buffer on disk.
Malformed, oversized, cancelled and abandoned requests give their slot back. Every simulator send takes the one slot, with
or without photos.

## 8. API and screens
| Route | Purpose |
|---|---|
| `GET /api/conversations`, `GET /api/conversations/{id}/messages` | 30 conversations or 50 messages a page, by cursor |
| `POST /api/conversations/{id}/replies` | Reply |
| `GET /api/conversations/{id}/photos/{photoId}/link` | Photo link |
| `GET /api/simulator/endpoints`, `GET /api/simulator/contacts` | Choices for the signed-in shop |
| `POST /api/simulator/messages` | Send as a customer (multipart) |
| `GET /api/simulator/contacts/{id}/deliveries` | Replies received |

- Customer addresses never appear in URLs or logs. Another shop's IDs give 404.
- The list shows the contact's address, a preview, the opt-out state and the delivery statuses (PR 5).
- Pages are positioned by activity and ID. Activity changes while paging, so a conversation may repeat or be skipped
  (accepted). A malformed cursor is a 400.
- Every state-changing route refuses a request without the antiforgery **header** before ASP.NET's own check, which would
  otherwise read the form to look for a token.
- The send route runs outside `TenantUnitOfWorkFilter`, under its own marker, which still requires sign-in and a shop.
  `EndpointGuardTests` allows exactly that route.
- Sending: stored 201; duplicate 200, without an ID if another contact sent the first; invalid 400; unknown or another
  shop's endpoint 404; storage failure 503. The client supplies the provider ID.
- Simulator routes exist only when `Simulator:Enabled` is true (default false), otherwise 404. The session
  response says whether it is enabled, so the screen can be hidden.
- A failed poll keeps the last messages visible and says they may be out of date. A draft reply survives polling.
- Message text is always shown as plain text.

**Approved for PR 6 (staff inbox):**
- The list and the conversation are separate pages. Every loaded page is read again every 5 seconds while the tab is visible,
  and items are shown once by ID. Each conversation has one request at a time, and an answer can only update its own.
- **Temporary MVP restriction:** at most 5 pages are shown, 150 conversations or 250 messages, because every poll reads them
  all. Anything older cannot be reached in the interface. **It must be lifted before production** (see "Obligations for
  later").
- A 401 stops polling and keeps the draft; staff can sign in in another tab. A 404 shows "Conversation not found".
- Drafts are kept for each conversation in memory only, and cleared on sign-in and sign-out. A reload loses them.
- When nobody knows whether a reply was saved, its text is locked and "Try again" repeats its client ID. Editing takes a
  new ID after a warning that the first version may already have been sent.
- A customer who opted out cannot be replied to, and the draft is kept. The server still decides.
- A photo loads only on demand. Its link is kept in memory, reused until 30 seconds before it expires, and replaced once if
  the photo fails.
- Times are the shop's. Text is plain.

**Approved for PR 7 (customer simulator):**
- `/simulator` and its link appear only if the session says that the simulator is on. The server decides. A permanent notice
  says that the user writes as a customer and must use invented data.
- One endpoint is preselected; with several, staff choose. Addresses are checked, never reformatted.
- When nobody knows whether a message was stored (lost connection, 408, 429 or 5xx), the form is locked. "Try again" repeats
  the same customer, endpoint, text, photos and provider ID. Editing takes a new ID after a warning. A duplicate answer
  counts as sent, unless it names no message.
- Photos are checked before sending and shown by name and size, without a preview, because that would need `blob:` in the
  Content Security Policy. File names are never sent.
- A customer's 50 newest replies are polled like the inbox. Each customer has its own request and cache, so a late answer
  cannot appear under another. There is no customer-side thread.
- What was typed and chosen is lost on leaving the page. Nothing is kept in the browser's storage.

## 9. Dependencies
Checked 2026-12-03 against NuGet, the GitHub advisory database and the Azurite repository.

| Dependency | Version | Licence | Advisories |
|---|---|---|---|
| `Azure.Storage.Blobs` | 12.30.2 | MIT | One, fixed in 12.13.0 |
| `SkiaSharp` and `SkiaSharp.NativeAssets.Linux.NoDependencies` | 4.159.0 | MIT | One (libwebp), fixed in 2.88.6 |
| `Testcontainers.Azurite` | 4.16.0, matching the current Testcontainers | MIT | None found |
| `mcr.microsoft.com/azure-storage/azurite` | 3.38.0 | MIT | None found for the npm package; the image was not scanned |

- `Azure.Storage.Blobs` also brings in `Azure.Core`, `Azure.Storage.Common` and `Apache.Arrow`. No advisories were
  found for them. Their other dependencies were not checked one by one.
- A throwaway test ran these versions on Linux in the .NET 10 SDK image: all three formats round-tripped; EXIF rotation
  was read; EXIF was gone after re-encoding a JPEG; a valid link returned 200, and no link or an expired
  one 403. **Not tested:** PNG and WebP metadata, GPS data from a real phone, the runtime image, and links from a
  browser. PR 4 covers these.
- Dependabot must move the two SkiaSharp packages together. Testcontainers 4.17.0 is separate (#18, #26).

## 10. Further approved details
These were not among decisions 1–9. Each is specified above.

| # | Detail |
|---|---|
| A | Limits: 4,000 characters inbound, 2,000 in a reply, 30 and 50 per page |
| B | Job timing, as in section 6 |
| C | Ask the channel before setting Blocked or Failed |
| D | A client message ID prevents duplicate replies |
| E | Two photo requests and two photo decodes at once per API instance, subject to PR 4's memory measurement (which made both one); 10 requests wait before decoding, and the rest are refused |
| F | Unreferenced files are deleted by a job after one hour |
| G | Separate, reusable photo links |
| H | Phone addresses must already be E.164 |
| I | The thread does not show which staff member replied; the user ID is stored |

## Implementation
| PR | Content |
|---|---|
| 1 | This ADR |
| 2 | Job runner, D3 architecture test |
| 3 | Inbound messages, routing, opt-out records |
| 4 | Photos and Azurite |
| 5 | Inbox API, outbound delivery, simulated channel |
| 6 | Staff inbox UI |
| 7 | Customer Simulator UI |
| 8 | E2E tests and acceptance audit |

The photo cleanup job is why the runner comes before photos. `snapfix_pgdata` and `snapfix-demo_pgdata` are not
migrated during M3 without the owner's approval. A new Compose project is used for the manual demo.

## Acceptance tests
**Inbound and tenancy**
- A repeated and a simultaneous duplicate give one message; the same provider ID in two shops gives one each.
- Unknown and other-shop endpoints: identical 404, nothing stored.
- Another shop's conversations, photos and contacts: 404. Anonymous: 401. Owner and Staff succeed.
- RLS on every tenant table; cross-tenant references rejected; `jobs` holds no message text or address.
- Existing shops, new shops and E2E shops each have an endpoint.

**Opt-out**
- Each keyword, case and surrounding spaces; `Please stop` and `CANCEL` do nothing; `START` reverses; a
  replayed `STOP` does not undo `START`.
- New replies refused; queued ones Blocked. A message already delivered before a crash stays Sent after `STOP`.
- One channel or contact does not affect another.

**Jobs and delivery**
- A **real API process** is killed before and after the simulated delivery; after recovery, exactly one delivery.
- Two runners never hold the same live lease; a stale token changes nothing.
- Delays, dead-lettering after failures and after repeated crashes; the message becomes Failed.
- Order within a conversation, including simultaneous replies; a final failure releases the next reply; other
  conversations are not held back.
- The same client ID sends once; different text with that ID is refused.

**Photos**
- Wrong type, disguised type, HEIC, 10 MB and 40-megapixel boundaries, a fourth photo, truncated file: nothing stored.
- No EXIF, GPS or text metadata in the stored bytes for each format, starting from real metadata; correct rotation.
- Links expire, cannot be used for another file, and need a lookup in the right shop.
- With two requests of three photos each, never more than one decode is active; a queued request decodes nothing and
  opens no transaction until it starts; a request beyond the queue gets 429.
- A failed save leaves a file that the cleanup removes; a referenced file is kept.

**Screens (Vitest) and E2E**
- Polling keeps the draft; failed poll; statuses; opted-out contact; photo errors; simulator hidden when off.
- Playwright: text and photo → inbox → reply → simulator, in a disposable shop.

**Mutation checks:** removing RLS, the tenant filter, the endpoint match, the opt-out check, the lease check, the
unique delivery key, the decode limit or metadata removal must each fail a test.

## Alternatives considered
| Alternative | Why not |
|---|---|
| Streaming photos through the API | No shareable link, but more API load; the plan specifies SAS |
| Keeping the transaction open during delivery | Holds a connection and locks during a provider call |
| Message broker or Hangfire/Quartz | No demonstrated need; the plan specifies a PostgreSQL table |
| Removing metadata without re-encoding | Must understand every metadata block; missing one leaks location |
| ImageSharp | Managed code, but a split licence with paid commercial terms |
| libphonenumber | A dependency for parsing that M3 does not need |
| A retention setting now | Promises deletion that does not happen |

## Obligations for later
- **M4:** send confirmations through this outbox; decide what opting out means for appointment messages.
- **M7:** managed identity and user-delegation links; HTTPS-only links; HEIC decision. Monitoring of dead-lettered jobs,
  failed cleanups and the oldest unfinished job; an audited way to resolve a job by hand; whether a stuck runner fails a
  health check. Before production, delete succeeded jobs after 30 days and dead ones after 90, in small batches.
- **Before production (decide by M7), settled by ADR 0021:** enforce `tenants.is_active` everywhere together: sign-in, existing sessions,
  inbound messages, queued jobs and delivery. Decide what a customer of an inactive shop sees, and how opt-outs
  that arrive meanwhile are kept.
- **Before production:** lift PR 6's limit of 5 pages, so that staff can reach every conversation and message. It needs
  polling whose cost does not grow with the pages loaded. *Done in ADR 0021.*
- **M8, production-readiness requirement: delivery.** Every real provider needs an explicit **idempotency** strategy and an
  explicit **reconciliation** strategy before it is used. Together they must cover the gap accepted in section 5: a
  delivery that happens after the reply was marked Blocked or Failed, and an outcome that is unknown after a crash or
  timeout. Decide what staff see when the provider offers neither an idempotency key nor a lookup.
- **M8, before a real customer:** provider authentication before routing; retention, export and erasure, including job rows and an audited way around the append-only trigger on
  `consent_events`; opt-out languages and legal review;
  media fetched in a job.

## Consequences
- The channel can be replaced without changing ingestion or the inbox.
- Customer messages and photos are kept indefinitely until retention exists. Use invented data only.
- A dead-lettered reply can only be written again.
- `jobs` and `channel_endpoints` have no RLS, so their contents must stay minimal and their queries narrow.
