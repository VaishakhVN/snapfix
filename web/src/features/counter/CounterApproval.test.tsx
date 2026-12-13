import { screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { http, HttpResponse, type HttpHandler } from "msw";
import { renderApp } from "../../test/render";
import { problem, server, session, shop } from "../../test/server";

const SESSION_ID = "0198a1b2-0000-7000-8000-0000000000a9";
const DECISION_PATH = `*/api/counter/approval/${SESSION_ID}/decision`;

/** The one estimate a device is asked about, as the server returns it. */
const APPROVAL = {
  sessionId: SESSION_ID,
  idleExpiresAt: "2026-12-13T18:03:00Z",
  absoluteExpiresAt: "2026-12-13T18:30:00Z",
  estimateId: "0198a1b2-0000-7000-8000-0000000000e1",
  number: 1,
  version: 2,
  pricingVersion: 1,
  currency: "USD",
  chargeMode: "Charge",
  noChargeReason: null,
  noChargeNote: null,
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
  digest: "d1g3st",
  lines: [
    {
      kind: "Other",
      description: "Replacement screen",
      quantity: 1,
      unitMin: 60,
      unitMax: 80,
      lineMin: 60,
      lineMax: 80,
    },
  ],
};

const device = { ...session, email: "counter@northside.test", roles: ["Counter"] };

/** Signs the tablet in as its counter device, with the handlers a test needs. */
function asDevice(...handlers: HttpHandler[]) {
  server.use(
    http.get("*/api/auth/me", () => HttpResponse.json(device)),
    http.get("*/api/shop", () => HttpResponse.json(shop)),
    ...handlers,
  );
}

describe("the counter tablet's approval", () => {
  it("shows the one estimate waiting for this device, with the lines, the subtotal, the tax, the amount payable and the validity", async () => {
    asDevice(http.get("*/api/counter/approval", () => HttpResponse.json(APPROVAL)));

    renderApp("/counter");

    expect(await screen.findByRole("heading", { name: "Approve this estimate?", level: 1 })).toBeVisible();
    expect(screen.getByRole("table", { name: "Lines" })).toHaveTextContent("Replacement screen");
    expect(screen.getByText("Subtotal").nextElementSibling).toHaveTextContent("60.00");
    expect(screen.getByText("Subtotal").nextElementSibling).toHaveTextContent("80.00");
    expect(screen.getByText("Tax").nextElementSibling).toHaveTextContent("No tax");
    expect(screen.getByText("Amount payable").nextElementSibling).toHaveTextContent("60.00");
    expect(screen.getByText("Amount payable").nextElementSibling).toHaveTextContent("80.00");
    expect(screen.getByText("Valid until")).toBeVisible();
    expect(screen.getByRole("button", { name: "Approve" })).toBeVisible();
    expect(screen.getByRole("button", { name: "Decline" })).toBeVisible();
  });

  it("closes the session without a decision, and the screen returns to Start", async () => {
    let closed = false;
    asDevice(
      http.get("*/api/counter/approval", () => (closed ? problem(404, "Not found") : HttpResponse.json(APPROVAL))),
      http.post(`*/api/counter/approval/${SESSION_ID}/close`, () => {
        closed = true;
        return new HttpResponse(null, { status: 204 });
      }),
    );

    renderApp("/counter");

    await userEvent.click(await screen.findByRole("button", { name: "Close without a decision" }));

    await waitFor(() => expect(screen.queryByRole("heading", { name: "Approve this estimate?" })).not.toBeInTheDocument());
    expect(closed).toBe(true);
  });

  it("sends the digest it showed when the customer approves, and says the answer is recorded", async () => {
    const sent: unknown[] = [];
    asDevice(
      http.get("*/api/counter/approval", () => HttpResponse.json(APPROVAL)),
      http.post(DECISION_PATH, async ({ request }) => {
        sent.push(await request.json());
        return HttpResponse.json({ decision: "approve", estimateNumber: 1 });
      }),
    );

    renderApp("/counter");
    await userEvent.click(await screen.findByRole("button", { name: "Approve" }));

    await waitFor(() =>
      expect(sent).toEqual([{ decision: "approve", digest: "d1g3st", submissionId: expect.any(String) }]),
    );
    expect(await screen.findByRole("heading", { name: "Approved", level: 1 })).toBeVisible();
    expect(screen.getByRole("button", { name: "Done" })).toBeVisible();
  });

  it("records a decline with the digest it showed", async () => {
    const sent: unknown[] = [];
    asDevice(
      http.get("*/api/counter/approval", () => HttpResponse.json(APPROVAL)),
      http.post(DECISION_PATH, async ({ request }) => {
        sent.push(await request.json());
        return HttpResponse.json({ decision: "decline", estimateNumber: 1 });
      }),
    );

    renderApp("/counter");
    await userEvent.click(await screen.findByRole("button", { name: "Decline" }));

    await waitFor(() => expect(sent).toEqual([expect.objectContaining({ decision: "decline", digest: "d1g3st" })]));
    expect(await screen.findByRole("heading", { name: "Declined", level: 1 })).toBeVisible();
  });

  it("goes to the start screen when no estimate is waiting for this device", async () => {
    asDevice(http.get("*/api/counter/approval", () => problem(404, "This approval has ended or does not exist.")));

    renderApp("/counter");

    expect(await screen.findByRole("heading", { name: "Book a repair", level: 1 })).toBeVisible();
    expect(screen.queryByRole("button", { name: "Approve" })).toBeNull();
  });

  it("asks the device to look again when the estimate changed, and does not record the answer", async () => {
    asDevice(
      http.get("*/api/counter/approval", () => HttpResponse.json(APPROVAL)),
      http.post(DECISION_PATH, () =>
        problem(409, "The estimate changed.", "urn:snapfix:problem:estimate-changed"),
      ),
    );

    renderApp("/counter");
    await userEvent.click(await screen.findByRole("button", { name: "Approve" }));

    expect(await screen.findByText(/changed while it was on screen/)).toBeVisible();
    expect(screen.getByRole("button", { name: "Look again" })).toBeVisible();
    expect(screen.queryByRole("heading", { name: "Approved", level: 1 })).toBeNull();
  });
});
