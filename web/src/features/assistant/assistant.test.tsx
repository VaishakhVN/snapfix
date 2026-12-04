import { act, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { http, HttpResponse } from "msw";
import type { Handling, IntakeField } from "../../api/client";
import { renderApp } from "../../test/render";
import { problem, server, session, signedIn } from "../../test/server";

const ID = "0198a1b2-0000-7000-8000-00000000000a";

const handling = (values: Partial<Handling> = {}): Handling => ({
  handledBy: "Assistant",
  reason: null,
  needsAttention: false,
  hazardReportedAt: null,
  hazardNeedsAttention: false,
  ...values,
});

const device = (values: Partial<IntakeField> = {}): IntakeField => ({
  field: "Device",
  value: "Pixel 7",
  author: "Assistant",
  assistantValue: "Pixel 7",
  isUnverified: true,
  history: [{ value: "Pixel 7", author: "Assistant", staffEmail: null, recordedAt: "2026-12-03T18:30:00Z" }],
  ...values,
});

const corrected = device({
  value: "Pixel 8",
  author: "Staff",
  isUnverified: false,
  history: [
    ...device().history,
    { value: "Pixel 8", author: "Staff", staffEmail: "staff@northside.test", recordedAt: "2026-12-03T19:00:00Z" },
    { value: null, author: "Staff", staffEmail: null, recordedAt: "2026-12-03T19:05:00Z" },
  ],
});

function backend(current = handling(), fields: IntakeField[] = [device()], enabled = true) {
  const state = { handling: current, fields, saved: [] as [string, unknown][], resumed: 0, fails: false };
  server.use(...signedIn);
  server.use(
    http.get("*/api/shop/assistant", () => HttpResponse.json({ enabled, isAvailable: true })),
    http.get("*/api/conversations", () =>
      HttpResponse.json({
        items: [
          {
            id: ID,
            contactAddress: "+15550142",
            isOptedOut: false,
            lastActivityAt: "2026-12-03T18:30:00Z",
            latestMessage: null,
            handling: state.handling,
          },
        ],
        nextCursor: null,
      }),
    ),
    http.get("*/api/conversations/:id/messages", () =>
      HttpResponse.json({
        contactAddress: "+15550142",
        isOptedOut: false,
        handling: state.handling,
        items: ["Staff", "Assistant", "Confirmation"].map((origin) => ({
          id: origin,
          direction: "Outbound",
          text: `from ${origin}`,
          at: "2026-12-03T18:30:00Z",
          status: "Sent",
          clientMessageId: null,
          origin,
          photos: [],
        })),
        nextCursor: null,
      }),
    ),
    http.get("*/api/conversations/:id/intake", () => HttpResponse.json({ fields: state.fields })),
    http.put("*/api/conversations/:id/intake/:field", async ({ params, request }) => {
      state.saved.push([String(params.field), await request.json()]);
      if (state.fails) return problem(500, "Broken");
      state.fields = [corrected];
      return new HttpResponse(null, { status: 204 });
    }),
    http.post("*/api/conversations/:id/resume", () => {
      state.resumed += 1;
      state.handling = { ...handling(), hazardReportedAt: state.handling.hazardReportedAt };
      return new HttpResponse(null, { status: 204 });
    }),
  );
  return state;
}

const panel = () => screen.findByRole("group", { name: "Who answers" });
const deviceGroup = () => screen.findByRole("group", { name: "Device" });

describe("who answers", () => {
  it.each([
    ["current", { handledBy: "Staff", reason: "Handoff", needsAttention: true, hazardNeedsAttention: true }, "Possible hazard: needs attention now"],
    ["current, with the assistant answering", { needsAttention: true, hazardNeedsAttention: true }, "Possible hazard: needs attention now"],
    ["historical", {}, "Possible hazard earlier"],
  ])("a %s hazard is told apart in the inbox", async (_, values, text) => {
    backend(handling({ ...values, hazardReportedAt: "2026-12-03T18:30:00Z" }));
    renderApp("/inbox");
    expect(await screen.findByText(text)).toBeInTheDocument();
    expect(screen.getAllByText(/Possible hazard/)).toHaveLength(1);
  });

  it("another reason for attention does not look like the earlier hazard", async () => {
    backend(handling({ handledBy: "Staff", reason: "Handoff", needsAttention: true, hazardReportedAt: "2026-12-03T18:30:00Z" }));
    renderApp("/inbox");
    expect(await screen.findByText("Needs attention")).toBeInTheDocument();
    expect(screen.getByText("Possible hazard earlier")).toBeInTheDocument();
    expect(await screen.findByText("Staff answer")).toBeInTheDocument();
  });

  it("resuming clears the alert, keeps the history and lets the assistant answer", async () => {
    const state = backend(
      handling({
        handledBy: "Staff",
        reason: "Handoff",
        needsAttention: true,
        hazardNeedsAttention: true,
        hazardReportedAt: "2026-12-03T18:30:00Z",
      }),
    );
    renderApp(`/inbox/${ID}`);
    expect(await screen.findByText("Possible hazard: needs attention now.")).toBeInTheDocument();
    expect(await panel()).toHaveTextContent("Staff answer: the assistant handed it over.");
    await userEvent.click(await screen.findByRole("button", { name: "Let the assistant answer again" }));

    expect(await screen.findByText(/A possible hazard was reported earlier on Dec 3, 2026, 12:30 PM/)).toBeInTheDocument();
    expect(await panel()).toHaveTextContent("The assistant answers.");
    expect(screen.queryByText(/needs attention/i)).not.toBeInTheDocument();
    expect(state.resumed).toBe(1);
  });

  it("with the assistant off, only what needs attention can be marked", async () => {
    backend(handling({ handledBy: "Staff", reason: "ProposalRejected", needsAttention: true }), [], false);
    renderApp(`/inbox/${ID}`);
    await userEvent.click(await screen.findByRole("button", { name: "Mark as dealt with" }));
    await waitFor(() => expect(screen.queryByRole("button", { name: "Mark as dealt with" })).not.toBeInTheDocument());
    expect(await panel()).not.toHaveTextContent("The assistant answers.");
  });

  it("messages say who wrote them", async () => {
    backend(handling(), []);
    renderApp(`/inbox/${ID}`);
    await screen.findByText("from Staff");
    expect(await screen.findByText(/^Shop, Dec/)).toBeInTheDocument();
    expect(screen.getByText(/^Assistant, Dec/)).toBeInTheDocument();
    expect(screen.getByText(/^Shop, confirmation, Dec/)).toBeInTheDocument();
  });
});

describe("intake", () => {
  it("keeps what the assistant noted beside the correction, with its author and history", async () => {
    const state = backend();
    renderApp(`/inbox/${ID}`);
    expect(await deviceGroup()).toHaveTextContent("Noted by the assistant, unverified");
    await userEvent.click(screen.getByRole("button", { name: "Correct device" }));
    const box = screen.getByLabelText("Correct: Device");
    await userEvent.clear(box);
    expect(screen.getByRole("button", { name: "Save" })).toBeDisabled();
    await userEvent.type(box, "Pixel 8");
    await userEvent.click(screen.getByRole("button", { name: "Save" }));

    expect(await screen.findByText("The assistant noted: Pixel 7")).toBeInTheDocument();
    expect(state.saved).toEqual([["Device", { value: "Pixel 8" }]]);
    expect(await deviceGroup()).toHaveTextContent("From staff");
    const history = screen.getByRole("list", { name: "History of Device", hidden: true });
    const entries = within(history).getAllByRole("listitem", { hidden: true });
    expect(entries.map((e) => e.textContent)).toEqual([
      "Pixel 7 Assistant, Dec 3, 2026, 12:30 PM",
      "Pixel 8 staff@northside.test, Dec 3, 2026, 1:00 PM",
      "Cleared Staff (account removed), Dec 3, 2026, 1:05 PM",
    ]);
  });

  it("names what a customer typed at the counter as theirs, unverified", async () => {
    backend(handling(), [
      device({
        author: "Customer",
        assistantValue: null,
        history: [{ value: "Pixel 7", author: "Customer", staffEmail: null, recordedAt: "2026-12-03T18:30:00Z" }],
      }),
    ]);
    renderApp(`/inbox/${ID}`);
    expect(await deviceGroup()).toHaveTextContent("Typed by the customer at the counter, unverified");
    const history = screen.getByRole("list", { name: "History of Device", hidden: true });
    expect(within(history).getByRole("listitem", { hidden: true })).toHaveTextContent(
      "Pixel 7 Customer at the counter, Dec 3, 2026, 12:30 PM",
    );
  });

  it("clears a field, and keeps the text when saving fails or another correction arrives", async () => {
    const state = backend();
    state.fails = true;
    const { queryClient } = renderApp(`/inbox/${ID}`);
    await userEvent.click(await screen.findByRole("button", { name: "Correct device" }));
    await userEvent.type(screen.getByLabelText("Correct: Device"), "!");
    await userEvent.click(screen.getByRole("button", { name: "Clear the field" }));
    expect(await screen.findByText("Could not save this. Try again.")).toBeInTheDocument();
    expect(state.saved).toEqual([["Device", { value: null }]]);

    state.fields = [corrected];
    await act(() => queryClient.refetchQueries({ queryKey: ["intake", ID] }));
    expect(await screen.findByText(/^This has changed since you began/)).toBeInTheDocument();
    expect(screen.getByLabelText("Correct: Device")).toHaveValue("Pixel 7!");
  });

  it("marks a photo observation as unverified, and shows empty and cleared fields", async () => {
    backend(handling(), [
      device({ value: null, author: null, assistantValue: null, isUnverified: false, history: [] }),
      device({ field: "Symptoms", value: null, author: "Staff", isUnverified: false }),
      device({ field: "PhotoObservation" }),
    ]);
    renderApp(`/inbox/${ID}`);
    expect(await deviceGroup()).toHaveTextContent("Nothing recorded");
    expect(screen.getByRole("group", { name: "Symptoms" })).toHaveTextContent("Cleared by staff");
    expect(screen.getByRole("group", { name: "Seen in a photo" })).toHaveTextContent("AI observation, unverified");
  });
});

describe("the assistant's switch", () => {
  const open = async (roles: string[], enabled: boolean, isAvailable: boolean) => {
    const state = { enabled, sent: [] as unknown[] };
    server.use(
      http.get("*/api/auth/me", () => HttpResponse.json({ ...session, roles })),
      ...signedIn.slice(1),
    );
    server.use(
      http.get("*/api/shop/assistant", () => HttpResponse.json({ enabled: state.enabled, isAvailable })),
      http.put("*/api/shop/assistant", async ({ request }) => {
        const body = (await request.json()) as { enabled: boolean };
        state.sent.push(body);
        state.enabled = body.enabled;
        return new HttpResponse(null, { status: 204 });
      }),
    );
    renderApp("/settings/assistant");
    await screen.findByText(`The assistant is ${enabled ? "on" : "off"}.`);
    return state;
  };

  it("is the owner's", async () => {
    const state = await open(["Owner"], false, true);
    await userEvent.click(screen.getByRole("button", { name: "Turn the assistant on" }));
    expect(await screen.findByText("The assistant is on.")).toBeInTheDocument();
    expect(state.sent).toEqual([{ enabled: true }]);
  });

  it("is only shown to staff", async () => {
    await open(["Staff"], true, true);
    expect(screen.getByText("Only the shop owner can change this.")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: /Turn the assistant/ })).not.toBeInTheDocument();
  });

  it("cannot be turned on without an assistant", async () => {
    await open(["Owner"], false, false);
    expect(screen.getByText("This installation has no assistant, so nothing is answered.")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: /Turn the assistant/ })).not.toBeInTheDocument();
  });
});
