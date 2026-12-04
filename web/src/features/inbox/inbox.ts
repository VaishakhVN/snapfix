import { useInfiniteQuery, type InfiniteData, type QueryKey } from "@tanstack/react-query";
import { ApiError, apiFetch, type ConversationPage, type MessagePage } from "../../api/client";

export const POLL_MS = 5_000;

/** Every poll reads every loaded page again, so their number is limited. Temporary: see ADR 0005, section 8. */
export const MAX_PAGES = 5;

/** A request that never ends would silently stop the polling, so it counts as failed. */
const REQUEST_TIMEOUT_MS = 15_000;

export const inboxQueryKey = ["inbox"] as const;
export const messagesQueryKey = (conversationId: string) => ["messages", conversationId] as const;

const conversationPath = (id: string) => `/api/conversations/${encodeURIComponent(id)}`;
export const repliesPath = (id: string) => `${conversationPath(id)}/replies`;
export const photoLinkPath = (id: string, photoId: string) => `${conversationPath(id)}/photos/${photoId}/link`;

export const useConversations = () => usePages<ConversationPage>(inboxQueryKey, "/api/conversations");
export const useMessages = (id: string) => usePages<MessagePage>(messagesQueryKey(id), `${conversationPath(id)}/messages`);

/**
 * Pages that are read again while the tab is visible. Each key has one request at a time: a poll that is due while
 * one runs joins it, and loading another page cancels it. Leaving the page cancels it too.
 */
function usePages<TPage extends { nextCursor: string | null }>(queryKey: QueryKey, path: string) {
  return useInfiniteQuery({
    queryKey,
    queryFn: ({ pageParam, signal }) =>
      apiFetch<TPage>(pageParam === null ? path : `${path}?cursor=${encodeURIComponent(pageParam)}`, {
        signal: withTimeout(signal),
      }),
    initialPageParam: null as string | null,
    getNextPageParam: (page) => page.nextCursor,
    ...polling,
  });
}

export const withTimeout = (signal: AbortSignal) => AbortSignal.any([signal, AbortSignal.timeout(REQUEST_TIMEOUT_MS)]);

export const polling = {
  retry: false, // the next poll is the retry
  networkMode: "always", // offline is a failure to show, not a pause
  staleTime: 0,
  refetchInterval: (query: { state: { error: Error | null } }) => (isFinal(query.state.error) ? false : POLL_MS),
  refetchIntervalInBackground: false,
} as const;

/** Polling would only repeat these. */
const isFinal = (error: Error | null) => statusOf(error) === 401 || statusOf(error) === 404;

/** What went wrong with the whole list. Polling repairs a failure to load more, unless it stopped the polling. */
export const pollErrorOf = (query: { error: Error | null; isFetchNextPageError: boolean }) =>
  query.isFetchNextPageError && !isFinal(query.error) ? null : query.error;

export const statusOf = (error: unknown) => (error instanceof ApiError ? error.status : undefined);

/** Everything loaded, once each: an item can move between pages while they are read. */
export function itemsOf<TItem extends { id: string }>(
  data: InfiniteData<{ items: readonly TItem[] }> | undefined,
): readonly TItem[] {
  const items = new Map<string, TItem>();
  for (const item of data?.pages.flatMap((page) => page.items) ?? []) {
    if (!items.has(item.id)) items.set(item.id, item);
  }
  return [...items.values()];
}

/** What a reply's status means to staff. Null for a customer's message. */
export function describeStatus(status: string | null): string | null {
  switch (status) {
    case "Queued":
      return "Queued";
    case "Sent":
      return "Sent";
    case "Failed":
      return "Failed: not delivered";
    case "Blocked":
      return "Blocked: the customer opted out";
    case "Cancelled":
      return "Not sent: the appointment was cancelled";
    default:
      return status;
  }
}
