import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { ApiError, apiFetch, resetAntiforgeryToken, type LoginRequest, type Session } from "../../api/client";

export const sessionQueryKey = ["session"] as const;

async function fetchSession(): Promise<Session | null> {
  try {
    return await apiFetch<Session>("/api/auth/me");
  } catch (error) {
    if (error instanceof ApiError && error.status === 401) {
      return null;
    }
    throw error;
  }
}

/** The signed-in user, or null when signed out. */
export function useSession() {
  return useQuery({ queryKey: sessionQueryKey, queryFn: fetchSession, staleTime: 60_000, retry: false });
}

export function useLogin() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (request: LoginRequest) => apiFetch<Session>("/api/auth/login", { method: "POST", body: request }),
    onSuccess: (session) => {
      resetAntiforgeryToken();
      // Drop anything cached for a previous user before showing the new one's data.
      queryClient.clear();
      queryClient.setQueryData(sessionQueryKey, session);
    },
  });
}

export function useLogout() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: () => apiFetch<undefined>("/api/auth/logout", { method: "POST" }),
    onSettled: () => {
      resetAntiforgeryToken();
      queryClient.clear();
      queryClient.setQueryData(sessionQueryKey, null);
    },
  });
}
