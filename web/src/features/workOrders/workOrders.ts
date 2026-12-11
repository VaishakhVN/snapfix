import { useQuery } from "@tanstack/react-query";
import { apiFetch, type WorkOrderDetail, type WorkOrderList } from "../../api/client";
import { formatDate, formatMinute } from "../../format";
import { parseLocalTime } from "../availability/availability";
import { polling, withTimeout } from "../inbox/inbox";

export const workOrdersQueryKey = ["work-orders"] as const;

/** The shop's work orders, newest check-in first. Polled, because staff check in from another screen. */
export function useWorkOrders() {
  return useQuery({
    queryKey: [...workOrdersQueryKey, "list"],
    queryFn: ({ signal }) => apiFetch<WorkOrderList>("/api/work-orders", { signal: withTimeout(signal) }),
    ...polling,
  });
}

export function useWorkOrder(id: string) {
  return useQuery({
    queryKey: [...workOrdersQueryKey, id],
    queryFn: ({ signal }) =>
      apiFetch<WorkOrderDetail>(`/api/work-orders/${encodeURIComponent(id)}`, { signal: withTimeout(signal) }),
  });
}

/**
 * An appointment's time as recorded: the shop's clock with the offset it had, never converted. Falls back to the text
 * as given when it is not in that form.
 */
export function describeWhen(text: string, locale: string): string {
  try {
    const { date, minute, offset } = parseLocalTime(text);
    return `${formatDate(date, locale)}, ${formatMinute(minute, locale)} (UTC${offset.replace("-", "−")})`;
  } catch {
    return text;
  }
}
