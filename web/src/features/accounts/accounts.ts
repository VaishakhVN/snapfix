import { useMutation, useQuery, useQueryClient, type QueryClient } from "@tanstack/react-query";
import { apiFetch, type Account, type CreateAccountRequest } from "../../api/client";

export const accountsQueryKey = ["accounts"] as const;

/** The shop's staff and counter devices. Owner only: the server refuses anyone else (ADR 0019). */
export function useAccounts(enabled: boolean) {
  return useQuery({ queryKey: accountsQueryKey, queryFn: () => apiFetch<Account[]>("/api/accounts"), enabled });
}

/** Puts the saved account on screen. A refetch that started before the change must not put the older one back. */
async function show(queryClient: QueryClient, saved: Account) {
  await queryClient.cancelQueries({ queryKey: accountsQueryKey });
  queryClient.setQueryData<Account[]>(
    accountsQueryKey,
    (accounts) =>
      accounts &&
      [...accounts.filter((account) => account.id !== saved.id), saved].sort((a, b) => a.email.localeCompare(b.email)),
  );
}

export function useCreateAccount() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (request: CreateAccountRequest) =>
      apiFetch<Account>("/api/accounts", { method: "POST", body: request }),
    onSuccess: (created) => show(queryClient, created),
  });
}

/** Disabling ends every sign-in of the account at once. Enabling lets it sign in again, but revives none. */
export function useSetAccountDisabled() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ id, disabled }: { id: string; disabled: boolean }) =>
      apiFetch<Account>(`/api/accounts/${id}/${disabled ? "disable" : "enable"}`, { method: "POST" }),
    onSuccess: (saved) => show(queryClient, saved),
  });
}

/** Sets a new password and ends every sign-in. A staff member must change it at the next sign-in; a device keeps it. */
export function useResetAccountPassword() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ id, password }: { id: string; password: string }) =>
      apiFetch<Account>(`/api/accounts/${id}/password`, { method: "POST", body: { password } }),
    onSuccess: (saved) => show(queryClient, saved),
  });
}
