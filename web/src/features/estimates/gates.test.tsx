import { screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { http, HttpResponse } from "msw";
import { renderApp } from "../../test/render";
import {
  approved,
  confirmed,
  estimate,
  WORK_ORDER_ID,
  WORK_ORDER_PATH,
  withOrder,
  workOrder,
} from "../../test/estimateFixtures";
import { problem, server, signedIn } from "../../test/server";
import { APPROVAL_REQUIRED_REASON, ESTIMATE_OPEN_REASON } from "./estimates";

const ESTIMATE_APPROVAL_REQUIRED = "urn:snapfix:problem:estimate-approval-required";

describe("moves the server gates on the estimates", () => {
  it("does not offer starting a repair until an estimate is approved, and says why", async () => {
    withOrder(workOrder({ status: "Diagnosing", availableTransitions: ["InRepair"] }), [confirmed()]);

    renderApp(`/work-orders/${WORK_ORDER_ID}`);
    const start = await screen.findByRole("button", { name: "Start repair" });
    await waitFor(() => expect(start).toBeDisabled());
    expect(await screen.findByText(APPROVAL_REQUIRED_REASON)).toBeVisible();
  });

  it("offers starting a repair once an estimate is approved", async () => {
    withOrder(workOrder({ status: "Diagnosing", availableTransitions: ["InRepair"] }), [approved()]);

    renderApp(`/work-orders/${WORK_ORDER_ID}`);
    await screen.findByRole("list", { name: "Estimates" });
    expect(screen.getByRole("button", { name: "Start repair" })).toBeEnabled();
    expect(screen.queryByText(APPROVAL_REQUIRED_REASON)).toBeNull();
  });

  it("does not offer ready for collection while an estimate is open, and says why", async () => {
    withOrder(workOrder({ status: "InRepair", availableTransitions: ["ReadyForCollection"] }), [estimate()]);

    renderApp(`/work-orders/${WORK_ORDER_ID}`);
    await screen.findByRole("list", { name: "Estimates" });
    await waitFor(() => expect(screen.getByRole("button", { name: "Mark ready for collection" })).toBeDisabled());
    expect(screen.getByText(ESTIMATE_OPEN_REASON)).toBeVisible();
  });

  it("shows the server's refusal on screen when the screen could not see the gate", async () => {
    server.use(
      ...signedIn,
      http.get(`*${WORK_ORDER_PATH}`, () => HttpResponse.json(workOrder({ status: "Diagnosing", availableTransitions: ["InRepair"] }))),
      http.get(`*${WORK_ORDER_PATH}/estimates`, () => problem(500, "Unavailable")),
      http.get("*/api/technicians", () => HttpResponse.json({ items: [] })),
      http.post(`*${WORK_ORDER_PATH}/transitions`, () => problem(409, APPROVAL_REQUIRED_REASON, ESTIMATE_APPROVAL_REQUIRED)),
    );

    renderApp(`/work-orders/${WORK_ORDER_ID}`);
    await userEvent.click(await screen.findByRole("button", { name: "Start repair" }));

    expect(await screen.findByText(APPROVAL_REQUIRED_REASON, { selector: "[role='alert']" })).toBeVisible();
  });

  it("asks for an approval before a repaired device is marked ready, and clears the reason when it is not repaired", async () => {
    withOrder(workOrder({ status: "InRepair", availableTransitions: ["ReadyForCollection"] }), []);

    renderApp(`/work-orders/${WORK_ORDER_ID}`);
    await userEvent.click(await screen.findByRole("button", { name: "Mark ready for collection" }));
    await userEvent.click(screen.getByRole("radio", { name: "Repaired" }));

    expect(screen.getByText(APPROVAL_REQUIRED_REASON)).toBeVisible();
    expect(screen.getByRole("button", { name: "Confirm" })).toBeDisabled();

    await userEvent.click(screen.getByRole("radio", { name: "Not repaired" }));
    expect(screen.queryByText(APPROVAL_REQUIRED_REASON)).toBeNull();
    expect(screen.getByRole("button", { name: "Confirm" })).toBeEnabled();
  });
});
