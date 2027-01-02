# ADR 0020: Minimum job operations

Status: Accepted (2026-12-07). Part of M6 Part B (PR 7). Builds on ADR 0005 (jobs) and ADR 0007 (lanes). Amended on 2027-01-01
by ADR 0027, C2: a failed stock fill may be retried too.

## Context

Until now a dead-lettered job was visible only in the logs. Nothing deleted finished jobs, and a runner stuck on a
handler that ignores cancellation went unnoticed. The pilot shop has no operator: the owner must see what needs attention
and act safely, without SnapFix ever repeating a customer-facing action by accident.

## Decisions (the owner's, 2026-12-07)

1. **Jobs only.** Enforcing `tenants.is_active` and the list limits stay for B8.
2. **In-app alerts only.** No email, SMS or push. The owner's home page shows an alert; the "Background tasks" page shows
   the details. It refreshes every minute while open.
3. **A dead photo clean-up may be retried.** `DeleteUnreferencedPhoto` is safe to repeat. Retrying sets the job back to
   Pending with every attempt available; the runner then claims it under a lease like any job.
4. **Any other dead job is only marked handled, never resent by hand.** A delivery may have reached the customer before
   it failed. The owner deals with it (for example, by replying in the inbox) and records that. A kind this process does
   not know is treated the same way. **Amendment, 2027-01-01 (ADR 0027, C2):** a failed stock fill may also be retried. It reaches
   no customer and is safe to repeat. Everything else stays as decided here.
5. **A stuck runner is reported, not failed.** `JobRunnerHeartbeat` marks a lane stuck when one loop has been on a job for
   more than twice the handler's timeout plus 30 seconds. Readiness stays healthy: failing it would make Docker and the
   upgrade script restart SnapFix, which would abandon a handler whose effects might then run twice.
6. **Retention:** succeeded jobs are deleted 30 days after they finish and dead jobs 90 days after (ADR 0005), in batches
   of 500, hourly (`Jobs:RetentionInterval`).
7. **Manual resolutions are recorded on the job row** (`resolution`, `resolved_at`, `resolved_by`, with a check
   constraint) and logged only after the change has committed.

## How the guarantees are kept

- **Owner only, own shop only.** `/api/jobs/*` require `ManageShopConfiguration`. `jobs` has no row-level security, so
  these are platform endpoints (named in `EndpointGuardTests`): every statement names the shop from the cookie's tenant,
  and another shop's job is reported as not found.
- **Metadata only.** The status lists ID, kind, label, attempts, times, the allowed action and whether it was retried
  before. Never the subject, ordering key, tenant or any customer data.
- **No duplicate execution.** Each action is a single conditional `UPDATE` outside any transaction: it changes the row only
  if it is still dead and still needs attention (`resolved_at` is null or older than `finished_at`). PostgreSQL re-checks
  the condition after a concurrent update, so of two simultaneous retries exactly one changes the row; the other gets 409.
  A retried job runs only through a normal claim, under one lease.
- **Logged after persistence.** The update has committed when it returns, and only then is
  `job-retried-by-owner` or `job-marked-handled-by-owner` logged, with the job, shop and owner IDs only.
- **A job that dies again needs attention again**, marked as retried before.
- **Retention never deletes unfinished or leased jobs.** It selects only Succeeded rows and Dead rows past their age, with
  `FOR UPDATE SKIP LOCKED`, so it neither waits for nor touches a row another transaction holds.

## Deviation from ADR 0005

Retention keeps a dead job that the owner has **not** dealt with, however old: deleting it would remove the only
record of a failure nobody has looked at. It is deleted 90 days after it finished once the owner marks it handled
(a retried job is judged by its new outcome).

## Limitations

- The heartbeat is per process and in memory. A restart forgets a stuck loop, and the status describes only the process
  that answered.
- "Behind" is judged by one threshold: a due job waiting more than 15 minutes.
- The page lists at most 50 failed tasks; the rest are reported as more waiting.
- No notification outside the app: the owner sees an alert only when signed in.
- Staff cannot see or act on background tasks.
