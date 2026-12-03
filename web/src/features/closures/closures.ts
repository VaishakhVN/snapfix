import { useMutation, useQuery, useQueryClient, type QueryClient } from "@tanstack/react-query";
import { apiFetch, type Closure, type CreateClosureRequest, type UpdateClosureRequest } from "../../api/client";
import { compareClosures } from "./closureDraft";

export const closuresQueryKey = ["closures"] as const;

const fetchClosures = () => apiFetch<Closure[]>("/api/shop/closures");

export function useClosures() {
  return useQuery({ queryKey: closuresQueryKey, queryFn: fetchClosures });
}

/** Reads the saved closures now, whatever is cached. */
export function useFetchLatestClosures() {
  const queryClient = useQueryClient();
  return () => queryClient.fetchQuery({ queryKey: closuresQueryKey, queryFn: fetchClosures, staleTime: 0 });
}

/** Changes the list on screen. A refetch that started before the save must not put the older list back. */
async function change(queryClient: QueryClient, edit: (closures: Closure[]) => Closure[]) {
  await queryClient.cancelQueries({ queryKey: closuresQueryKey });
  queryClient.setQueryData<Closure[]>(closuresQueryKey, (closures) => closures && edit(closures).sort(compareClosures));
}

export function useCreateClosure() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (request: CreateClosureRequest) =>
      apiFetch<Closure>("/api/shop/closures", { method: "POST", body: request }),
    onSuccess: (created) => change(queryClient, (closures) => [...closures, created]),
  });
}

export function useUpdateClosure() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ id, request }: { id: string; request: UpdateClosureRequest }) =>
      apiFetch<Closure>(`/api/shop/closures/${id}`, { method: "PUT", body: request }),
    onSuccess: (saved) =>
      change(queryClient, (closures) => closures.map((closure) => (closure.id === saved.id ? saved : closure))),
  });
}

export function useDeleteClosure() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ id, version }: Closure) =>
      apiFetch<undefined>(`/api/shop/closures/${id}?version=${version}`, { method: "DELETE" }),
    onSuccess: (_, { id }) => change(queryClient, (closures) => closures.filter((closure) => closure.id !== id)),
  });
}
