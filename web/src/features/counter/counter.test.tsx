import { act, fireEvent, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { http, HttpResponse } from "msw";
import type {
  CounterBooking,
  CounterOffer,
  CounterOutcome,
  CounterRequestRequest,
  CounterService,
  CounterSession,
} from "../../api/client";
import { SLOT_UNAVAILABLE } from "../../api/problemTypes";
import { problem, server, session as owner } from "../../test/server";
import { renderApp } from "../../test/render";
import { COUNTER_STAGE, IDLE_MS, IDLE_WARNING_MS, POLL_MS } from "./counter";

const device = { ...owner, email: "counter@northside.test", roles: ["Counter"] };

const SCREEN: CounterService = {
  id: "svc-screen",
  terms: {
    name: "Screen repair",
    durationMinutes: 60,
    estimateKind: "Priced",
    estimateMin: "50",
    estimateMax: "90",
    estimateCurrency: "USD",
  },
  estimateText: "USD 50.00 to 90.00",
};

const booking = (timeText: string, name = SCREEN.terms.name): CounterBooking => ({
  serviceId: SCREEN.id,
  time: { startsAt: "2026-12-07T10:00:00-06:00", endsAt: "2026-12-07T11:00:00-06:00", timeZone: "America/Chicago" },
  terms: { ...SCREEN.terms, name },
  timeText,
  estimateText: SCREEN.estimateText,
});

const offer = (id: string, timeText: string): CounterOffer => ({ offerId: id, booking: booking(timeText) });

const MONDAY = "Monday 7 December, 10:00 to 11:00";
const TUESDAY = "Tuesday 8 December, 14:00 to 15:00";
const HANDOFF = "Please stop using the device and keep it away from anything that can burn. Staff will help you now.";

interface Recorded {
  path: string;
  method: string;
  body: unknown;
}

/** A counter API with one customer at a time; each start opens the next session. */
function backend() {
  const state = {
    sessions: 0,
    stage: "Intake",
    handoffText: null as string | null,
    /** Given by the next intake. */
    hazard: null as string | null,
    outcome: null as CounterOutcome | null,
    services: [SCREEN],
    offers: [offer("offer-1", MONDAY), offer("offer-2", TUESDAY)],
    calls: [] as Recorded[],
    onIntake: null as null | (() => Response | undefined),
    onRequest: null as null | ((body: CounterRequestRequest) => Response | undefined),
    onPoll: null as null | (() => Promise<Response | undefined> | Response | undefined),
  };
  const current = (): CounterSession => ({
    sessionId: `session-${state.sessions}`,
    reference: `K-REF0000${state.sessions}`,
    stage: state.stage,
    handoffText: state.handoffText,
    outcome: state.outcome,
    idleExpiresAt: "2026-12-04T19:10:00Z",
    expiresAt: "2026-12-04T19:30:00Z",
  });
  const record = async (request: Request, path: string) => {
    const text = request.method === "GET" ? "" : await request.text();
    state.calls.push({ path, method: request.method, body: text ? JSON.parse(text) : undefined });
  };
  const own = (id: unknown) => id === `session-${state.sessions}`;
  const ended = () => problem(404, "This session has ended or does not exist.");

  server.use(
    http.get("*/api/auth/me", () => HttpResponse.json(device)),
    http.post("*/api/auth/logout", () => new HttpResponse(null, { status: 204 })),
    http.get("*/api/shop", ({ request }) => {
      void record(request, "/api/shop");
      return problem(403, "Forbidden");
    }),
    http.post("*/api/counter/sessions", async ({ request }) => {
      await record(request, "start");
      state.sessions += 1;
      state.stage = "Intake";
      state.handoffText = null;
      state.outcome = null;
      return HttpResponse.json(current());
    }),
    http.get("*/api/counter/services", () => HttpResponse.json({ items: state.services })),
    http.get("*/api/counter/sessions/:id", async ({ request, params }) => {
      await record(request, "read");
      const answer = await state.onPoll?.();
      if (answer) return answer;
      return own(params.id) ? HttpResponse.json(current()) : ended();
    }),
    http.post("*/api/counter/sessions/:id/intake", async ({ request, params }) => {
      await record(request, "intake");
      if (!own(params.id)) return ended();
      const answer = state.onIntake?.();
      if (answer) return answer;
      state.handoffText = state.hazard;
      state.stage = state.hazard ? "HandedToStaff" : "ChooseTime";
      return HttpResponse.json(current());
    }),
    http.post("*/api/counter/sessions/:id/times", async ({ request, params }) => {
      await record(request, "times");
      if (!own(params.id)) return ended();
      return HttpResponse.json({ items: state.offers });
    }),
    http.post("*/api/counter/sessions/:id/request", async ({ request, params }) => {
      await record(request, "request");
      if (!own(params.id)) return ended();
      const body = state.calls.at(-1)?.body as CounterRequestRequest;
      const answer = state.onRequest?.(body);
      if (answer) return answer;
      const chosen = state.offers.find((o) => o.offerId === body.offerId);
      if (!chosen) return problem(409, "Not offered.", SLOT_UNAVAILABLE);
      state.stage = "Submitted";
      state.outcome = { status: "Pending", requested: chosen.booking, booked: null };
      return HttpResponse.json(current());
    }),
    http.post("*/api/counter/sessions/:id/close", async ({ request }) => {
      await record(request, "close");
      return new HttpResponse(null, { status: 204 });
    }),
  );
  const calls = (path: string) => state.calls.filter((call) => call.path === path);
  return { state, calls };
}

const button = (name: string) => screen.getByRole("button", { name });
const heading = (name: string) => screen.findByRole("heading", { name, level: 1 });

async function start() {
  renderApp("/counter");
  await userEvent.click(await screen.findByRole("button", { name: "Start" }));
  await heading("Your device");
}

async function describeDevice() {
  await userEvent.type(screen.getByLabelText("Device"), "Pixel 7");
  await userEvent.type(screen.getByLabelText("What is wrong?"), "Cracked screen");
  await userEvent.click(button("Next"));
  await heading("A few safety questions");
}

async function answerSafety(answer: "Yes" | "No" = "No") {
  for (const group of screen.getAllByRole("group")) {
    await userEvent.click(within(group).getByRole("radio", { name: answer }));
  }
  await userEvent.click(button("Continue"));
}

async function chooseTime(time = MONDAY) {
  await heading("Choose a service");
  await userEvent.click(await screen.findByRole("button", { name: /Screen repair/ }));
  await heading("Choose a time");
  await userEvent.click(button(time));
  await heading("Your details");
}

async function giveDetails(name = "Ada Lovelace", phone = "+1 555 0100") {
  await userEvent.type(screen.getByLabelText("Name"), name);
  await userEvent.type(screen.getByLabelText("Phone"), phone);
  await userEvent.click(button("Send request"));
}

async function requestAs(name?: string, phone?: string) {
  await start();
  await describeDevice();
  await answerSafety();
  await chooseTime();
  await giveDetails(name, phone);
  await heading("Request sent");
}

/** Advances fake timers inside act, letting the requests they start finish. */
const advance = (ms: number) => act(async () => void (await vi.advanceTimersByTimeAsync(ms)));
/** Before rendering, so that every timer is fake. They still advance with real time, for the user events and queries. */
const useFakeTimers = () =>
  vi.useFakeTimers({ toFake: ["setTimeout", "clearTimeout", "setInterval", "clearInterval"], shouldAdvanceTime: true });

afterEach(() => vi.useRealTimers());

describe("who sees the counter", () => {
  it("sends a counter device from the staff pages to the counter before any staff page asks the server", async () => {
    const api = backend();
    renderApp("/");

    expect(await heading("Book a repair")).toBeInTheDocument();
    expect(screen.queryByRole("navigation", { name: "Main" })).not.toBeInTheDocument();
    expect(api.calls("/api/shop")).toHaveLength(0);
  });

  it("tells owners and staff that the page is for the tablet", async () => {
    server.use(http.get("*/api/auth/me", () => HttpResponse.json(owner)));
    renderApp("/counter");

    expect(await heading("This page is for the counter tablet")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Start" })).not.toBeInTheDocument();
  });

  it("sends the tablet to the sign-in page when its sign-in has ended", async () => {
    backend();
    server.use(http.post("*/api/counter/sessions", () => problem(401, "Unauthorized")));
    renderApp("/counter");
    await userEvent.click(await screen.findByRole("button", { name: "Start" }));

    expect(await screen.findByRole("heading", { name: "Sign in to SnapFix" })).toBeInTheDocument();
  });

  it("sends a signed-out tablet to the sign-in page", async () => {
    renderApp("/counter");

    expect(await screen.findByRole("heading", { name: "Sign in to SnapFix" })).toBeInTheDocument();
  });
});

describe("a customer's request", () => {
  it("goes through the device, the safety questions, a time and the customer's details", async () => {
    const api = backend();
    await start();
    await describeDevice();

    // No answer is chosen for the customer, and all three are needed.
    const radios = screen.getAllByRole("radio");
    expect(radios).toHaveLength(6);
    radios.forEach((radio) => expect(radio).not.toBeChecked());
    expect(button("Continue")).toBeDisabled();
    const [first, second] = screen.getAllByRole("group") as [HTMLElement, HTMLElement, HTMLElement];
    await userEvent.click(within(first).getByRole("radio", { name: "No" }));
    await userEvent.click(within(second).getByRole("radio", { name: "No" }));
    expect(button("Continue")).toBeDisabled();

    await answerSafety("No");
    expect(api.calls("intake")[0]?.body).toEqual({
      device: "Pixel 7",
      problem: "Cracked screen",
      urgentSigns: false,
      batteryProblem: false,
      liquidContact: false,
    });

    await chooseTime(TUESDAY);
    expect(api.calls("times")[0]?.body).toEqual({ serviceId: SCREEN.id, from: null });
    expect(screen.getByText(TUESDAY)).toBeInTheDocument();

    await giveDetails();
    await heading("Request sent");
    const sent = api.calls("request")[0]?.body as CounterRequestRequest;
    expect(sent).toMatchObject({ offerId: "offer-2", name: "Ada Lovelace", phone: "+1 555 0100" });
    expect(sent.submissionId).toMatch(/^[0-9a-f-]{36}$/);
    expect(screen.getByText("K-REF00001")).toBeInTheDocument();
    const appointment = screen.getByRole("region", { name: "Your appointment" });
    expect(appointment).toHaveTextContent("Waiting for staff");
    expect(appointment).toHaveTextContent(TUESDAY);
  });

  it("never autocompletes what a customer types", async () => {
    backend();
    await start();
    expect(screen.getByLabelText("Device")).toHaveAttribute("autocomplete", "off");
    expect(screen.getByLabelText("What is wrong?")).toHaveAttribute("autocomplete", "off");
    await describeDevice();
    await answerSafety();
    await chooseTime();
    expect(screen.getByLabelText("Name")).toHaveAttribute("autocomplete", "off");
    expect(screen.getByLabelText("Phone")).toHaveAttribute("autocomplete", "off");
  });

  it("shows the server's handoff text, as it is, and offers no time", async () => {
    const api = backend();
    api.state.hazard = HANDOFF;
    await start();
    await describeDevice();
    await answerSafety("Yes");

    expect(await heading("Please wait for staff")).toBeInTheDocument();
    expect(screen.getByText(HANDOFF)).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: /Screen repair/ })).not.toBeInTheDocument();
    expect(api.calls("times")).toHaveLength(0);

    await userEvent.click(button("Finish"));
    expect(await heading("Book a repair")).toBeInTheDocument();
    expect(api.calls("close")).toHaveLength(1);
  });

  it("brings the device and problem back with the server's messages when it refuses them", async () => {
    const api = backend();
    api.state.onIntake = () =>
      HttpResponse.json(
        { status: 400, title: "Invalid", errors: { problem: ["1 to 1000 characters are required."] } },
        { status: 400 },
      );
    await start();
    await describeDevice();
    await answerSafety();

    expect(await heading("Your device")).toBeInTheDocument();
    expect(screen.getByLabelText("Device")).toHaveValue("Pixel 7");
    expect(screen.getByText("1 to 1000 characters are required.")).toBeInTheDocument();
  });

  it("lets the customer choose again when the time was taken, with a new attempt", async () => {
    const api = backend();
    api.state.onRequest = () => {
      api.state.onRequest = null;
      api.state.offers = [offer("offer-3", TUESDAY)];
      return problem(409, "This time can no longer be requested. Choose another time.", SLOT_UNAVAILABLE);
    };
    await start();
    await describeDevice();
    await answerSafety();
    await chooseTime(MONDAY);
    await giveDetails();

    expect(await heading("Choose a time")).toBeInTheDocument();
    expect(screen.getByRole("alert")).toHaveTextContent("That time was just taken. Please choose another.");
    expect(screen.queryByRole("button", { name: MONDAY })).not.toBeInTheDocument();
    expect(api.calls("times")).toHaveLength(2);

    await userEvent.click(button(TUESDAY));
    await giveDetails();
    await heading("Request sent");
    const [refused, accepted] = api.calls("request").map((call) => call.body as CounterRequestRequest);
    expect(accepted?.offerId).toBe("offer-3");
    expect(accepted?.submissionId).toBeDefined();
    expect(accepted?.submissionId).not.toBe(refused?.submissionId);
  });

  it("sends the same submission again after a failure, so the request is made once", async () => {
    const api = backend();
    api.state.onRequest = () => {
      api.state.onRequest = null;
      return HttpResponse.error();
    };
    await start();
    await describeDevice();
    await answerSafety();
    await chooseTime();
    await giveDetails();

    expect(await screen.findByRole("alert")).toHaveTextContent("could not reach");
    await userEvent.click(button("Send request"));
    await heading("Request sent");
    const [first, second] = api.calls("request").map((call) => call.body as CounterRequestRequest);
    expect(second?.submissionId).toBeDefined();
    expect(second?.submissionId).toBe(first?.submissionId);
  });

  it("shows the session as the server has it when another tap got there first", async () => {
    const api = backend();
    api.state.onRequest = () => {
      api.state.stage = "Submitted";
      api.state.outcome = { status: "Pending", requested: booking(MONDAY), booked: null };
      return problem(409, "A request was already submitted in this session.", COUNTER_STAGE);
    };
    await start();
    await describeDevice();
    await answerSafety();
    await chooseTime();
    await giveDetails();

    expect(await heading("Request sent")).toBeInTheDocument();
  });

  it("shows a neutral screen when the session has ended", async () => {
    const api = backend();
    await start();
    api.state.sessions += 1; // as if another start replaced it
    await describeDevice();
    await answerSafety();

    expect(await heading("This session has ended")).toBeInTheDocument();
    expect(screen.queryByText("Pixel 7")).not.toBeInTheDocument();
    await userEvent.click(button("Start again"));
    expect(await heading("Book a repair")).toBeInTheDocument();
  });
});

