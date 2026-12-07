import { notifyManager, type QueryClient, type RefetchQueryFilters } from "@tanstack/react-query";
import { act } from "@testing-library/react";

/**
 * Refetches the queries, and returns once the components have rendered the result.
 *
 * React Query hands a result to its components in a batch that its notify manager schedules (`setTimeout(0)` by default).
 * `act` waits for the refetch and for React, but not for that batch, so an assertion straight after
 * `act(() => refetchQueries(...))` can see the previous data. Whether it does depends on the machine's load. A callback
 * given to the same notify manager after the refetch runs after the batch that delivers it, so awaiting one inside `act`
 * makes the rendered result visible: it is ordering, not a delay.
 */
export function refetchAndRender(queryClient: QueryClient, filters: RefetchQueryFilters) {
  return act(async () => {
    await queryClient.refetchQueries(filters);
    await new Promise<void>((resolve) => notifyManager.schedule(resolve));
  });
}
