import { act, fireEvent, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { focusManager, onlineManager } from "@tanstack/react-query";
import { http, HttpResponse } from "msw";
import type { Availability, AvailableSlot, Closure, CreateClosureRequest, Service } from "../../api/client";
import { SHOP_CONFIGURATION } from "../../api/problemTypes";
import { problem, server, session, shop } from "../../test/server";
import { renderApp } from "../../test/render";
import { addDays } from "./availability";

const service = (id: string, name: string, durationMinutes: number): Service => ({
  id,
  version: 1,
  name,
  durationMinutes,
  priceMin: null,
  priceMax: null,
  currency: null,
});

const BATTERY = service("battery", "Battery", 30);
const SCREEN = service("screen", "Screen", 90);

const slot = (start: string, end: string, flags: Partial<AvailableSlot> = {}): AvailableSlot => ({
  start,
  end,
  startIsAmbiguous: false,
  endIsAmbiguous: false,
  ...flags,
});

const day = (date: string, start: string, end: string) => slot(`${date}T${start}:00-06:00`, `${date}T${end}:00-06:00`);

const BOTH = { startIsAmbiguous: true, endIsAmbiguous: true };
const TEN = day("2026-12-07", "10:00", "11:30");
const THIRTEEN = day("2026-12-07", "13:00", "14:30");
const NEXT_WEEK = day("2026-12-14", "09:00", "10:30");

interface Asked {
  readonly serviceId: string | null;
  readonly from: string | null;
  readonly to: string | null;
  /** Answers a held request. */
  readonly reply: (response: Response) => void;
}

/** A server whose today is 7 December 2026. It answers at once, or when told to while `hold` is set. */
function backend(options: { roles?: string[]; services?: Service[]; slots?: AvailableSlot[] } = {}) {
  const state = {
    services: options.services ?? [BATTERY, SCREEN],
    slots: options.slots ?? [TEN, THIRTEEN],
    bookableFrom: "2026-12-07",
    bookableTo: "2027-01-05",
    timeZone: "America/Chicago",
    hold: false,
    asked: [] as Asked[],
    listLoads: 0,
    closures: [] as Closure[],
    /** What the server would say now. */
    answer(serviceId: string | null, from: string | null = null, to: string | null = null): Availability {
      const first = from ?? state.bookableFrom;
      const last = to ?? addDays(first, 6);
      return {
        serviceId: serviceId ?? "",
        timeZone: state.timeZone,
        from: first,
        to: last,
        bookableFrom: state.bookableFrom,
        bookableTo: state.bookableTo,
        slots: state.slots.filter(({ start }) => {
          const date = start.slice(0, 10);
          return date >= first && date <= last && date >= state.bookableFrom && date <= state.bookableTo;
        }),
      };
    },
  };
  server.use(
    http.get("*/api/auth/me", () => HttpResponse.json({ ...session, roles: options.roles ?? ["Owner"] })),
    http.get("*/api/shop", () => HttpResponse.json(shop)),
    http.get("*/api/shop/services", () => {
      state.listLoads += 1;
      return HttpResponse.json(state.services);
    }),
    http.get("*/api/shop/closures", () => HttpResponse.json(state.closures)),
    http.post("*/api/shop/closures", async ({ request }) => {
      const created = { ...((await request.json()) as CreateClosureRequest), id: "new", version: 1 } as Closure;
      state.closures = [...state.closures, created];
      state.slots = state.slots.filter((s) => s !== TEN); // the closure covers the morning
      return HttpResponse.json(created, { status: 201 });
    }),
    http.get("*/api/availability", ({ request }) => {
      const query = new URL(request.url).searchParams;
      const serviceId = query.get("serviceId");
      const from = query.get("from");
      const to = query.get("to");
      return new Promise<Response>((reply) => {
        state.asked.push({ serviceId, from, to, reply });
        if (!state.hold) reply(HttpResponse.json(state.answer(serviceId, from, to)));
      });
    }),
  );
  return state;
}

type Backend = ReturnType<typeof backend>;

const selector = () => screen.getByRole("combobox", { name: "Service" });
const button = (name: string) => screen.getByRole("button", { name });
const click = async (name: string) => userEvent.click(await screen.findByRole("button", { name }));
const follow = async (name: string) => userEvent.click(screen.getByRole("link", { name }));
const range = () => screen.findByRole("heading", { level: 2 });
const dates = () => screen.queryAllByRole("heading", { level: 3 }).map((heading) => heading.textContent);
const times = () => screen.queryAllByRole("listitem").map((item) => item.textContent);
const datesAsked = (state: Backend) => state.asked.map(({ from, to }) => [from, to]);
const loading = () => screen.findByText("Calculating times…");

function last(state: Backend): Asked {
  const asked = state.asked.at(-1);
  if (!asked) throw new Error("Nothing was asked.");
  return asked;
}

const hasAsked = (state: Backend, count: number) => waitFor(() => expect(state.asked).toHaveLength(count));

async function open() {
  const app = renderApp("/availability");
  await screen.findByRole("heading", { name: "Availability" });
  return app;
}

async function choose(id: string) {
  await waitFor(() => expect(selector()).toBeEnabled());
  await userEvent.selectOptions(selector(), id);
}

async function openAndChoose(id = "screen") {
  await open();
  await choose(id);
}

/** Lets every answer already sent arrive. */
const settle = () => act(() => new Promise((resolve) => setTimeout(resolve, 30)));

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllEnvs();
  focusManager.setFocused(undefined);
  onlineManager.setOnline(true);
});