describe("the outcome", () => {
  it("shows what staff booked, not what the customer asked for", async () => {
    const api = backend();
    useFakeTimers();
    await requestAs();
    api.state.outcome = { status: "Confirmed", requested: booking(MONDAY), booked: booking(TUESDAY) };
    await advance(POLL_MS);

    const appointment = screen.getByRole("region", { name: "Your appointment" });
    expect(appointment).toHaveTextContent("Booked");
    expect(appointment).toHaveTextContent(TUESDAY);
    expect(appointment).not.toHaveTextContent(MONDAY);
    expect(appointment).toHaveTextContent("Staff changed this from what you asked for.");
  });

  it.each([
    ["Rejected", "Staff could not accept this request."],
    ["Cancelled", "This appointment was cancelled."],
    ["Withdrawn", "This request was withdrawn."],
  ])("says when the request was %s", async (status, text) => {
    const api = backend();
    useFakeTimers();
    await requestAs();
    api.state.outcome = { status, requested: booking(MONDAY), booked: null };
    await advance(POLL_MS);

    expect(screen.getByRole("region", { name: "Your appointment" })).toHaveTextContent(text);
  });

  it("keeps what it shows when a poll fails, and says so", async () => {
    const api = backend();
    useFakeTimers();
    await requestAs();
    api.state.onPoll = () => problem(500, "Boom");
    await advance(POLL_MS);

    expect(screen.getByText(/What is shown may be out of date/)).toBeInTheDocument();
    expect(screen.getByRole("region", { name: "Your appointment" })).toHaveTextContent(MONDAY);
  });

  it("shows the neutral screen when the server ended the session", async () => {
    const api = backend();
    useFakeTimers();
    await requestAs();
    api.state.sessions += 1;
    await advance(POLL_MS);

    expect(screen.getByRole("heading", { name: "This session has ended" })).toBeInTheDocument();
    expect(screen.queryByText("K-REF00001")).not.toBeInTheDocument();
  });
});

