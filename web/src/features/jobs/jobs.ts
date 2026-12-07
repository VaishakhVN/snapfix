import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { apiFetch, type JobStatus } from "../../api/client";

export const jobStatusQueryKey = ["jobs", "status"] as const;

/** What needs the owner's attention among the shop's background tasks (ADR 0020). The server refuses anyone else. */
export function useJobStatus(enabled: boolean) {
  return useQuery({
    queryKey: jobStatusQueryKey,
    queryFn: () => apiFetch<JobStatus>("/api/jobs/status"),
    enabled,
    refetchInterval: 60_000,
  });
}

/**
 * Retries a dead photo clean-up, or records that the owner dealt with any other dead task. Either is done once: the server
 * refuses a repeat, so the list is reloaded whatever the answer.
 */
export function useResolveJob() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ id, action }: { id: string; action: "retry" | "handled" }) =>
      apiFetch<undefined>(`/api/jobs/${id}/${action}`, { method: "POST" }),
    onSettled: () => queryClient.invalidateQueries({ queryKey: jobStatusQueryKey }),
  });
}
