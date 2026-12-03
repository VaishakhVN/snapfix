import { act, fireEvent, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { http, HttpResponse } from "msw";
import type { UpdateWeeklyHoursRequest, WeeklyHours, WeeklyPeriod } from "../../api/client";
import { STALE_EDIT } from "../../api/problemTypes";
import { problem, server, session, shop, TOKEN } from "../../test/server";
import { renderApp } from "../../test/render";
import { sessionQueryKey } from "../auth/session";
import { hoursQueryKey } from "./hours";

const period = (weekday: number, opensMinute: number, closesMinute: number): WeeklyPeriod => ({
  weekday,
  opensMinute,
  closesMinute,
});

// Monday with a lunch break, Friday until midnight.
const MONDAY_SPLIT = [period(1, 540, 720), period(1, 780, 1020)];
const FRIDAY_LATE = [period(5, 1080, 1440)];
const WEEK: WeeklyHours = { version: 1, periods: [...MONDAY_SPLIT, ...FRIDAY_LATE] };

/** A server that keeps one week and checks versions, like the real one. */
function backend(options: { roles?: string[]; saved?: WeeklyHours; locale?: string } = {}) {
  const state = { saved: options.saved ?? WEEK, requests: [] as UpdateWeeklyHoursRequest[] };
  server.use(
    http.get("*/api/auth/me", () => HttpResponse.json({ ...session, roles: options.roles ?? ["Owner"] })),
    http.get("*/api/shop", () => HttpResponse.json({ ...shop, locale: options.locale ?? "en-US" })),
    http.get("*/api/shop/hours", () => HttpResponse.json(state.saved)),
    http.put("*/api/shop/hours", async ({ request }) => {
      const body = (await request.json()) as UpdateWeeklyHoursRequest;
      state.requests.push(body);
      if (request.headers.get(TOKEN.headerName) !== TOKEN.token) return problem(400, "No antiforgery token.");
      if (body.version !== state.saved.version) return problem(409, "Changed.", STALE_EDIT);
      state.saved = { version: body.version + 1, periods: body.periods };
      return HttpResponse.json(state.saved);
    }),
  );
  return state;
}

async function open() {
  const app = renderApp("/settings/hours");
  await screen.findByRole("heading", { name: "Weekly hours" });
  return app;
}

const day = (name: string) => within(screen.getByRole("group", { name }));
const opens = (name: string, n = 1) => screen.getByLabelText(`Opens, ${name} period ${n}`);
const closes = (name: string, n = 1) => screen.getByLabelText(`Closes, ${name} period ${n}`);
const setTime = (input: HTMLElement, value: string) => fireEvent.change(input, { target: { value } });
const click = (name: string) => userEvent.click(screen.getByRole("button", { name }));
const save = () => click("Save week");

async function addPeriod(name: string, n: number, from: string, to: string | "midnight") {
  await click(n === 1 ? `Add hours on ${name}` : `Add another period on ${name}`);
  setTime(opens(name, n), from);
  if (to === "midnight") await userEvent.click(screen.getByLabelText(`Closes at midnight, ${name} period ${n}`));
  else setTime(closes(name, n), to);
}

describe("HoursPage", () => {
  describe("for staff", () => {
    it("shows the saved week read-only, in readable times, with closed days obvious", async () => {
      backend({ roles: ["Staff"] });
      await open();

      const terms = screen.getAllByRole("term").map((e) => e.textContent);
      const values = screen.getAllByRole("definition").map((e) => e.textContent);
      expect(Object.fromEntries(terms.map((term, i) => [term, values[i]]))).toEqual({
        Monday: "9:00 AM – 12:00 PM, 1:00 PM – 5:00 PM",
        Tuesday: "Closed",
        Wednesday: "Closed",
        Thursday: "Closed",
        Friday: "6:00 PM – midnight",
        Saturday: "Closed",
        Sunday: "Closed",
      });
      expect(screen.getByText(/time zone, America\/Chicago/)).toBeInTheDocument();
      expect(screen.getByText("Only the shop owner can change these hours.")).toBeInTheDocument();
      expect(screen.queryByRole("button", { name: /Save|Add|Remove/ })).not.toBeInTheDocument();
      expect(document.querySelector("input")).toBeNull();
    });

    it("writes times the way the shop's locale does", async () => {
      backend({ roles: ["Staff"], locale: "de-DE" });
      await open();

      expect(await screen.findByText("9:00 – 12:00, 13:00 – 17:00")).toBeInTheDocument();
      expect(screen.getByText("18:00 – midnight")).toBeInTheDocument();
    });

    it("tells an opening at midnight from a closing at midnight", async () => {
      backend({ roles: ["Staff"], saved: { version: 1, periods: [period(6, 0, 1440)] } });
      await open();

      expect(await screen.findByText("12:00 AM – midnight")).toBeInTheDocument();
    });

    it("says so when hours cannot be loaded, and never shows them as closed", async () => {
      backend({ roles: ["Staff"] });
      server.use(http.get("*/api/shop/hours", () => problem(500, "Faulty", "urn:snapfix:problem:shop-configuration")));
      renderApp("/settings/hours");

      expect(await screen.findByRole("alert")).toHaveTextContent("Could not load your weekly hours.");
      expect(screen.queryByText("Closed")).not.toBeInTheDocument();
    });
  });

  describe("for an owner", () => {
    it("is reached from the navigation and shows the saved week", async () => {
      backend();
      renderApp("/");
      await userEvent.click(await screen.findByRole("link", { name: "Weekly hours" }));
      await screen.findByRole("heading", { name: "Weekly hours" });

      expect(opens("Monday", 1)).toHaveValue("09:00");
      expect(closes("Monday", 1)).toHaveValue("12:00");
      expect(opens("Monday", 2)).toHaveValue("13:00");
      expect(day("Tuesday").getByText("Closed")).toBeInTheDocument();
      expect(day("Monday").queryByText("Closed")).not.toBeInTheDocument();
      expect(screen.getByLabelText("Closes at midnight, Friday period 1")).toBeChecked();
      expect(day("Friday").getByText("midnight")).toBeInTheDocument();
      expect(screen.getByRole("button", { name: "Save week" })).toBeDisabled();
    });

    it("saves the complete week with the version it was loaded with", async () => {
      const state = backend({ saved: { ...WEEK, version: 4 } });
      await open();

      await addPeriod("Tuesday", 1, "13:00", "17:30");
      await addPeriod("Tuesday", 2, "08:15", "12:00");
      await click("Remove Monday period 2");
      await save();

      expect(await screen.findByText("Weekly hours saved.")).toBeInTheDocument();
      expect(state.requests).toEqual([
        {
          version: 4,
          periods: [period(1, 540, 720), period(2, 495, 720), period(2, 780, 1050), ...FRIDAY_LATE],
        },
      ]);

      // The next edit is based on the version that was just saved.
      await click("Remove Friday period 1");
      expect(day("Friday").getByText("Closed")).toBeInTheDocument();
      await save();
      await waitFor(() => expect(state.saved.version).toBe(6));
    });

    it("saves closing at midnight as 1440, and an ordinary time again when unticked", async () => {
      const state = backend({ saved: { version: 1, periods: [] } });
      await open();

      await addPeriod("Saturday", 1, "20:00", "midnight");
      expect(screen.queryByLabelText("Closes, Saturday period 1")).not.toBeInTheDocument();
      await save();
      await screen.findByText("Weekly hours saved.");
      expect(state.saved.periods).toEqual([period(6, 1200, 1440)]);

      await userEvent.click(screen.getByLabelText("Closes at midnight, Saturday period 1"));
      setTime(closes("Saturday"), "23:30");
      await save();
      await waitFor(() => expect(state.saved.periods).toEqual([period(6, 1200, 1410)]));
    });

    it("can save an empty week", async () => {
      const state = backend();
      await open();

      await click("Remove Monday period 2");
      await click("Remove Monday period 1");
      await click("Remove Friday period 1");
      await save();

      await screen.findByText("Weekly hours saved.");
      expect(state.saved.periods).toEqual([]);
      expect(screen.getAllByText("Closed")).toHaveLength(7);
    });

    it("reads each day back in the shop's own time format while editing", async () => {
      backend();
      await open();
      expect(await screen.findByText("9:00 AM – 12:00 PM, 1:00 PM – 5:00 PM")).toBeInTheDocument();
      expect(screen.getByText("6:00 PM – midnight")).toBeInTheDocument();

      setTime(closes("Monday", 2), "18:30");
      expect(day("Monday").getByText("9:00 AM – 12:00 PM, 1:00 PM – 6:30 PM")).toBeInTheDocument();

      setTime(closes("Monday", 2), "");
      expect(day("Monday").queryByText(/AM –/)).not.toBeInTheDocument(); // incomplete: nothing to read back
    });

    it("offers at most four periods a day", async () => {
      backend();
      await open();

      await click("Add another period on Monday");
      await click("Add another period on Monday");

      expect(screen.queryByRole("button", { name: "Add another period on Monday" })).not.toBeInTheDocument();
    });

    it("discards changes on request", async () => {
      backend();
      await open();
      setTime(opens("Monday"), "10:00");

      await click("Discard changes");

      expect(opens("Monday")).toHaveValue("09:00");
    });

    it("keeps the draft when the save fails, and shows the server's messages", async () => {
      backend();
      server.use(http.put("*/api/shop/hours", () => HttpResponse.error()));
      await open();
      setTime(opens("Monday"), "10:00");

      await save();
      expect(await screen.findByRole("alert")).toHaveTextContent("Could not reach SnapFix");
      expect(opens("Monday")).toHaveValue("10:00");

      server.use(
        http.put("*/api/shop/hours", () =>
          HttpResponse.json(
            { status: 400, title: "Invalid.", errors: { periods: ["Monday: periods are overlapping."] } },
            { status: 400, headers: { "Content-Type": "application/problem+json" } },
          ),
        ),
      );
      await save();
      expect(await screen.findByText("Monday: periods are overlapping.")).toBeInTheDocument();
      expect(opens("Monday")).toHaveValue("10:00");
    });
  });

  describe("invalid weeks", () => {
    it.each([
      ["touching", "12:00", "17:00", "Monday: 9:00 AM – 12:00 PM and 12:00 PM – 5:00 PM touch. Combine them into one period, 9:00 AM – 5:00 PM."],
      ["overlapping", "11:30", "17:00", "Monday: 9:00 AM – 12:00 PM overlaps 11:30 AM – 5:00 PM."],
      ["identical", "09:00", "12:00", "Monday: 9:00 AM – 12:00 PM overlaps 9:00 AM – 12:00 PM."],
      ["reversed", "17:00", "13:00", "Monday, period 2: the closing time must be after the opening time, on the same day."],
      ["empty", "13:00", "13:00", "Monday, period 2: the closing time must be after the opening time, on the same day."],
      ["midnight as 00:00", "13:00", "00:00", "Monday, period 2: to close at the end of the day, tick “Closes at midnight”."],
      ["incomplete", "13:00", "", "Monday, period 2: enter both an opening and a closing time."],
    ])("explains %s periods beside the day and sends nothing", async (_, from, to, message) => {
      const state = backend();
      await open();

      setTime(opens("Monday", 2), from);
      setTime(closes("Monday", 2), to);
      await save();

      expect(day("Monday").getByText(message)).toBeInTheDocument();
      expect(screen.getByRole("group", { name: "Monday" })).toHaveAccessibleDescription(message);
      expect(screen.getByRole("alert")).toHaveTextContent("Nothing was saved.");
      expect(state.requests).toEqual([]);

      setTime(opens("Monday", 2), "13:00");
      setTime(closes("Monday", 2), "17:00");
      expect(screen.queryByText(message)).not.toBeInTheDocument();
    });

    it("does not drop a row that was added but never filled in", async () => {
      const state = backend();
      await open();

      await click("Add hours on Tuesday");
      await save();

      expect(day("Tuesday").getByText("Tuesday, period 1: enter both an opening and a closing time.")).toBeInTheDocument();
      expect(state.requests).toEqual([]);
    });

    it("names every overlap of a long period, on the right day", async () => {
      backend({ saved: { version: 1, periods: [period(3, 600, 660), period(3, 720, 780)] } });
      await open();

      await addPeriod("Wednesday", 3, "09:00", "17:00");
      await save();

      expect(day("Wednesday").getByText("Wednesday: 9:00 AM – 5:00 PM overlaps 10:00 AM – 11:00 AM.")).toBeInTheDocument();
      expect(day("Wednesday").getByText("Wednesday: 9:00 AM – 5:00 PM overlaps 12:00 PM – 1:00 PM.")).toBeInTheDocument();
      expect(screen.getByRole("group", { name: "Thursday" })).not.toHaveAccessibleDescription();
    });

    it("lets neighbouring days meet at midnight", async () => {
      const state = backend({ saved: { version: 1, periods: FRIDAY_LATE } });
      await open();

      await addPeriod("Saturday", 1, "00:00", "02:00");
      await save();

      await screen.findByText("Weekly hours saved.");
      expect(state.saved.periods).toEqual([...FRIDAY_LATE, period(6, 0, 120)]);
    });
  });

  describe("background refetch", () => {
    it("never advances the version a draft is based on", async () => {
      const state = backend();
      const { queryClient } = await open();
      setTime(opens("Monday"), "10:00");

      state.saved = { version: 2, periods: [...WEEK.periods, period(7, 600, 660)] };
      await act(() => queryClient.refetchQueries({ queryKey: hoursQueryKey }));
      expect(queryClient.getQueryData<WeeklyHours>(hoursQueryKey)?.version).toBe(2);

      expect(opens("Monday")).toHaveValue("10:00");
      expect(day("Sunday").getByText("Closed")).toBeInTheDocument();
      await save();

      await screen.findByText("The weekly hours were changed since you opened them");
      expect(state.requests.map((r) => r.version)).toEqual([1]);
      expect(state.saved.periods).toContainEqual(period(7, 600, 660));
    });

    it("keeps the draft on screen when a refetch of the hours, shop or session fails", async () => {
      backend();
      const { queryClient } = await open();
      setTime(opens("Monday"), "10:00");

      server.use(
        http.get("*/api/shop/hours", () => problem(503, "Service Unavailable")),
        http.get("*/api/shop", () => problem(503, "Service Unavailable")),
        http.get("*/api/auth/me", () => problem(503, "Service Unavailable")),
      );
      await act(() => queryClient.refetchQueries());
      expect(queryClient.getQueryState(sessionQueryKey)?.status).toBe("error");

      expect(opens("Monday")).toHaveValue("10:00");
    });
  });

  describe("stale week", () => {
    const line = (name: string) => screen.getByText(name, { selector: "strong" }).closest("li")?.textContent;
    const otherFriday = [period(5, 600, 900)];

    /** I move Monday to 10:00; meanwhile another tab saves the given week as version 2. */
    async function conflict(saved: WeeklyPeriod[]) {
      const state = backend();
      await open();
      setTime(opens("Monday"), "10:00");
      state.saved = { version: 2, periods: saved };
      await save();
      await screen.findByText("The weekly hours were changed since you opened them");
      return state;
    }

    const myMonday = [period(1, 600, 720), period(1, 780, 1020)];

    it("preserves independent edits to Monday and Friday, for review and an explicit save", async () => {
      const state = await conflict([...MONDAY_SPLIT, ...otherFriday]);

      expect(line("Monday")).toContain("10:00 AM – 12:00 PM, 1:00 PM – 5:00 PM your change");
      expect(line("Friday")).toContain("10:00 AM – 3:00 PM changed elsewhere");
      expect(line("Tuesday")).toMatch(/Closed\s*$/);
      expect(screen.queryByRole("radio")).not.toBeInTheDocument();

      await click("Use this week");
      expect(state.requests).toHaveLength(1); // reviewing does not save
      expect(screen.getByText(/Nothing is saved yet/)).toBeInTheDocument();
      expect(opens("Monday")).toHaveValue("10:00");
      expect(opens("Friday")).toHaveValue("10:00");

      await save();
      await screen.findByText("Weekly hours saved.");
      expect(state.requests[1]).toEqual({ version: 2, periods: [...myMonday, ...otherFriday] });
    });

    it("can be edited further between the review and the save", async () => {
      const state = await conflict([...MONDAY_SPLIT, ...otherFriday]);
      await click("Use this week");

      await addPeriod("Sunday", 1, "12:00", "13:00");
      await save();

      await screen.findByText("Weekly hours saved.");
      expect(state.saved.periods).toEqual([...myMonday, ...otherFriday, period(7, 720, 780)]);
    });

    it.each([
      ["Yours: 10:00 AM – 12:00 PM, 1:00 PM – 5:00 PM", myMonday],
      ["Saved now: 8:00 AM – 12:00 PM", [period(1, 480, 720)]],
    ])("shows both versions of the same day and requires a choice: %s", async (choice, monday) => {
      const state = await conflict([period(1, 480, 720), ...otherFriday]);

      const group = within(screen.getByRole("group", { name: "Monday: changed in both places" }));
      expect(group.getAllByRole("radio")).toHaveLength(2);
      for (const radio of group.getAllByRole("radio")) expect(radio).not.toBeChecked();
      expect(group.getByLabelText("Yours: 10:00 AM – 12:00 PM, 1:00 PM – 5:00 PM")).toBeInTheDocument();
      expect(group.getByLabelText("Saved now: 8:00 AM – 12:00 PM")).toBeInTheDocument();
      expect(screen.getByText("Choose which hours to use for Monday.")).toBeInTheDocument();
      expect(screen.getByRole("button", { name: "Use this week" })).toBeDisabled();

      await userEvent.click(group.getByLabelText(choice));
      await click("Use this week");
      expect(state.requests).toHaveLength(1);

      if (monday === myMonday) {
        await save();
        await screen.findByText("Weekly hours saved.");
        expect(state.saved.periods).toEqual([...myMonday, ...otherFriday]);
      } else {
        // Nothing of mine is left, so there is nothing to save.
        expect(screen.getByText(/There is nothing left to save/)).toBeInTheDocument();
        expect(opens("Monday")).toHaveValue("08:00");
        expect(screen.getByRole("button", { name: "Save week" })).toBeDisabled();
      }
    });

    it("compares a deleted day as closed, not as unchanged", async () => {
      await conflict(FRIDAY_LATE); // the other tab closed Monday

      const group = within(screen.getByRole("group", { name: "Monday: changed in both places" }));
      expect(group.getByLabelText("Saved now: Closed")).toBeInTheDocument();
    });

    it("accepts the same change made in both places without asking", async () => {
      await conflict([...myMonday, ...otherFriday]);

      // Nothing of the draft differs except Friday, which only they changed.
      expect(line("Monday")).toContain("changed the same way by both");
      expect(screen.getByRole("button", { name: "Use this week" })).toBeEnabled();
    });

    it("ignores the order in which periods were entered", async () => {
      const state = backend({ saved: { version: 1, periods: MONDAY_SPLIT } });
      await open();
      // The same two periods, entered the other way round, plus a real change on Tuesday.
      setTime(opens("Monday", 1), "13:00");
      setTime(closes("Monday", 1), "17:00");
      setTime(opens("Monday", 2), "09:00");
      setTime(closes("Monday", 2), "12:00");
      await addPeriod("Tuesday", 1, "09:00", "10:00");
      state.saved = { version: 2, periods: [period(1, 480, 720)] };
      await save();
      await screen.findByText("The weekly hours were changed since you opened them");

      expect(line("Monday")).toContain("changed elsewhere");
      expect(line("Tuesday")).toContain("your change");
    });

    it("uses the reviewed week and version as the baseline in a second conflict", async () => {
      const original = [period(1, 540, 1020)]; // Monday 9-5
      const state = backend({ saved: { version: 1, periods: original } });
      await open();
      await addPeriod("Friday", 1, "09:00", "12:00"); // mine

      state.saved = { version: 2, periods: [period(1, 600, 1020)] }; // they move Monday to 10-5
      await save();
      await screen.findByText("The weekly hours were changed since you opened them");
      await click("Use this week"); // accepts their Monday

      state.saved = { version: 3, periods: [period(1, 660, 1020)] }; // they move Monday again, to 11-5
      await save();
      await screen.findByText("The weekly hours were changed since you opened them");

      // Monday was never mine: with the old baseline this would be a false conflict.
      expect(screen.queryByRole("radio")).not.toBeInTheDocument();
      expect(line("Monday")).toContain("11:00 AM – 5:00 PM changed elsewhere");
      expect(line("Friday")).toContain("9:00 AM – 12:00 PM your change");
      await click("Use this week");
      await save();

      await screen.findByText("Weekly hours saved.");
      expect(state.requests.map((r) => r.version)).toEqual([1, 2, 3]);
      expect(state.saved).toEqual({ version: 4, periods: [period(1, 660, 1020), period(5, 540, 720)] });
    });

    it("asks again when a chosen day changes a second time", async () => {
      const state = await conflict([period(1, 480, 720), ...FRIDAY_LATE]);
      await userEvent.click(screen.getByLabelText(/^Yours/));
      await click("Use this week");

      state.saved = { version: 3, periods: [period(1, 420, 720), ...FRIDAY_LATE] };
      await save();

      const group = within(await screen.findByRole("group", { name: "Monday: changed in both places" }));
      expect(group.getByLabelText("Saved now: 7:00 AM – 12:00 PM")).not.toBeChecked();
      expect(group.getByLabelText(/^Yours/)).not.toBeChecked();
      expect(screen.getByRole("button", { name: "Use this week" })).toBeDisabled();
    });

    it("can discard the draft and show the latest week", async () => {
      const state = await conflict([period(1, 480, 720)]);

      await click("Discard my changes");

      expect(opens("Monday")).toHaveValue("08:00");
      expect(state.requests).toHaveLength(1);
    });

    it("keeps the draft when the latest week cannot be loaded, and can try again", async () => {
      const state = backend();
      await open();
      setTime(opens("Monday"), "10:00");
      state.saved = { version: 2, periods: [...MONDAY_SPLIT, ...otherFriday] };
      server.use(http.get("*/api/shop/hours", () => problem(503, "Service Unavailable"), { once: true }));
      await save();

      await userEvent.click(await screen.findByRole("button", { name: "Load the latest schedule" }));

      await screen.findByRole("button", { name: "Use this week" });
      expect(line("Monday")).toContain("10:00 AM");
    });

    it("says so when the save had succeeded but its response was lost", async () => {
      const state = backend();
      await open();
      setTime(opens("Monday"), "10:00");
      state.saved = { version: 2, periods: [...myMonday, ...FRIDAY_LATE] };
      await save();

      expect(await screen.findByText("Your changes are already reflected in the saved schedule.")).toBeInTheDocument();
      expect(screen.queryByRole("alert")).not.toBeInTheDocument();
    });
  });
});
