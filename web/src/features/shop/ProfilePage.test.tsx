import { act, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { http, HttpResponse } from "msw";
import type { Shop, UpdateShopRequest } from "../../api/client";
import { problem, server, session, shop, TOKEN } from "../../test/server";
import { renderApp } from "../../test/render";
import { shopQueryKey } from "./shop";
import { sessionQueryKey } from "../auth/session";

const STALE = "urn:snapfix:problem:stale-edit";
const CURRENCY_IN_USE = "urn:snapfix:problem:currency-in-use";

/** A server that keeps one profile and checks versions, like the real one. */
function backend(options: { roles?: string[]; saved?: Shop } = {}) {
  const state = { saved: options.saved ?? shop, requests: [] as UpdateShopRequest[] };
  server.use(
    http.get("*/api/auth/me", () => HttpResponse.json({ ...session, roles: options.roles ?? ["Owner"] })),
    http.get("*/api/shop", () => HttpResponse.json(state.saved)),
    http.put("*/api/shop", async ({ request }) => {
      const body = (await request.json()) as UpdateShopRequest;
      state.requests.push(body);
      if (request.headers.get(TOKEN.headerName) !== TOKEN.token) return problem(400, "No antiforgery token.");
      if (body.version !== state.saved.version) return problem(409, "Changed.", STALE);
      state.saved = { ...body, id: shop.id, version: body.version + 1 };
      return HttpResponse.json(state.saved);
    }),
  );
  return state;
}

async function open() {
  const app = renderApp("/settings/profile");
  await screen.findByRole("heading", { name: "Shop profile" });
  return app;
}

const save = () => userEvent.click(screen.getByRole("button", { name: "Save" }));

async function retype(label: string, text: string) {
  await userEvent.clear(screen.getByLabelText(label));
  await userEvent.type(screen.getByLabelText(label), text);
}

describe("ProfilePage", () => {
  describe("for an owner", () => {
    it("is reached from the navigation and shows the saved values", async () => {
      backend();
      renderApp("/");
      await userEvent.click(await screen.findByRole("link", { name: "Shop profile" }));

      expect(await screen.findByLabelText("Shop name")).toHaveValue("Northside Phone Repair");
      expect(screen.getByLabelText("Time zone")).toHaveValue("America/Chicago");
      expect(screen.getByLabelText("Currency")).toHaveValue("USD");
      expect(screen.getByLabelText("Locale")).toHaveValue("en-US");
      expect(screen.getByLabelText("Capacity")).toHaveValue("1");
      expect(screen.getByText(/does not account for bookings/)).toBeInTheDocument();
      expect(screen.getByRole("button", { name: "Save" })).toBeDisabled();
    });

    it("saves every field with the version it was loaded with", async () => {
      const state = backend({ saved: { ...shop, version: 7 } });
      await open();

      await retype("Shop name", "  New Name ");
      await retype("Currency", "eur");
      await retype("Locale", "de-DE");
      await retype("Capacity", "3");
      await save();

      expect(await screen.findByRole("status")).toHaveTextContent("Shop profile saved.");
      expect(state.requests).toEqual([
        { name: "New Name", timeZone: "America/Chicago", currency: "EUR", locale: "de-DE", capacity: 3, version: 7 },
      ]);
      expect(screen.getByLabelText("Shop name")).toHaveValue("New Name");

      // The next edit is based on the version that was just saved.
      await retype("Capacity", "4");
      await save();
      await waitFor(() => expect(state.saved).toMatchObject({ capacity: 4, version: 9 }));
    });

    it("disables the form while saving, so a save is sent once", async () => {
      const state = backend();
      let release!: () => void;
      const pending = new Promise<void>((resolve) => (release = resolve));
      server.use(
        http.put("*/api/shop", async ({ request }) => {
          state.requests.push((await request.json()) as UpdateShopRequest);
          await pending;
          return HttpResponse.json({ ...shop, capacity: 2, version: 2 });
        }),
      );
      await open();

      await retype("Capacity", "2");
      await save();

      expect(await screen.findByRole("button", { name: "Saving…" })).toBeDisabled();
      expect(screen.getByLabelText("Capacity")).toBeDisabled();
      release();
      await screen.findByText("Shop profile saved.");
      expect(state.requests).toHaveLength(1);
    });

    it.each(["", "0", "101", "1.5", "-1", "1e1", "abc"])("refuses capacity %j without calling the server", async (value) => {
      const state = backend();
      await open();

      await userEvent.clear(screen.getByLabelText("Capacity"));
      if (value) await userEvent.type(screen.getByLabelText("Capacity"), value);
      await save();

      expect(screen.getByText("Enter a whole number from 1 to 100.")).toBeInTheDocument();
      expect(screen.getByLabelText("Capacity")).toHaveAttribute("aria-invalid", "true");
      expect(state.requests).toEqual([]);
    });

    it("shows the server's message beside the field and keeps the draft", async () => {
      backend();
      server.use(
        http.put("*/api/shop", () =>
          HttpResponse.json(
            { status: 400, title: "Invalid.", errors: { currency: ["Choose a supported ISO 4217 currency."] } },
            { status: 400, headers: { "Content-Type": "application/problem+json" } },
          ),
        ),
      );
      await open();

      await retype("Currency", "ZZZ");
      await save();

      expect(await screen.findByText("Choose a supported ISO 4217 currency.")).toBeInTheDocument();
      expect(screen.getByLabelText("Currency")).toHaveAccessibleDescription(/Choose a supported/);
      expect(screen.getByLabelText("Currency")).toHaveValue("ZZZ");
    });

    it("keeps the draft when the server cannot be reached or refuses the save", async () => {
      backend();
      server.use(http.put("*/api/shop", () => HttpResponse.error()));
      await open();
      await retype("Shop name", "Draft name");

      await save();
      expect(await screen.findByRole("alert")).toHaveTextContent("Could not reach SnapFix");
      expect(screen.getByLabelText("Shop name")).toHaveValue("Draft name");

      server.use(http.put("*/api/shop", () => problem(403, "Forbidden")));
      await save();
      await waitFor(() => expect(screen.getByRole("alert")).toHaveTextContent("Forbidden"));
      expect(screen.getByLabelText("Shop name")).toHaveValue("Draft name");
    });

    it("discards changes on request", async () => {
      backend();
      await open();
      await retype("Shop name", "Draft name");

      await userEvent.click(screen.getByRole("button", { name: "Discard changes" }));

      expect(screen.getByLabelText("Shop name")).toHaveValue("Northside Phone Repair");
    });

    it("keeps a saved zone that the browser does not list", async () => {
      backend({ saved: { ...shop, timeZone: "Not/AZone" } });
      await open();

      expect(screen.getByLabelText("Time zone")).toHaveValue("Not/AZone");
    });
  });

  describe("for staff", () => {
    it("shows the same values read-only", async () => {
      backend({ roles: ["Staff"], saved: { ...shop, capacity: 3 } });
      await open();

      for (const value of ["Northside Phone Repair", "America/Chicago", "USD", "en-US", "3"]) {
        expect(screen.getByText(value)).toBeInTheDocument();
      }
      expect(screen.getByText("Only the shop owner can change these settings.")).toBeInTheDocument();
      expect(screen.queryByRole("textbox")).not.toBeInTheDocument();
      expect(screen.queryByRole("combobox")).not.toBeInTheDocument();
      expect(screen.queryByRole("button", { name: "Save" })).not.toBeInTheDocument();
    });
  });

  describe("time-zone change", () => {
    it("warns first and saves only after confirmation", async () => {
      const state = backend();
      await open();

      await userEvent.selectOptions(screen.getByLabelText("Time zone"), "Asia/Tokyo");
      await save();

      const warning = screen.getByRole("alert");
      expect(warning).toHaveTextContent("Change the time zone from America/Chicago to Asia/Tokyo?");
      expect(warning).toHaveTextContent("Weekly hours keep their wall-clock times.");
      expect(warning).toHaveTextContent("Closures keep their local dates and times.");
      expect(warning).toHaveTextContent("Availability is recalculated in the new zone.");
      expect(state.requests).toEqual([]);

      await userEvent.click(screen.getByRole("button", { name: "Change time zone and save" }));
      expect(await screen.findByText("Shop profile saved.")).toBeInTheDocument();
      expect(state.saved.timeZone).toBe("Asia/Tokyo");
    });

    it("sends nothing when the owner goes back, and keeps the draft", async () => {
      const state = backend();
      await open();

      await userEvent.selectOptions(screen.getByLabelText("Time zone"), "Asia/Tokyo");
      await save();
      await userEvent.click(screen.getByRole("button", { name: "Go back" }));

      expect(screen.queryByRole("alert")).not.toBeInTheDocument();
      expect(screen.getByLabelText("Time zone")).toHaveValue("Asia/Tokyo");
      expect(state.requests).toEqual([]);
    });

    it("does not warn about other changes", async () => {
      const state = backend();
      await open();

      await retype("Capacity", "2");
      await save();

      await waitFor(() => expect(state.saved.capacity).toBe(2));
      expect(screen.queryByText(/Change the time zone/)).not.toBeInTheDocument();
    });
  });

  describe("background refetch", () => {
    it("never advances the version a draft is based on", async () => {
      const state = backend();
      const { queryClient } = await open();
      await retype("Shop name", "My draft");

      state.saved = { ...shop, capacity: 9, version: 2 };
      await act(() => queryClient.refetchQueries({ queryKey: shopQueryKey }));
      expect(queryClient.getQueryData<Shop>(shopQueryKey)?.version).toBe(2);

      expect(screen.getByLabelText("Shop name")).toHaveValue("My draft");
      expect(screen.getByLabelText("Capacity")).toHaveValue("1");
      await save();

      expect(await screen.findByText("The shop profile was changed since you opened it")).toBeInTheDocument();
      expect(state.requests.map((r) => r.version)).toEqual([1]);
      expect(state.saved.capacity).toBe(9); // the other save was not overwritten
    });

    it("shows newer values while nothing has been edited, and edits are then based on them", async () => {
      const state = backend();
      const { queryClient } = await open();

      state.saved = { ...shop, capacity: 9, version: 2 };
      await act(() => queryClient.refetchQueries({ queryKey: shopQueryKey }));
      expect(await screen.findByDisplayValue("9")).toBeInTheDocument();
      await retype("Shop name", "Newer");
      await save();

      await screen.findByText("Shop profile saved.");
      expect(state.requests).toMatchObject([{ capacity: 9, version: 2 }]);
    });

    it("keeps the draft on screen when a refetch of the shop or the session fails", async () => {
      backend();
      const { queryClient } = await open();
      await retype("Shop name", "My draft");

      server.use(
        http.get("*/api/shop", () => problem(503, "Service Unavailable")),
        http.get("*/api/auth/me", () => problem(503, "Service Unavailable")),
      );
      await act(() => queryClient.refetchQueries({ queryKey: shopQueryKey }));
      await act(() => queryClient.refetchQueries({ queryKey: sessionQueryKey }));
      expect(queryClient.getQueryState(sessionQueryKey)?.status).toBe("error");

      expect(screen.getByLabelText("Shop name")).toHaveValue("My draft");
    });
  });

  describe("stale profile", () => {
    const row = (label: string) => within(screen.getByRole("row", { name: new RegExp(`^${label}`) })).getAllByRole("cell");

    async function conflict() {
      const state = backend();
      await open();
      await retype("Shop name", "Mine");
      state.saved = { ...shop, locale: "es-US", capacity: 5, version: 2 };
      await save();
      await screen.findByText("The shop profile was changed since you opened it");
      return state;
    }

    it("keeps the draft, shows it beside the saved values and saves nothing by itself", async () => {
      const state = await conflict();

      expect(screen.getByLabelText("Shop name")).toHaveValue("Mine");
      expect(row("Shop name").map((c) => c.textContent)).toEqual(["Mine your change", "Northside Phone Repair "]);
      expect(row("Capacity").map((c) => c.textContent)).toEqual(["1 ", "5 changed elsewhere"]);
      expect(screen.queryByRole("button", { name: "Save" })).not.toBeInTheDocument();
      expect(screen.queryByText(/while services have prices/)).not.toBeInTheDocument();
      expect(state.requests).toHaveLength(1);
      expect(state.saved.version).toBe(2);
    });

    it("keeps my changes on top of the latest profile, without undoing others, and needs an explicit save", async () => {
      const state = await conflict();

      await userEvent.click(screen.getByRole("button", { name: "Keep my changes" }));
      expect(screen.getByLabelText("Shop name")).toHaveValue("Mine");
      expect(screen.getByLabelText("Capacity")).toHaveValue("5");
      expect(state.requests).toHaveLength(1);

      await save();
      await screen.findByText("Shop profile saved.");
      expect(state.saved).toMatchObject({ name: "Mine", locale: "es-US", capacity: 5, version: 3 });
    });

    it("handles a second conflict against the profile that was reviewed, not the original", async () => {
      const state = await conflict();
      await userEvent.click(screen.getByRole("button", { name: "Keep my changes" }));

      state.saved = { ...state.saved, capacity: 6, version: 3 };
      await save();
      await screen.findByText("The shop profile was changed since you opened it");

      // The locale was accepted in the first review, so it is neither my change nor news.
      expect(row("Locale").map((c) => c.textContent)).toEqual(["es-US ", "es-US "]);
      expect(row("Capacity").map((c) => c.textContent)).toEqual(["5 ", "6 changed elsewhere"]);
      await userEvent.click(screen.getByRole("button", { name: "Keep my changes" }));
      await save();

      await screen.findByText("Shop profile saved.");
      expect(state.requests.map((r) => r.version)).toEqual([1, 2, 3]);
      expect(state.saved).toMatchObject({ name: "Mine", locale: "es-US", capacity: 6, version: 4 });
    });

    it("can discard the draft and show the latest profile", async () => {
      const state = await conflict();

      await userEvent.click(screen.getByRole("button", { name: "Discard my changes" }));

      expect(screen.getByLabelText("Shop name")).toHaveValue("Northside Phone Repair");
      expect(screen.getByLabelText("Capacity")).toHaveValue("5");
      expect(state.requests).toHaveLength(1);
    });

    it("keeps the draft when the latest profile cannot be loaded, and can try again", async () => {
      const state = backend();
      await open();
      await retype("Shop name", "Mine");
      state.saved = { ...shop, capacity: 5, version: 2 };
      server.use(http.get("*/api/shop", () => problem(503, "Service Unavailable"), { once: true }));
      await save();

      await userEvent.click(await screen.findByRole("button", { name: "Load the latest profile" }));
      expect(await screen.findByRole("button", { name: "Keep my changes" })).toBeInTheDocument();
      expect(screen.getByLabelText("Shop name")).toHaveValue("Mine");
    });

    it("says so when the save had succeeded but its response was lost", async () => {
      const state = backend();
      await open();
      await retype("Shop name", "Mine ");
      state.saved = { ...shop, name: "Mine", version: 2 };
      await save();

      expect(await screen.findByText("Your changes are already reflected in the saved profile.")).toBeInTheDocument();
      expect(screen.queryByRole("alert")).not.toBeInTheDocument();
    });

    it("still warns about a time-zone change after the review", async () => {
      const state = backend();
      await open();
      await userEvent.selectOptions(screen.getByLabelText("Time zone"), "Asia/Tokyo");
      state.saved = { ...shop, timeZone: "Europe/London", version: 2 };
      await save();
      await userEvent.click(screen.getByRole("button", { name: "Change time zone and save" }));
      await userEvent.click(await screen.findByRole("button", { name: "Keep my changes" }));

      await save();

      expect(screen.getByRole("alert")).toHaveTextContent("from Europe/London to Asia/Tokyo");
      expect(state.requests).toHaveLength(1);
    });
  });

  describe("currency blocked by priced services", () => {
    async function blocked() {
      const state = backend();
      server.use(
        http.put("*/api/shop", async ({ request }) => {
          const body = (await request.json()) as UpdateShopRequest;
          state.requests.push(body);
          if (body.currency !== "USD") return problem(409, "The currency cannot change.", CURRENCY_IN_USE);
          state.saved = { ...body, id: shop.id, version: body.version + 1 };
          return HttpResponse.json(state.saved);
        }),
        http.get("*/api/shop/services", () =>
          HttpResponse.json([
            { id: "1", version: 1, name: "Screen", durationMinutes: 45, priceMin: "50.00", priceMax: "90.00", currency: "USD" },
            { id: "2", version: 1, name: "Diagnostic", durationMinutes: 20, priceMin: "0.00", priceMax: "0.00", currency: "USD" },
            { id: "3", version: 1, name: "Water damage", durationMinutes: 60, priceMin: null, priceMax: null, currency: null },
          ]),
        ),
      );
      await open();
      await retype("Shop name", "Mine");
      await retype("Currency", "EUR");
      await save();
      await screen.findByText("The currency cannot change to EUR while services have prices");
      return state;
    }

    it("explains what to clear, keeps the draft and is not mistaken for a stale profile", async () => {
      await blocked();

      expect(await screen.findByText("Screen")).toBeInTheDocument();
      expect(screen.getByText("Diagnostic")).toBeInTheDocument(); // free is a price
      expect(screen.queryByText("Water damage")).not.toBeInTheDocument();
      expect(screen.queryByText(/changed since you opened it/)).not.toBeInTheDocument();
      expect(screen.getByLabelText("Shop name")).toHaveValue("Mine");
      expect(screen.getByLabelText("Currency")).toHaveValue("EUR");
    });

    it("can keep the old currency and save the other changes", async () => {
      const state = await blocked();

      await userEvent.click(screen.getByRole("button", { name: "Keep USD" }));
      expect(screen.queryByRole("alert")).not.toBeInTheDocument();
      await save();

      await screen.findByText("Shop profile saved.");
      expect(state.saved).toMatchObject({ name: "Mine", currency: "USD" });
      expect(state.requests.map((r) => r.version)).toEqual([1, 1]);
    });
  });
});
