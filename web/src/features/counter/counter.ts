import {
  ApiError,
  apiFetch,
  type ApprovalDecisionRequest,
  type ApprovalDecisionResult,
  type CounterApproval,
  type CounterIntakeRequest,
  type CounterOffer,
  type CounterOfferList,
  type CounterRequestRequest,
  type CounterService,
  type CounterServiceList,
  type CounterSession,
} from "../../api/client";

/** How often the "Request sent" screen asks for the outcome. Reading never keeps a session open (ADR 0013). */
export const POLL_MS = 15_000;

/**
 * After this long without a touch or a key, the tablet closes the session and returns to Start, whatever is shown. Polling
 * is not a touch: a request that nobody watches any more leaves the screen. The server ends a session on its own anyway.
 */
export const IDLE_MS = 180_000;

/** How long before that the customer is asked whether they are still there. */
export const IDLE_WARNING_MS = 30_000;

/** Matches ProblemTypes.CounterStage on the server. */
export const COUNTER_STAGE = "urn:snapfix:problem:counter-stage";

const sessionPath = (id: string) => `/api/counter/sessions/${id}`;

export const startSession = () => apiFetch<CounterSession>("/api/counter/sessions", { method: "POST" });

export const readSession = (id: string, signal?: AbortSignal) =>
  apiFetch<CounterSession>(sessionPath(id), signal ? { signal } : {});

export const listServices = () => apiFetch<CounterServiceList>("/api/counter/services").then((list) => list.items);

export const recordIntake = (id: string, intake: CounterIntakeRequest) =>
  apiFetch<CounterSession>(`${sessionPath(id)}/intake`, { method: "POST", body: intake });

export const findTimes = (id: string, service: CounterService) =>
  apiFetch<CounterOfferList>(`${sessionPath(id)}/times`, {
    method: "POST",
    body: { serviceId: service.id, from: null },
  }).then((list) => list.items);

export const requestTime = (id: string, request: CounterRequestRequest) =>
  apiFetch<CounterSession>(`${sessionPath(id)}/request`, { method: "POST", body: request });

/** Ends the session on the server. The shop keeps the request or booking. A failure changes nothing for the tablet. */
export function closeSession(id: string): void {
  apiFetch<undefined>(`${sessionPath(id)}/close`, { method: "POST" }).catch(() => undefined);
}

/** A session that ended, expired, was replaced or was never this device's. */
export const isEnded = (error: unknown) => error instanceof ApiError && error.status === 404;

export const isSignedOut = (error: unknown) => error instanceof ApiError && error.status === 401;

/**
 * The one estimate this device may approve, or null when none is waiting. The server answers 404 when there is none; the
 * device never receives a list. Reading keeps nothing open.
 */
export const readApproval = (signal?: AbortSignal): Promise<CounterApproval | null> =>
  apiFetch<CounterApproval>("/api/counter/approval", signal ? { signal } : {}).catch((error: unknown) => {
    if (isEnded(error)) return null;
    throw error;
  });

/**
 * Records the device's answer on the estimate it showed. The digest is the one on screen, so a change since then is refused;
 * the submission ID makes a retry of the same answer return the recorded result rather than a second one.
 */
export const decideApproval = (sessionId: string, request: ApprovalDecisionRequest) =>
  apiFetch<ApprovalDecisionResult>(`/api/counter/approval/${encodeURIComponent(sessionId)}/decision`, {
    method: "POST",
    body: request,
  });

/**
 * Closes the device's open approval without a decision (ADR 0026, section 10). The estimate stays as it was: a later answer
 * needs a new session.
 */
export const closeApproval = (sessionId: string) =>
  apiFetch<undefined>(`/api/counter/approval/${encodeURIComponent(sessionId)}/close`, { method: "POST" });

/** What the customer is told when a call fails for another reason. Never repeats what they typed. */
export function describeFailure(error: unknown): string {
  if (error instanceof ApiError && error.status === 0) {
    return "The tablet could not reach the shop's system. Please try again.";
  }
  return "Something went wrong. Please try again, or ask staff for help.";
}

/** Field messages from a validation problem, which never repeat the values. */
export function fieldErrors(error: unknown): Record<string, string> {
  if (!(error instanceof ApiError) || error.status !== 400) return {};
  return Object.fromEntries(
    Object.entries(error.errors)
      .filter(([, messages]) => messages.length > 0)
      .map(([field, messages]) => [field, messages.join(" ")]),
  );
}

/**
 * A new random ID for one request attempt. `crypto.randomUUID` exists only in secure contexts, so a tablet on a plain-http
 * address still gets one from `getRandomValues`.
 */
export function newSubmissionId(): string {
  if (typeof crypto.randomUUID === "function") return crypto.randomUUID();
  const bytes = crypto.getRandomValues(new Uint8Array(16));
  bytes[6] = ((bytes[6] ?? 0) & 0x0f) | 0x40;
  bytes[8] = ((bytes[8] ?? 0) & 0x3f) | 0x80;
  const hex = Array.from(bytes, (byte) => byte.toString(16).padStart(2, "0")).join("");
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
}

export type { CounterOffer, CounterService, CounterSession };
