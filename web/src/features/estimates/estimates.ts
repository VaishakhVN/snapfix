import { useMutation, useQuery, useQueryClient, type QueryClient } from "@tanstack/react-query";
import {
  apiFetch,
  type Account,
  type CancelApprovalRequest,
  type ConfirmEstimateRequest,
  type CounterDeviceList,
  type DraftEstimateRequest,
  type EditEstimateRequest,
  type Estimate,
  type EstimateList,
  type StartApprovalRequest,
  type VersionRequest,
  type WithdrawEstimateRequest,
} from "../../api/client";
import { ESTIMATE_APPROVAL_REQUIRED, ESTIMATE_OPEN } from "../../api/problemTypes";
import { withTimeout } from "../inbox/inbox";
import { workOrdersQueryKey } from "../workOrders/workOrders";

/** The reasons a gate gives. They are the server's own words, so the screen says what the server would say. */
export const ESTIMATE_OPEN_REASON =
  "An estimate is open. Discard the draft or withdraw the estimate before the work is ready for collection.";
export const APPROVAL_REQUIRED_REASON =
  "The customer has not approved an estimate for this work. Record the approval at the counter first.";

const STATUS_LABELS: Record<string, string> = {
  Draft: "Draft",
  Confirmed: "Confirmed, waiting for the customer",
  Approved: "Approved at the counter",
  Declined: "Declined at the counter",
  Superseded: "Superseded by a later estimate",
  Withdrawn: "Withdrawn",
  Discarded: "Discarded",
  Completed: "Completed with the work",
};

export function estimateStatusLabel(status: string): string {
  return STATUS_LABELS[status] ?? status;
}

/** The estimate still open, a draft or a confirmed one. A work order has at most one. */
export function openEstimate(estimates: readonly Estimate[]): Estimate | undefined {
  return estimates.find((estimate) => estimate.status === "Draft" || estimate.status === "Confirmed");
}

/** The approved estimate: the work order's authority, if it has one. */
export function approvedEstimate(estimates: readonly Estimate[]): Estimate | undefined {
  return estimates.find((estimate) => estimate.status === "Approved");
}

export interface Gate {
  /** The problem type the server answers with, so a test or a log can name it. */
  readonly problemType: string;
  readonly reason: string;
}

/**
 * The gate a move would meet, judged from the estimates staff can see. The server is the only enforcement: it refuses what
 * the estimates do not allow. This only explains the refusal before a control is pressed. With no estimates loaded there is
 * no gate to show, and the server still decides.
 *
 * `outcome` is the outcome the person has chosen for ReadyForCollection, or "" before one is chosen.
 */
export function gateFor(to: string, estimates: readonly Estimate[] | undefined, outcome: string): Gate | null {
  if (!estimates) return null;
  if (to === "ReadyForCollection" && openEstimate(estimates)) {
    return { problemType: ESTIMATE_OPEN, reason: ESTIMATE_OPEN_REASON };
  }
  const needsAuthority = to === "InRepair" || (to === "ReadyForCollection" && outcome === "Repaired");
  if (needsAuthority && !approvedEstimate(estimates)) {
    return { problemType: ESTIMATE_APPROVAL_REQUIRED, reason: APPROVAL_REQUIRED_REASON };
  }
  return null;
}

function readAgain(queryClient: QueryClient) {
  return queryClient.invalidateQueries({ queryKey: workOrdersQueryKey });
}

const workOrderPath = (workOrderId: string) => `/api/work-orders/${encodeURIComponent(workOrderId)}`;
const estimatePath = (estimateId: string) => `/api/estimates/${encodeURIComponent(estimateId)}`;

/** The estimates of one work order, newest first. Staff see every estimate; a counter device never reads this. */
export function useEstimates(workOrderId: string) {
  return useQuery({
    queryKey: [...workOrdersQueryKey, workOrderId, "estimates"],
    queryFn: ({ signal }) =>
      apiFetch<EstimateList>(`${workOrderPath(workOrderId)}/estimates`, { signal: withTimeout(signal) }),
  });
}

/** Refreshes the work order too: every estimate change adds one version and one timeline event. */
export function useDraftEstimate(workOrderId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (request: DraftEstimateRequest) =>
      apiFetch<Estimate>(`${workOrderPath(workOrderId)}/estimates`, { method: "POST", body: request }),
    onSettled: () => readAgain(queryClient),
  });
}

export function useEditEstimate() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ estimateId, request }: { readonly estimateId: string; readonly request: EditEstimateRequest }) =>
      apiFetch<Estimate>(estimatePath(estimateId), { method: "PUT", body: request }),
    onSettled: () => readAgain(queryClient),
  });
}

export function useDiscardEstimate() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ estimateId, request }: { readonly estimateId: string; readonly request: VersionRequest }) =>
      apiFetch<Estimate>(`${estimatePath(estimateId)}/discard`, { method: "POST", body: request }),
    onSettled: () => readAgain(queryClient),
  });
}

export function useConfirmEstimate() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ estimateId, request }: { readonly estimateId: string; readonly request: ConfirmEstimateRequest }) =>
      apiFetch<Estimate>(`${estimatePath(estimateId)}/confirm`, { method: "POST", body: request }),
    onSettled: () => readAgain(queryClient),
  });
}

export function useWithdrawEstimate() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ estimateId, request }: { readonly estimateId: string; readonly request: WithdrawEstimateRequest }) =>
      apiFetch<Estimate>(`${estimatePath(estimateId)}/withdraw`, { method: "POST", body: request }),
    onSettled: () => readAgain(queryClient),
  });
}

/** Starts an approval on one counter device. The device is named by its account ID; the work order's version is sent. */
export function useStartApproval() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ estimateId, request }: { readonly estimateId: string; readonly request: StartApprovalRequest }) =>
      apiFetch<unknown>(`${estimatePath(estimateId)}/approval-sessions`, { method: "POST", body: request }),
    onSettled: () => readAgain(queryClient),
  });
}

export function useCancelApproval() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ estimateId, request }: { readonly estimateId: string; readonly request: CancelApprovalRequest }) =>
      apiFetch<unknown>(`${estimatePath(estimateId)}/approval-sessions/cancel`, { method: "POST", body: request }),
    onSettled: () => readAgain(queryClient),
  });
}

/** A counter device an approval can start on: its account ID and login email. */
export type CounterDevice = { readonly id: string; readonly email: string };

/**
 * The shop's counter devices, for an owner or staff member to choose from (ADR 0026). An owner reads the accounts and keeps the
 * enabled counter ones; staff read the shop's device list, which the server gives them. Disabled devices are left out, because
 * they cannot sign in to decide.
 */
export function useCounterDevices(isOwner: boolean) {
  return useQuery({
    queryKey: [...workOrdersQueryKey, "counter-devices", isOwner],
    queryFn: async ({ signal }): Promise<CounterDevice[]> => {
      const options = { signal: withTimeout(signal) };
      if (!isOwner) {
        return (await apiFetch<CounterDeviceList>("/api/shop/counter-devices", options)).items;
      }
      const accounts = await apiFetch<Account[]>("/api/accounts", options);
      return accounts
        .filter((account) => account.role === "Counter" && !account.disabled)
        .map(({ id, email }) => ({ id, email }));
    },
  });
}