describe("the next customer", () => {
  it("sees nothing of the previous one's after Finish", async () => {
    const api = backend();
    await requestAs("Ada Lovelace", "+1 555 0100");
    await userEvent.click(button("Finish"));
    expect(api.calls("close")).toHaveLength(1);

    await start();
    expect(screen.getByLabelText("Device")).toHaveValue("");
    expect(screen.getByLabelText("What is wrong?")).toHaveValue("");
    await describeDevice();
    screen.getAllByRole("radio").forEach((radio) => expect(radio).not.toBeChecked());
    await answerSafety();
    await chooseTime();
    expect(screen.getByLabelText("Name")).toHaveValue("");
    expect(screen.getByLabelText("Phone")).toHaveValue("");
    for (const old of ["Ada Lovelace", "+1 555 0100", "K-REF00001"]) {
      expect(document.body).not.toHaveTextContent(old);
    }
  });

  it("never sees a late answer for the previous session", async () => {
    const api = backend();
    useFakeTimers();
    await requestAs();
    let release = () => {};
    api.state.onPoll = async () => {
      await new Promise<void>((resolve) => (release = resolve));
      return HttpResponse.json({
        sessionId: "session-1",
        reference: "K-REF00001",
        stage: "Submitted",
        handoffText: null,
        outcome: { status: "Confirmed", requested: booking(MONDAY), booked: booking(MONDAY) },
        idleExpiresAt: "2026-12-04T19:10:00Z",
        expiresAt: "2026-12-04T19:30:00Z",
      });
    };
    await advance(POLL_MS); // the poll is now waiting
    fireEvent.click(button("Finish"));
    expect(screen.getByRole("heading", { name: "Book a repair" })).toBeInTheDocument();

    release();
    await advance(POLL_MS * 2);
    expect(screen.getByRole("heading", { name: "Book a repair" })).toBeInTheDocument();
    expect(document.body).not.toHaveTextContent("K-REF00001");
  });

  it("starts from nothing after a reload", async () => {
    const api = backend();
    const first = renderApp("/counter");
    await userEvent.click(await screen.findByRole("button", { name: "Start" }));
    await heading("Your device");
    first.unmount();

    renderApp("/counter");
    expect(await heading("Book a repair")).toBeInTheDocument();
    expect(api.calls("read")).toHaveLength(0);
    expect(api.calls("start")).toHaveLength(1);
  });
});

