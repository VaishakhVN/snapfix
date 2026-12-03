import { useMutation, useQuery, useQueryClient, type QueryClient } from "@tanstack/react-query";
import { apiFetch, type CreateServiceRequest, type Service, type UpdateServiceRequest } from "../../api/client";
import { compareServices } from "./serviceDraft";

export const servicesQueryKey = ["services"] as const;

const fetchServices = () => apiFetch<Service[]>("/api/shop/services");

export function useServices() {
  return useQuery({ queryKey: servicesQueryKey, queryFn: fetchServices });
}

/** Reads the saved services now, whatever is cached. */
export function useFetchLatestServices() {
  const queryClient = useQueryClient();
  return () => queryClient.fetchQuery({ queryKey: servicesQueryKey, queryFn: fetchServices, staleTime: 0 });
}

/** Changes the list on screen. A refetch that started before the save must not put the older list back. */
async function change(queryClient: QueryClient, edit: (services: Service[]) => Service[]) {
  await queryClient.cancelQueries({ queryKey: servicesQueryKey });
  queryClient.setQueryData<Service[]>(servicesQueryKey, (services) => services && edit(services).sort(compareServices));
}

export function useCreateService() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (request: CreateServiceRequest) =>
      apiFetch<Service>("/api/shop/services", { method: "POST", body: request }),
    onSuccess: (created) => change(queryClient, (services) => [...services, created]),
  });
}

export function useUpdateService() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ id, request }: { id: string; request: UpdateServiceRequest }) =>
      apiFetch<Service>(`/api/shop/services/${id}`, { method: "PUT", body: request }),
    onSuccess: (saved) =>
      change(queryClient, (services) => services.map((service) => (service.id === saved.id ? saved : service))),
  });
}

export function useDeleteService() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ id, version }: Service) =>
      apiFetch<undefined>(`/api/shop/services/${id}?version=${version}`, { method: "DELETE" }),
    onSuccess: (_, { id }) => change(queryClient, (services) => services.filter((service) => service.id !== id)),
  });
}
