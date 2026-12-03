import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { apiFetch, type UpdateWeeklyHoursRequest, type WeeklyHours } from "../../api/client";

export const hoursQueryKey = ["hours"] as const;

const fetchHours = () => apiFetch<WeeklyHours>("/api/shop/hours");

export function useHours() {
  return useQuery({ queryKey: hoursQueryKey, queryFn: fetchHours });
}

export function useUpdateHours() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (request: UpdateWeeklyHoursRequest) =>
      apiFetch<WeeklyHours>("/api/shop/hours", { method: "PUT", body: request }),
    onSuccess: async (saved) => {
      // A refetch that started before the save must not put the older week back.
      await queryClient.cancelQueries({ queryKey: hoursQueryKey });
      queryClient.setQueryData(hoursQueryKey, saved);
    },
  });
}

/** Reads the saved week now, whatever is cached. */
export function useFetchLatestHours() {
  const queryClient = useQueryClient();
  return () => queryClient.fetchQuery({ queryKey: hoursQueryKey, queryFn: fetchHours, staleTime: 0 });
}
