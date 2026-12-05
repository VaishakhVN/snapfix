import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { http, HttpResponse } from "msw";
import type { Appointment, BookingTerms, ConfirmProposalRequest, Proposal, Service } from "../../api/client";
import {
  CHANGES_NOT_ACCEPTED,
  CONTACT_OPTED_OUT,
  PROPOSAL_DECIDED,
  SERVICE_UNAVAILABLE,
  SHOP_CONFIGURATION,
  SLOT_UNAVAILABLE,
  TERMS_CHANGED,
} from "../../api/problemTypes";
import { refetchAndRender } from "../../test/queries";
import { renderApp } from "../../test/render";
import { problem, server, shop, signedIn } from "../../test/server";

const CONVERSATION = "0198a1b2-0000-7000-8000-00000000000a";
const SCREEN = "0198a1b2-0000-7000-8000-0000000000s1";
const BATTERY = "0198a1b2-0000-7000-8000-0000000000s2";

const terms = (values: Partial<BookingTerms> = {}): BookingTerms => ({
  name: "Screen repair",
  durationMinutes: 60,
  estimateKind: "Priced",
  estimateMin: "50.00",
  estimateMax: "90.00",
  estimateCurrency: "USD",
  ...values,
});

const proposal = (values: Partial<Proposal> = {}): Proposal => ({
  id: "0198a1b2-0000-7000-8000-0000000000p1",
  conversationId: CONVERSATION,
  contactAddress: "+15550142",
  isOptedOut: false,
  serviceId: SCREEN,
  time: { startsAt: "2026-12-07T10:00:00-06:00", endsAt: "2026-12-07T11:00:00-06:00", timeZone: "America/Chicago" },
  terms: terms(),
  currentTerms: terms(),
  createdAt: "2026-12-03T18:30:00Z",
  ...values,
});

const appointment = (values: Partial<Appointment> = {}): Appointment => ({
  id: "0198a1b2-0000-7000-8000-0000000000a1",
  conversationId: CONVERSATION,
  contactAddress: "+15550142",
  serviceId: SCREEN,
  time: proposal().time,
  terms: terms(),
  confirmation: "Sent",
  warnings: [],
  ...values,
});

const service = (id: string, name: string): Service => ({
  id,
  version: 1,
  name,
  durationMinutes: 60,
  priceMin: "20.00",
  priceMax: "20.00",
  currency: "USD",
});

function backend(first: Proposal | null = proposal()) {
  const state = {
    proposals: first ? [first] : [],
    appointments: [] as Appointment[],
    confirms: [] as ConfirmProposalRequest[],
    rejects: 0,
    onConfirm: null as null | (() => Response),
    onCancel: () => HttpResponse.json({ confirmation: "Sent", customerMayHaveConfirmation: true }) as Response,
  };
  server.use(...signedIn);
  server.use(
    http.get("*/api/conversations/:id/messages", () =>
      HttpResponse.json({
        contactAddress: "+15550142",
        isOptedOut: false,
        handling: {
          handledBy: "Assistant",
          reason: null,
          needsAttention: false,
          hazardReportedAt: null,
          hazardNeedsAttention: false,
        },
        items: [],
        nextCursor: null,
      }),
    ),
    http.get("*/api/proposals", ({ request }) => {
      const id = new URL(request.url).searchParams.get("conversationId");
      return HttpResponse.json({ items: state.proposals.filter((p) => !id || p.conversationId === id), hasMore: false });
    }),
    http.get("*/api/appointments", () => HttpResponse.json({ items: state.appointments, hasMore: false })),
    http.get("*/api/shop/services", () =>
      HttpResponse.json([service(BATTERY, "Battery"), service(SCREEN, "Screen repair")]),
    ),
    http.get("*/api/availability", ({ request }) =>
      HttpResponse.json({
        serviceId: new URL(request.url).searchParams.get("serviceId"),
        timeZone: "America/Chicago",
        from: "2026-12-07",
        to: "2026-12-13",
        bookableFrom: "2026-12-03",
        bookableTo: "2026-12-31",
        slots: [
          {
            start: "2026-12-08T09:00:00-06:00",
            end: "2026-12-08T10:00:00-06:00",
            startIsAmbiguous: false,
            endIsAmbiguous: false,
          },
        ],
      }),
    ),
    http.post("*/api/proposals/:id/confirm", async ({ request }) => {
      state.confirms.push((await request.json()) as ConfirmProposalRequest);
      const refused = state.onConfirm?.();
      if (refused) return refused;
      const isSilent = state.confirms.at(-1)?.acknowledgesNoMessage ?? false;
      state.proposals = [];
      return HttpResponse.json({ appointmentId: "a", messageQueued: !isSilent }, { status: 201 });
    }),
    http.post("*/api/proposals/:id/reject", () => {
      state.rejects += 1;
      state.proposals = [];
      return new HttpResponse(null, { status: 204 });
    }),
    http.post("*/api/appointments/:id/cancel", () => {
      state.appointments = [];
      return state.onCancel();
    }),
  );
  return state;
}

