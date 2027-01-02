import { useMutation, useQuery, useQueryClient, type QueryClient } from "@tanstack/react-query";
import {
  ApiError,
  apiFetch,
  type AdjustStockRequest,
  type CreatePartRequest,
  type OwnerStockLevel,
  type Part,
  type ReceiveStockRequest,
  type StockCheck,
  type StockLevel,
  type StockMovement,
  type UpdatePartRequest,
} from "../../api/client";
import { withTimeout } from "../inbox/inbox";

export const stockQueryKey = ["stock"] as const;

/** A background fill or a colleague's use changes the stock without this screen, so it is read again now and then. */
const REFRESH_MS = 30_000;

/** A change whose answer does not come counts as unanswered after this long. It is then safe to send again. */
const CHANGE_TIMEOUT_MS = 15_000;

const partPath = (id: string) => `/api/inventory/parts/${encodeURIComponent(id)}`;

/** A row of the stock list. Only an owner's has the two amounts. */
export type StockRow = StockLevel & Partial<Pick<OwnerStockLevel, "value" | "averageCost">>;

/** The stock of every active part. Staff read the list without costs, and never ask for the other one (ADR 0027, AC-K). */
export function useStock(isOwner: boolean) {
  const path = isOwner ? "/api/inventory/stock/costs" : "/api/inventory/stock";
  return useQuery({
    queryKey: [...stockQueryKey, isOwner ? "costs" : "levels"],
    queryFn: ({ signal }) => apiFetch<StockRow[]>(path, { signal: withTimeout(signal) }),
    refetchInterval: REFRESH_MS,
  });
}

const fetchParts = (archived: boolean, signal: AbortSignal) =>
  apiFetch<Part[]>(`/api/inventory/parts${archived ? "?archived=true" : ""}`, { signal: withTimeout(signal) });

export function useArchivedParts(enabled: boolean) {
  return useQuery({
    queryKey: [...stockQueryKey, "archived"],
    queryFn: ({ signal }) => fetchParts(true, signal),
    enabled,
  });
}

/** One part, archived or not, or null when the shop has no such part. */
export function usePart(id: string) {
  return useQuery({
    queryKey: [...stockQueryKey, "part", id],
    queryFn: async ({ signal }) => {
      const [active, archived] = await Promise.all([fetchParts(false, signal), fetchParts(true, signal)]);
      return [...active, ...archived].find((part) => part.id === id) ?? null;
    },
  });
}

/** A part's newest movements, with their costs. Owners only. */
export function useMovements(id: string) {
  return useQuery({
    queryKey: [...stockQueryKey, "movements", id],
    queryFn: ({ signal }) => apiFetch<StockMovement[]>(`${partPath(id)}/movements`, { signal: withTimeout(signal) }),
    refetchInterval: REFRESH_MS, // with the figures, so that both tell the same story
  });
}

/** After a change or a refusal: a refusal usually means that the screen was out of date. */
function readAgain(queryClient: QueryClient) {
  return queryClient.invalidateQueries({ queryKey: stockQueryKey });
}

export function useCreatePart() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (request: CreatePartRequest) => apiFetch<Part>("/api/inventory/parts", { method: "POST", body: request }),
    onSettled: () => readAgain(queryClient),
  });
}

export function useUpdatePart(id: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (request: UpdatePartRequest) => apiFetch<Part>(partPath(id), { method: "PUT", body: request }),
    onSettled: () => readAgain(queryClient),
  });
}

/** Archives the part, or restores it. Repeating either changes nothing. */
export function useArchivePart(id: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (archive: boolean) =>
      apiFetch<Part>(`${partPath(id)}/${archive ? "archive" : "unarchive"}`, { method: "POST" }),
    onSettled: () => readAgain(queryClient),
  });
}

/** Compares every stored figure with the movements that explain it. Run only when the owner asks. */
export function useStockCheck() {
  return useMutation({ mutationFn: () => apiFetch<StockCheck>("/api/inventory/reconciliation") });
}

/** What a person may do to the shelf. All but a receipt are for owners. */
export type ChangeKind = "receipt" | "count-up" | "count-down" | "write-off";

interface Entry {
  readonly partId: string;
  /** The form's own ID. The server records one form once, however often it is sent (ADR 0027, C1). */
  readonly submissionId: string;
  readonly quantity: number;
}

/** Only stock that comes in has a cost, and only a receipt needs no reason. */
export type StockChange = Entry &
  (
    | { readonly kind: "receipt"; readonly unitCost: number }
    | { readonly kind: "count-up"; readonly unitCost: number; readonly reason: string }
    | { readonly kind: "count-down" | "write-off"; readonly reason: string }
  );

function requestOf(change: StockChange): { readonly path: string; readonly body: ReceiveStockRequest | AdjustStockRequest } {
  const { kind, partId, submissionId, quantity } = change;
  if (kind === "receipt") {
    return { path: "/api/inventory/receipts", body: { submissionId, partId, quantity, unitCost: change.unitCost } };
  }
  const unitCost = kind === "count-up" ? change.unitCost : null;
  return { path: `${partPath(partId)}/${kind}`, body: { submissionId, quantity, reason: change.reason, unitCost } };
}

export function useStockChange() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (change: StockChange) => {
      const { path, body } = requestOf(change);
      return apiFetch<StockLevel>(path, { method: "POST", body, signal: AbortSignal.timeout(CHANGE_TIMEOUT_MS) });
    },
    networkMode: "always", // offline is a failure to show, not a pause
    // The answer is shown at once, and does not wait for the lists.
    onSettled: () => void readAgain(queryClient),
  });
}

/**
 * Whether it is still unknown if the entry was saved. Without an answer, or with a server error, it may have been. Once that is
 * so, only an answer about the entry itself settles it: a sign-in that ran out, for example, says nothing about the first attempt.
 */
export function isUnanswered(error: Error, wasUnanswered: boolean): boolean {
  if (!(error instanceof ApiError) || error.status === 0 || error.status >= 500) return true;
  return wasUnanswered && ![400, 404, 409].includes(error.status);
}
