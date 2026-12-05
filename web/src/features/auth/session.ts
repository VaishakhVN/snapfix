import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import {
  ApiError,
  apiFetch,
  resetAntiforgeryToken,
  type ChangePasswordRequest,
  type LoginRequest,
  type Session,
} from "../../api/client";
import { clearDrafts } from "../inbox/drafts";

export const sessionQueryKey = ["session"] as const;

export const CHANGE_PASSWORD_PATH = "/account/password";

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

/** Decides only what is shown. The server decides what is allowed. */
export function useIsOwner(): boolean {
  return useSession().data?.roles.includes("Owner") ?? false;
}

export function useLogin() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (request: LoginRequest) => apiFetch<Session>("/api/auth/login", { method: "POST", body: request }),
    onSuccess: (session) => {
      resetAntiforgeryToken();
      // Drop anything cached for a previous user before showing the new one's data.
      clearDrafts();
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
      clearDrafts();
      queryClient.clear();
      queryClient.setQueryData(sessionQueryKey, null);
    },
  });
}

/** Goes to the sign-in page when the server says that the session has ended. */
export function useSignInAgain() {
  const queryClient = useQueryClient();
  return () => queryClient.setQueryData(sessionQueryKey, null);
}

/**
 * Changes the signed-in account's own password. Every other sign-in of the account ends; this one stays. A temporary
 * password's flag goes with it, so the session is read again.
 */
export function useChangePassword() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (request: ChangePasswordRequest) =>
      apiFetch<undefined>("/api/auth/password", { method: "POST", body: request }),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: sessionQueryKey }),
  });
}
