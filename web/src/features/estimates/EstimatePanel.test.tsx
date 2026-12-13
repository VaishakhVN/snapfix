import { screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { http, HttpResponse } from "msw";
import { renderApp } from "../../test/render";
import { server } from "../../test/server";
import {
  asStaff,
  COUNTER_DEVICES,
  COUNTER_ID,
  confirmed,
  ESTIMATE_ID,
  estimate,
  recordWrite,
  WORK_ORDER_ID,
  WORK_ORDER_PATH,
  withOrder,
  workOrder,
} from "../../test/estimateFixtures";

describe("estimates on a work order", () => {
  it("lets staff draft an estimate while the device is diagnosed, and offers no approval decision", async () => {
    const sent: unknown[] = [];
    withOrder(workOrder(), [], recordWrite(`${WORK_ORDER_PATH}/estimates`, sent, estimate()));
    asStaff();

    renderApp(`/work-orders/${WORK_ORDER_ID}`);
    await userEvent.click(await screen.findByRole("button", { name: "Draft an estimate" }));

    await waitFor(() => expect(sent).toEqual([{ expectedVersion: 3 }]));
    expect(screen.queryByRole("button", { name: /approve|decline/i })).toBeNull();
  });

  it("lets the owner start an approval on a counter device the shop lists, and not on a disabled one", async () => {
    const sent: unknown[] = [];
    withOrder(
      workOrder(),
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

  it("adds a labour line from the service picker, copying the service's name and price, and saves it with the service", async () => {
    const sent: unknown[] = [];
    const service = {
      id: "0198a1b2-0000-7000-8000-0000000000d1",
      version: 1,
      name: "Screen replacement",
      durationMinutes: 60,
      priceMin: "40.00",
      priceMax: "55.00",
      currency: "USD",
    };
    withOrder(workOrder(), [estimate()], recordWrite(`/api/estimates/${ESTIMATE_ID}`, sent, estimate({ version: 3 }), "put"));
    // withOrder registers the shop's default services list (empty) first; this override is registered after it, so it wins.
    server.use(http.get("*/api/shop/services", () => HttpResponse.json([service])));

    renderApp(`/work-orders/${WORK_ORDER_ID}`);
    await screen.findByRole("option", { name: "Screen replacement" });
    await userEvent.selectOptions(screen.getByLabelText("Service for a labour line"), service.id);
    await userEvent.click(screen.getByRole("button", { name: "Add a labour line" }));

    expect(screen.getByLabelText("Line 2 description")).toHaveValue("Screen replacement");
    expect(screen.getByLabelText("Line 2 description")).toHaveAttribute("readonly");
    expect(screen.getByLabelText("Line 2 lowest price")).toHaveValue("40.00");
    expect(screen.getByLabelText("Line 2 highest price")).toHaveValue("55.00");

    await userEvent.click(screen.getByRole("button", { name: "Save changes" }));
    await waitFor(() => expect(sent).toHaveLength(1));
    expect((sent[0] as { lines: unknown[] }).lines[1]).toEqual({
      kind: "Labour",
      serviceId: service.id,
      description: "Screen replacement",
      quantity: 1,
      unitMin: 40,
      unitMax: 55,
    });
  });

  it("offers to cancel an approval only while a session is open", async () => {
    withOrder(
      workOrder(),
      [confirmed({ approvalSessionOpen: false })],
      http.get("*/api/accounts", () => HttpResponse.json(COUNTER_DEVICES)),
    );

    renderApp(`/work-orders/${WORK_ORDER_ID}`);
    expect(await screen.findByRole("button", { name: "Start approval on the counter" })).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Cancel the approval" })).toBeNull();
  });

  it("offers to cancel an approval while a session is open", async () => {
    withOrder(
      workOrder(),
      [confirmed({ approvalSessionOpen: true })],
      http.get("*/api/accounts", () => HttpResponse.json(COUNTER_DEVICES)),
    );

    renderApp(`/work-orders/${WORK_ORDER_ID}`);
    expect(await screen.findByRole("button", { name: "Cancel the approval" })).toBeVisible();
  });

  it("lets staff start an approval on a counter device from the shop's device list, and never reads the owner's accounts", async () => {
    const sent: unknown[] = [];
    const accountsAsked: string[] = [];
    withOrder(
      workOrder(),
      [confirmed()],
      http.get("*/api/accounts", ({ request }) => {
        accountsAsked.push(request.url);
        return HttpResponse.json(COUNTER_DEVICES);
      }),
      http.get("*/api/shop/counter-devices", () =>
        HttpResponse.json({ items: [{ id: COUNTER_ID, email: "counter@northside.test" }] }),
      ),
      recordWrite(`/api/estimates/${ESTIMATE_ID}/approval-sessions`, sent, { sessionId: COUNTER_ID }),
    );
    asStaff();

    renderApp(`/work-orders/${WORK_ORDER_ID}`);
    const choice = await screen.findByLabelText("Counter device");
    expect(await screen.findByRole("option", { name: "counter@northside.test" })).toBeInTheDocument();
    await userEvent.selectOptions(choice, COUNTER_ID);
    await userEvent.click(screen.getByRole("button", { name: "Start approval on the counter" }));

    await waitFor(() => expect(sent).toEqual([{ expectedVersion: 3, counterDeviceUserId: COUNTER_ID }]));
    expect(accountsAsked).toEqual([]);
  });

  it("keeps a draft's changes in the form until they are saved, and confirms only the saved draft", async () => {
    const sent: unknown[] = [];
    withOrder(
      workOrder(),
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
      workOrder(),
      [estimate()],
      recordWrite(`/api/estimates/${ESTIMATE_ID}/discard`, sent, estimate({ status: "Discarded" })),
    );

    renderApp(`/work-orders/${WORK_ORDER_ID}`);
    await userEvent.click(await screen.findByRole("button", { name: "Discard draft" }));

    await waitFor(() => expect(sent).toEqual([{ expectedVersion: 3, estimateVersion: 2 }]));
  });
});