describe("an abandoned session", () => {
  it("leaves the screen after a while without a touch, however often the outcome is polled", async () => {
    const api = backend();
    useFakeTimers();
    await requestAs();
    fireEvent.pointerDown(screen.getByRole("heading", { name: "Request sent" })); // the last touch

    await advance(IDLE_MS - IDLE_WARNING_MS);
    expect(screen.getByRole("status")).toHaveTextContent("Still there?");
    expect(api.calls("read").length).toBeGreaterThanOrEqual(Math.floor((IDLE_MS - IDLE_WARNING_MS) / POLL_MS) - 1);

    await advance(IDLE_WARNING_MS);
    expect(screen.getByRole("heading", { name: "Book a repair" })).toBeInTheDocument();
    expect(document.body).not.toHaveTextContent("K-REF00001");
    expect(api.calls("close")).toHaveLength(1);

    // Nothing polls any more.
    const reads = api.calls("read").length;
    await advance(POLL_MS * 3);
    expect(api.calls("read")).toHaveLength(reads);
  });

  it("stays while the customer keeps touching the screen", async () => {
    backend();
    useFakeTimers();
    await start();
    fireEvent.pointerDown(screen.getByLabelText("Device"));

    await advance(IDLE_MS - 1_000);
    fireEvent.keyDown(screen.getByLabelText("Device"), { key: "a" });
    expect(screen.queryByRole("status")).not.toBeInTheDocument();
    await advance(IDLE_MS - 1_000);
    expect(screen.getByRole("heading", { name: "Your device" })).toBeInTheDocument();

    await advance(1_000);
    expect(screen.getByRole("heading", { name: "Book a repair" })).toBeInTheDocument();
  });

  it("does not time out the Start screen", async () => {
    const api = backend();
    useFakeTimers();
    renderApp("/counter");
    await heading("Book a repair");
    await advance(IDLE_MS * 2);

    expect(screen.getByRole("heading", { name: "Book a repair" })).toBeInTheDocument();
    expect(api.calls("close")).toHaveLength(0);
  });
});

describe("the tablet's sign-out", () => {
  it("is on the Start screen only, behind a confirmation", async () => {
    backend();
    renderApp("/counter");
    await userEvent.click(await screen.findByRole("button", { name: "Sign out this tablet" }));
    const dialog = screen.getByRole("alertdialog", { name: "Sign out this tablet" });
    await userEvent.click(within(dialog).getByRole("button", { name: "Sign out" }));

    await waitFor(() => expect(screen.getByRole("heading", { name: "Sign in to SnapFix" })).toBeInTheDocument());
  });

  it("is not offered once a customer has started", async () => {
    backend();
    await start();

    expect(screen.queryByRole("button", { name: "Sign out this tablet" })).not.toBeInTheDocument();
  });
});
