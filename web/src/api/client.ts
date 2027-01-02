import type { components } from "./schema";

export type Session = components["schemas"]["SessionResponse"];
export type Shop = components["schemas"]["ShopResponse"];
export type UpdateShopRequest = components["schemas"]["UpdateShopRequest"];
export type Service = components["schemas"]["ServiceResponse"];
export type CreateServiceRequest = components["schemas"]["CreateServiceRequest"];
export type UpdateServiceRequest = components["schemas"]["UpdateServiceRequest"];
export type WeeklyPeriod = components["schemas"]["WeeklyPeriod"];
export type WeeklyHours = components["schemas"]["WeeklyHoursResponse"];
export type UpdateWeeklyHoursRequest = components["schemas"]["UpdateWeeklyHoursRequest"];
/** The generated type also allows strings for nullable integers, but the server sends only numbers or null. */
export type Closure = Omit<components["schemas"]["ClosureResponse"], "startMinute" | "endMinute"> & {
  startMinute: number | null;
  endMinute: number | null;
};
export type CreateClosureRequest = components["schemas"]["CreateClosureRequest"];
export type UpdateClosureRequest = components["schemas"]["UpdateClosureRequest"];
export type Availability = components["schemas"]["AvailabilityResponse"];
export type AvailableSlot = components["schemas"]["AvailableSlot"];
/** The generated types also allow strings for integers, but the server sends only numbers. */
export type ConversationPage = Omit<components["schemas"]["ConversationPage"], "items"> & {
  items: ConversationSummary[];
};
export type ConversationSummary = Omit<components["schemas"]["ConversationSummary"], "latestMessage"> & {
  latestMessage: MessagePreview | null;
};
export type MessagePreview = Omit<components["schemas"]["MessagePreview"], "photoCount"> & { photoCount: number };
export type MessagePage = Omit<components["schemas"]["MessagePage"], "items"> & { items: Message[] };
export type Message = Omit<components["schemas"]["MessageResponse"], "photos"> & { photos: Photo[] };
export type Photo = { id: string; width: number; height: number };
export type ReplyRequest = components["schemas"]["ReplyRequest"];
export type SimulatorEndpoint = components["schemas"]["SimulatorEndpointResponse"];
export type SimulatorContact = components["schemas"]["SimulatorContactResponse"];
export type SimulatorDelivery = components["schemas"]["SimulatorDeliveryResponse"];
export type SimulatorMessageResult = components["schemas"]["SimulatorMessageResponse"];
export type BookingTerms = components["schemas"]["BookingTerms"];
export type BookingInterval = components["schemas"]["BookingInterval"];
/** The generated types wrap nullable objects and arrays; these say what the server sends. */
export type Proposal = Omit<components["schemas"]["ProposalResponse"], "currentTerms"> & { currentTerms: BookingTerms | null };
export type ProposalList = Omit<components["schemas"]["ProposalList"], "items"> & { items: Proposal[] };
export type ConfirmProposalRequest = components["schemas"]["ConfirmProposalRequest"];
export type ConfirmResult = components["schemas"]["ConfirmProposalResponse"];
export type Appointment = components["schemas"]["AppointmentResponse"];
export type AppointmentList = components["schemas"]["AppointmentList"];
export type CancelResult = components["schemas"]["CancelAppointmentResponse"];
export type CheckInResponse = components["schemas"]["CheckInResponse"];
export type WorkOrderList = components["schemas"]["WorkOrderList"];
export type WorkOrderSummary = components["schemas"]["WorkOrderSummary"];
export type WorkOrderDetail = components["schemas"]["WorkOrderDetail"];
export type WorkOrderState = components["schemas"]["WorkOrderState"];
export type WorkOrderNote = components["schemas"]["WorkOrderNoteItem"];
export type WorkOrderEvent = components["schemas"]["WorkOrderEventItem"];
export type Technician = components["schemas"]["Technician"];
export type TechnicianList = components["schemas"]["TechnicianList"];
export type AssignWorkOrderRequest = components["schemas"]["AssignRequest"];
export type AddWorkOrderNoteRequest = components["schemas"]["NoteRequest"];
export type TransitionWorkOrderRequest = components["schemas"]["TransitionRequest"];
export type Estimate = components["schemas"]["EstimateResponse"];
export type EstimateList = components["schemas"]["EstimateList"];
export type EstimateLine = components["schemas"]["EstimateLineResponse"];
export type EstimateLineRequest = components["schemas"]["EstimateLineRequest"];
export type DraftEstimateRequest = components["schemas"]["DraftRequest"];
export type EditEstimateRequest = components["schemas"]["EditDraftRequest"];
export type ConfirmEstimateRequest = components["schemas"]["ConfirmRequest"];
export type VersionRequest = components["schemas"]["VersionRequest"];
export type WithdrawEstimateRequest = components["schemas"]["WithdrawRequest"];
export type StartApprovalRequest = components["schemas"]["StartApprovalRequest"];
export type CancelApprovalRequest = components["schemas"]["CancelApprovalRequest"];
export type ApprovalStarted = components["schemas"]["ApprovalStartedResponse"];
export type CounterApproval = components["schemas"]["CounterApprovalResponse"];
export type CounterApprovalLine = components["schemas"]["CounterApprovalLine"];
export type ApprovalDecisionRequest = components["schemas"]["ApprovalDecisionRequest"];
export type ApprovalDecisionResult = components["schemas"]["ApprovalDecisionResponse"];
export type PricingTerms = components["schemas"]["PricingTermsResponse"];
export type PricingTermsRequest = components["schemas"]["PricingTermsRequest"];
export type Part = components["schemas"]["PartResponse"];
export type CreatePartRequest = components["schemas"]["CreatePartRequest"];
export type UpdatePartRequest = components["schemas"]["UpdatePartRequest"];
/** Stock without any cost: all that staff are ever sent. */
export type StockLevel = components["schemas"]["StockLevelResponse"];
/** Stock with its value and average cost. Owners only. */
export type OwnerStockLevel = components["schemas"]["OwnerStockLevelResponse"];
export type StockMovement = components["schemas"]["OwnerMovementResponse"];
export type StockCheck = components["schemas"]["ReconciliationResponse"];
export type ReceiveStockRequest = components["schemas"]["ReceiveStockRequest"];
export type AdjustStockRequest = components["schemas"]["AdjustStockRequest"];
export type Handling = components["schemas"]["ConversationHandling"];
export type AssistantSettings = components["schemas"]["AssistantSettingsResponse"];
export type Intake = components["schemas"]["IntakeResponse"];
export type IntakeField = components["schemas"]["IntakeFieldResponse"];
export type CounterSession = components["schemas"]["CounterSessionResponse"];
export type CounterOutcome = components["schemas"]["CounterOutcome"];
export type CounterBooking = components["schemas"]["CounterBooking"];
export type CounterService = components["schemas"]["CounterServiceResponse"];
export type CounterServiceList = components["schemas"]["CounterServiceList"];
export type CounterOffer = components["schemas"]["CounterOffer"];
export type CounterOfferList = components["schemas"]["CounterOfferList"];
export type CounterIntakeRequest = components["schemas"]["CounterIntakeRequest"];
export type CounterRequestRequest = components["schemas"]["CounterRequestRequest"];
export type LoginRequest = components["schemas"]["LoginRequest"];
export type ChangePasswordRequest = components["schemas"]["ChangePasswordRequest"];
export type Account = components["schemas"]["AccountResponse"];
export type CounterDeviceList = components["schemas"]["CounterDeviceList"];
export type CreateAccountRequest = components["schemas"]["CreateAccountRequest"];
export type JobStatus = components["schemas"]["JobStatusResponse"];
export type DeadJob = components["schemas"]["DeadJobResponse"];
export type ResetAccountPasswordRequest = components["schemas"]["ResetAccountPasswordRequest"];
type AntiforgeryToken = components["schemas"]["AntiforgeryTokenResponse"];

