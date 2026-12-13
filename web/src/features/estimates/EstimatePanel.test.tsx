import { screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { http, HttpResponse, type HttpHandler } from "msw";
import { renderApp } from "../../test/render";
import { server, session, signedIn } from "../../test/server";

const WORK_ORDER_ID = "0198a1b2-0000-7000-8000-0000000000c1";
const ESTIMATE_ID = "0198a1b2-0000-7000-8000-0000000000e1";
const COUNTER_ID = "0198a1b2-0000-7000-8000-0000000000f2";
const RETIRED_COUNTER_ID = "0198a1b2-0000-7000-8000-0000000000f3";
const TECHNICIAN = { id: "0198a1b2-0000-7000-8000-0000000000f1", email: "tech@northside.test" };
const CHECKED_IN = "2026-12-10T16:00:00.1234567Z";
const WORK_ORDER_PATH = `/api/work-orders/${WORK_ORDER_ID}`;

/** A work order being diagnosed, with its technician, at version 3. */
function diagnosing(overrides: Record<string, unknown> = {}): Record<string, unknown> {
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

/** An estimate as the server returns it, with the fields a draft has. Tests change what they need. */
function estimate(overrides: Record<string, unknown> = {}): Record<string, unknown> {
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

const confirmed = (overrides: Record<string, unknown> = {}) =>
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

const COUNTER_DEVICES = [
  { id: COUNTER_ID, email: "counter@northside.test", role: "Counter", disabled: false, mustChangePassword: false },
  { id: RETIRED_COUNTER_ID, email: "old-counter@northside.test", role: "Counter", disabled: true, mustChangePassword: false },
  { id: "0198a1b2-0000-7000-8000-0000000000f4", email: "staff@northside.test", role: "Staff", disabled: false, mustChangePassword: false },
];

/** Serves the signed-in owner, one work order, its estimates and the technicians, with any handlers a test adds. */
function withOrder(order: Record<string, unknown>, estimates: Record<string, unknown>[], ...handlers: HttpHandler[]) {
  server.use(
    ...signedIn,
    http.get(`*${WORK_ORDER_PATH}`, () => HttpResponse.json(order)),
    http.get(`*${WORK_ORDER_PATH}/estimates`, () => HttpResponse.json({ items: estimates })),
    http.get("*/api/technicians", () => HttpResponse.json({ items: [{ ...TECHNICIAN, role: "Staff" }] })),
    ...handlers,
  );
}

/** A change the test records. It answers with `answer`. */
function recordWrite(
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

const asStaff = () =>
  server.use(http.get("*/api/auth/me", () => HttpResponse.json({ ...session, email: "staff@northside.test", roles: ["Staff"] })));

describe("estimates on a work order", () => {
  it("lets staff draft an estimate while the device is diagnosed, and offers no approval decision", async () => {
    const sent: unknown[] = [];
    withOrder(diagnosing(), [], recordWrite(`${WORK_ORDER_PATH}/estimates`, sent, estimate()));
    asStaff();

    renderApp(`/work-orders/${WORK_ORDER_ID}`);
    await userEvent.click(await screen.findByRole("button", { name: "Draft an estimate" }));

    await waitFor(() => expect(sent).toEqual([{ expectedVersion: 3 }]));
    expect(screen.queryByRole("button", { name: /approve|decline/i })).toBeNull();
  });

  it("lets the owner start an approval on a counter device the shop lists, and not on a disabled one", async () => {
    const sent: unknown[] = [];
    withOrder(
      diagnosing(),
      [confirmed()],
      http.get("*/api/accounts", () => HttpResponse.json(COUNTER_DEVICES)),
      recordWrite(`/api/estimates/${ESTIMATE_ID}/approval-sessions`, sent, { sessionId: COUNTER_ID }),
    );

    renderApp(`/work-orders/${WORK_ORDER_ID}`);
    const choice = await screen.findByLabelText("Counter device");
    expect(await screen.findByRole("option", { name: "counter@northside.test" })).toBeInTheDocument();
    expect(screen.queryByRole("option", { name: "old-counter@northside.test" })).toBeNull();
    await userEvent.selectOptions(choice, COUNTER_ID);
    await userEvent.click(screen.getByRole("button", { name: "Start approval on the counter" }));

    await waitFor(() => expect(sent).toEqual([{ expectedVersion: 3, counterDeviceUserId: COUNTER_ID }]));
  });

  it("tells staff who are not the owner that the owner starts the approval, and asks for no device list", async () => {
    const asked: string[] = [];
    withOrder(
      diagnosing(),
      [confirmed()],
      http.get("*/api/accounts", ({ request }) => {
        asked.push(request.url);
        return HttpResponse.json(COUNTER_DEVICES);
      }),
    );
    asStaff();

    renderApp(`/work-orders/${WORK_ORDER_ID}`);
    expect(await screen.findByText(/Only the owner starts an approval/)).toBeVisible();
    expect(screen.queryByLabelText("Counter device")).toBeNull();
    expect(asked).toEqual([]);
  });

  it("keeps a draft's changes in the form until they are saved, and confirms only the saved draft", async () => {
    const sent: unknown[] = [];
    withOrder(
      diagnosing(),
      [estimate()],
      recordWrite(`/api/estimates/${ESTIMATE_ID}`, sent, estimate({ version: 3, lines: [] }), "put"),
    );

    renderApp(`/work-orders/${WORK_ORDER_ID}`);
    const quantity = await screen.findByLabelText("Line 1 quantity");
    expect(screen.getByRole("button", { name: "Save changes" })).toBeDisabled();

    await userEvent.clear(quantity);
    await userEvent.type(quantity, "2");
    expect(screen.getByRole("button", { name: "Confirm estimate" })).toBeDisabled();

    await userEvent.click(screen.getByRole("button", { name: "Save changes" }));
    await waitFor(() =>
      expect(sent).toEqual([
        {
          expectedVersion: 3,
          estimateVersion: 2,
          chargeMode: "Charge",
          noChargeReason: null,
          noChargeNote: null,
          lines: [
            { kind: "Other", serviceId: null, description: "Replacement screen", quantity: 2, unitMin: 60, unitMax: 80 },
          ],
        },
      ]),
    );
  });

  it("discards a draft with the versions the screen showed", async () => {
    const sent: unknown[] = [];
    withOrder(
      diagnosing(),
      [estimate()],
      recordWrite(`/api/estimates/${ESTIMATE_ID}/discard`, sent, estimate({ status: "Discarded" })),
    );

    renderApp(`/work-orders/${WORK_ORDER_ID}`);
    await userEvent.click(await screen.findByRole("button", { name: "Discard draft" }));

    await waitFor(() => expect(sent).toEqual([{ expectedVersion: 3, estimateVersion: 2 }]));
  });
});
