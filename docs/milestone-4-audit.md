# Milestone 4: acceptance audit

Written 2026-12-03. Audited state: `main` at `5ca49e3` (#61) plus PR 5. Criteria A1–A11 are from the approved design; A1–A6
come from `plan.md` §2 (M4). Evidence is named tests. They were matched by name and by what was written in this milestone; bodies
marked † were written or read again for this audit.

**Result:** every criterion has evidence, and no acceptance blocker was found.

## Results

| Check | Local | CI on PR 5 |
|---|---|---|
| Build, format, pending model changes | Clean; 0 warnings; none | See its pull request |
| Backend unit / integration (real PostgreSQL and Azurite) | 337 / 659 passed | |
| Lint, typecheck, generated-type drift | Clean | |
| Vitest | 392 passed | |
| Playwright, in `snapfix-e2e` | 18 passed (3 new) | |

Local: Windows, Node 24, .NET SDK 10. PRs 1–4 passed their three checks, and `main` passed after each merge: #58 (run
47244476113), #59 (47246083452), #60 (47248264332), #61 (47251062713).

## Criteria

| # | Criterion | Result | Evidence |
|---|---|---|---|
| A1 | Invented prices and times are blocked and become a handoff | Pass | `Text_is_rendered_only_from_the_facts`, `Anything_else_is_refused_and_has_no_text`, `References_resolve_in_their_shop_and_conversation_only` †, `An_offer_that_no_longer_holds_is_not_repeated_to_the_customer` †, `A_price_that_changes_after_the_facts_were_read_cannot_reach_the_text` †, `A_refused_reply_drops_every_effect_and_keeps_the_handoff` |
| A2 | A proposal for an unavailable slot is rejected, when requested and when confirmed | Pass | Requested: `A_changed_offer_must_be_chosen_again`, `An_offer_is_bound_to_its_conversation_and_service`. Confirmed: `The_whole_interval_and_service_are_judged_again_when_staff_confirm`, `Notice_is_judged_again_when_staff_confirm`, `Every_refusal_has_its_own_problem_type_and_changes_nothing` |
| A3 | Only the staff command can create an appointment | Pass, partly by construction | `Modules_only_use_other_modules_through_their_contracts`; Scheduling's Contracts offer requesting and no confirming †; `confirmed_by_user_id` is required; a turn's request leaves no appointment: `A_time_is_presented_then_requested_by_a_later_turn` †; `No_template_says_that_an_appointment_is_booked`. No test searches the assembly for another place that constructs an appointment |
| A4 | Turn cap → handoff | Pass | `The_twenty_first_turn_hands_off_and_only_a_real_resume_starts_again` †, `Eight_rounds_without_a_reply_hand_off`, `Retries_count_once_and_the_last_failure_calls_staff` |
| A5 | Staff corrections are stored beside the assistant's original values | Pass | `A_staff_correction_stays_active_whatever_the_assistant_records_later` †, `Revisions_are_append_only_checked_and_isolated` †, `Owners_and_staff_correct_what_the_assistant_noted_and_see_who_did` † (also after confirming, with the appointment's row unchanged), `assistant.test.tsx` †, `assistant.spec.ts` † |
| A6 | E2E: scripted conversation → library steps → proposal → corrected device → confirmation received | Pass | `assistant.spec.ts` †, first test, through the screens: the simulated customer receives the confirmation, and the original device stays beside the correction. `The_demonstration_goes_from_the_device_to_a_request_that_staff_see` † |
| A7 | Simultaneous confirmations never exceed capacity | Pass | `Two_transactions_competing_for_the_last_bench…`, `With_three_benches_exactly_three_of_six…`, `Confirming_the_same_proposal_twice_at_once…`, `Booking_refuses_a_transaction_whose_snapshot_could_predate_the_lock`, `A_booking_waits_for_an_edit_and_sees_what_it_committed` |
| A8 | Price and service snapshots survive archiving; an unpriced service gets no number | Pass | `A_changed_estimate_is_shown_and_must_be_accepted_and_both_snapshots_are_kept` (archives the service), `What_changed_since_is_a_warning_and_cancels_nothing`, `Unpriced_is_not_free`, `The_estimate_is_the_accepted_one` |
| A9 | A retried or crashed turn gives one reply and one proposal | Pass | `A_lost_lease_writes_nothing_and_the_retry_answers_once`, `Retries_count_once_and_the_last_failure_calls_staff`, `A_dropped_turns_time_cannot_be_used_by_a_later_turn`. Reply and proposal are written in one transaction with the job's completion. A killed process is tested for deliveries (M3), which share the runner, and not again for turns |
| A10 | STOP, staff takeover or a newer message discards an in-flight answer | Pass | `What_happens_during_the_model_call_drops_the_turn`, `A_turn_from_an_earlier_state_does_not_start`, `A_message_stored_while_the_final_writes_wait_for_the_contact_drops_the_turn`, `STOP_before_delivery_blocks_the_assistants_reply` |
| A11 | RLS, cross-tenant access, roles and guards cover every new table and route | Pass | `Every_tenant_owned_table_has_forced_row_level_security_and_a_policy`, `EndpointGuardTests`, `Every_write_route_needs_the_antiforgery_header…`, `Every_route_needs_a_sign_in_the_antiforgery_header_and_the_right_shop`, `Another_shop_finds_nothing_to_request_confirm_reject_or_cancel`, `Intake_needs_a_sign_in_the_right_shop_a_field_and_a_valid_value` †, `The_switch_is_off_at_first_and_only_the_owners` † |

