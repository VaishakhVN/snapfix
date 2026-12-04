import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { apiFetch, type AssistantSettings, type Intake } from "../../api/client";
import { polling, withTimeout } from "../inbox/inbox";

const settingsQueryKey = ["assistant"] as const;
const intakeQueryKey = (conversationId: string) => ["intake", conversationId] as const;
const intakePath = (conversationId: string) => `/api/conversations/${encodeURIComponent(conversationId)}/intake`;

export function useAssistantSettings() {
  return useQuery({
    queryKey: settingsQueryKey,
    queryFn: () => apiFetch<AssistantSettings>("/api/shop/assistant"),
    staleTime: 0,
  });
}

export function useSwitchAssistant() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (enabled: boolean) => apiFetch<undefined>("/api/shop/assistant", { method: "PUT", body: { enabled } }),
    onSettled: () => queryClient.invalidateQueries({ queryKey: settingsQueryKey }),
  });
}

export function useIntake(conversationId: string) {
  return useQuery({
    queryKey: intakeQueryKey(conversationId),
    queryFn: ({ signal }) => apiFetch<Intake>(intakePath(conversationId), { signal: withTimeout(signal) }),
    ...polling,
  });
}

/** Null clears the field. */
export function useCorrectIntake(conversationId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ field, value }: { field: string; value: string | null }) =>
      apiFetch<undefined>(`${intakePath(conversationId)}/${field}`, { method: "PUT", body: { value } }),
    onSettled: () => queryClient.invalidateQueries({ queryKey: intakeQueryKey(conversationId) }),
  });
}
