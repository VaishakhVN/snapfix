import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { apiFetch, type Service, type Shop, type UpdateShopRequest } from "../../api/client";

export const shopQueryKey = ["shop"] as const;

const fetchShop = () => apiFetch<Shop>("/api/shop");

export function useShop() {
  return useQuery({ queryKey: shopQueryKey, queryFn: fetchShop });
}

export function useUpdateShop() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (request: UpdateShopRequest) => apiFetch<Shop>("/api/shop", { method: "PUT", body: request }),
    onSuccess: async (saved) => {
      // A refetch that started before the save must not put the older profile back.
      await queryClient.cancelQueries({ queryKey: shopQueryKey });
      queryClient.setQueryData(shopQueryKey, saved);
    },
  });
}

/** Reads the saved profile now, whatever is cached. */
export function useFetchLatestShop() {
  const queryClient = useQueryClient();
  return () => queryClient.fetchQuery({ queryKey: shopQueryKey, queryFn: fetchShop, staleTime: 0 });
}

/** The services that have a price, including free ones. Loaded only when they block a currency change. */
export function usePricedServices(enabled: boolean) {
  return useQuery({
    queryKey: ["services"],
    queryFn: () => apiFetch<Service[]>("/api/shop/services"),
    enabled,
    staleTime: 0,
    select: (services) => services.filter((service) => service.currency !== null),
  });
}