/** Matches AntiforgeryValidationFilter.ProblemType on the server. */
const ANTIFORGERY_PROBLEM_TYPE = "urn:snapfix:problem:antiforgery";

/** An RFC 7807 problem returned by the API, or a transport failure mapped onto one. */
export class ApiError extends Error {
  readonly status: number;
  readonly title: string;
  readonly type: string | undefined;
  /** Messages per field, from a validation problem. */
  readonly errors: Readonly<Record<string, readonly string[]>>;

  constructor(
    status: number,
    title: string,
    type?: string,
    errors: Readonly<Record<string, readonly string[]>> = {},
  ) {
    super(title);
    this.name = "ApiError";
    this.status = status;
    this.title = title;
    this.type = type;
    this.errors = errors;
  }
}

type Method = "GET" | "POST" | "PUT" | "PATCH" | "DELETE";

interface RequestOptions {
  method?: Method;
  /** Sent as JSON, or as multipart if it is a form. */
  body?: unknown;
  signal?: AbortSignal;
}

let antiforgeryToken: Promise<AntiforgeryToken> | null = null;

/**
 * Forget the cached antiforgery token. Tokens are bound to the signed-in identity, so this must
 * be called after login and logout.
 */
export function resetAntiforgeryToken(): void {
  antiforgeryToken = null;
}

