import { useQuery, useQueryClient, type QueryKey } from "@tanstack/react-query";
import { useState } from "react";
import {
  ApiError,
  apiFetch,
  type ConversationPage,
  type ConversationSummary,
  type MessagePage,
} from "../../api/client";

export const POLL_MS = 5_000;

/**
 * How many pages a poll reads at most to reach what is already loaded. A larger gap starts the list again from the newest,
 * and says so, rather than skip anything silently.
 */
export const MAX_FILL_PAGES = 5;

/** A request that never ends would silently stop the polling, so it counts as failed. */
const REQUEST_TIMEOUT_MS = 15_000;

export const inboxQueryKey = ["inbox"] as const;
export const messagesQueryKey = (conversationId: string) => ["messages", conversationId] as const;

const conversationPath = (id: string) => `/api/conversations/${encodeURIComponent(id)}`;
export const repliesPath = (id: string) => `${conversationPath(id)}/replies`;
export const photoPath = (id: string, photoId: string) => `${conversationPath(id)}/photos/${encodeURIComponent(photoId)}`;

/** A conversation moves to the top when something happens in it: it is unchanged only with the same activity time. */
export const useConversations = () =>
  usePolledList<ConversationPage>(
    inboxQueryKey,
    "/api/conversations",
    (a: ConversationSummary, b: ConversationSummary) => a.lastActivityAt === b.lastActivityAt,
  );

/** A message keeps its place for good. */
export const useMessages = (id: string) =>
  usePolledList<MessagePage>(messagesQueryKey(id), `${conversationPath(id)}/messages`, () => true);

type Page<TItem> = { items: readonly TItem[]; nextCursor: string | null };

/** Everything loaded, newest first, once each. */
export interface PolledList<TPage extends Page<{ id: string }>> {
  /** The newest page as last read, for what it says besides its items. */
  readonly head: TPage;
  readonly items: TPage["items"];
  /** Where the next older page starts, or null when everything is loaded. */
  readonly olderCursor: string | null;
  /** The last poll found too many new items to reach the loaded ones, so the list starts again from the newest. */
  readonly restarted: boolean;
}

/**
 * A list that polls only its newest page while the tab is visible, so a poll costs the same however much is loaded. Older
 * pages are read once, when asked for. Nothing is skipped: a poll reads on until it reaches an item that is loaded and
 * unchanged, and everything below that is as it was. Nothing is shown twice: items are merged by ID, the newest copy first.
 * Each key has one poll at a time; loading older items cancels a running one.
 */
function usePolledList<TPage extends Page<{ id: string }>>(
  queryKey: QueryKey,
  path: string,
  isUnchanged: (fresh: TPage["items"][number], known: TPage["items"][number]) => boolean,
) {
  const queryClient = useQueryClient();
  const [older, setOlder] = useState<{ isLoading: boolean; error: Error | null }>({ isLoading: false, error: null });
  const read = (cursor: string | null, signal: AbortSignal) =>
    apiFetch<TPage>(cursor === null ? path : `${path}?cursor=${encodeURIComponent(cursor)}`, {
      signal: withTimeout(signal),
    });

  const query = useQuery({
    queryKey,
    queryFn: async ({ signal }): Promise<PolledList<TPage>> => {
      const head = await read(null, signal);
      const fresh = [...head.items];
      let cursor = head.nextCursor;
      const reaches = (known: PolledList<TPage> | undefined) =>
        !known ||
        known.items.length === 0 ||
        fresh.some((item) => known.items.some((k) => k.id === item.id && isUnchanged(item, k)));
      for (let pages = 1; !reaches(queryClient.getQueryData(queryKey)) && cursor !== null; pages++) {
        if (pages > MAX_FILL_PAGES) return { head, items: fresh, olderCursor: cursor, restarted: true };
        const page = await read(cursor, signal);
        fresh.push(...page.items);
        cursor = page.nextCursor;
      }

      // Read again after the last await, so that older items loaded meanwhile are kept.
      const known = queryClient.getQueryData<PolledList<TPage>>(queryKey);
      const ids = new Set(fresh.map((item) => item.id));
      const below = known?.items.filter((item) => !ids.has(item.id)) ?? [];
      return {
        head,
        items: [...fresh, ...below],
        olderCursor: known && below.length > 0 ? known.olderCursor : cursor,
        restarted: false,
      };
    },
    ...polling,
  });

  async function loadOlder() {
    const cursor = queryClient.getQueryData<PolledList<TPage>>(queryKey)?.olderCursor;
    if (cursor == null || older.isLoading) return;
    setOlder({ isLoading: true, error: null });
    await queryClient.cancelQueries({ queryKey });
    try {
      const page = await read(cursor, new AbortController().signal);
      queryClient.setQueryData<PolledList<TPage>>(queryKey, (list) => {
        if (!list) return list;
        const ids = new Set(list.items.map((item) => item.id));
        return {
          ...list,
          items: [...list.items, ...page.items.filter((item) => !ids.has(item.id))],
          olderCursor: page.nextCursor,
        };
      });
      setOlder({ isLoading: false, error: null });
    } catch (error) {
      setOlder({ isLoading: false, error: error instanceof Error ? error : new Error(String(error)) });
    }
  }

  return {
    query,
    head: query.data?.head,
    items: query.data?.items ?? [],
    hasOlder: (query.data?.olderCursor ?? null) !== null,
    restarted: query.data?.restarted ?? false,
    loadOlder,
    isLoadingOlder: older.isLoading,
    /** What went wrong with the whole list: polling, or a load of older items that polling cannot repair (signed out). */
    error: query.error ?? (isFinal(older.error) ? older.error : null),
    /** A failed load of older items that may be tried again. */
    olderError: isFinal(older.error) ? null : older.error,
  };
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

export const statusOf = (error: unknown) => (error instanceof ApiError ? error.status : undefined);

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
      return "Not sent: withdrawn before delivery";
    default:
      return status;
  }
}
