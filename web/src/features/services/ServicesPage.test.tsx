import { act, fireEvent, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { http, HttpResponse } from "msw";
import type { CreateServiceRequest, Service, Shop, UpdateServiceRequest, WeeklyHours } from "../../api/client";
import { CURRENCY_CHANGED, STALE_EDIT } from "../../api/problemTypes";
import { problem, server, session, shop, TOKEN } from "../../test/server";
import { renderApp } from "../../test/render";
import { shopQueryKey } from "../shop/shop";
import { compareServices } from "./serviceDraft";
import { servicesQueryKey } from "./services";

const service = (id: string, name: string, price: [string, string] | null, values: Partial<Service> = {}): Service => ({
  id,
  version: 1,
  name,
  durationMinutes: 45,
  priceMin: price?.[0] ?? null,
  priceMax: price?.[1] ?? null,
  currency: price ? "USD" : null,
  ...values,
});

const BATTERY = service("a", "Battery", ["60.00", "60.00"]);
const DIAGNOSTIC = service("b", "Diagnostic", ["0.00", "0.00"], { durationMinutes: 20 });
const SCREEN = service("c", "Screen", ["50.00", "90.50"], { durationMinutes: 90 });
const WATER = service("d", "Water damage", null, { durationMinutes: 120 });
const ALL = [BATTERY, DIAGNOSTIC, SCREEN, WATER];

const BATTERY_TEXT = "Battery, 45 min, Fixed price $60.00";
const SCREEN_TEXT = "Screen, 1 h 30 min, Price range $50.00 – $90.50";
const WATER_TEXT = "Water damage, 2 h, Price on request";

const NINE_TO_FIVE: WeeklyHours = { version: 1, periods: [{ weekday: 1, opensMinute: 540, closesMinute: 1020 }] };

interface Options {
  roles?: string[];
  saved?: Service[];
  shop?: Partial<Shop>;
  hours?: WeeklyHours;
}

/** A server that keeps services, versions and the shop's currency, and never rounds, like the real one. */
function backend(options: Options = {}) {
  const state = {
    saved: options.saved ?? ALL,
    shop: { ...shop, ...options.shop },
    creates: [] as CreateServiceRequest[],
    updates: [] as { id: string; body: UpdateServiceRequest }[],
    deletes: [] as string[],
    /** Another tab saves. */
    change(id: string, values: Partial<Service>) {
      state.saved = state.saved.map((s) => (s.id === id ? { ...s, ...values, version: s.version + 1 } : s));
    },
    /** Another tab deletes. */
    remove(id: string) {
      state.saved = state.saved.filter((s) => s.id !== id);
    },
  };
  const stored = (body: CreateServiceRequest, id: string, version: number): Service => {
    const decimals = state.shop.currency === "JPY" ? 0 : 2;
    const display = (amount: string | null) => {
      if (amount === null) return null;
      const [whole = "", fraction = ""] = amount.split(".");
      return decimals === 0 ? whole : `${whole}.${fraction.padEnd(decimals, "0")}`;
    };
    return {
      id,
      version,
      name: body.name,
      durationMinutes: body.durationMinutes,
      priceMin: display(body.priceMin),
      priceMax: display(body.priceMax),
      currency: body.currency ?? null,
    };
  };
  const conflict = (body: CreateServiceRequest) => body.priceMin !== null && body.currency !== state.shop.currency;
  server.use(
    http.get("*/api/auth/me", () => HttpResponse.json({ ...session, roles: options.roles ?? ["Owner"] })),
    http.get("*/api/shop", () => HttpResponse.json(state.shop)),
    http.get("*/api/shop/hours", () => HttpResponse.json(options.hours ?? NINE_TO_FIVE)),
    http.get("*/api/shop/pricing-terms", () =>
      HttpResponse.json({ configured: false, pricingVersion: 0, taxMode: null, taxRateBasisPoints: null, taxLabel: null, currency: "USD" }),
    ),
    http.get("*/api/shop/services", () => HttpResponse.json([...state.saved].sort(compareServices))),
    http.post("*/api/shop/services", async ({ request }) => {
      const body = (await request.json()) as CreateServiceRequest;
      state.creates.push(body);
      if (request.headers.get(TOKEN.headerName) !== TOKEN.token) return problem(400, "No antiforgery token.");
      if (conflict(body)) return problem(409, "Currency changed.", CURRENCY_CHANGED);
      const created = stored(body, `new-${state.creates.length}`, 1);
      state.saved = [...state.saved, created];
      return HttpResponse.json(created, { status: 201 });
    }),
    http.put("*/api/shop/services/:id", async ({ request, params }) => {
      const body = (await request.json()) as UpdateServiceRequest;
      state.updates.push({ id: String(params.id), body });
      const current = state.saved.find((s) => s.id === params.id);
      if (!current) return problem(404, "Service not found.");
      if (body.version !== current.version) return problem(409, "Changed.", STALE_EDIT);
      if (conflict(body)) return problem(409, "Currency changed.", CURRENCY_CHANGED);
      const saved = stored(body, current.id, current.version + 1);
      state.saved = state.saved.map((s) => (s.id === saved.id ? saved : s));
      return HttpResponse.json(saved);
    }),
    http.delete("*/api/shop/services/:id", ({ request, params }) => {
      const version = new URL(request.url).searchParams.get("version");
      state.deletes.push(`${String(params.id)}@${version}`);
      const current = state.saved.find((s) => s.id === params.id);
      if (!current) return problem(404, "Service not found.");
      if (version !== String(current.version)) return problem(409, "Changed.", STALE_EDIT);
      state.saved = state.saved.filter((s) => s !== current);
      return new HttpResponse(null, { status: 204 });
    }),
  );
  return state;
}

const plain = (text: string | null | undefined) => text?.replace(/\s+/g, " ").trim();

async function open() {
  const app = renderApp("/settings/services");
  await screen.findByRole("heading", { name: "Services" });
  return app;
}

const click = async (name: string) => userEvent.click(await screen.findByRole("button", { name }));
const rows = () =>
  within(screen.getByRole("list", { name: "Services" }))
    .getAllByRole("listitem")
    .map((item) => plain(item.querySelector(":scope > div")?.textContent));
const set = (label: string, value: string) => fireEvent.change(screen.getByLabelText(label), { target: { value } });
const choose = (label: string) => userEvent.click(screen.getByLabelText(label));

async function startNew(name = "New", duration = "30") {
  await click("Add service");
  set("Service name", name);
  set("Duration in minutes", duration);
}

describe("ServicesPage", () => {
  describe("for staff", () => {
    it("is a read-only catalog in which the four kinds of price look different", async () => {
      backend({ roles: ["Staff"] });
      await open();

      expect(rows()).toEqual([
        "Battery45 min Fixed price $60.00",
        "Diagnostic20 min Free",
        "Screen1 h 30 min Price range $50.00 – $90.50",
        "Water damage2 h Price on request",
      ]);
      const labels = ["Fixed price", "Free", "Price range", "Price on request"];
      expect(new Set(labels.map((label) => screen.getByText(label).className)).size).toBe(4);
      expect(screen.getByText("Only the shop owner can change services.")).toBeInTheDocument();
      expect(screen.queryByRole("button", { name: /Add|Edit|Delete/ })).not.toBeInTheDocument();
    });

    it("writes prices the way the shop's locale does", async () => {
      backend({
        roles: ["Staff"],
        shop: { locale: "de-DE", currency: "EUR" },
        saved: [service("a", "Akku", ["49.90", "1234.50"], { currency: "EUR" })],
      });
      await open();

      expect(rows()).toEqual(["Akku45 min Price range 49,90 € – 1.234,50 €"]);
    });

    it("says so when there are none, and when they cannot be loaded", async () => {
      backend({ roles: ["Staff"], saved: [] });
      const { unmount } = await open();
      expect(screen.getByText("No services.")).toBeInTheDocument();
      unmount();

      server.use(http.get("*/api/shop/services", () => problem(503, "Service Unavailable")));
      renderApp("/settings/services");
      expect(await screen.findByRole("alert")).toHaveTextContent("Could not load your services.");
      expect(screen.queryByText("No services.")).not.toBeInTheDocument();
    });
  });

  describe("adding", () => {
    it("is reached from the navigation and makes the price an explicit choice", async () => {
      const state = backend();
      renderApp("/");
      await userEvent.click(await screen.findByRole("link", { name: "Services" }));
      await startNew();

      for (const radio of screen.getAllByRole("radio")) expect(radio).not.toBeChecked();
      await click("Add service");

      expect(screen.getByText("Choose how this service is priced.")).toBeInTheDocument();
      expect(state.creates).toEqual([]);
    });

    it("sends price on request as nulls without a currency", async () => {
      const state = backend({ saved: [] });
      await open();
      await startNew("  Water damage ", "120");
      await choose("Price on request");
      await click("Add service");

      expect(await screen.findByRole("status")).toHaveTextContent("Service added.");
      expect(state.creates).toEqual([
        { name: "Water damage", durationMinutes: 120, priceMin: null, priceMax: null, currency: null },
      ]);
      expect(rows()).toEqual(["Water damage2 h Price on request"]);
    });

    it("sends free as zero with the currency, unlike price on request", async () => {
      const state = backend({ saved: [] });
      await open();
      await startNew("Diagnostic", "20");
      await choose("Free");
      await click("Add service");

      await screen.findByText("Service added.");
      expect(state.creates).toEqual([
        { name: "Diagnostic", durationMinutes: 20, priceMin: "0", priceMax: "0", currency: "USD" },
      ]);
      expect(rows()).toEqual(["Diagnostic20 min Free"]);
    });

    it("sends a comma-decimal price as an exact decimal string", async () => {
      const state = backend({ saved: [], shop: { locale: "de-DE", currency: "EUR" } });
      await open();
      await startNew("Akku");
      await choose("Fixed price");
      expect(screen.getByLabelText("Price in EUR")).toHaveAccessibleDescription("Such as 49,90, with at most 2 decimals.");
      set("Price in EUR", "49,90");
      expect(plain(screen.getByText(/^Reads as/).textContent)).toBe("Reads as: Fixed price 49,90 €");
      await click("Add service");

      await screen.findByText("Service added.");
      expect(state.creates[0]).toMatchObject({ priceMin: "49.90", priceMax: "49.90", currency: "EUR" });
      expect(rows()).toEqual(["Akku30 min Fixed price 49,90 €"]);

      // Editing it shows the same text again, and an unchanged price is no change.
      await userEvent.click(screen.getByRole("button", { name: /^Edit Akku/ }));
      expect(screen.getByLabelText("Price in EUR")).toHaveValue("49,90");
      expect(screen.getByRole("button", { name: "Save service" })).toBeDisabled();
    });

    it("sends a range", async () => {
      const state = backend({ saved: [] });
      await open();
      await startNew();
      await choose("Price range");
      set("Lowest price in USD", "0");
      set("Highest price in USD", "90.5");
      await click("Add service");

      await screen.findByText("Service added.");
      expect(state.creates[0]).toMatchObject({ priceMin: "0", priceMax: "90.5", currency: "USD" });
    });

    it("never sends amounts that belong to another kind of price", async () => {
      const state = backend({ saved: [] });
      await open();
      await startNew();
      await choose("Fixed price");
      set("Price in USD", "75");
      await choose("Price on request");
      await click("Add service");

      await screen.findByText("Service added.");
      expect(state.creates[0]).toMatchObject({ priceMin: null, priceMax: null, currency: null });
    });

    it.each([
      ["en-US", "USD", "49.905", "USD has at most 2 decimals. Nothing was rounded."],
      ["en-US", "USD", "49.900", "USD has at most 2 decimals. Nothing was rounded."],
      ["ja-JP", "JPY", "50.5", "JPY has no decimals. Nothing was rounded."],
      ["en-US", "USD", "49,90", "Enter an amount such as 49.90, without a currency sign or thousands separators."],
      ["de-DE", "EUR", "49.90", "Enter an amount such as 49,90, without a currency sign or thousands separators."],
      ["de-DE", "EUR", "1.500", "Enter an amount such as 49,90, without a currency sign or thousands separators."],
      ["en-US", "USD", "-5", "Enter an amount such as 49.90, without a currency sign or thousands separators."],
      ["en-US", "USD", "", "Enter an amount such as 49.90, without a currency sign or thousands separators."],
      ["en-US", "USD", "0", "For no charge, choose Free."],
    ])("in %s refuses %s %j and sends nothing", async (locale, currency, text, message) => {
      const state = backend({ saved: [], shop: { locale, currency } });
      await open();
      await startNew();
      await choose("Fixed price");
      set(`Price in ${currency}`, text);
      await click("Add service");

      expect(screen.getByText(message)).toBeInTheDocument();
      expect(screen.getByLabelText(`Price in ${currency}`)).toHaveValue(text); // left exactly as typed
      expect(state.creates).toEqual([]);
    });

    it.each([
      ["90", "50", "The highest price must not be below the lowest."],
      ["9", "10", null], // compared as amounts, not as text
      ["50", "50.00", "The prices are the same. Choose Fixed price instead."],
      ["0", "0", "The prices are the same. Choose Fixed price instead."],
    ])("checks a range of %s to %s", async (min, max, message) => {
      const state = backend({ saved: [] });
      await open();
      await startNew();
      await choose("Price range");
      set("Lowest price in USD", min);
      set("Highest price in USD", max);
      await click("Add service");

      if (message) expect(screen.getByText(message)).toBeInTheDocument();
      await waitFor(() => expect(state.creates).toHaveLength(message ? 0 : 1));
    });

    it.each([
      ["", "30", "Enter a service name."],
      ["x".repeat(201), "30", "The name must be at most 200 characters."],
      ["Screen", "0", "Enter a whole number of minutes from 1 to 1440."],
      ["Screen", "1441", "Enter a whole number of minutes from 1 to 1440."],
      ["Screen", "1.5", "Enter a whole number of minutes from 1 to 1440."],
      ["Screen", "", "Enter a whole number of minutes from 1 to 1440."],
    ])("refuses name %j with duration %j", async (name, duration, message) => {
      const state = backend();
      await open();
      await startNew(name, duration);
      await choose("Free");
      await click("Add service");

      expect(screen.getByText(message)).toBeInTheDocument();
      expect(state.creates).toEqual([]);
    });

    it("drops a message once what it is about was corrected, and only that one", async () => {
      backend();
      await open();
      await startNew("", "30");
      await choose("Price range");
      set("Lowest price in USD", "90");
      set("Highest price in USD", "50");
      await click("Add service");
      expect(screen.getByText("The highest price must not be below the lowest.")).toBeInTheDocument();

      set("Lowest price in USD", "40"); // the other field of the pair
      expect(screen.queryByText("The highest price must not be below the lowest.")).not.toBeInTheDocument();
      expect(screen.getByText("Enter a service name.")).toBeInTheDocument();
    });

    it("keeps the draft when the server cannot be reached or refuses it", async () => {
      backend();
      server.use(http.post("*/api/shop/services", () => HttpResponse.error()));
      await open();
      await startNew("Draft");
      await choose("Fixed price");
      set("Price in USD", "75");
      await click("Add service");
      expect(await screen.findByRole("alert")).toHaveTextContent("Could not reach SnapFix");

      server.use(
        http.post("*/api/shop/services", () =>
          HttpResponse.json(
            { status: 400, title: "Invalid.", errors: { name: ["Server says no."] } },
            { status: 400, headers: { "Content-Type": "application/problem+json" } },
          ),
        ),
      );
      await click("Add service");
      expect(await screen.findByText("Server says no.")).toBeInTheDocument();
      expect(screen.getByLabelText("Price in USD")).toHaveValue("75");
    });
  });

  describe("hours advisory", () => {
    it("warns when a service is longer than every opening period, without blocking the save", async () => {
      const state = backend({ saved: [] });
      await open();
      await startNew("Long", "480");
      expect(screen.queryByText(/Longer than every/)).not.toBeInTheDocument(); // exactly as long as the period

      set("Duration in minutes", "481");
      expect(await screen.findByText(/Longer than every opening period \(the longest is 8 h\)/)).toBeInTheDocument();
      await choose("Free");
      await click("Add service");

      await screen.findByText("Service added.");
      expect(state.creates).toHaveLength(1);
      expect(rows()[0]).toContain("Longer than every opening period");
    });

    it("uses the longest single period, not the day's total", async () => {
      backend({
        saved: [service("a", "Long", null, { durationMinutes: 300 })],
        hours: {
          version: 1,
          periods: [
            { weekday: 1, opensMinute: 540, closesMinute: 720 },
            { weekday: 1, opensMinute: 780, closesMinute: 1020 },
          ],
        },
      });
      await open();

      expect(await screen.findByText(/the longest is 4 h/)).toBeInTheDocument();
    });

    it("says so when there are no opening hours, and nothing while hours are unknown", async () => {
      backend({ saved: [WATER], hours: { version: 1, periods: [] } });
      const { unmount } = await open();
      expect(await screen.findByText(/No opening hours are set/)).toBeInTheDocument();
      unmount();

      server.use(http.get("*/api/shop/hours", () => problem(500, "Faulty")));
      await open();
      expect(screen.queryByText(/No opening hours|Longer than/)).not.toBeInTheDocument();
    });
  });

  describe("editing", () => {
    it("starts from the saved values and saves with their version", async () => {
      const state = backend();
      await open();
      await click(`Edit ${SCREEN_TEXT}`);

      expect(screen.getByLabelText("Price range")).toBeChecked();
      expect(screen.getByLabelText("Lowest price in USD")).toHaveValue("50.00");
      expect(screen.getByLabelText("Highest price in USD")).toHaveValue("90.50");
      expect(screen.getByRole("button", { name: "Save service" })).toBeDisabled();
      set("Highest price in USD", "95");
      await click("Save service");

      expect(await screen.findByRole("status")).toHaveTextContent("Service saved.");
      expect(state.updates).toEqual([
        {
          id: "c",
          body: { name: "Screen", durationMinutes: 90, priceMin: "50.00", priceMax: "95", currency: "USD", version: 1 },
        },
      ]);
      expect(rows()).toContain("Screen1 h 30 min Price range $50.00 – $95.00");
    });

    it("clears a price explicitly", async () => {
      const state = backend();
      await open();
      await click(`Edit ${BATTERY_TEXT}`);
      await choose("Price on request");
      await click("Save service");

      await screen.findByText("Service saved.");
      expect(state.updates[0]?.body).toMatchObject({ priceMin: null, priceMax: null, currency: null });
    });

    it("opens free and unpriced services as what they are", async () => {
      backend();
      await open();
      await click("Edit Diagnostic, 20 min, Free");
      expect(screen.getByLabelText("Free")).toBeChecked();
      await click("Cancel");

      await click(`Edit ${WATER_TEXT}`);
      expect(screen.getByLabelText("Price on request")).toBeChecked();
    });

    it("never lets a background refetch change the draft's version, currency or locale", async () => {
      const state = backend();
      const { queryClient } = await open();
      await click(`Edit ${BATTERY_TEXT}`);
      set("Price in USD", "65.50");

      state.change("a", { name: "Battery pack" });
      state.shop = { ...state.shop, locale: "de-DE", currency: "EUR" };
      await act(() => queryClient.refetchQueries({ queryKey: servicesQueryKey }));
      await act(() => queryClient.refetchQueries({ queryKey: shopQueryKey }));
      expect(queryClient.getQueryData<Shop>(shopQueryKey)?.currency).toBe("EUR");

      expect(screen.getByLabelText("Price in USD")).toHaveValue("65.50");
      expect(screen.getByLabelText("Service name")).toHaveValue("Battery");
      await click("Save service");
      await waitFor(() =>
        expect(state.updates[0]?.body).toMatchObject({ priceMin: "65.50", currency: "USD", version: 1 }),
      );
    });

    it("keeps the draft on screen when a refetch fails", async () => {
      backend();
      const { queryClient } = await open();
      await click(`Edit ${BATTERY_TEXT}`);
      set("Price in USD", "65");

      server.use(
        http.get("*/api/shop/services", () => problem(503, "Service Unavailable")),
        http.get("*/api/shop", () => problem(503, "Service Unavailable")),
        http.get("*/api/shop/hours", () => problem(503, "Service Unavailable")),
        http.get("*/api/auth/me", () => problem(503, "Service Unavailable")),
      );
      await act(() => queryClient.refetchQueries());

      expect(screen.getByLabelText("Price in USD")).toHaveValue("65");
    });
  });

  describe("currency change while a price form is open", () => {
    /** The owner types 50.50 in USD for a new service; meanwhile the shop moves to the given currency. */
    async function changed(currency: string, saved: Service[] = []) {
      const state = backend({ saved });
      await open();
      await startNew("Screen");
      await choose("Fixed price");
      set("Price in USD", "50.50");
      state.shop = { ...state.shop, currency, version: 2 };
      await click("Add service");
      await screen.findByText("The shop’s currency changed while you were editing");
      return state;
    }

    it("keeps the draft and says which currency the owner saw and which one applies now", async () => {
      const state = await changed("EUR");

      const alert = screen.getByRole("alert");
      expect(alert).toHaveTextContent("You entered Fixed price $50.50 when the shop used USD. It now uses EUR.");
      expect(alert).toHaveTextContent("Amounts are never converted.");
      expect(state.creates).toHaveLength(1);
      expect(state.saved).toEqual([]);
    });

    it("requires the amount to be checked in the new currency before it can be saved", async () => {
      const state = await changed("EUR");
      await click("Review the price in EUR");

      expect(screen.getByLabelText("Service name")).toHaveValue("Screen");
      expect(screen.getByLabelText("Price in EUR")).toHaveValue("50.50");
      expect(screen.getByText(/You entered this as Fixed price \$50\.50 in USD/)).toBeInTheDocument();
      expect(screen.getByRole("button", { name: "Add service" })).toBeDisabled();
      fireEvent.submit(screen.getByRole("form", { name: "Add a service" }));
      await act(() => new Promise((resolve) => setTimeout(resolve, 50)));
      expect(state.creates).toHaveLength(1); // not however the form is submitted

      await choose("I have checked the price in EUR");
      await click("Add service");

      await screen.findByText("Service added.");
      expect(state.creates.map((c) => [c.priceMin, c.currency])).toEqual([
        ["50.50", "USD"],
        ["50.50", "EUR"],
      ]);
    });

    it("needs a new check when the amount changes after it was checked, but not for other fields", async () => {
      await changed("EUR");
      await click("Review the price in EUR");
      await choose("I have checked the price in EUR");

      set("Service name", "Screen repair");
      expect(screen.getByLabelText("I have checked the price in EUR")).toBeChecked();

      set("Price in EUR", "46.00");
      expect(screen.getByLabelText("I have checked the price in EUR")).not.toBeChecked();
      expect(screen.getByRole("button", { name: "Add service" })).toBeDisabled();
    });

    it("checks the amount against the new currency's decimals without rounding", async () => {
      const state = await changed("JPY");
      await click("Review the price in JPY");
      await choose("I have checked the price in JPY");
      await click("Add service");

      expect(screen.getByText("JPY has no decimals. Nothing was rounded.")).toBeInTheDocument();
      expect(state.creates).toHaveLength(1);
    });

    it("handles a second change before the save", async () => {
      const state = await changed("EUR");
      await click("Review the price in EUR");
      await choose("I have checked the price in EUR");
      state.shop = { ...state.shop, currency: "GBP" };
      await click("Add service");

      expect(await screen.findByText(/when the shop used EUR. It now uses GBP/)).toBeInTheDocument();
      await click("Review the price in GBP");
      expect(screen.getByLabelText("I have checked the price in GBP")).not.toBeChecked();
    });

    it("reads the typed amount in the locale it was typed in, even if the locale changed too", async () => {
      const state = backend({ saved: [] });
      await open();
      await startNew();
      await choose("Fixed price");
      set("Price in USD", "50.50");
      state.shop = { ...state.shop, currency: "EUR", locale: "de-DE" };
      await click("Add service");
      await click("Review the price in EUR");
      await choose("I have checked the price in EUR");
      await click("Add service");

      await screen.findByText("Service added.");
      expect(state.creates[1]).toMatchObject({ priceMin: "50.50", currency: "EUR" });
    });

    it("applies when editing, and can be discarded", async () => {
      const state = backend({ saved: [WATER] });
      await open();
      await click(`Edit ${WATER_TEXT}`);
      await choose("Price range");
      set("Lowest price in USD", "50");
      set("Highest price in USD", "90");
      state.shop = { ...state.shop, currency: "EUR" };
      await click("Save service");

      await screen.findByText("The shop’s currency changed while you were editing");
      expect(screen.getByRole("alert")).toHaveTextContent("You entered Price range $50.00 – $90.00 when the shop used USD.");
      await click("Discard my changes");
      expect(state.saved).toEqual([WATER]);
      expect(state.updates).toHaveLength(1);
    });

    it("needs no price check to add an unpriced service, and none is converted for a free one", async () => {
      const state = backend({ saved: [] });
      await open();
      await startNew("Diagnostic");
      await choose("Free");
      state.shop = { ...state.shop, currency: "EUR" };
      await click("Add service");
      await click("Review the price in EUR");
      expect(state.creates).toHaveLength(1); // still an explicit save
      await click("Add service");

      await screen.findByText("Service added.");
      expect(state.creates[1]).toMatchObject({ priceMin: "0", currency: "EUR" });
    });

    it("keeps the draft when the new currency cannot be loaded, and can try again", async () => {
      const state = backend({ saved: [] });
      await open();
      await startNew("Screen");
      await choose("Fixed price");
      set("Price in USD", "50.50");
      state.shop = { ...state.shop, currency: "EUR" };
      server.use(http.get("*/api/shop", () => problem(503, "Service Unavailable"), { once: true }));
      await click("Add service");

      await click("Load the shop’s currency");
      await click("Review the price in EUR");
      expect(screen.getByLabelText("Price in EUR")).toHaveValue("50.50");
    });
  });

  describe("stale edit", () => {
    const row = (label: string) =>
      within(screen.getByRole("row", { name: new RegExp(`^${label}`) }))
        .getAllByRole("cell")
        .map((cell) => plain(cell.textContent));

    /** I change the battery's price to 65; meanwhile another tab saves the given change. */
    async function conflict(values: Partial<Service>) {
      const state = backend();
      await open();
      await click(`Edit ${BATTERY_TEXT}`);
      set("Price in USD", "65");
      state.change("a", values);
      await click("Save service");
      await screen.findByText("The service was changed since you opened it");
      return state;
    }

    it("keeps the draft and shows it beside the latest saved values", async () => {
      const state = await conflict({ name: "Battery pack", durationMinutes: 60 });

      expect(row("Service name")).toEqual(["Battery", "Battery pack changed elsewhere"]);
      expect(row("Duration")).toEqual(["45 min", "1 h changed elsewhere"]);
      expect(row("Price")).toEqual(["Fixed price $65.00 your change", "Fixed price $60.00"]);
      expect(state.updates).toHaveLength(1); // nothing is resent by itself
    });

    it("keeps my change without undoing theirs, and needs an explicit save", async () => {
      const state = await conflict({ name: "Battery pack", durationMinutes: 60 });
      await click("Keep my changes");

      expect(screen.getByLabelText("Service name")).toHaveValue("Battery pack");
      expect(screen.getByLabelText("Price in USD")).toHaveValue("65");
      expect(state.updates).toHaveLength(1);
      await click("Save service");

      await screen.findByText("Service saved.");
      expect(state.updates[1]?.body).toEqual({
        name: "Battery pack",
        durationMinutes: 60,
        priceMin: "65",
        priceMax: "65",
        currency: "USD",
        version: 2,
      });
    });

    it("never mixes two people's prices into a range nobody entered", async () => {
      const state = await conflict({ priceMin: "40.00", priceMax: "55.00" });

      expect(row("Price")).toEqual(["Fixed price $65.00 your change", "Price range $40.00 – $55.00 changed elsewhere"]);
      await click("Keep my changes");
      await click("Save service");
      await screen.findByText("Service saved.");
      expect(state.updates[1]?.body).toMatchObject({ priceMin: "65", priceMax: "65" });
    });

    it("takes their price whole, with the shop's present currency, when only my name changed", async () => {
      const state = backend();
      await open();
      await click(`Edit ${BATTERY_TEXT}`);
      set("Service name", "Mine");
      state.shop = { ...state.shop, currency: "EUR", locale: "de-DE" };
      state.change("a", { priceMin: "55.00", priceMax: "70.00", currency: "EUR" });
      await click("Save service");
      await click("Keep my changes");

      expect(screen.getByLabelText("Lowest price in EUR")).toHaveValue("55,00");
      await click("Save service");
      await screen.findByText("Service saved.");
      expect(state.updates[1]?.body).toMatchObject({ name: "Mine", priceMin: "55.00", priceMax: "70.00", currency: "EUR" });
    });

    it("still asks for a currency review when my price was entered in the old currency", async () => {
      const state = backend();
      await open();
      await click(`Edit ${BATTERY_TEXT}`);
      set("Price in USD", "65");
      state.shop = { ...state.shop, currency: "EUR" };
      state.change("a", { priceMin: null, priceMax: null, currency: null });
      await click("Save service");
      await click("Keep my changes");
      expect(screen.getByLabelText("Price in USD")).toHaveValue("65"); // still what I entered
      await click("Save service");

      expect(await screen.findByText(/Fixed price \$65\.00/)).toBeInTheDocument();
      await click("Review the price in EUR");
      expect(screen.getByRole("button", { name: "Save service" })).toBeDisabled();
      await choose("I have checked the price in EUR");
      await click("Save service");
      await screen.findByText("Service saved.");
      expect(state.saved.find((s) => s.id === "a")).toMatchObject({ priceMin: "65.00", currency: "EUR" });
    });

    it("uses the reviewed service as the baseline in a second conflict", async () => {
      const state = await conflict({ name: "Battery pack" });
      await click("Keep my changes");
      state.change("a", { name: "Battery set" });
      await click("Save service");

      await screen.findByText("The service was changed since you opened it");
      // "Battery pack" was accepted in the first review, so the name is not my change.
      expect(row("Service name")).toEqual(["Battery pack", "Battery set changed elsewhere"]);
      await click("Keep my changes");
      await click("Save service");

      await screen.findByText("Service saved.");
      expect(state.updates.map((u) => u.body.version)).toEqual([1, 2, 3]);
      expect(state.updates[2]?.body.name).toBe("Battery set");
    });

    it("can discard the draft", async () => {
      const state = await conflict({ name: "Battery pack" });
      await click("Discard my changes");

      expect(rows()[0]).toBe("Battery pack45 min Fixed price $60.00");
      expect(state.updates).toHaveLength(1);
    });

    it("keeps the draft when the latest service cannot be loaded, and can try again", async () => {
      const state = backend();
      await open();
      await click(`Edit ${BATTERY_TEXT}`);
      set("Price in USD", "65");
      state.change("a", { name: "Battery pack" });
      server.use(http.get("*/api/shop/services", () => problem(503, "Service Unavailable"), { once: true }));
      await click("Save service");
      await click("Load the latest service");

      await screen.findByRole("button", { name: "Keep my changes" });
      expect(row("Price")[0]).toContain("$65.00 your change");
    });

    it("says so when the save had succeeded but its response was lost", async () => {
      const state = backend();
      await open();
      await click(`Edit ${BATTERY_TEXT}`);
      set("Price in USD", "65");
      state.change("a", { priceMin: "65.00", priceMax: "65.00" }); // the same amount, written differently
      await click("Save service");

      expect(await screen.findByText("Your changes are already reflected in the saved service.")).toBeInTheDocument();
    });
  });

  describe("edited service deleted elsewhere", () => {
    it("keeps the draft as text to copy, and can become a new service after an explicit save", async () => {
      const state = backend();
      await open();
      await click(`Edit ${BATTERY_TEXT}`);
      set("Price in USD", "65");
      state.remove("a");
      await click("Save service");
      await screen.findByText("This service was deleted elsewhere");

      expect(screen.getByLabelText("Your draft")).toHaveValue("Battery\n45 min\nFixed price $65.00");
      expect(screen.getByLabelText("Your draft")).toHaveAttribute("readonly");
      await waitFor(() => expect(rows()).toHaveLength(3));
      await click("Use as a new service");
      expect(state.creates).toEqual([]);
      await click("Add service");

      await screen.findByText("Service added.");
      expect(state.creates[0]).toMatchObject({ name: "Battery", priceMin: "65", currency: "USD" });
    });
  });

  describe("deleting", () => {
    it("names the service exactly and deletes only after confirmation", async () => {
      const state = backend();
      await open();
      await click(`Delete ${SCREEN_TEXT}`);

      const dialog = screen.getByRole("alertdialog", { name: "Delete this service?" });
      expect(dialog).toHaveTextContent(SCREEN_TEXT);
      expect(dialog).toHaveTextContent("permanent");
      expect(state.deletes).toEqual([]);
      await click("Delete service");

      expect(await screen.findByRole("status")).toHaveTextContent(`Deleted: ${SCREEN_TEXT}.`);
      expect(state.deletes).toEqual(["c@1"]);
      expect(state.saved).toEqual([BATTERY, DIAGNOSTIC, WATER]);
      expect(rows()).toHaveLength(3);
    });

    it("needs a fresh review of the latest values before another attempt when it was stale", async () => {
      const state = backend();
      await open();
      await click(`Delete ${SCREEN_TEXT}`);
      state.change("c", { priceMax: "120.00" });
      await click("Delete service");

      await screen.findByText("The service was changed since you chose to delete it");
      expect(screen.getByText(SCREEN_TEXT)).toBeInTheDocument();
      expect(screen.getByText("Screen, 1 h 30 min, Price range $50.00 – $120.00")).toBeInTheDocument();
      expect(screen.queryByRole("button", { name: "Delete service" })).not.toBeInTheDocument();

      await click("Review deletion again");
      expect(state.deletes).toEqual(["c@1"]); // reviewing again does not delete
      expect(screen.getByRole("alertdialog")).toHaveTextContent("$120.00");
      await click("Delete service");
      await screen.findByText(/^Deleted: /);
      expect(state.deletes).toEqual(["c@1", "c@2"]);
    });

    it("uses the version that was on screen, whatever a refetch brings meanwhile", async () => {
      const state = backend();
      const { queryClient } = await open();
      await click(`Delete ${SCREEN_TEXT}`);
      state.change("c", { name: "Display" });
      await act(() => queryClient.refetchQueries({ queryKey: servicesQueryKey }));
      await click("Delete service");

      await screen.findByText("The service was changed since you chose to delete it");
      expect(state.deletes).toEqual(["c@1"]);
    });

    it("says so when it had already been deleted, and does nothing when kept", async () => {
      const state = backend();
      await open();
      await click(`Delete ${SCREEN_TEXT}`);
      await click("Keep it");
      expect(state.deletes).toEqual([]);

      await click(`Delete ${SCREEN_TEXT}`);
      state.remove("c");
      await click("Delete service");
      expect(await screen.findByText("That service had already been deleted.")).toBeInTheDocument();
      await waitFor(() => expect(rows()).toHaveLength(3));
    });
  });

  it("does one thing at a time, so starting another cannot lose a draft", async () => {
    backend();
    await open();
    await click(`Edit ${BATTERY_TEXT}`);

    expect(screen.queryByRole("button", { name: /^(Delete|Edit) / })).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Add service" })).not.toBeInTheDocument();
    expect(rows()).toHaveLength(4);
  });
});