## The owner's refinements

| Refinement | Evidence |
|---|---|
| Acceptance is bound to the exact terms shown; a second price change shows the latest and needs fresh acceptance | The API refuses terms that are not current: `A_changed_estimate_is_shown_and_must_be_accepted…`, `Every_refusal_has_its_own_problem_type…`. Screens: `bookings.test.tsx` † ("need fresh acceptance…", "lose their acceptance…"), `assistant.spec.ts` †, second test |
| Both entry points behave identically | One component. `bookings.test.tsx` † runs every case on both pages |
| STOP with acknowledged silent booking | `An_opted_out_customer_can_be_booked_without_a_message_which_stays_so`, `assistant.spec.ts` †, third test |
| A stale hazard is recorded once and never reopened; staff's decision stays | `A_stale_hazard_is_recorded_once_and_stays_acknowledged_when_its_job_runs_again` †, `A_hazard_that_may_not_be_answered_still_calls_staff_unless_the_shop_is_off` † |
| Current and historical hazards look different | `A_hazard_needs_attention_until_staff_deal_with_it_and_stays_visible` †, `assistant.test.tsx` † |
| A request is always reported to the customer, or everything is dropped | `A_turn_may_request_its_own_time_and_must_tell_the_customer` † |
| A deliberate handoff keeps intake; nothing else does | `A_model_that_gives_up_leaves_its_notes_but_no_request` †, `A_refused_reply_drops_every_effect…` |
| The fake needs the simulator; every shop's switch is off at first | `The_fake_needs_the_simulator_and_nothing_else_is_a_provider`, `The_switch_is_off_at_first_and_only_the_owners` † |

No mutation round was run for this audit, as agreed. Earlier PRs ran the approved ones.

## Known limits

- **No real model.** Only a keyword script exists. Nothing here says how a real model behaves.
- **Not for real customers.** The hazard copy and terms need a qualified review, and are English only. Tax presentation of
  estimates is undecided.
- **One runner per process** performs turns and deliveries alike. A slow model would delay deliveries (M5 entry item).
- **Intake** belongs to the conversation, so a correction also holds for the customer's next device until corrected again.
  Two people who correct at once both stay in the history, and the later one counts.
- **After commit** a reply is delivered even if staff answer or the switch goes off. Only STOP blocks it.
- **Lists** show 100 requests and 200 appointments. There is no appointment history, rescheduling or cancellation message.
- **Migrating down** fails once a confirmation or assistant message exists, or while the assistant handles a conversation
  that needs attention. Restore a backup or fix forward.
- **Not verified by anyone:** the manual M3 demo (deferred by the owner), browsers other than Chromium, screen readers, phones, a real
  process killed during a turn, many staff at once. `snapfix_pgdata` and `snapfix-demo_pgdata` are not migrated.