function getAntiforgeryToken(): Promise<AntiforgeryToken> {
  antiforgeryToken ??= send<AntiforgeryToken>("/api/auth/antiforgery", "GET", undefined, undefined).catch(
    (error: unknown) => {
      antiforgeryToken = null;
      throw error;
    },
  );
  return antiforgeryToken;
}

/**
 * Calls the SnapFix API on the current origin. Mutating requests carry the antiforgery header;
 * if the server rejects a stale token, a fresh one is fetched and the request retried once.
 */
export async function apiFetch<T>(path: string, options: RequestOptions = {}): Promise<T> {
  const method = options.method ?? "GET";
  if (method === "GET") {
    return send<T>(path, method, options.body, undefined, options.signal);
  }

  try {
    return await send<T>(path, method, options.body, await getAntiforgeryToken(), options.signal);
  } catch (error) {
    if (error instanceof ApiError && error.type === ANTIFORGERY_PROBLEM_TYPE) {
      resetAntiforgeryToken();
      return send<T>(path, method, options.body, await getAntiforgeryToken(), options.signal);
    }
    throw error;
  }
}

async function send<T>(
  path: string,
  method: Method,
  body: unknown,
  antiforgery: AntiforgeryToken | undefined,
  signal?: AbortSignal,
): Promise<T> {
  const headers: Record<string, string> = { Accept: "application/json" };
  // The browser names the type of a form itself, with its boundary.
  if (body !== undefined && !(body instanceof FormData)) {
    headers["Content-Type"] = "application/json";
  }
  if (antiforgery) {
    headers[antiforgery.headerName] = antiforgery.token;
  }

  const init: RequestInit = { method, headers, credentials: "same-origin" };
  if (body !== undefined) {
    init.body = body instanceof FormData ? body : JSON.stringify(body);
  }
  if (signal) {
    init.signal = signal;
  }

  let response: Response;
  try {
    response = await fetch(new URL(path, window.location.origin), init);
  } catch {
    throw new ApiError(0, "Could not reach SnapFix. Check your connection and try again.");
  }

  if (!response.ok) {
    throw await toApiError(response);
  }

  if (response.status === 204) {
    return undefined as T;
  }

  return (await response.json()) as T;
}

async function toApiError(response: Response): Promise<ApiError> {
  try {
    const problem = (await response.json()) as { title?: unknown; type?: unknown; errors?: unknown };
    const title = typeof problem.title === "string" ? problem.title : response.statusText;
    const type = typeof problem.type === "string" ? problem.type : undefined;
    return new ApiError(response.status, title || "Request failed.", type, toFieldMessages(problem.errors));
  } catch {
    return new ApiError(response.status, response.statusText || "Request failed.");
  }
}

function toFieldMessages(errors: unknown): Record<string, string[]> {
  if (typeof errors !== "object" || errors === null) return {};
  return Object.fromEntries(
    Object.entries(errors)
      .filter((entry): entry is [string, unknown[]] => Array.isArray(entry[1]))
      .map(([field, messages]) => [field, messages.filter((message) => typeof message === "string")]),
  );
}
