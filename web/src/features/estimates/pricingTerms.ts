import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { apiFetch, type PricingTerms, type PricingTermsRequest } from "../../api/client";

export const pricingTermsQueryKey = ["shop", "pricing-terms"] as const;

/** The shop's pricing terms, with the version a change must be based on. Only the owner's form reads them. */
export function usePricingTerms() {
  return useQuery({
    queryKey: pricingTermsQueryKey,
    queryFn: () => apiFetch<PricingTerms>("/api/shop/pricing-terms"),
  });
}

/** Replaces the pricing terms. The server refuses the change when the terms moved since the version it names. */
export function useSavePricingTerms() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (request: PricingTermsRequest) =>
      apiFetch<PricingTerms>("/api/shop/pricing-terms", { method: "PUT", body: request }),
    onSuccess: (terms) => {
      queryClient.setQueryData(pricingTermsQueryKey, terms);
    },
  });
}
