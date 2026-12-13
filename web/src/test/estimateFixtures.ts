import { http, HttpResponse, type HttpHandler } from "msw";
import { server, session, signedIn } from "./server";

export const WORK_ORDER_ID = "0198a1b2-0000-7000-8000-0000000000c1";
export const ESTIMATE_ID = "0198a1b2-0000-7000-8000-0000000000e1";
export const COUNTER_ID = "0198a1b2-0000-7000-8000-0000000000f2";
export const RETIRED_COUNTER_ID = "0198a1b2-0000-7000-8000-0000000000f3";
export const TECHNICIAN = { id: "0198a1b2-0000-7000-8000-0000000000f1", email: "tech@northside.test" };
export const CHECKED_IN = "2026-12-10T16:00:00.1234567Z";
export const WORK_ORDER_PATH = `/api/work-orders/${WORK_ORDER_ID}`;

/** A work order as the server returns it, at version 3. Tests change the status and what they need. */
export function workOrder(overrides: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    id: WORK_ORDER_ID,
    appointmentId: "0198a1b2-0000-7000-8000-0000000000a1",
    conversationId: "0198a1b2-0000-7000-8000-0000000000b1",
    status: "Diagnosing",
    version: 3,
    outcome: null,
    customerAddress: "+1 555 0100",
    startsAt: "2026-12-14T10:00:00-06:00",
    endsAt: "2026-12-14T10:30:00-06:00",
    checkedInAt: CHECKED_IN,
    checkedInBy: "staff@northside.test",
    lastChangedAt: CHECKED_IN,
    technician: TECHNICIAN,
    device: "Laptop",
    symptoms: "Cracked screen",
    isOptedOut: false,
    photos: [],
    collectedBy: null,
    collectedAt: null,
    notes: [],
    events: [],
    availableTransitions: ["InRepair"],
    canAssign: true,
    canAddNote: ["General"],
    notesNeeded: [],
    ...overrides,
  };
}

/** An estimate as the server returns it: a draft with one typed line. Tests change what they need. */
export function estimate(overrides: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    id: ESTIMATE_ID,
    number: 1,
    status: "Draft",
    version: 2,
    chargeMode: "Charge",
    noChargeReason: null,
    noChargeNote: null,
    currency: null,
    pricingVersion: null,
    taxMode: null,
    taxRateBasisPoints: null,
    taxLabel: null,
    subtotalMin: null,
    subtotalMax: null,
    taxMin: null,
    taxMax: null,
    payableMin: null,
    payableMax: null,
    validUntil: null,
    expired: false,
    digest: null,
    createdBy: TECHNICIAN.email,
    createdAt: CHECKED_IN,
    confirmedBy: null,
    confirmedAt: null,
    endedAt: null,
    supersededByEstimateId: null,
    withdrawnReason: null,
    approvalSessionOpen: false,
    lines: [
      {
        position: 1,
        kind: "Other",
        description: "Replacement screen",
        serviceId: null,
        quantity: 1,
        unitMin: 60,
        unitMax: 80,
        lineMin: 60,
        lineMax: 80,
      },
    ],
    ...overrides,
  };
}

/** An estimate confirmed for the customer, with its totals and validity set. */
export const confirmed = (overrides: Record<string, unknown> = {}) =>
  estimate({
    status: "Confirmed",
    currency: "USD",
    pricingVersion: 1,
    taxMode: "None",
    taxRateBasisPoints: 0,
    taxLabel: "No tax",
    subtotalMin: 60,
    subtotalMax: 80,
    taxMin: 0,
    taxMax: 0,
    payableMin: 60,
    payableMax: 80,
    validUntil: "2026-12-27T23:59:59-06:00",
    confirmedBy: TECHNICIAN.email,
    confirmedAt: CHECKED_IN,
    ...overrides,
  });

/** A confirmed estimate the counter device approved: the work order's authority. */
export const approved = (overrides: Record<string, unknown> = {}) => confirmed({ status: "Approved", ...overrides });

export const COUNTER_DEVICES = [
  { id: COUNTER_ID, email: "counter@northside.test", role: "Counter", disabled: false, mustChangePassword: false },
  { id: RETIRED_COUNTER_ID, email: "old-counter@northside.test", role: "Counter", disabled: true, mustChangePassword: false },
  { id: "0198a1b2-0000-7000-8000-0000000000f4", email: "staff@northside.test", role: "Staff", disabled: false, mustChangePassword: false },
];

/** Serves the signed-in owner, one work order, its estimates and the technicians, with any handlers a test adds. */
export function withOrder(order: Record<string, unknown>, estimates: Record<string, unknown>[], ...handlers: HttpHandler[]) {
  server.use(
    ...signedIn,
    http.get(`*${WORK_ORDER_PATH}`, () => HttpResponse.json(order)),
    http.get(`*${WORK_ORDER_PATH}/estimates`, () => HttpResponse.json({ items: estimates })),
    http.get("*/api/technicians", () => HttpResponse.json({ items: [{ ...TECHNICIAN, role: "Staff" }] })),
    ...handlers,
  );
}

/** A change the test records, which answers with `answer`. */
export function recordWrite(
  path: string,
  sent: unknown[],
  answer: Record<string, unknown>,
  method: "post" | "put" = "post",
): HttpHandler {
  const handler = method === "post" ? http.post : http.put;
  return handler(`*${path}`, async ({ request }) => {
    sent.push(await request.json());
    return HttpResponse.json(answer);
  });
}

/** Signs the same work in as a staff member rather than the owner. Call after withOrder, so it takes precedence. */
export const asStaff = () =>
  server.use(http.get("*/api/auth/me", () => HttpResponse.json({ ...session, email: "staff@northside.test", roles: ["Staff"] })));
