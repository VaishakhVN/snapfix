# Milestone 3: acceptance audit

Written 2026-12-03. Audited state: `main` at `4527c1a` (#56) plus PR 8, which adds tests and documents only.
Criteria are from `plan.md` §2 (M3) and ADR 0005, "Acceptance tests". Evidence is named tests. Most were matched to
criteria by name and by earlier review; the bodies marked † were read again for this audit.

**Result:** every criterion has evidence, and no acceptance blocker was found. Some evidence is indirect; those criteria
say so, and "Known limits" lists what nobody has verified.

## Results

| Check | Local | CI on `4527c1a` (run 47229901323) |
|---|---|---|
| Build, format | Clean; 0 warnings | Passed |
| Backend unit / integration (real PostgreSQL and Azurite) | 252 / 542 passed (1 new) | 252 / 541 passed |
| Lint, typecheck, generated-type drift | Clean | Passed |
| Vitest | 340 passed | 340 passed |
| Playwright | 15 passed (3 new) | 12 passed |

Local: Windows, Node 24.22.3, .NET SDK 10.0.402; results include PR 8. Its own CI result is on its pull request and on `main` after the merge.

## Plan (§2, M3)

| Criterion | Result | Evidence |
|---|---|---|
| Build: messaging model, simulator, storage, jobs and outbox, inbox | Pass | #49, #51–#53, #55, #56; deviations D8–D10 are approved |
| Demo: text and photo → inbox → reply → simulator | Pass | `messaging.spec.ts` †, through the screens only. The owner has not tried it yet |
| Ingestion is idempotent | Pass | `A_repeated_message_returns_the_first…` †, `Simultaneous_duplicates_give_one_message` † |
| Unknown endpoint rejected | Pass | `Unknown_and_other_shops_endpoints…` †, `Another_shops_endpoint_and_an_unknown_one…` † |
| Bad file type or size rejected | Pass | `PhotoProcessorTests` †, `One_bad_photo_rejects_the_whole_message…` † |
| Delivered exactly once when the runner is killed mid-job | Pass, for the simulated channel only | `A_process_killed_around_the_delivery…` † |
| Opt-out keyword stops outbound messages | Pass | `A_queued_reply_is_blocked_by_STOP…` †, `messaging.spec.ts` † |
| Cross-tenant inbox access denied | Pass | `Everything_needs_a_sign_in_and_the_right_shop` †, `messaging.spec.ts` † |
| E2E: the round trip | Pass | `messaging.spec.ts` † |
| D3, deferred from M1: handlers do not reference `HttpContext` | Pass | `Job_handlers_do_not_reference_HttpContext`, `The_job_infrastructure_does_not…`, `HandlerDependencyTests` |

## ADR 0005: inbound and tenancy

| Criterion | Result | Evidence |
|---|---|---|
| Repeated and simultaneous duplicates; same ID in two shops | Pass | The two above, `The_loser_of_a_simultaneous_duplicate…` †, `Provider_IDs_are_case_sensitive_and_belong_to_one_shop` † |
| Unknown and other-shop endpoints: identical 404, nothing stored | Pass | As above. Over HTTP the statuses and titles are compared, not whole bodies |
| Another shop: 404; anonymous: 401; Owner and Staff succeed | Pass | `Everything_needs_a_sign_in…` †, `Links_need_a_sign_in…` †, `Owner_and_staff_get_a_link…` †, `messaging.spec.ts` † (both roles of both shops) |
| RLS on every tenant table | Pass | `Every_tenant_owned_table_has_forced_row_level_security_and_a_policy` † |
| Cross-tenant references rejected | Pass | `References_to_another_shops_rows_are_refused` †, `Photos_are_isolated…` †, `Deliveries_are_isolated…` † |
| `jobs` holds no message text or address | Pass | Its columns hold only IDs, a kind, a status, counts and times (migration †); `Text_and_addresses_reach_neither…` † |
| Existing, new and E2E shops have an endpoint | Pass | `Migrating_gives_every_existing_shop_a_simulated_endpoint…`; every `SimulatorTests` shop; `messaging.spec.ts` † |

## ADR 0005: opt-out

| Criterion | Result | Evidence |
|---|---|---|
| Keywords, case, spaces; `Please stop`, `CANCEL` | Pass | `Only_a_whole_keyword_changes_consent` † |
| `START` reverses; a replayed `STOP` does not undo it | Pass | `Consent_records_changes_only_and_a_replay_changes_nothing` † |
| New replies refused, queued ones Blocked | Pass | `An_opted_out_customer_gets_no_reply…`, `Saving_a_reply_waits_for_a_STOP…` †, `A_queued_reply_is_blocked…` † |
| Delivered before a crash stays Sent after `STOP` | Pass | `A_reply_handed_over_before_STOP_stays_sent…` † |
| Another contact is unaffected | Pass | `One_contacts_opt_out_does_not_affect_another` † |
| Another channel is unaffected | Pass by design | Consent belongs to a contact, which has one channel. Only one channel exists, and the database refuses others †, so there is nothing to test until M8 |

## ADR 0005: jobs and delivery

| Criterion | Result | Evidence |
|---|---|---|
| Real process killed before and after delivery: one delivery | Pass | `A_process_killed_around_the_delivery…` † |
| One live lease; a stale token changes nothing | Pass | `Simultaneous_claims_of_one_job…`, `A_live_lease_protects…`, `A_stale_token_changes_nothing`, `A_handler_that_lost_its_lease_hands_nothing_over` † |
| Delays, dead-lettering, message becomes Failed | Pass | `A_failing_job_is_retried_with_each_delay…`, `A_job_that_crashed_every_time…`, `A_reply_that_uses_every_attempt…` † |
| Order, including simultaneous replies; a failure releases the next; others not held back | Pass | `Simultaneous_replies_are_delivered_in_the_order…` †, `A_dead_lettered_job_lets_the_next_one_run`, `Another_conversation_is_not_held_back` † |
| Same client ID sends once; other text refused | Pass | `Repeating_a_reply_sends_it_once…` †, `The_same_ID_at_once_in_two_conversations…` † |
| No transaction open while the channel is called (section 5) | Pass, **new in PR 8** | `The_channel_is_called_with_no_transaction_and_no_connection_open` † |

## ADR 0005: photos

| Criterion | Result | Evidence |
|---|---|---|
| Type, disguise, HEIC, both size boundaries, truncated | Pass | `The_bytes_decide_the_type` †, `Bytes_are_limited…` †, `Pixels_are_limited…` †, `An_incomplete_photo…` † |
| Nothing stored; a fourth photo | Pass | `One_bad_photo_rejects_the_whole_message_and_uploads_nothing` †, `A_fourth_photo_is_refused_without_reading_it` †. The first uses a truncated file and a fourth photo; the other reasons take the same path |
| No metadata, from real metadata, per format; rotation | Pass | `Only_the_pixels_survive` †, `Every_orientation_becomes_upright` † |
| Links expire, open one file, need the right shop | Pass | `A_link_can_only_read_its_own_blob` †, `Links_need_a_sign_in…` †, `Links_and_credentials_are_never_logged` †, `photos.spec.ts` |
| One decode at a time; queued requests do nothing; 429 beyond the queue | Pass, in parts | `A_photo_waits_for_the_only_decode_slot` †, `One_runs_ten_wait_untouched…` † (a stand-in handler), `SimulatorTests` slot tests (the real route). No one test sends two real requests of three photos; the memory measurement ran the real route |
| Failed save cleaned up; referenced file kept | Pass | `A_failed_save_leaves_a_file…` †, `The_cleanup_cannot_run_while…` †, `Photos_are_stored… and_kept_by_the_cleanup` † |

## ADR 0005: screens and E2E

| Criterion | Result | Evidence |
|---|---|---|
| Polling keeps the draft; failed poll; statuses; opted-out; errors | Pass | `inbox.test.tsx` (34) |
| Photo errors; simulator hidden when off | Pass | `simulator.test.tsx` (33); `Without_the_flag_the_simulator_does_not_exist` † |
| Round trip in a disposable shop | Pass | `messaging.spec.ts` †: two photos, checked to be the right ones in the right order |

## Mutation checks run for this audit

Each change was made temporarily, once, and restored. The first eight are ADR 0005's list.

| Removed or broken | Caught by |
|---|---|
| RLS on `messages` | `Every_tenant_owned_table_has_forced_row_level_security_and_a_policy` |
| Tenant filter on the conversations routes | `Every_endpoint_is_tenant_scoped_or_a_named_platform_endpoint` |
| Endpoint match against the signed-in shop | `Unknown_and_other_shops_endpoints_look_the_same_and_store_nothing` |
| Opt-out check before delivery | `A_queued_reply_is_blocked_by_STOP_and_allowed_again_by_START` and two others |
| Lease check | `A_handler_that_lost_its_lease_hands_nothing_over` |
| Unique delivery key | `The_simulator_delivers_a_repeated_message_once` |
| Decode limit | `A_photo_waits_for_the_only_decode_slot` |
| Metadata removal | `Only_the_pixels_survive`, `Every_orientation_becomes_upright` |
| Replies are never handed over | Playwright: round trip, STOP and START |
| The inbox ignores the opt-out | Playwright: STOP and START |
| The link opens another photo | Playwright: round trip |

Two notes. The tenant filter's first attempt did not compile, so it proved nothing and was corrected and run again. To check
the new transaction test itself, the transaction was kept open during the hand-over once; the test caught it.

## How the E2E data is isolated

As in [Milestone 2](milestone-2-audit.md): each writing test creates its own shop, owner and staff member in the Compose
project named by `COMPOSE_PROJECT_NAME`, and refuses to run without it or on `snapfix`. The three new tests passed twice in
a row against the same stack.

## Known limits

- **Exactly-once delivery is proven only for the simulator**, whose delivery key is in the same database. A stalled process
  can still deliver a reply already marked Blocked or Failed. M8 must settle this for every real provider (ADR 0005).
- **Memory:** the peak of 962 MiB of 1536 was measured in PR 5, before the `Connection: close` fix and on this machine. It was
  not repeated: that fix only affects refused uploads. It says nothing about production sizes.
- **Not verified by anyone:** photos from a real phone, browsers other than Chromium, screen readers, phones as devices, many
  staff polling at once, a real process receiving a shutdown signal, the Azurite image's own vulnerabilities, storage
  as deployed.
- **The inbox reaches only 5 pages**, a temporary restriction that must be lifted before production.
- **Customer data is kept indefinitely** and cannot be erased yet. Use invented data only.
- `tests/SnapFix.PhotoMemory` is outside the solution and CI, so nothing checks that it still compiles.
- **Not upgraded:** `snapfix_pgdata` is not migrated. Migrations ran only on test and fresh databases.
- Process kills are tested at the API level, not in Playwright, as agreed. Branch protection is still not enforceable.
- Obligations for M4, M7, M8 and production are in ADR 0005 and the handoff.