describe("AvailabilityPage", () => {
  describe("choosing a service", () => {
    it.each([["Owner"], ["Staff"]])("lets %s choose from the list, in its order, with names and durations", async (role) => {
      backend({ roles: [role] });
      await open();

      await waitFor(() => expect(selector()).toBeEnabled());
      expect(within(selector()).getAllByRole("option").map((option) => option.textContent)).toEqual([
        "Choose a service",
        "Battery, 30 min",
        "Screen, 1 h 30 min",
      ]);
      await choose("screen");
      expect(await screen.findByText("10:00 AM – 11:30 AM")).toBeInTheDocument();
    });

    it("asks nothing until a service is chosen, even when there is only one", async () => {
      const state = backend({ services: [SCREEN] });
      await open();

      await waitFor(() => expect(selector()).toBeEnabled());
      await settle();
      expect(selector()).toHaveValue("");
      expect(state.asked).toEqual([]);
      expect(times()).toEqual([]);
    });

    it("sends the chosen id when names and durations are the same", async () => {
      const state = backend({ services: [service("one", "Screen", 90), service("two", "Screen", 90)] });
      await openAndChoose("two");

      await range();
      expect(state.asked.map((asked) => asked.serviceId)).toEqual(["two"]);
    });

    it("keeps the selector disabled while the list loads", async () => {
      const state = backend();
      let release = () => {};
      server.use(
        http.get("*/api/shop/services", async () => {
          await new Promise<void>((resolve) => (release = resolve));
          return HttpResponse.json(state.services);
        }),
      );
      await open();
      await settle();

      expect(selector()).toBeDisabled();
      release();
      await waitFor(() => expect(selector()).toBeEnabled());
    });

    it("reloads the list and starts with no choice each time it opens", async () => {
      const state = backend();
      await openAndChoose();
      await range();
      state.services = [BATTERY];

      await follow("Home");
      await follow("Availability");

      await waitFor(() => expect(selector()).toBeEnabled());
      expect(state.listLoads).toBe(2);
      expect(selector()).toHaveValue("");
      expect(screen.queryByRole("option", { name: /Screen/ })).not.toBeInTheDocument();
      expect(state.asked).toHaveLength(1);
    });

    it.each([
      ["Owner", 1],
      ["Staff", 0],
    ])("says when there are no services, with a link for the owner only: %s, %i", async (role, links) => {
      backend({ roles: [role], services: [] });
      await open();

      expect(await screen.findByText(/No services have been added yet\./)).toBeInTheDocument();
      expect(screen.queryAllByRole("link", { name: "Go to Services" })).toHaveLength(links);
      expect(screen.queryByRole("combobox")).not.toBeInTheDocument();
    });

    it("says when the list cannot be loaded, and retries the list only when asked", async () => {
      const state = backend();
      let loads = 0;
      server.use(
        http.get("*/api/shop/services", () => {
          loads += 1;
          return loads === 1 ? problem(500, "Broken.") : HttpResponse.json(state.services);
        }),
      );
      await open();

      expect(await screen.findByRole("alert")).toHaveTextContent("Could not load your services.");
      expect(selector()).toBeDisabled();
      expect(screen.queryByText(/No services/)).not.toBeInTheDocument();
      expect(loads).toBe(1);
      await click("Try again");

      await waitFor(() => expect(selector()).toBeEnabled());
      expect(screen.queryByRole("alert")).not.toBeInTheDocument();
      expect(loads).toBe(2);
      expect(state.asked).toEqual([]);
    });
  });

  describe("a service that no longer exists", () => {
    /** The service is deleted elsewhere, and a refresh is waiting for its 404. */
    async function askAboutDeleted(remaining: Service[]) {
      const state = backend();
      await openAndChoose();
      await screen.findByText("10:00 AM – 11:30 AM");
      state.hold = true;
      state.services = remaining;
      await click("Refresh");
      await hasAsked(state, 2);
      return state;
    }

    it("clears the choice and times, reloads the list and asks for another", async () => {
      const state = await askAboutDeleted([BATTERY]);
      last(state).reply(problem(404, "Service not found."));

      await waitFor(() =>
        expect(screen.getByRole("alert")).toHaveTextContent("This service no longer exists. Choose another."),
      );
      expect(selector()).toHaveValue("");
      expect(screen.queryByRole("option", { name: /Screen/ })).not.toBeInTheDocument();
      expect(times()).toEqual([]);
      expect(screen.queryByRole("button", { name: "Try again" })).not.toBeInTheDocument();
      expect(state.listLoads).toBe(2);

      state.hold = false;
      await choose("battery");
      expect(await range()).toBeInTheDocument();
      expect(screen.queryByRole("alert")).not.toBeInTheDocument();
    });

    it("does not ask for another when none remain", async () => {
      const state = await askAboutDeleted([]);
      last(state).reply(problem(404, "Service not found."));

      expect(await screen.findByText(/No services have been added yet\./)).toBeInTheDocument();
      expect(screen.getByRole("alert")).toHaveTextContent(/^This service no longer exists\.$/);
    });

    it("retries the list when the reload fails", async () => {
      const state = await askAboutDeleted([BATTERY]);
      let loads = 0;
      server.use(
        http.get("*/api/shop/services", () => {
          loads += 1;
          return loads === 1 ? problem(500, "Broken.") : HttpResponse.json(state.services);
        }),
      );
      last(state).reply(problem(404, "Service not found."));

      expect(await screen.findByText("Could not load your services.")).toBeInTheDocument();
      expect(screen.getByText("This service no longer exists.")).toBeInTheDocument();
      expect(screen.queryByText(/Choose another/)).not.toBeInTheDocument();
      expect(selector()).toBeDisabled();
      await click("Try again");

      expect(await screen.findByText(/This service no longer exists\. Choose another\./)).toBeInTheDocument();
      expect(state.asked).toHaveLength(2);
    });

    it("ignores a late 404 for an earlier choice", async () => {
      const state = backend();
      state.hold = true;
      await openAndChoose("battery");
      await hasAsked(state, 1);
      await choose("screen");
      await hasAsked(state, 2);

      state.asked[0]?.reply(problem(404, "Service not found."));
      await settle();

      expect(selector()).toHaveValue("screen");
      expect(screen.queryByText(/no longer exists/)).not.toBeInTheDocument();
      expect(state.listLoads).toBe(1);
      last(state).reply(HttpResponse.json(state.answer("screen")));
      expect(await screen.findByText("10:00 AM – 11:30 AM")).toBeInTheDocument();
    });
  });

  describe("freshness", () => {
    it.each([
      ["Refresh", () => click("Refresh")],
      ["Next", () => click("Next")],
      ["a service change", () => choose("battery")],
    ])("hides the times as soon as %s asks again", async (_, trigger) => {
      const state = backend();
      await openAndChoose();
      await screen.findByText("10:00 AM – 11:30 AM");
      state.hold = true;

      await trigger();

      expect(await loading()).toHaveAttribute("role", "status");
      expect(times()).toEqual([]);
      expect(screen.queryByText("No times available")).not.toBeInTheDocument();
      expect(button("Previous")).toBeDisabled();
      expect(button("Next")).toBeDisabled();
      expect(button("Refresh")).toBeEnabled();
    });

    it("hides the times as soon as Previous asks again", async () => {
      const state = backend({ slots: [TEN, NEXT_WEEK] });
      await openAndChoose();
      await screen.findByText("10:00 AM – 11:30 AM");
      await click("Next");
      await screen.findByText("9:00 AM – 10:30 AM");
      state.hold = true;

      await click("Previous");

      expect(await loading()).toBeInTheDocument();
      expect(times()).toEqual([]);
    });

    it.each([
      ["succeeds", (state: Backend) => HttpResponse.json({ ...state.answer("screen"), slots: [TEN] })],
      ["fails", () => problem(500, "Broken.")],
      ["gives a 404", () => problem(404, "Service not found.")],
    ])("lets only the latest of two identical requests update the screen when the earlier one %s", async (_, early) => {
      const state = backend();
      await openAndChoose();
      await range();
      state.hold = true;
      await click("Refresh");
      await hasAsked(state, 2);
      await click("Refresh");
      await hasAsked(state, 3);
      expect(datesAsked(state)[2]).toEqual(datesAsked(state)[1]);

      state.asked[1]?.reply(early(state));
      await settle();
      expect(screen.getByText("Calculating times…")).toBeInTheDocument();
      expect(screen.queryByRole("alert")).not.toBeInTheDocument();
      expect(times()).toEqual([]);

      state.slots = [THIRTEEN];
      last(state).reply(HttpResponse.json(state.answer("screen", "2026-12-07", "2026-12-13")));
      expect(await screen.findByText("1:00 PM – 2:30 PM")).toBeInTheDocument();
      expect(times()).toEqual(["1:00 PM – 2:30 PM"]);
    });

    it("ignores an earlier answer that arrives after the latest", async () => {
      const state = backend();
      state.hold = true;
      await openAndChoose();
      await hasAsked(state, 1);
      await click("Refresh");
      await hasAsked(state, 2);
      const old = state.answer("screen");

      state.slots = [THIRTEEN];
      last(state).reply(HttpResponse.json(state.answer("screen")));
      await screen.findByText("1:00 PM – 2:30 PM");
      state.asked[0]?.reply(HttpResponse.json(old));
      await settle();

      expect(times()).toEqual(["1:00 PM – 2:30 PM"]);
    });

    it("keeps the times hidden after a failure, without retrying, until asked for the same dates again", async () => {
      const state = backend({ slots: [TEN, NEXT_WEEK] });
      await openAndChoose();
      await range();
      state.hold = true;
      await click("Next");
      await hasAsked(state, 2);
      last(state).reply(problem(500, "Broken."));

      expect(await screen.findByRole("alert")).toHaveTextContent("Could not calculate the times.");
      await settle();
      expect(state.asked).toHaveLength(2);
      expect(times()).toEqual([]);
      expect(screen.queryByText("No times available")).not.toBeInTheDocument();
      expect(button("Previous")).toBeDisabled();
      expect(button("Next")).toBeDisabled();

      state.hold = false;
      await click("Try again");
      expect(await screen.findByText("9:00 AM – 10:30 AM")).toBeInTheDocument();
      expect(datesAsked(state).slice(1)).toEqual([
        ["2026-12-14", "2026-12-20"],
        ["2026-12-14", "2026-12-20"],
      ]);
      await click("Previous");
      expect(await screen.findByText("10:00 AM – 11:30 AM")).toBeInTheDocument();
      expect(await range()).toHaveTextContent("Mon, Dec 7, 2026 – Sun, Dec 13, 2026");
    });

    it("fails visibly when offline instead of waiting, and does not retry on reconnection", async () => {
      const state = backend();
      await openAndChoose();
      await range();
      onlineManager.setOnline(false);
      let isOffline = true;
      server.use(http.get("*/api/availability", () => (isOffline ? HttpResponse.error() : undefined)));
      await click("Refresh");

      expect(await screen.findByRole("alert")).toHaveTextContent("Could not reach SnapFix.");
      expect(times()).toEqual([]);
      isOffline = false;
      act(() => onlineManager.setOnline(true));
      await settle();
      expect(times()).toEqual([]);
      expect(state.asked).toHaveLength(1);
      await click("Try again");
      expect(await screen.findByText("10:00 AM – 11:30 AM")).toBeInTheDocument();
    });

    it("explains a configuration fault, keeps the choice and offers to try again", async () => {
      const state = backend();
      state.hold = true;
      await openAndChoose();
      await hasAsked(state, 1);
      last(state).reply(problem(500, "Faulty.", SHOP_CONFIGURATION));

      expect(await screen.findByRole("alert")).toHaveTextContent(
        "The shop’s configuration prevents availability from being calculated.",
      );
      expect(selector()).toHaveValue("screen");
      expect(times()).toEqual([]);
      expect(screen.queryByText("No times available")).not.toBeInTheDocument();
      state.hold = false;
      await click("Try again");
      expect(await screen.findByText("10:00 AM – 11:30 AM")).toBeInTheDocument();
    });

    it("treats an unreadable time as a failure, not a gap", async () => {
      backend({ slots: [slot("2026-12-07T10:00", "2026-12-07T11:30")] });
      await openAndChoose();

      expect(await screen.findByRole("alert")).toHaveTextContent("Could not calculate the times.");
    });

    it("does not reload on focus, on reconnection or with time, and says so without a timestamp", async () => {
      const state = backend();
      await openAndChoose();
      await range();
      vi.useFakeTimers();
      act(() => {
        focusManager.setFocused(false);
        focusManager.setFocused(true);
        window.dispatchEvent(new Event("focus"));
        document.dispatchEvent(new Event("visibilitychange"));
        onlineManager.setOnline(false);
        onlineManager.setOnline(true);
        window.dispatchEvent(new Event("online"));
      });
      await act(() => vi.advanceTimersByTimeAsync(60 * 60 * 1000));

      expect(state.asked).toHaveLength(1);
      expect(screen.getByText("These times don’t update automatically. Refresh to recalculate.")).toBeInTheDocument();
      expect(screen.queryByText(/last updated|updated at/i)).not.toBeInTheDocument();
    });

    it("never shows the old 10:00 after the owner adds a morning closure and returns", async () => {
      const state = backend();
      await openAndChoose();
      await screen.findByText("10:00 AM – 11:30 AM");
      const expectOldTimeHidden = () => expect(screen.queryByText(/10:00 AM/)).not.toBeInTheDocument();

      await follow("Closures");
      await click("Add closure");
      await userEvent.click(screen.getByLabelText("Part of one day"));
      fireEvent.change(screen.getByLabelText("Date"), { target: { value: "2026-12-07" } });
      fireEvent.change(screen.getByLabelText("Starts"), { target: { value: "09:00" } });
      fireEvent.change(screen.getByLabelText("Ends"), { target: { value: "12:00" } });
      await click("Add closure");
      await screen.findByText("Closure added.");
      expect(state.closures).toMatchObject([{ firstDate: "2026-12-07", startMinute: 540, endMinute: 720 }]);
      state.hold = true;
      await follow("Availability");

      await waitFor(() => expect(selector()).toBeEnabled());
      expectOldTimeHidden(); // before selection
      expect(state.asked).toHaveLength(1);
      await choose("screen");
      await loading();
      expectOldTimeHidden();
      await hasAsked(state, 2);
      last(state).reply(problem(500, "Broken."));
      await screen.findByRole("alert");
      expectOldTimeHidden();
      state.hold = false;
      await click("Try again");
      expect(await screen.findByText("1:00 PM – 2:30 PM")).toBeInTheDocument();
      expectOldTimeHidden();
    });
  });

  describe("dates", () => {
    const PAGES = [
      ["2026-12-07", "2026-12-13"],
      ["2026-12-14", "2026-12-20"],
      ["2026-12-21", "2026-12-27"],
      ["2026-12-28", "2027-01-03"],
      ["2027-01-04", "2027-01-05"],
    ];

    async function goToLastPage(state: Backend) {
      await openAndChoose();
      await range();
      for (let page = 1; page < PAGES.length; page += 1) {
        await click("Next");
        await hasAsked(state, page + 1);
        await range();
      }
    }

    it("covers the whole horizon from the server's today, seven dates at a time", async () => {
      vi.useFakeTimers({ toFake: ["Date"], now: new Date("2031-03-03T03:00:00Z") }); // the browser's date is wrong
      const state = backend();
      await goToLastPage(state);

      expect(datesAsked(state)).toEqual([[null, null], ...PAGES.slice(1)]);
      expect(await range()).toHaveTextContent("Mon, Jan 4, 2027 – Tue, Jan 5, 2027");
      expect(dates()).toEqual([]); // the whole page is empty
      expect(button("Next")).toBeDisabled();

      await click("Previous");
      await hasAsked(state, 6);
      expect(await range()).toHaveTextContent("Mon, Dec 28, 2026 – Sun, Jan 3, 2027");
      expect(datesAsked(state)[5]).toEqual(PAGES[3]);
      expect(button("Next")).toBeEnabled();
    });

    it("goes back page by page and stops at the first", async () => {
      const state = backend();
      await openAndChoose();
      await range();
      expect(button("Previous")).toBeDisabled();
      await click("Next");
      await hasAsked(state, 2);
      await range();
      expect(button("Previous")).toBeEnabled();
      await click("Previous");
      await hasAsked(state, 3);

      expect(await range()).toHaveTextContent("Mon, Dec 7, 2026 – Sun, Dec 13, 2026");
      expect(datesAsked(state)[2]).toEqual(PAGES[0]);
      expect(button("Previous")).toBeDisabled();
    });

    it("returns to the first page when the service changes", async () => {
      const state = backend();
      await openAndChoose();
      await range();
      await click("Next");
      await hasAsked(state, 2);
      await range();
      await choose("battery");
      await hasAsked(state, 3);

      expect(last(state)).toMatchObject({ serviceId: "battery", from: null, to: null });
      expect(await range()).toHaveTextContent("Mon, Dec 7, 2026");
      expect(button("Previous")).toBeDisabled();
    });

    it("refreshes the same dates, drops the expired ones and follows the new window", async () => {
      const state = backend({ slots: [TEN, day("2026-12-08", "10:00", "11:30")] });
      await openAndChoose();
      await range();
      state.bookableFrom = "2026-12-08";
      state.bookableTo = "2027-01-06";
      await click("Refresh");
      await hasAsked(state, 2);

      expect(datesAsked(state)[1]).toEqual(["2026-12-07", "2026-12-13"]);
      expect(await range()).toHaveTextContent("Tue, Dec 8, 2026 – Sun, Dec 13, 2026");
      expect(dates()).toHaveLength(6);
      expect(dates()[0]).toBe("Tue, Dec 8, 2026");
      expect(button("Previous")).toBeDisabled();
      await click("Next");
      await hasAsked(state, 3);
      expect(datesAsked(state)[2]).toEqual(["2026-12-14", "2026-12-20"]);
    });

    it("enables Next on the last page when the window grows", async () => {
      const state = backend();
      await goToLastPage(state);
      expect(button("Next")).toBeDisabled();
      state.bookableFrom = "2026-12-08";
      state.bookableTo = "2027-01-06";
      await click("Refresh");
      await waitFor(() => expect(button("Next")).toBeEnabled());
      await click("Next");

      await waitFor(() => expect(last(state)).toMatchObject({ from: "2027-01-06", to: "2027-01-06" }));
    });

    it("reloads from the server's today when the whole page has expired, showing nothing from it", async () => {
      const state = backend();
      await openAndChoose();
      await range();
      state.bookableFrom = "2026-12-14";
      state.bookableTo = "2027-01-12";
      state.slots = [NEXT_WEEK];
      await click("Refresh");

      expect(await screen.findByText("9:00 AM – 10:30 AM")).toBeInTheDocument();
      expect(datesAsked(state).slice(1)).toEqual([
        ["2026-12-07", "2026-12-13"],
        [null, null],
      ]);
      expect(await range()).toHaveTextContent("Mon, Dec 14, 2026 – Sun, Dec 20, 2026");
      expect(button("Previous")).toBeDisabled();
    });

    it("disables Previous when every earlier date has expired", async () => {
      const state = backend();
      await openAndChoose();
      await range();
      await click("Next");
      await waitFor(() => expect(button("Previous")).toBeEnabled());
      state.bookableFrom = "2026-12-14";
      state.bookableTo = "2027-01-12";
      await click("Refresh");
      await hasAsked(state, 3);

      expect(await range()).toHaveTextContent("Mon, Dec 14, 2026 – Sun, Dec 20, 2026");
      expect(button("Previous")).toBeDisabled();
    });
  });

  describe("display", () => {
    it("shows every date, saying where there are no times, without a reason", async () => {
      backend();
      await openAndChoose();
      await range();

      expect(dates()).toEqual([
        "Mon, Dec 7, 2026",
        "Tue, Dec 8, 2026",
        "Wed, Dec 9, 2026",
        "Thu, Dec 10, 2026",
        "Fri, Dec 11, 2026",
        "Sat, Dec 12, 2026",
        "Sun, Dec 13, 2026",
      ]);
      expect(screen.getAllByText("No times available")).toHaveLength(6);
      expect(times()).toEqual(["10:00 AM – 11:30 AM", "1:00 PM – 2:30 PM"]);
      expect(within(screen.getByRole("list")).queryByRole("button")).not.toBeInTheDocument();
    });

    it("says it once and keeps the date range when the whole page is empty", async () => {
      backend({ slots: [] });
      await openAndChoose();

      expect(await range()).toHaveTextContent("Mon, Dec 7, 2026 – Sun, Dec 13, 2026");
      expect(screen.getAllByText("No times available")).toHaveLength(1);
      expect(screen.queryAllByRole("heading", { level: 3 })).toEqual([]);
    });

    it("says what the times cover, where, and what they leave out", async () => {
      backend();
      await openAndChoose();

      expect(
        await screen.findByText(
          "Times are in the shop’s time zone, America/Chicago. Bookable dates: Mon, Dec 7, 2026 – Tue, Jan 5, 2027.",
        ),
      ).toBeInTheDocument();
      expect(screen.getByText(/services and confirmed appointments\./)).toBeInTheDocument();
    });

    it.each(["Asia/Tokyo", "Pacific/Pago_Pago"])("keeps the server's clock values in a browser in %s", async (zone) => {
      vi.stubEnv("TZ", zone);
      expect(new Date("2026-12-07T10:00:00-06:00").getHours()).not.toBe(10); // the browser's zone differs
      backend();
      await openAndChoose();
      await range();

      expect(times()).toEqual(["10:00 AM – 11:30 AM", "1:00 PM – 2:30 PM"]);
      expect(dates()[0]).toBe("Mon, Dec 7, 2026");
    });

    it("keeps the server's order in a repeated hour and shows the offset beside each flagged time only", async () => {
      const state = backend({
        slots: [
          slot("2026-11-01T00:45:00-05:00", "2026-11-01T01:15:00-05:00", { endIsAmbiguous: true }),
          slot("2026-11-01T01:45:00-05:00", "2026-11-01T01:15:00-06:00", BOTH),
          slot("2026-11-01T01:00:00-06:00", "2026-11-01T01:30:00-06:00", BOTH),
          slot("2026-11-01T01:30:00-06:00", "2026-11-01T03:00:00-06:00", { startIsAmbiguous: true }),
          slot("2026-11-01T02:00:00-06:00", "2026-11-01T02:30:00-06:00"),
        ],
      });
      state.bookableFrom = "2026-11-01";
      state.bookableTo = "2026-11-30";
      await openAndChoose();
      await range();

      expect(times()).toEqual([
        "12:45 AM – 1:15 AM UTC−05:00",
        "1:45 AM UTC−05:00 – 1:15 AM UTC−06:00",
        "1:00 AM UTC−06:00 – 1:30 AM UTC−06:00",
        "1:30 AM UTC−06:00 – 3:00 AM",
        "2:00 AM – 2:30 AM",
      ]);
    });

    it("shows the end's date when it differs, including where midnight is skipped", async () => {
      const state = backend({
        slots: [
          slot("2026-09-04T23:30:00-04:00", "2026-09-05T00:00:00-04:00"),
          slot("2026-09-05T23:30:00-04:00", "2026-09-06T01:00:00-03:00"),
        ],
      });
      state.bookableFrom = "2026-09-04";
      state.bookableTo = "2026-10-03";
      state.timeZone = "America/Santiago";
      await openAndChoose();
      await range();

      expect(times()).toEqual(["11:30 PM – 12:00 AM Sat, Sep 5, 2026", "11:30 PM – 1:00 AM Sun, Sep 6, 2026"]);
    });

    it("groups by local start date when a clock change interleaves two dates", async () => {
      // The clock goes back across midnight, so the order by instant is not the order by date.
      const state = backend({
        slots: [
          slot("2026-04-05T00:00:00-03:00", "2026-04-05T00:30:00-03:00", BOTH),
          slot("2026-04-04T23:30:00-04:00", "2026-04-05T00:00:00-04:00", BOTH),
          slot("2026-04-05T00:15:00-04:00", "2026-04-05T00:45:00-04:00", BOTH),
        ],
      });
      state.bookableFrom = "2026-04-04";
      state.bookableTo = "2026-05-03";
      await openAndChoose();
      await range();

      const on = (date: string) =>
        within(screen.getByRole("region", { name: date }))
          .getAllByRole("listitem")
          .map((item) => item.textContent);
      expect(on("Sat, Apr 4, 2026")).toEqual(["11:30 PM UTC−04:00 – 12:00 AM UTC−04:00 Sun, Apr 5, 2026"]);
      expect(on("Sun, Apr 5, 2026")).toEqual([
        "12:00 AM UTC−03:00 – 12:30 AM UTC−03:00",
        "12:15 AM UTC−04:00 – 12:45 AM UTC−04:00",
      ]);
    });

    it("writes positive offsets and the shop's locale", async () => {
      const state = backend({ slots: [slot("2026-04-05T01:30:00+11:00", "2026-04-05T01:30:00+10:30", BOTH)] });
      server.use(http.get("*/api/shop", () => HttpResponse.json({ ...shop, locale: "de-DE" })));
      state.bookableFrom = "2026-04-05";
      state.bookableTo = "2026-05-04";
      await openAndChoose();
      await range();

      await waitFor(() => expect(times()).toEqual(["1:30 UTC+11:00 – 1:30 UTC+10:30"]));
    });
  });
});
