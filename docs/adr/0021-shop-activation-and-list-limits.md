# ADR 0021: Shop activation and list limits

Status: Accepted (2026-12-07). Part of M6 Part B (PR 8). Settles two obligations of ADR 0005: enforcing `tenants.is_active`, and
lifting the inbox's page limit.

## Decisions (the owner's, 2026-12-07)

1. A shop is deactivated and reactivated only by `admin deactivate-shop` and `admin activate-shop` on the shop's computer.
   There is no API for it.
2. An inactive shop's accounts are refused with the same generic answer as a wrong password.
3. An inactive shop's customers get no reply and no notice.
4. Deliveries queued when a shop is deactivated are never sent, not even after a reactivation.
5. Limits: 200 active services, 500 upcoming closures (the list shows those, and the last 90 days), and 50 staff and device
   accounts.
6. The in-flight delivery window below is accepted.

Also required: a reactivation revives no sign-in that was ended; paging must neither repeat nor silently skip a
conversation or message when newer ones arrive. How estimates show tax stays outside this PR.

## Activation

- **Deactivating** is one transaction:
  1. it locks the shop's row (`FOR NO KEY UPDATE`) and sets `is_active` to false;
  2. it advances the assistant switch's version, so that no turn from before applies again (B9, below);
  3. it replaces every account's security stamp, so no cookie from before works again;
  4. it withdraws every reply still queued, as staff withdraw one.
  A reactivation changes only `is_active`, so it brings back no turn, sign-in or reply. Both commands log
  `shop-deactivated` or `shop-reactivated` (IDs and a count only) after the commit. Running one twice changes nothing.
- **Sign-in and every request.** `ShopSignInManager` refuses an account of an inactive shop at sign-in and on every request,
  next to the disabled check, reading `tenants` fresh each time (`IShopStatus`, never cached). This is a second, independent
  layer: the stamps alone already end every session.
- **Inbound messages.** An inactive shop stores nothing (`IngestOutcome.ShopInactive`) except an opt-out, which is stored
  without photos so that it still applies after a reactivation.
- **Assistant turns.** After the hazard check, which must come first (ADR 0007), an inactive shop's turn is discarded:
  no model call and no reply. The turn trigger checks too, for a message whose ingestion overlapped a deactivation.
- **Stale turns after a reactivation (B9, found after B8 merged).** Every turn is bound to the switch's version (ADR 0007),
  and every check of it, at the start, before a fallback and in the final writes, compares that version. Deactivating
  advances it, so a turn queued or in flight across a deactivation and reactivation calls no model, sends no fallback
  and queues no reply. Each check holds the switch (`FOR SHARE`) until its transaction ends, and deactivation advances
  the version before withdrawing replies, so it waits for a turn that is writing and then withdraws what that turn
  queued. The shop's row is not locked `FOR UPDATE`: a turn that holds the switch enqueues a delivery job, which
  references the shop and takes a key share of its row, and must not wait for the deactivation that waits for it. A
  hazard in such a turn is still handed to staff, without its text to the customer, as for any turn that no longer
  applies.
- **Delivery.** `DeliverReply` checks the shop first. For an inactive shop it withdraws the reply and commits, then asks
  the channel whether an earlier attempt handed it over; otherwise the reply ends as Cancelled. A withdrawal and an
  attempt update the same message row, so whichever commits first is seen by the other (ADR 0005). A reply withdrawn
  this way can never be sent later.
- **Photo clean-ups** still run: they only delete.

### The accepted in-flight window

A channel is called with no transaction open (ADR 0005). An attempt that has already committed its start and passed its
checks, and is handing the reply over while the shop is being deactivated, can still deliver it. That is at most one reply
per runner slot, the same window that a withdrawal or an opt-out already accepts. Every other queued reply, including one
whose earlier attempt failed, is withdrawn and never sent.

### Deviation from the proposal

The proposal said these deliveries would appear as failed jobs on the Background tasks page. They are withdrawn instead,
so they show as "Not sent: withdrawn before delivery" in their conversation. This reuses the withdrawal protocol, which is
already proven against races, and nothing is left for the owner to resolve by hand.

## Paging

The inbox and a conversation's messages poll only their newest page. A poll that does not reach an item that is already
loaded and unchanged reads on, up to 5 pages, until it does. Everything below that point is as it was. A conversation is
unchanged only if its activity time is unchanged; a message never moves. If the gap is longer than 5 pages, the list starts
again from the newest and says so. Older pages are read once, when asked for, and are never polled. Items merge by ID, the
newest copy first. Nothing is repeated, nothing is skipped silently, and a poll costs the same however much is loaded.

**Limitation:** the status of a message deeper than the newest page is not refreshed while the page is open. Only a
conversation with 50 newer messages before its delivery ends would show that.

## Limits

Each limit is checked inside the transaction that adds to the list, under a transaction-scoped advisory lock per shop and
list (`ListLimits.LockAsync`). Two additions at once cannot both pass, and no existing row-lock order changes. Going over a
limit returns 409.

- **Services:** archived ones do not count.
- **Closures:** an edit that moves a past closure into the future counts too. "Upcoming" is counted from yesterday in UTC,
  so it never undercounts the shop's own local upcoming closures.
- **Accounts:** owners do not count.
