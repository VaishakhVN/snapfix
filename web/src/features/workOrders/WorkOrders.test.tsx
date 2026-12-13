import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { http, HttpResponse, type HttpHandler } from "msw";
import { NOT_THE_TECHNICIAN, STALE_WORK_ORDER } from "../../api/problemTypes";
import { renderApp } from "../../test/render";
import { problem, server, signedIn } from "../../test/server";

const WORK_ORDER_ID = "0198a1b2-0000-7000-8000-0000000000c1";
const APPOINTMENT_ID = "0198a1b2-0000-7000-8000-0000000000a1";
const CONVERSATION_ID = "0198a1b2-0000-7000-8000-0000000000b1";
const PHOTO_ID = "0198a1b2-0000-7000-8000-0000000000e1";
const NOTE_ID = "0198a1b2-0000-7000-8000-0000000000d2";
const TECHNICIAN_ID = "0198a1b2-0000-7000-8000-0000000000f1";
const CHECKED_IN = "2026-12-10T16:00:00.1234567Z";

const TECHNICIAN = { id: TECHNICIAN_ID, email: "tech@northside.test" };
const TECHNICIANS = { items: [{ ...TECHNICIAN, role: "Staff" }] };

const SUMMARY = {
  id: WORK_ORDER_ID,
  appointmentId: APPOINTMENT_ID,
  conversationId: CONVERSATION_ID,
  status: "Intake",
  version: 1,
  outcome: null,
  customerAddress: "+1 555 0100",
  startsAt: "2026-12-14T10:00:00-06:00",
  endsAt: "2026-12-14T10:30:00-06:00",
  checkedInAt: CHECKED_IN,
  lastChangedAt: CHECKED_IN,
  technician: null,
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

const CHECKED_IN_EVENT = {
  version: 1,
  kind: "CheckedIn",
  fromStatus: null,
  toStatus: null,
  outcome: null,
  technicianBefore: null,
  technicianAfter: null,
  noteId: null,
  actorEmail: "staff@northside.test",
  occurredAt: CHECKED_IN,
};

const GENERAL_NOTE = {
  id: NOTE_ID,
  kind: "General",
  body: "Customer changed their mind.",
  authorEmail: "staff@northside.test",
  createdAt: CHECKED_IN,
  version: 2,
};

const NOTE_ADDED_EVENT = {
  version: 2,
  kind: "NoteAdded",
  fromStatus: null,
  toStatus: null,
  outcome: null,
  technicianBefore: null,
  technicianAfter: null,
  noteId: NOTE_ID,
  actorEmail: "staff@northside.test",
  occurredAt: CHECKED_IN,
};

/** A work order as the server returns it: at intake, with no technician and nothing written yet. Tests change what they need. */
function detail(overrides: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    ...SUMMARY,
    isOptedOut: false,
    checkedInBy: "staff@northside.test",
    device: "Laptop",
    symptoms: "Cracked screen",
    photos: [{ id: PHOTO_ID, width: 800, height: 600 }],
    collectedBy: null,
    collectedAt: null,
    notes: [],
    events: [CHECKED_IN_EVENT],
    availableTransitions: ["Diagnosing"],
    canAssign: true,
    canAddNote: ["General"],
    notesNeeded: [],
    ...overrides,
  };
}

/** A work order's state as the server answers a change to it. */
function state(overrides: Record<string, unknown>): Record<string, unknown> {
  return {
    id: WORK_ORDER_ID,
    status: "Intake",
    version: 1,
    outcome: null,
    technician: null,
    lastChangedAt: CHECKED_IN,
    ...overrides,
  };
}

/** Serves the signed-in shop, one work order and the technicians, with any handlers a test adds. */
function withOrder(order: Record<string, unknown>, ...handlers: HttpHandler[]) {
  server.use(
    ...signedIn,
    http.get("*/api/work-orders/:id", () => HttpResponse.json(order)),
    http.get("*/api/technicians", () => HttpResponse.json(TECHNICIANS)),
    ...handlers,
  );
}