const review = () => screen.findByRole("article", { name: "Request of +15550142" });
const confirmButton = () => screen.getByRole("button", { name: "Confirm appointment" });
const acceptance = () => screen.getByRole("checkbox", { name: "I accept exactly these terms and this time" });
const silence = () => screen.getByRole("checkbox", { name: /^Book without a message/ });
const toBeBooked = () => screen.getByText("To be booked").parentElement as HTMLElement;

/** Both places share their components, and this keeps it so. */
describe.each([
  ["the shop-wide page", "/bookings"],
  ["the conversation", `/inbox/${CONVERSATION}`],
])("requests in %s", (_, route) => {
  const open = async () => {
    const app = renderApp(route);
    await review();
    return { poll: () => refetchAndRender(app.queryClient, { queryKey: ["bookings"] }) };
  };

  it("are confirmed exactly as shown", async () => {
    const state = backend();
    await open();

    expect(screen.getAllByText(/Screen repair, 1 h, Price range \$50\.00 – \$90\.00/)).toHaveLength(2);
    expect(screen.getAllByText(/Mon, Dec 7, 2026, 10:00 AM \(UTC−06:00\)/)).toHaveLength(2);
    expect(screen.queryByRole("checkbox")).not.toBeInTheDocument();
    await userEvent.click(confirmButton());

    expect(await screen.findByText("Booked for +15550142. The confirmation is on its way.")).toBeInTheDocument();
    expect(await screen.findByText("No request is waiting.")).toBeInTheDocument();
    expect(state.confirms).toEqual([
      {
        serviceId: SCREEN,
        startsAt: "2026-12-07T10:00:00-06:00",
        endsAt: "2026-12-07T11:00:00-06:00",
        terms: terms(),
        acceptsChanges: false,
        acknowledgesNoMessage: false,
      },
    ]);
  });

  it("need fresh acceptance when the price changes again between the review and the click", async () => {
    const state = backend(proposal({ currentTerms: terms({ estimateMax: "95.00" }) }));
    await open();
    expect(confirmButton()).toBeDisabled();
    await userEvent.click(acceptance());
    state.onConfirm = () => {
      state.proposals = [proposal({ currentTerms: terms({ estimateMax: "120.00" }) })];
      state.onConfirm = null;
      return problem(409, "The service has changed since it was shown.", TERMS_CHANGED);
    };
    await userEvent.click(confirmButton());

    expect(await screen.findByText("The service changed while you were reviewing. Check the latest terms.")).toBeInTheDocument();
    expect(toBeBooked()).toHaveTextContent("$50.00 – $120.00");
    expect(screen.getByText("The customer saw").parentElement).toHaveTextContent("$50.00 – $90.00");
    expect(acceptance()).not.toBeChecked();
    expect(confirmButton()).toBeDisabled();
    await userEvent.click(acceptance());
    await userEvent.click(confirmButton());

    expect(await screen.findByText(/^Booked for/)).toBeInTheDocument();
    expect(state.confirms.map((c) => [c.terms.estimateMax, c.acceptsChanges])).toEqual([
      ["95.00", true],
      ["120.00", true],
    ]);
  });

  it("lose their acceptance when a poll brings other terms", async () => {
    const state = backend(proposal({ currentTerms: terms({ estimateMax: "95.00" }) }));
    const { poll } = await open();
    await userEvent.click(acceptance());
    expect(confirmButton()).toBeEnabled();
    await poll();
    expect(acceptance()).toBeChecked();

    state.proposals = [proposal({ currentTerms: terms({ durationMinutes: 90 }) })];
    await poll();

    // The new terms are on screen, and what was accepted before them no longer counts.
    expect(screen.getAllByText(/Screen repair, 1 h 30 min/).length).toBeGreaterThan(0);
    expect(acceptance()).not.toBeChecked();
    expect(confirmButton()).toBeDisabled();
    expect(state.confirms).toEqual([]);
  });

  it.each([
    [SERVICE_UNAVAILABLE, "This service is not offered any more. Choose another.", true],
    [SLOT_UNAVAILABLE, "This time is not available any more. Choose another.", true],
    [TERMS_CHANGED, "The service changed while you were reviewing. Check the latest terms.", false],
    [CHANGES_NOT_ACCEPTED, "This differs from what the customer saw. Nothing was booked.", false],
    [CONTACT_OPTED_OUT, "The customer has opted out of messages. Nothing was booked.", false],
    [SHOP_CONFIGURATION, "The shop’s settings have an error. Nothing was booked.", false],
    [undefined, "Could not tell whether this was saved. Trying again is safe: nothing is booked twice.", false],
  ])("say why they were refused: %s", async (type, text, picks) => {
    const state = backend();
    state.onConfirm = () => problem(type === undefined ? 500 : 409, "Refused", type);
    await open();
    await userEvent.click(confirmButton());

    expect(await screen.findByText(text)).toBeInTheDocument();
    expect(await review()).toBeInTheDocument();
    expect(screen.queryAllByRole("combobox", { name: "Service" })).toHaveLength(picks ? 1 : 0);
  });

  it("disappear, with the reason, when someone else decided them", async () => {
    const state = backend();
    state.onConfirm = () => {
      state.proposals = [];
      return problem(409, "Decided", PROPOSAL_DECIDED);
    };
    await open();
    await userEvent.click(confirmButton());

    expect(await screen.findByText("This request was already decided, or the customer replaced it.")).toBeInTheDocument();
    expect(await screen.findByText("No request is waiting.")).toBeInTheDocument();
  });

  it("can be accepted when only the server sees the difference", async () => {
    const state = backend();
    state.onConfirm = () => {
      state.onConfirm = null;
      return problem(409, "Differs", CHANGES_NOT_ACCEPTED);
    };
    await open();
    await userEvent.click(confirmButton());
    expect(await screen.findByText("Different from what the customer saw: the shop’s clock.")).toBeInTheDocument();
    await waitFor(() => expect(acceptance()).toBeEnabled());
    expect(confirmButton()).toBeDisabled();
    await userEvent.click(acceptance());
    await userEvent.click(confirmButton());

    expect(await screen.findByText(/^Booked for/)).toBeInTheDocument();
    expect(state.confirms[1]?.acceptsChanges).toBe(true);
  });

  it("show the shop's new time zone and need acceptance of it", async () => {
    backend(proposal({ time: { ...proposal().time, timeZone: "America/New_York" } }));
    await open();

    expect(await screen.findByText("Different from what the customer saw: the shop’s time zone.")).toBeInTheDocument();
    expect(toBeBooked()).toHaveTextContent("Now Dec 7, 2026, 10:00 AM, America/Chicago");
    expect(confirmButton()).toBeDisabled();
  });

  it("need an acknowledgement when the customer opted out, also during the review", async () => {
    const state = backend();
    state.onConfirm = () => {
      state.proposals = [proposal({ isOptedOut: true })];
      state.onConfirm = null;
      return problem(409, "Opted out", CONTACT_OPTED_OUT);
    };
    await open();
    await userEvent.click(confirmButton());

    await waitFor(() => expect(silence()).toBeEnabled());
    expect(confirmButton()).toBeDisabled();
    await userEvent.click(silence());
    await userEvent.click(confirmButton());

    expect(
      await screen.findByText("Booked for +15550142. No message is sent: tell the customer yourself."),
    ).toBeInTheDocument();
    expect(state.confirms.map((c) => c.acknowledgesNoMessage)).toEqual([false, true]);
  });

  it("can be booked for another service and time, which must be accepted", async () => {
    const state = backend();
    await open();
    await userEvent.click(screen.getByRole("button", { name: "Choose another service or time" }));
    await userEvent.selectOptions(await screen.findByRole("combobox", { name: "Service" }), BATTERY);
    await userEvent.click(await screen.findByRole("button", { name: "9:00 AM – 10:00 AM" }));

    expect(toBeBooked()).toHaveTextContent("Battery, 1 h, Fixed price $20.00");
    expect(toBeBooked()).toHaveTextContent("Tue, Dec 8, 2026, 9:00 AM (UTC−06:00)");
    expect(screen.getByText("Different from what the customer saw: another service, the service’s terms, another time.")).toBeInTheDocument();
    await userEvent.click(acceptance());
    await userEvent.click(confirmButton());

    expect(await screen.findByText(/^Booked for/)).toBeInTheDocument();
    expect(state.confirms).toEqual([
      {
        serviceId: BATTERY,
        startsAt: "2026-12-08T09:00:00-06:00",
        endsAt: "2026-12-08T10:00:00-06:00",
        terms: terms({ name: "Battery", estimateMin: "20.00", estimateMax: "20.00" }),
        acceptsChanges: true,
        acknowledgesNoMessage: false,
      },
    ]);
  });

  it("cannot be confirmed for an archived service", async () => {
    backend(proposal({ currentTerms: null }));
    await open();
    expect(toBeBooked()).toHaveTextContent("This service is not offered any more.");
    expect(confirmButton()).toBeDisabled();
  });

  it("are rejected only after saying that no message is sent", async () => {
    const state = backend();
    await open();
    await userEvent.click(screen.getByRole("button", { name: "Reject…" }));
    expect(state.rejects).toBe(0);
    const dialog = screen.getByRole("alertdialog", { name: "Reject the request" });
    expect(dialog).toHaveTextContent("No message is sent.");
    await userEvent.click(within(dialog).getByRole("button", { name: "Reject the request" }));

    expect(await screen.findByText(/^Rejected the request of \+15550142/)).toBeInTheDocument();
    expect(state.rejects).toBe(1);
  });

  it.each([
    [true, "Cancelled. +15550142 may have the confirmation, and no message tells them: contact them yourself."],
    [false, "Cancelled. +15550142 got no confirmation, and no message is sent."],
  ])("appointments say what cancelling leaves to do (customer may have the confirmation: %s)", async (mayHave, text) => {
    const state = backend(null);
    state.appointments = [appointment({ warnings: ["Closed", "ServiceChanged"] })];
    state.onCancel = () => HttpResponse.json({ confirmation: "x", customerMayHaveConfirmation: mayHave });
    renderApp(route);

    expect(await screen.findByText("The shop is closed then · The service has changed since")).toBeInTheDocument();
    expect(screen.getByText("Confirmation sent")).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Cancel appointment…" }));
    const dialog = screen.getByRole("alertdialog", { name: "Cancel the appointment" });
    expect(dialog).toHaveTextContent("No message is sent to the customer");
    await userEvent.click(within(dialog).getByRole("button", { name: "Cancel the appointment" }));

    expect(await screen.findByText(text)).toBeInTheDocument();
    expect(await screen.findByText("No upcoming appointments.")).toBeInTheDocument();
  });
});

it("shows a request only in its own conversation", async () => {
  backend(proposal({ conversationId: "0198a1b2-0000-7000-8000-00000000000b" }));
  renderApp(`/inbox/${CONVERSATION}`);
  expect(await screen.findByText("No request is waiting.")).toBeInTheDocument();
  expect(shop.timeZone).toBe("America/Chicago");
});
