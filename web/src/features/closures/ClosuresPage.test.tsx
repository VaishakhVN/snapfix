import { act, fireEvent, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { http, HttpResponse } from "msw";
import type { Closure, CreateClosureRequest, UpdateClosureRequest } from "../../api/client";
import { STALE_EDIT } from "../../api/problemTypes";
import { problem, server, session, shop, TOKEN } from "../../test/server";
import { renderApp } from "../../test/render";
import { compareClosures } from "./closureDraft";
import { closuresQueryKey } from "./closures";

const partial = (id: string, startMinute: number, endMinute: number, reason: string | null = null): Closure => ({
  id,
  version: 1,
  firstDate: "2026-06-01",
  lastDate: "2026-06-01",
  startMinute,
  endMinute,
  reason,
});

// Two overlapping closures on the same morning, and a holiday.
const DELIVERY = partial("a", 540, 630, "Delivery");
const MEETING = partial("b", 600, 660, "Staff meeting");
const HOLIDAY: Closure = {
  id: "c",
  version: 1,
  firstDate: "2026-12-24",
  lastDate: "2026-12-26",
  startMinute: null,
  endMinute: null,
  reason: null,
};

const DELIVERY_TEXT = "Mon, Jun 1, 2026, 9:00 AM – 10:30 AM";
const MEETING_TEXT = "Mon, Jun 1, 2026, 10:00 AM – 11:00 AM";
const HOLIDAY_TEXT = "Thu, Dec 24, 2026 – Sat, Dec 26, 2026, all day (3 dates)";

/** A server that keeps closures and checks versions, like the real one. */
function backend(options: { roles?: string[]; saved?: Closure[]; locale?: string } = {}) {
  const state = {
    saved: options.saved ?? [DELIVERY, MEETING, HOLIDAY],
    creates: [] as CreateClosureRequest[],
    updates: [] as { id: string; body: UpdateClosureRequest }[],
    deletes: [] as string[],
  };
  const find = (id: unknown) => state.saved.find((closure) => closure.id === id);
  const replace = (next: Closure) => {
    state.saved = state.saved.map((closure) => (closure.id === next.id ? next : closure));
  };
  server.use(
    http.get("*/api/auth/me", () => HttpResponse.json({ ...session, roles: options.roles ?? ["Owner"] })),
    http.get("*/api/shop", () => HttpResponse.json({ ...shop, locale: options.locale ?? "en-US" })),
    http.get("*/api/shop/closures", () => HttpResponse.json([...state.saved].sort(compareClosures))),
    http.post("*/api/shop/closures", async ({ request }) => {
      const body = (await request.json()) as CreateClosureRequest;
      state.creates.push(body);
      if (request.headers.get(TOKEN.headerName) !== TOKEN.token) return problem(400, "No antiforgery token.");
      const created = { ...body, id: `new-${state.creates.length}`, version: 1 } as Closure;
      state.saved = [...state.saved, created];
      return HttpResponse.json(created, { status: 201 });
    }),
    http.put("*/api/shop/closures/:id", async ({ request, params }) => {
      const body = (await request.json()) as UpdateClosureRequest;
      state.updates.push({ id: String(params.id), body });
      const closure = find(params.id);
      if (!closure) return problem(404, "Closure not found.");
      if (body.version !== closure.version) return problem(409, "Changed.", STALE_EDIT);
      const saved = { ...body, id: closure.id, version: closure.version + 1 } as Closure;
      replace(saved);
      return HttpResponse.json(saved);
    }),
    http.delete("*/api/shop/closures/:id", ({ request, params }) => {
      const version = new URL(request.url).searchParams.get("version");
      state.deletes.push(`${String(params.id)}@${version}`);
      const closure = find(params.id);
      if (!closure) return problem(404, "Closure not found.");
      if (version !== String(closure.version)) return problem(409, "Changed.", STALE_EDIT);
      state.saved = state.saved.filter((other) => other !== closure);
      return new HttpResponse(null, { status: 204 });
    }),
  );
  return {
    ...state,
    get saved() {
      return state.saved;
    },
    /** Another tab saves. */
    change(id: string, values: Partial<Closure>) {
      const closure = find(id);
      if (closure) replace({ ...closure, ...values, version: closure.version + 1 });
    },
    /** Another tab deletes. */
    remove(id: string) {
      state.saved = state.saved.filter((closure) => closure.id !== id);
    },
  };
}

async function open() {
  const app = renderApp("/settings/closures");
  await screen.findByRole("heading", { name: "Closures" });
  return app;
}

const click = async (name: string) => userEvent.click(await screen.findByRole("button", { name }));
const list = () =>
  within(screen.getByRole("list", { name: "Closures" }))
    .getAllByRole("listitem")
    .map((item) => item.querySelector("div > div")?.textContent);
const set = (label: string, value: string) => fireEvent.change(screen.getByLabelText(label), { target: { value } });
const choose = (label: string) => userEvent.click(screen.getByLabelText(label));

describe("ClosuresPage", () => {
  describe("for staff", () => {
    it("lists every closure separately and read-only, with its internal reason", async () => {
      backend({ roles: ["Staff"] });
      await open();

      await waitFor(() => expect(list()).toEqual([DELIVERY_TEXT, MEETING_TEXT, HOLIDAY_TEXT]));
      expect(screen.getByText("Internal reason: Delivery")).toBeInTheDocument();
      expect(screen.getByText("Only the shop owner can change closures.")).toBeInTheDocument();
      expect(screen.queryByRole("button", { name: /Add|Edit|Delete/ })).not.toBeInTheDocument();
    });

    it("writes dates and times the way the shop's locale does, and one closed date plainly", async () => {
      backend({
        roles: ["Staff"],
        locale: "en-GB",
        saved: [partial("a", 1320, 1440), { ...HOLIDAY, lastDate: "2026-12-24" }],
      });
      await open();

      await waitFor(() =>
        expect(list()).toEqual(["Mon, 1 Jun 2026, 22:00 – midnight", "Thu, 24 Dec 2026, all day"]),
      );
    });

    it("says so when there are none, and when they cannot be loaded", async () => {
      backend({ roles: ["Staff"], saved: [] });
      const { unmount } = await open();
      expect(screen.getByText("No closures.")).toBeInTheDocument();
      unmount();

      server.use(http.get("*/api/shop/closures", () => problem(503, "Service Unavailable")));
      renderApp("/settings/closures");
      expect(await screen.findByRole("alert")).toHaveTextContent("Could not load your closures.");
      expect(screen.queryByText("No closures.")).not.toBeInTheDocument();
    });
  });

  describe("adding", () => {
    it("is reached from the navigation and makes the kind an explicit choice", async () => {
      const state = backend();
      renderApp("/");
      await userEvent.click(await screen.findByRole("link", { name: "Closures" }));
      await click("Add closure");

      expect(screen.getByLabelText("All day")).not.toBeChecked();
      expect(screen.getByLabelText("Part of one day")).not.toBeChecked();
      expect(screen.queryByLabelText("Date")).not.toBeInTheDocument();
      await click("Add closure");

      expect(screen.getByText("Choose all day or part of one day.")).toBeInTheDocument();
      expect(state.creates).toEqual([]);
    });

    it("saves an inclusive all-day range with null minutes", async () => {
      const state = backend({ saved: [] });
      await open();
      await click("Add closure");

      await choose("All day");
      expect(screen.queryByLabelText("Starts")).not.toBeInTheDocument();
      set("First closed date", "2026-07-01");
      set("Last closed date (included)", "2026-07-03");
      await click("Add closure");

      expect(await screen.findByRole("status")).toHaveTextContent("Closure added.");
      expect(state.creates).toEqual([
        { firstDate: "2026-07-01", lastDate: "2026-07-03", startMinute: null, endMinute: null, reason: null },
      ]);
      expect(list()).toEqual(["Wed, Jul 1, 2026 – Fri, Jul 3, 2026, all day (3 dates)"]);
    });

    it("saves part of one date to the minute, with a trimmed reason", async () => {
      const state = backend({ saved: [] });
      await open();
      await click("Add closure");

      await choose("Part of one day");
      expect(screen.queryByLabelText("Last closed date (included)")).not.toBeInTheDocument();
      set("Date", "2026-06-01");
      set("Starts", "12:10");
      set("Ends", "13:05");
      set("Internal reason (optional)", "  Delivery ");
      await click("Add closure");

      await screen.findByText("Closure added.");
      expect(state.creates).toEqual([
        { firstDate: "2026-06-01", lastDate: "2026-06-01", startMinute: 730, endMinute: 785, reason: "Delivery" },
      ]);
    });

    it("saves an end at midnight as 1440", async () => {
      const state = backend({ saved: [] });
      await open();
      await click("Add closure");

      await choose("Part of one day");
      set("Date", "2026-06-01");
      set("Starts", "22:00");
      await choose("Ends at midnight");
      expect(screen.queryByLabelText("Ends")).not.toBeInTheDocument();
      await click("Add closure");

      await screen.findByText("Closure added.");
      expect(state.creates[0]).toMatchObject({ startMinute: 1320, endMinute: 1440 });
      expect(list()).toEqual(["Mon, Jun 1, 2026, 10:00 PM – midnight"]);
    });

    it("never sends dates or times that belong to the other kind", async () => {
      const state = backend({ saved: [] });
      await open();
      await click("Add closure");

      await choose("Part of one day");
      set("Date", "2026-06-01");
      set("Starts", "09:00");
      set("Ends", "10:00");
      await choose("All day");
      set("Last closed date (included)", "2026-06-05");
      await click("Add closure");
      await screen.findByText("Closure added.");
      expect(state.creates[0]).toMatchObject({ lastDate: "2026-06-05", startMinute: null, endMinute: null });

      await click("Add closure");
      await choose("All day");
      set("First closed date", "2026-06-01");
      set("Last closed date (included)", "2026-06-05");
      await choose("Part of one day");
      set("Starts", "09:00");
      set("Ends", "10:00");
      await click("Add closure");
      await waitFor(() => expect(state.creates).toHaveLength(2));
      expect(state.creates[1]).toMatchObject({ firstDate: "2026-06-01", lastDate: "2026-06-01", startMinute: 540 });
    });

    it("labels the reason as internal and asks to leave out health or personal details", async () => {
      backend();
      await open();
      await click("Add closure");

      expect(screen.getByLabelText("Internal reason (optional)")).toHaveAccessibleDescription(
        /never by customers.*leave out health or personal details/,
      );
    });

    it.each([
      ["All day", { "First closed date": "2026-07-03", "Last closed date (included)": "2026-07-01" }, "The last date must not be before the first."],
      ["All day", { "First closed date": "2026-01-01", "Last closed date (included)": "2027-01-02" }, "A closure can cover at most 366 dates."],
      ["All day", { "First closed date": "2026-07-03" }, "Enter the last closed date. Use the same date for a single day."],
      ["All day", {}, "Enter the first closed date."],
      ["Part of one day", { Starts: "09:00", Ends: "10:00" }, "Enter the date."],
      ["Part of one day", { Date: "2026-06-01", Ends: "10:00" }, "Enter when the closure starts."],
      ["Part of one day", { Date: "2026-06-01", Starts: "09:00" }, "Enter when the closure ends."],
      ["Part of one day", { Date: "2026-06-01", Starts: "10:00", Ends: "10:00" }, "The end must be after the start, on the same day."],
      ["Part of one day", { Date: "2026-06-01", Starts: "22:00", Ends: "02:00" }, "The end must be after the start, on the same day."],
      ["Part of one day", { Date: "2026-06-01", Starts: "22:00", Ends: "00:00" }, "To end at the end of the day, tick “Ends at midnight”."],
      ["Part of one day", { "Internal reason (optional)": "x".repeat(201) }, "The reason must be at most 200 characters."],
    ])("explains an invalid closure (%s, %j) and sends nothing", async (kind, values, message) => {
      const state = backend();
      await open();
      await click("Add closure");
      await choose(kind);
      for (const [label, value] of Object.entries(values)) set(label, value);

      await click("Add closure");

      expect(screen.getByText(message)).toBeInTheDocument();
      expect(state.creates).toEqual([]);
    });

    it("accepts 366 dates", async () => {
      const state = backend({ saved: [] });
      await open();
      await click("Add closure");
      await choose("All day");
      set("First closed date", "2026-01-01");
      set("Last closed date (included)", "2027-01-01");

      await click("Add closure");

      await waitFor(() => expect(state.creates).toHaveLength(1));
    });

    it("keeps the draft when the server cannot be reached or refuses it", async () => {
      backend();
      server.use(http.post("*/api/shop/closures", () => HttpResponse.error()));
      await open();
      await click("Add closure");
      await choose("All day");
      set("First closed date", "2026-07-01");
      set("Last closed date (included)", "2026-07-02");
      await click("Add closure");
      expect(await screen.findByRole("alert")).toHaveTextContent("Could not reach SnapFix");

      server.use(
        http.post("*/api/shop/closures", () =>
          HttpResponse.json(
            { status: 400, title: "Invalid.", errors: { lastDate: ["Server says no."] } },
            { status: 400, headers: { "Content-Type": "application/problem+json" } },
          ),
        ),
      );
      await click("Add closure");
      expect(await screen.findByText("Server says no.")).toBeInTheDocument();
      expect(screen.getByLabelText("First closed date")).toHaveValue("2026-07-01");
    });

    it("cancels without sending", async () => {
      const state = backend();
      await open();
      await click("Add closure");
      await click("Cancel");

      expect(screen.queryByLabelText("All day")).not.toBeInTheDocument();
      expect(state.creates).toEqual([]);
    });
  });

  describe("overlapping closures", () => {
    it("stay separate, and deleting one names it exactly and leaves the other with its boundaries", async () => {
      const state = backend();
      await open();

      await click(`Delete ${DELIVERY_TEXT}`);
      const dialog = screen.getByRole("alertdialog", { name: "Delete this closure?" });
      expect(dialog).toHaveAccessibleDescription(new RegExp(`${DELIVERY_TEXT}.*Delivery`));
      expect(dialog).not.toHaveTextContent(MEETING_TEXT);
      expect(state.deletes).toEqual([]);
      await click("Delete closure");

      expect(await screen.findByRole("status")).toHaveTextContent(`Deleted: ${DELIVERY_TEXT}.`);
      expect(state.deletes).toEqual(["a@1"]);
      expect(list()).toEqual([MEETING_TEXT, HOLIDAY_TEXT]);
      expect(state.saved).toEqual([MEETING, HOLIDAY]);
    });
  });

  describe("editing", () => {
    it("starts from the saved values and saves with their version", async () => {
      const state = backend();
      await open();
      await click(`Edit ${MEETING_TEXT}`);

      expect(screen.getByLabelText("Part of one day")).toBeChecked();
      expect(screen.getByLabelText("Date")).toHaveValue("2026-06-01");
      expect(screen.getByLabelText("Starts")).toHaveValue("10:00");
      expect(screen.getByRole("button", { name: "Save closure" })).toBeDisabled();
      set("Ends", "11:45");
      set("Internal reason (optional)", "");
      await click("Save closure");

      expect(await screen.findByRole("status")).toHaveTextContent("Closure saved.");
      expect(state.updates).toEqual([
        {
          id: "b",
          body: { firstDate: "2026-06-01", lastDate: "2026-06-01", startMinute: 600, endMinute: 705, reason: null, version: 1 },
        },
      ]);
      expect(list()).toEqual([DELIVERY_TEXT, "Mon, Jun 1, 2026, 10:00 AM – 11:45 AM", HOLIDAY_TEXT]);

      // The next edit uses the version that was just saved.
      await click("Edit Mon, Jun 1, 2026, 10:00 AM – 11:45 AM");
      set("Ends", "12:00");
      await click("Save closure");
      await waitFor(() => expect(state.updates[1]?.body.version).toBe(2));
    });

    it("shows a saved end at midnight as ticked", async () => {
      backend({ saved: [partial("a", 1320, 1440)] });
      await open();
      await click("Edit Mon, Jun 1, 2026, 10:00 PM – midnight");

      expect(screen.getByLabelText("Ends at midnight")).toBeChecked();
    });

    it("never lets a background refetch advance the draft's version", async () => {
      const state = backend();
      const { queryClient } = await open();
      await click(`Edit ${MEETING_TEXT}`);
      set("Ends", "12:00");

      state.change("b", { reason: "Changed elsewhere" });
      await act(() => queryClient.refetchQueries({ queryKey: closuresQueryKey }));
      expect(screen.getByLabelText("Ends")).toHaveValue("12:00");
      expect(screen.getByLabelText("Internal reason (optional)")).toHaveValue("Staff meeting");
      await click("Save closure");

      await screen.findByText("The closure was changed since you opened it");
      expect(state.updates.map((u) => u.body.version)).toEqual([1]);
    });

    it("keeps the draft on screen when a refetch fails", async () => {
      backend();
      const { queryClient } = await open();
      await click(`Edit ${MEETING_TEXT}`);
      set("Ends", "12:00");

      server.use(
        http.get("*/api/shop/closures", () => problem(503, "Service Unavailable")),
        http.get("*/api/shop", () => problem(503, "Service Unavailable")),
        http.get("*/api/auth/me", () => problem(503, "Service Unavailable")),
      );
      await act(() => queryClient.refetchQueries());

      expect(screen.getByLabelText("Ends")).toHaveValue("12:00");
    });
  });

  describe("stale edit", () => {
    const row = (label: string) =>
      within(screen.getByRole("row", { name: new RegExp(`^${label}`) }))
        .getAllByRole("cell")
        .map((cell) => cell.textContent?.trim());

    /** I move the meeting's end to 12:00; meanwhile another tab saves the given change. */
    async function conflict(values: Partial<Closure>) {
      const state = backend();
      await open();
      await click(`Edit ${MEETING_TEXT}`);
      set("Ends", "12:00");
      state.change("b", values);
      await click("Save closure");
      await screen.findByText("The closure was changed since you opened it");
      return state;
    }

    it("keeps the draft and shows it beside the latest saved values", async () => {
      const state = await conflict({ reason: "Training" });

      expect(row("When")).toEqual(["Mon, Jun 1, 2026, 10:00 AM – 12:00 PM your change", MEETING_TEXT]);
      expect(row("Internal reason")).toEqual(["Staff meeting", "Training changed elsewhere"]);
      expect(state.updates).toHaveLength(1); // nothing is resent by itself
    });

    it("keeps my change without undoing theirs, and needs an explicit save", async () => {
      const state = await conflict({ reason: "Training" });

      await click("Keep my changes");
      expect(screen.getByLabelText("Ends")).toHaveValue("12:00");
      expect(screen.getByLabelText("Internal reason (optional)")).toHaveValue("Training");
      expect(state.updates).toHaveLength(1);

      await click("Save closure");
      await screen.findByText("Closure saved.");
      expect(state.updates[1]?.body).toMatchObject({ version: 2, endMinute: 720, reason: "Training" });
    });

    it("never mixes two people's dates and times into a closure nobody entered", async () => {
      const state = await conflict({ startMinute: 480, endMinute: 540 });

      expect(row("When")).toEqual([
        "Mon, Jun 1, 2026, 10:00 AM – 12:00 PM your change",
        "Mon, Jun 1, 2026, 8:00 AM – 9:00 AM changed elsewhere",
      ]);
      await click("Keep my changes");
      await click("Save closure");

      await screen.findByText("Closure saved.");
      expect(state.updates[1]?.body).toMatchObject({ startMinute: 600, endMinute: 720 }); // mine, whole
    });

    it("takes their dates and times whole when only my reason changed", async () => {
      const state = backend();
      await open();
      await click(`Edit ${MEETING_TEXT}`);
      set("Internal reason (optional)", "Mine");
      state.change("b", { firstDate: "2026-06-02", lastDate: "2026-06-03", startMinute: null, endMinute: null });
      await click("Save closure");
      await click("Keep my changes");

      expect(screen.getByLabelText("All day")).toBeChecked();
      await click("Save closure");
      await screen.findByText("Closure saved.");
      expect(state.updates[1]?.body).toEqual({
        firstDate: "2026-06-02",
        lastDate: "2026-06-03",
        startMinute: null,
        endMinute: null,
        reason: "Mine",
        version: 2,
      });
    });

    it("uses the reviewed closure as the baseline in a second conflict", async () => {
      const state = await conflict({ reason: "Training" });
      await click("Keep my changes");
      state.change("b", { reason: "Training, room 2" });
      await click("Save closure");

      await screen.findByText("The closure was changed since you opened it");
      // "Training" was accepted in the first review, so the reason is not my change.
      expect(row("Internal reason")).toEqual(["Training", "Training, room 2 changed elsewhere"]);
      await click("Keep my changes");
      await click("Save closure");

      await screen.findByText("Closure saved.");
      expect(state.updates.map((u) => u.body.version)).toEqual([1, 2, 3]);
      expect(state.updates[2]?.body.reason).toBe("Training, room 2");
    });

    it("can discard the draft", async () => {
      const state = await conflict({ startMinute: 480, endMinute: 540 });

      await click("Discard my changes");

      expect(list()).toEqual(["Mon, Jun 1, 2026, 8:00 AM – 9:00 AM", DELIVERY_TEXT, HOLIDAY_TEXT]);
      expect(state.updates).toHaveLength(1);
    });

    it("keeps the draft when the latest closure cannot be loaded, and can try again", async () => {
      const state = backend();
      await open();
      await click(`Edit ${MEETING_TEXT}`);
      set("Ends", "12:00");
      state.change("b", { reason: "Training" });
      server.use(http.get("*/api/shop/closures", () => problem(503, "Service Unavailable"), { once: true }));
      await click("Save closure");
      await click("Load the latest closure");

      await screen.findByRole("button", { name: "Keep my changes" });
      expect(row("When")[0]).toContain("12:00 PM your change");
    });

    it("says so when the save had succeeded but its response was lost", async () => {
      const state = backend();
      await open();
      await click(`Edit ${MEETING_TEXT}`);
      set("Ends", "12:00");
      state.change("b", { endMinute: 720 });
      await click("Save closure");

      expect(await screen.findByText("Your changes are already reflected in the saved closure.")).toBeInTheDocument();
    });
  });

  describe("edited closure deleted elsewhere", () => {
    async function gone() {
      const state = backend();
      await open();
      await click(`Edit ${MEETING_TEXT}`);
      set("Ends", "12:00");
      state.remove("b");
      await click("Save closure");
      await screen.findByText("This closure was deleted elsewhere");
      return state;
    }

    it("keeps the draft on screen as text to copy and updates the list", async () => {
      const state = await gone();

      expect(screen.getByLabelText("Your draft")).toHaveValue(
        "Mon, Jun 1, 2026, 10:00 AM – 12:00 PM\nInternal reason: Staff meeting",
      );
      expect(screen.getByLabelText("Your draft")).toHaveAttribute("readonly");
      await waitFor(() => expect(list()).toEqual([DELIVERY_TEXT, HOLIDAY_TEXT]));
      expect(state.creates).toEqual([]);
    });

    it("can become a new closure, but only after an explicit save", async () => {
      const state = await gone();

      await click("Use as a new closure");
      expect(screen.getByLabelText("Ends")).toHaveValue("12:00");
      expect(state.creates).toEqual([]);

      await click("Add closure");
      await screen.findByText("Closure added.");
      expect(state.creates).toEqual([
        { firstDate: "2026-06-01", lastDate: "2026-06-01", startMinute: 600, endMinute: 720, reason: "Staff meeting" },
      ]);
    });

    it("is recognised when the deletion is only found while loading the latest", async () => {
      const state = backend();
      await open();
      await click(`Edit ${MEETING_TEXT}`);
      set("Ends", "12:00");
      server.use(http.put("*/api/shop/closures/:id", () => problem(409, "Changed.", STALE_EDIT)));
      state.remove("b");
      await click("Save closure");

      expect(await screen.findByText("This closure was deleted elsewhere")).toBeInTheDocument();
      expect(screen.getByLabelText("Your draft")).toBeInTheDocument();
    });
  });

  describe("deleting", () => {
    it("does nothing when the owner keeps it", async () => {
      const state = backend();
      await open();
      await click(`Delete ${HOLIDAY_TEXT}`);
      await click("Keep it");

      expect(screen.queryByRole("alertdialog")).not.toBeInTheDocument();
      expect(state.deletes).toEqual([]);
    });

    it("needs a fresh review of the latest values before another attempt when it was stale", async () => {
      const state = backend();
      await open();
      await click(`Delete ${MEETING_TEXT}`);
      state.change("b", { endMinute: 780, reason: "Training" });
      await click("Delete closure");

      await screen.findByText("The closure was changed since you chose to delete it");
      expect(screen.getByText(`${MEETING_TEXT} (Staff meeting)`)).toBeInTheDocument();
      expect(screen.getByText("Mon, Jun 1, 2026, 10:00 AM – 1:00 PM (Training)")).toBeInTheDocument();
      expect(screen.queryByRole("button", { name: "Delete closure" })).not.toBeInTheDocument();
      expect(state.deletes).toEqual(["b@1"]);

      await click("Review deletion again");
      expect(state.deletes).toEqual(["b@1"]); // reviewing again does not delete
      expect(screen.getByRole("alertdialog")).toHaveAccessibleDescription(/10:00 AM – 1:00 PM.*Training/);

      await click("Delete closure");
      await screen.findByText("Deleted: Mon, Jun 1, 2026, 10:00 AM – 1:00 PM.");
      expect(state.deletes).toEqual(["b@1", "b@2"]);
    });

    it("uses the version that was on screen, whatever a refetch brings meanwhile", async () => {
      const state = backend();
      const { queryClient } = await open();
      await click(`Delete ${MEETING_TEXT}`);
      state.change("b", { endMinute: 780 });
      await act(() => queryClient.refetchQueries({ queryKey: closuresQueryKey }));
      await click("Delete closure");

      await screen.findByText("The closure was changed since you chose to delete it");
      expect(state.deletes).toEqual(["b@1"]);
      expect(state.saved).toHaveLength(3);
    });

    it("can keep the closure after a stale attempt, or when the latest cannot be loaded at first", async () => {
      const state = backend();
      await open();
      await click(`Delete ${MEETING_TEXT}`);
      state.change("b", { endMinute: 780 });
      server.use(http.get("*/api/shop/closures", () => problem(503, "Service Unavailable"), { once: true }));
      await click("Delete closure");
      expect(await screen.findByText(/The latest closure could not be loaded/)).toBeInTheDocument();

      await click("Load the latest closure");
      await screen.findByRole("button", { name: "Review deletion again" });
      await click("Keep it");

      expect(state.deletes).toEqual(["b@1"]);
      expect(list()).toContain("Mon, Jun 1, 2026, 10:00 AM – 1:00 PM");
    });

    it("says so when it had already been deleted", async () => {
      const state = backend();
      await open();
      await click(`Delete ${MEETING_TEXT}`);
      state.remove("b");
      await click("Delete closure");

      expect(await screen.findByText("That closure had already been deleted.")).toBeInTheDocument();
      await waitFor(() => expect(list()).toEqual([DELIVERY_TEXT, HOLIDAY_TEXT]));
    });

    it("stays open with the reason when the server cannot be reached", async () => {
      backend();
      server.use(http.delete("*/api/shop/closures/:id", () => HttpResponse.error()));
      await open();
      await click(`Delete ${MEETING_TEXT}`);
      await click("Delete closure");

      expect(await screen.findByText(/Could not reach SnapFix/)).toBeInTheDocument();
      expect(screen.getByRole("alertdialog")).toBeInTheDocument();
    });
  });

  it("does one thing at a time, so starting another cannot lose a draft", async () => {
    backend();
    await open();
    await click(`Edit ${MEETING_TEXT}`);

    expect(screen.queryByRole("button", { name: /^Delete / })).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: /^Edit / })).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Add closure" })).not.toBeInTheDocument();
    expect(list()).toEqual([DELIVERY_TEXT, MEETING_TEXT, HOLIDAY_TEXT]); // still visible for reference
  });
});
