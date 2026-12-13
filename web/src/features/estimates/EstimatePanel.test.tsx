import { screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { http, HttpResponse } from "msw";
import { renderApp } from "../../test/render";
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

  it("tells staff who are not the owner that the owner starts the approval, and asks for no device list", async () => {
    const asked: string[] = [];
    withOrder(
      workOrder(),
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