/** A change to a work order. It answers with `answer` and keeps the body it was sent with. */
function recordWrite(path: string, sent: unknown[], answer: Record<string, unknown>, status = 200): HttpHandler {
  return http.post(path, async ({ request }) => {
    sent.push(await request.json());
    return HttpResponse.json(answer, { status });
  });
}

const TRANSITIONS = "*/api/work-orders/:id/transitions";

describe("work orders", () => {
  it("lists the shop's work orders and opens one", async () => {
    server.use(
      ...signedIn,
      http.get("*/api/work-orders", () => HttpResponse.json({ items: [SUMMARY], hasMore: false })),
      http.get("*/api/technicians", () => HttpResponse.json(TECHNICIANS)),
    );

    renderApp("/work-orders");

    const link = await screen.findByRole("link", { name: SUMMARY.customerAddress });
    expect(link).toHaveAttribute("href", `/work-orders/${WORK_ORDER_ID}`);
  });

  it("filters the list by status and technician, sending one technician selector", async () => {
    const queries: string[] = [];
    server.use(
      ...signedIn,
      http.get("*/api/work-orders", ({ request }) => {
        queries.push(new URL(request.url).search);
        return HttpResponse.json({ items: [], hasMore: false });
      }),
      http.get("*/api/technicians", () => HttpResponse.json(TECHNICIANS)),
    );

    renderApp("/work-orders");
    const user = userEvent.setup();
    await user.click(await screen.findByRole("checkbox", { name: "Intake" }));
    await user.click(screen.getByRole("checkbox", { name: "Diagnosing" }));
    await user.selectOptions(screen.getByLabelText("Technician"), await screen.findByRole("option", { name: TECHNICIAN.email }));
    await waitFor(() => expect(queries).toContain(`?status=Intake&status=Diagnosing&technicianId=${TECHNICIAN_ID}`));

    await user.selectOptions(screen.getByLabelText("Technician"), "assignedToMe");
    await waitFor(() => expect(queries).toContain("?status=Intake&status=Diagnosing&assignedToMe=true"));
    expect(screen.getByText("No work orders match these filters.")).toBeInTheDocument();
  });

  it("asks the server for the work orders waiting for the customer to approve, and keeps the choice in the address", async () => {
    const queries: string[] = [];
    server.use(
      ...signedIn,
      http.get("*/api/work-orders", ({ request }) => {
        queries.push(new URL(request.url).search);
        return HttpResponse.json({ items: [SUMMARY], hasMore: false });
      }),
      http.get("*/api/technicians", () => HttpResponse.json(TECHNICIANS)),
    );

    renderApp("/work-orders?status=Diagnosing&awaitingApproval=true");
    const toggle = await screen.findByRole("checkbox", { name: "Waiting for the customer to approve" });
    expect(toggle).toBeChecked();
    expect(await screen.findByRole("link", { name: SUMMARY.customerAddress })).toBeInTheDocument();
    expect(queries).toContain("?status=Diagnosing&awaitingApproval=true");

    await userEvent.setup().click(toggle);
    await waitFor(() => expect(queries).toContain("?status=Diagnosing"));
    expect(toggle).not.toBeChecked();
  });

  it("shows the review made at check-in and the photos linked to it", async () => {
    withOrder(detail());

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

  it("assigns a technician with the version the person saw", async () => {
    const sent: unknown[] = [];
    withOrder(
      detail({ version: 4 }),
      recordWrite(
        "*/api/work-orders/:id/assignment",
        sent,
        state({ version: 5, technician: { id: TECHNICIAN_ID, email: TECHNICIAN.email } }),
      ),
    );

    renderApp(`/work-orders/${WORK_ORDER_ID}`);
    const user = userEvent.setup();
    await user.selectOptions(
      await screen.findByLabelText("Assigned to"),
      await screen.findByRole("option", { name: TECHNICIAN.email }),
    );
    await user.click(screen.getByRole("button", { name: "Save technician" }));

    expect(await screen.findByText("Technician saved.")).toBeInTheDocument();
    expect(sent).toEqual([{ technicianUserId: TECHNICIAN_ID, expectedVersion: 4 }]);
  });

  it("offers the steps the server allows, and asks for the outcome before it is recorded", async () => {
    const sent: unknown[] = [];
    withOrder(
      detail({
        status: "Diagnosing",
        version: 6,
        technician: TECHNICIAN,
        availableTransitions: ["InRepair", "ReadyForCollection"],
        canAddNote: ["Diagnosis", "General"],
      }),
      recordWrite(TRANSITIONS, sent, state({ status: "ReadyForCollection", version: 7, technician: TECHNICIAN })),
    );

    renderApp(`/work-orders/${WORK_ORDER_ID}`);
    const user = userEvent.setup();
    expect(await screen.findByRole("button", { name: "Start repair" })).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Close work order" })).not.toBeInTheDocument();

    await user.click(screen.getByRole("button", { name: "Mark ready for collection" }));
    const confirm = screen.getByRole("button", { name: "Confirm" });
    expect(confirm).toBeDisabled();
    await user.click(screen.getByRole("radio", { name: "Repaired" }));
    await user.click(confirm);

    expect(await screen.findByText("Status is now Ready for collection.")).toBeInTheDocument();
    expect(sent).toEqual([{ to: "ReadyForCollection", expectedVersion: 6, outcome: "Repaired", collectorName: null }]);
  });

  it("records a device returned without work as not repaired, and says the technician is needed first", async () => {
    const sent: unknown[] = [];
    withOrder(
      detail({
        version: 3,
        notes: [GENERAL_NOTE],
        events: [CHECKED_IN_EVENT, NOTE_ADDED_EVENT],
        availableTransitions: ["Diagnosing", "ReadyForCollection"],
      }),
      recordWrite(TRANSITIONS, sent, state({ status: "ReadyForCollection", version: 4, outcome: "NotRepaired" })),
    );

    renderApp(`/work-orders/${WORK_ORDER_ID}`);
    const user = userEvent.setup();
    expect(await screen.findByRole("button", { name: "Start diagnosis" })).toBeDisabled();
    expect(screen.getByText("Assign a technician before starting the diagnosis.")).toBeInTheDocument();

    await user.click(screen.getByRole("button", { name: "Mark ready for collection" }));
    expect(screen.queryByRole("radio", { name: "Repaired" })).not.toBeInTheDocument();
    await user.click(screen.getByRole("radio", { name: "Not repaired" }));
    await user.click(screen.getByRole("button", { name: "Confirm" }));

    await waitFor(() =>
      expect(sent).toEqual([{ to: "ReadyForCollection", expectedVersion: 3, outcome: "NotRepaired", collectorName: null }]),
    );
  });

  it("needs the collector's name before the device is recorded as collected", async () => {
    const sent: unknown[] = [];
    withOrder(
      detail({
        status: "ReadyForCollection",
        version: 8,
        technician: TECHNICIAN,
        outcome: "Repaired",
        availableTransitions: ["InRepair", "Collected"],
      }),
      recordWrite(TRANSITIONS, sent, state({ status: "Collected", version: 9, outcome: "Repaired", technician: TECHNICIAN })),
    );

    renderApp(`/work-orders/${WORK_ORDER_ID}`);
    const user = userEvent.setup();
    await user.click(await screen.findByRole("button", { name: "Record collection" }));
    const confirm = screen.getByRole("button", { name: "Confirm" });
    expect(confirm).toBeDisabled();

    await user.type(screen.getByLabelText("Collected by"), "Ada Lovelace");
    await user.click(confirm);

    await waitFor(() =>
      expect(sent).toEqual([{ to: "Collected", expectedVersion: 8, outcome: null, collectorName: "Ada Lovelace" }]),
    );
  });

  it("says why a note was refused, and reads the work order again", async () => {
    let reads = 0;
    server.use(
      ...signedIn,
      http.get("*/api/work-orders/:id", () => {
        reads += 1;
        return HttpResponse.json(detail({ version: 2 }));
      }),
      http.get("*/api/technicians", () => HttpResponse.json(TECHNICIANS)),
      http.post("*/api/work-orders/:id/notes", () =>
        problem(409, "The work order changed since you last saw it. Refresh it and try again.", STALE_WORK_ORDER),
      ),
    );

    renderApp(`/work-orders/${WORK_ORDER_ID}`);
    const user = userEvent.setup();
    await user.type(await screen.findByLabelText("Note"), "Customer is in a hurry.");
    await user.click(screen.getByRole("button", { name: "Add note" }));

    expect(
      await screen.findByText("The work order changed since you last saw it. Refresh it and try again."),
    ).toBeInTheDocument();
    await waitFor(() => expect(reads).toBeGreaterThan(1));
  });

  it("shows the server's refusal when the caller may not act as the technician", async () => {
    withOrder(
      detail({
        status: "Diagnosing",
        version: 5,
        technician: { id: "0198a1b2-0000-7000-8000-0000000000f2", email: "other@northside.test" },
        notes: [{ ...GENERAL_NOTE, id: NOTE_ID, kind: "Diagnosis", body: "Battery swollen." }],
        availableTransitions: ["InRepair"],
        canAddNote: ["General"],
      }),
      http.post(TRANSITIONS, () =>
        problem(403, "Only the assigned technician or an owner can make this change.", NOT_THE_TECHNICIAN),
      ),
    );

    renderApp(`/work-orders/${WORK_ORDER_ID}`);
    const user = userEvent.setup();
    await user.click(await screen.findByRole("button", { name: "Start repair" }));

    expect(
      await screen.findByText("Only the assigned technician or an owner can make this change."),
    ).toBeInTheDocument();
  });

  it("keeps a note's words among the notes, out of the timeline", async () => {
    withOrder(detail({ notes: [GENERAL_NOTE], events: [CHECKED_IN_EVENT, NOTE_ADDED_EVENT] }));

    renderApp(`/work-orders/${WORK_ORDER_ID}`);

    expect(await screen.findByText("Customer changed their mind.")).toBeInTheDocument();
    const timeline = screen.getByRole("list", { name: "Timeline" });
    expect(within(timeline).getByText(/A note was added/)).toBeInTheDocument();
    expect(within(timeline).queryByText(/changed their mind/)).not.toBeInTheDocument();
  });

  it("offers no assignment, step or note the server does not allow", async () => {
    withOrder(
      detail({
        status: "Closed",
        outcome: "Repaired",
        canAssign: false,
        availableTransitions: [],
        canAddNote: [],
      }),
    );

    renderApp(`/work-orders/${WORK_ORDER_ID}`);

    expect(await screen.findByText("No step can be taken from here.")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Save technician" })).not.toBeInTheDocument();
    expect(screen.getByText("No notes can be added to this work order now.")).toBeInTheDocument();
  });

  it("shows a staff member the technician, with no assignment control, because the server offers none", async () => {
    withOrder(detail({ status: "Diagnosing", technician: TECHNICIAN, canAssign: false }));

    renderApp(`/work-orders/${WORK_ORDER_ID}`);

    const section = await screen.findByRole("region", { name: "Technician" });
    expect(within(section).getByText(TECHNICIAN.email)).toBeInTheDocument();
    expect(within(section).queryByLabelText("Assigned to")).not.toBeInTheDocument();
    expect(within(section).queryByRole("button", { name: "Save technician" })).not.toBeInTheDocument();
  });
});
