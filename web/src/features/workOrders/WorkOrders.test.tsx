import { screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { http, HttpResponse } from "msw";
import { renderApp } from "../../test/render";
import { problem, server, signedIn } from "../../test/server";

const WORK_ORDER_ID = "0198a1b2-0000-7000-8000-0000000000c1";
const APPOINTMENT_ID = "0198a1b2-0000-7000-8000-0000000000a1";
const CONVERSATION_ID = "0198a1b2-0000-7000-8000-0000000000b1";
const PHOTO_ID = "0198a1b2-0000-7000-8000-0000000000e1";

const SUMMARY = {
  id: WORK_ORDER_ID,
  appointmentId: APPOINTMENT_ID,
  conversationId: CONVERSATION_ID,
  status: "Intake",
  customerAddress: "+1 555 0100",
  startsAt: "2026-12-14T10:00:00-06:00",
  endsAt: "2026-12-14T10:30:00-06:00",
  checkedInAt: "2026-12-10T16:00:00.1234567Z",
};

const APPOINTMENT = {
  id: APPOINTMENT_ID,
  conversationId: CONVERSATION_ID,
  contactAddress: "+1 555 0100",
  serviceId: "0198a1b2-0000-7000-8000-0000000000d1",
  time: { startsAt: SUMMARY.startsAt, endsAt: SUMMARY.endsAt, timeZone: "America/Chicago" },
  terms: {
    name: "Screen repair",
    durationMinutes: 30,
    estimateKind: "Priced",
    estimateMin: "80.00",
    estimateMax: "120.00",
    estimateCurrency: "USD",
  },
  confirmation: "Sent",
  warnings: [],
};

/** An intake with a device and symptoms, at the given revision. */
const intake = (revision: number) => ({
  revision,
  fields: [
    { field: "Device", value: "Laptop", author: "Customer", assistantValue: null, isUnverified: false, history: [] },
    { field: "Symptoms", value: "Cracked screen", author: "Customer", assistantValue: null, isUnverified: false, history: [] },
  ],
});

describe("work orders", () => {
  it("lists the shop's work orders and opens one", async () => {
    server.use(...signedIn, http.get("*/api/work-orders", () => HttpResponse.json({ items: [SUMMARY], hasMore: false })));

    renderApp("/work-orders");

    const link = await screen.findByRole("link", { name: SUMMARY.customerAddress });
    expect(link).toHaveAttribute("href", `/work-orders/${WORK_ORDER_ID}`);
  });

  it("shows the review made at check-in and the photos linked to it", async () => {
    server.use(
      ...signedIn,
      http.get("*/api/work-orders/:id", () =>
        HttpResponse.json({
          ...SUMMARY,
          isOptedOut: false,
          checkedInBy: "staff@northside.test",
          device: "Laptop",
          symptoms: "Cracked screen",
          photos: [{ id: PHOTO_ID, width: 800, height: 600 }],
        }),
      ),
    );

    renderApp(`/work-orders/${WORK_ORDER_ID}`);

    expect(await screen.findByText("Laptop")).toBeInTheDocument();
    expect(screen.getByText("Cracked screen")).toBeInTheDocument();
    expect(screen.getByText(/Staff did not review each photo individually/)).toBeInTheDocument();
    expect(screen.getByRole("img", { name: "Photo 1" })).toHaveAttribute(
      "src",
      `/api/conversations/${CONVERSATION_ID}/photos/${PHOTO_ID}`,
    );
  });

  it("says so when the work order does not exist", async () => {
    server.use(...signedIn, http.get("*/api/work-orders/:id", () => problem(404, "Not found")));

    renderApp(`/work-orders/${WORK_ORDER_ID}`);

    expect(await screen.findByText("This work order does not exist.")).toBeInTheDocument();
  });

  it("checks in with the revision of the intake that was shown", async () => {
    const posted: unknown[] = [];
    server.use(
      http.get("*/api/appointments", () => HttpResponse.json({ items: [APPOINTMENT], hasMore: false })),
      http.get("*/api/conversations/:id/intake", () => HttpResponse.json(intake(4))),
      http.post("*/api/appointments/:id/check-in", async ({ request }) => {
        posted.push(await request.json());
        return HttpResponse.json(
          { id: WORK_ORDER_ID, appointmentId: APPOINTMENT_ID, status: "Intake", checkedInAt: SUMMARY.checkedInAt },
          { status: 201 },
        );
      }),
      ...signedIn,
    );

    renderApp("/bookings");
    const user = userEvent.setup();
    await user.click(await screen.findByRole("button", { name: "Check in…" }));
    expect(await screen.findByText("Laptop")).toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Check in" }));

    expect(await screen.findByRole("link", { name: "Open the work order" })).toHaveAttribute(
      "href",
      `/work-orders/${WORK_ORDER_ID}`,
    );
    expect(posted).toEqual([{ reviewedThrough: 4 }]);
  });

  it("tells staff when the intake changed after they opened it", async () => {
    server.use(
      http.get("*/api/appointments", () => HttpResponse.json({ items: [APPOINTMENT], hasMore: false })),
      http.get("*/api/conversations/:id/intake", () => HttpResponse.json(intake(4))),
      http.post("*/api/appointments/:id/check-in", () =>
        problem(409, "Intake changed", "urn:snapfix:problem:intake-changed"),
      ),
      ...signedIn,
    );

    renderApp("/bookings");
    const user = userEvent.setup();
    await user.click(await screen.findByRole("button", { name: "Check in…" }));
    await user.click(await screen.findByRole("button", { name: "Check in" }));

    expect(await screen.findByText(/The intake changed after you opened it/)).toBeInTheDocument();
  });
});
