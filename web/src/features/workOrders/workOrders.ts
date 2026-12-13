import { useMutation, useQuery, useQueryClient, type QueryClient } from "@tanstack/react-query";
import {
  apiFetch,
  type AddWorkOrderNoteRequest,
  type AssignWorkOrderRequest,
  type TechnicianList,
  type TransitionWorkOrderRequest,
  type WorkOrderDetail,
  type WorkOrderList,
  type WorkOrderNote,
  type WorkOrderState,
} from "../../api/client";
import { formatDate, formatMinute } from "../../format";
import { parseLocalTime } from "../availability/availability";
import { polling, withTimeout } from "../inbox/inbox";

export const workOrdersQueryKey = ["work-orders"] as const;

/** The statuses in lifecycle order, named as the server names them. */
export const WORK_ORDER_STATUSES = [
  "Intake",
  "Diagnosing",
  "InRepair",
  "ReadyForCollection",
  "Collected",
  "Closed",
] as const;

export type WorkOrderStatus = (typeof WORK_ORDER_STATUSES)[number];

const TECHNICIAN_PREFIX = "technician:";

/** Whose work the list shows: everyone's, the caller's, unassigned, or one technician's account. */
export type TechnicianFilter = "anyone" | "assignedToMe" | "unassigned" | `technician:${string}`;

export interface WorkOrderFilter {
  /** The statuses to show. None means every status. */
  readonly statuses: readonly WorkOrderStatus[];
  readonly technician: TechnicianFilter;
  /** Only the work orders waiting for the customer to approve an open estimate. The server applies it (ADR 0026). */
  readonly awaitingApproval: boolean;
}

export const NO_FILTER: WorkOrderFilter = { statuses: [], technician: "anyone", awaitingApproval: false };

const TECHNICIAN_ID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/** A technician selector as the address names it: one of the words, or an account ID. Anything else means anyone. */
export function technicianFromParam(value: string): TechnicianFilter {
  if (value === "assignedToMe" || value === "unassigned") return value;
  return TECHNICIAN_ID.test(value) ? `technician:${value}` : "anyone";
}

/** The selector as the address and the technician menu name it. */
export function technicianParam(technician: TechnicianFilter): string {
  return technician.startsWith(TECHNICIAN_PREFIX) ? technician.slice(TECHNICIAN_PREFIX.length) : technician;
}

/** The filter an address names. Anything unrecognised is ignored, so an old link still opens the list. */
export function filterFromParams(params: URLSearchParams): WorkOrderFilter {
  const requested = params.getAll("status");
  return {
    statuses: WORK_ORDER_STATUSES.filter((status) => requested.includes(status)),
    technician: technicianFromParam(params.get("technician") ?? ""),
    awaitingApproval: params.get("awaitingApproval") === "true",
  };
}

function statusParams(statuses: readonly WorkOrderStatus[]): URLSearchParams {
  const params = new URLSearchParams();
  for (const status of statuses) params.append("status", status);
  return params;
}

/** The address that names a filter. The default filter has no parameters. */
export function paramsFromFilter({ statuses, technician, awaitingApproval }: WorkOrderFilter): URLSearchParams {
  const params = statusParams(statuses);
  if (technician !== "anyone") params.set("technician", technicianParam(technician));
  if (awaitingApproval) params.set("awaitingApproval", "true");
  return params;
}

/**
 * The list's query string. The server refuses a combination of technician selectors, so the filter sends at most one.
 */
export function workOrderQuery({ statuses, technician, awaitingApproval }: WorkOrderFilter): string {
  const params = statusParams(statuses);
  if (technician === "assignedToMe") params.set("assignedToMe", "true");
  else if (technician === "unassigned") params.set("unassigned", "true");
  else if (technician !== "anyone") params.set("technicianId", technicianParam(technician));
  if (awaitingApproval) params.set("awaitingApproval", "true");
  const text = params.toString();
  return text === "" ? "" : `?${text}`;
}

/** The shop's work orders for a filter, newest check-in first. Polled, because staff check in from other screens. */
export function useWorkOrders(filter: WorkOrderFilter) {
  const query = workOrderQuery(filter);
  return useQuery({
    queryKey: [...workOrdersQueryKey, "list", query],
    queryFn: ({ signal }) => apiFetch<WorkOrderList>(`/api/work-orders${query}`, { signal: withTimeout(signal) }),
    ...polling,
  });
}

/** One work order as this caller may see and change it now. Read again after any change: the version moves. */
export function useWorkOrder(id: string) {
  return useQuery({
    queryKey: [...workOrdersQueryKey, id],
    queryFn: ({ signal }) =>
      apiFetch<WorkOrderDetail>(`/api/work-orders/${encodeURIComponent(id)}`, { signal: withTimeout(signal) }),
  });
}

/** The owner and staff accounts that may be given work. */
export function useTechnicians() {
  return useQuery({
    queryKey: [...workOrdersQueryKey, "technicians"],
    queryFn: ({ signal }) => apiFetch<TechnicianList>("/api/technicians", { signal: withTimeout(signal) }),
  });
}

/**
 * Reads every work-order view again after a change or a refusal. A refusal usually means the screen was out of date,
 * and the server's version and history are the truth.
 */
function readAgain(queryClient: QueryClient) {
  return queryClient.invalidateQueries({ queryKey: workOrdersQueryKey });
}

function orderPath(id: string): string {
  return `/api/work-orders/${encodeURIComponent(id)}`;
}

export function useAssignWorkOrder(id: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (request: AssignWorkOrderRequest) =>
      apiFetch<WorkOrderState>(`${orderPath(id)}/assignment`, { method: "POST", body: request }),
    onSettled: () => readAgain(queryClient),
  });
}

export function useAddWorkOrderNote(id: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (request: AddWorkOrderNoteRequest) =>
      apiFetch<WorkOrderNote>(`${orderPath(id)}/notes`, { method: "POST", body: request }),
    onSettled: () => readAgain(queryClient),
  });
}

export function useTransitionWorkOrder(id: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (request: TransitionWorkOrderRequest) =>
      apiFetch<WorkOrderState>(`${orderPath(id)}/transitions`, { method: "POST", body: request }),
    onSettled: () => readAgain(queryClient),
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
