import { onlineManager } from "@tanstack/react-query";
import { act, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { delay, http, HttpResponse } from "msw";
import { ApiError, type OwnerStockLevel, type Part, type StockMovement } from "../../api/client";
import { STALE_EDIT } from "../../api/problemTypes";
import { renderApp } from "../../test/render";
import { problem, server, session, signedIn } from "../../test/server";
import { isUnanswered } from "./stock";
import { matching, movementLabel, parseQuantity, parseReorderLevel } from "./stockText";

const SCREEN_ID = "0198a1b2-0000-7000-8000-00000000c001";
const BATTERY_ID = "0198a1b2-0000-7000-8000-00000000c002";
const WORK_ORDER = "0198a1b2-0000-7000-8000-00000000d001";

const SCREEN_PART: Part = { id: SCREEN_ID, sku: "SCR-14", name: "Screen", reorderLevel: 2, version: 3, archived: false };
const BATTERY_PART: Part = { id: BATTERY_ID, sku: "BAT-9", name: "Battery", reorderLevel: null, version: 1, archived: false };

const level = (part: Part, values: Partial<OwnerStockLevel>): OwnerStockLevel => ({
  partId: part.id,
  sku: part.sku,
  name: part.name,
  onHand: 0,
  reserved: 0,
  available: 0,
  reorderLevel: part.reorderLevel,
  low: false,
  value: 0,
  averageCost: 0,
  ...values,
});

const LEVELS = [
  level(BATTERY_PART, { onHand: 9, available: 9, value: 90, averageCost: 10 }),
  level(SCREEN_PART, { onHand: 3, reserved: 2, available: 1, low: true, value: 151.5, averageCost: 50.5 }),
];

interface Sent {
  readonly path: string;
  readonly body: Record<string, unknown>;
}

/**
 * A shop's inventory. Like the real server it gives the costs to an owner only, records each submission once, and keeps a list of
 * every inventory address that was asked for.
 */
function backend({ roles = ["Owner"], parts = [BATTERY_PART, SCREEN_PART], levels = LEVELS } = {}) {
  const state = {
    parts: [...parts],
    levels: [...levels],
    movements: [] as StockMovement[],
    asked: [] as string[],
    sent: [] as Sent[],
    recorded: new Set<unknown>(),
    /** What happens to the next changes, instead of an answer: the change is made first, as when only its answer is lost. */
    answers: [] as (() => Response)[],
  };
  const isOwner = roles.includes("Owner");
  const ownerOnly = <T extends object | unknown[]>(data: () => T) => (isOwner ? HttpResponse.json(data()) : problem(403, "Forbidden"));
  const change = async (request: Request, path: string, partId: string, sign: 1 | -1) => {
    const body = (await request.json()) as Record<string, unknown>;
    state.sent.push({ path, body });
    const isNew = !state.recorded.has(body.submissionId);
    state.recorded.add(body.submissionId);
    state.levels = state.levels.map((row) =>
      row.partId === partId && isNew
        ? { ...row, onHand: row.onHand + sign * Number(body.quantity), available: row.available + sign * Number(body.quantity) }
        : row,
    );
    const answer = state.answers.shift();
    return answer ? answer() : HttpResponse.json(state.levels.find((row) => row.partId === partId));
  };
  server.use(
    http.get("*/api/auth/me", () => HttpResponse.json({ ...session, roles })),
    ...signedIn,
    http.all("*/api/inventory/*", ({ request }) => {
      const url = new URL(request.url);
      state.asked.push(`${request.method} ${url.pathname.replace("/api/inventory", "")}${url.search}`);
    }),
    http.get("*/api/inventory/stock", () =>
      HttpResponse.json(state.levels.map((row) => ({ ...row, value: undefined, averageCost: undefined }))),
    ),
    http.get("*/api/inventory/stock/costs", () => ownerOnly(() => state.levels)),
    http.get("*/api/inventory/parts", ({ request }) => {
      const archived = new URL(request.url).searchParams.get("archived") === "true";
      return HttpResponse.json(state.parts.filter((part) => part.archived === archived));
    }),
    http.get("*/api/inventory/parts/:id/movements", () => ownerOnly(() => state.movements)),
    http.post("*/api/inventory/receipts", async ({ request }) => {
      const { partId } = (await request.clone().json()) as { partId: string };
      return change(request, "receipts", partId, 1);
    }),
    http.post("*/api/inventory/parts/:id/:kind", ({ request, params }) => {
      const kind = String(params.kind);
      const id = String(params.id);
      if (kind === "archive" || kind === "unarchive") {
        state.parts = state.parts.map((part) =>
          part.id === id ? { ...part, archived: kind === "archive", version: part.version + 1 } : part,
        );
        return HttpResponse.json(state.parts.find((part) => part.id === id));
      }
      return change(request, kind, id, kind === "count-up" ? 1 : -1);
    }),
  );
  return state;
}

const lost = () => HttpResponse.error();
const press = async (name: string) => userEvent.click(await screen.findByRole("button", { name }));
const type = async (label: string | RegExp, text: string) => {
  const field = screen.getByLabelText(label);
  await userEvent.clear(field);
  await userEvent.type(field, text);
};
const cells = (row: HTMLElement) => within(row).getAllByRole("cell").map((cell) => cell.textContent);
const rowOf = async (name: RegExp) =>
  (await within(await screen.findByRole("table", { name: "Stock" })).findByRole("rowheader", { name })).closest("tr") as HTMLElement;

async function receive(quantity: string, cost: string) {
  await press("Receive Screen (SCR-14)");
  await type("Quantity", quantity);
  await type("Cost of one unit (USD)", cost);
  await press("Receive stock");
}

describe("the stock list", () => {
  it("shows staff the quantities and never asks for a cost, a history or a check", async () => {
    const state = backend({ roles: ["Staff"] });

    const { container } = renderApp("/stock");

    expect(cells(await rowOf(/Screen/))).toEqual(["3", "2", "1", "2", "Receive"]);
    expect(screen.getAllByRole("columnheader").map((header) => header.textContent)).toEqual([
      "Part", "On hand", "Reserved", "Available", "Low at", "Delivery",
    ]);
    expect(container).not.toHaveTextContent("$");
    expect(screen.queryByRole("link", { name: "Screen" })).toBeNull();
    for (const name of ["Add a part", "Show archived parts", "Check the records"]) {
      expect(screen.queryByRole("button", { name })).toBeNull();
    }
    expect(new Set(state.asked)).toEqual(new Set(["GET /stock"]));
  });

  it("asks for nothing when staff open a part by its address", async () => {
    const state = backend({ roles: ["Staff"] });
    renderApp(`/stock/${SCREEN_ID}`);
    expect(await screen.findByText("Only the shop owner can open a part.")).toBeVisible();
    expect(state.asked).toEqual([]);
  });

  it("shows the owner the average cost and the value, and links each part", async () => {
    backend();
    renderApp("/stock");
    expect(cells(await rowOf(/Screen/))).toEqual(["3", "2", "1", "2", "$50.50", "$151.50", "Receive"]);
    expect(screen.getByRole("link", { name: "Screen" })).toHaveAttribute("href", `/stock/${SCREEN_ID}`);
  });

  it("finds a part by SKU or name, and shows only low stock on request", async () => {
    backend();
    renderApp("/stock");
    await rowOf(/Screen/);
    const shown = () => screen.queryAllByRole("rowheader").map((header) => header.firstChild?.textContent);

    await type("Find a part by SKU or name", "bat-");
    expect(shown()).toEqual(["Battery"]);
    await type("Find a part by SKU or name", "SCREEN");
    expect(shown()).toEqual(["Screen"]);
    await userEvent.clear(screen.getByLabelText("Find a part by SKU or name"));
    expect(shown()).toEqual(["Battery", "Screen"]);

    await userEvent.click(screen.getByRole("checkbox", { name: "Only low stock (1)" }));
    expect(shown()).toEqual(["Screen"]);
    await type("Find a part by SKU or name", "bat-");
    expect(screen.getByText("No part matches.")).toBeVisible();
  });

  it("shows a long list in part, says so, and still finds the rest", async () => {
    const many = Array.from({ length: 101 }, (_, n) => ({ ...SCREEN_PART, id: `part-${n}`, sku: `P-${n}`, name: `Part ${n}` }));
    backend({ parts: many, levels: many.map((part) => level(part, {})) });
    renderApp("/stock");

    expect(await screen.findByText("Showing the first 100 of 101 parts. Search to find the others.")).toBeVisible();
    expect(screen.queryByRole("link", { name: "Part 100" })).toBeNull();
    await type("Find a part by SKU or name", "P-100");
    expect(screen.getByRole("link", { name: "Part 100" })).toBeVisible();
  });

  it("says that the stock could not be loaded, and never that there is none", async () => {
    backend();
    server.use(http.get("*/api/inventory/stock/costs", () => problem(500, "Unavailable")));
    renderApp("/stock");
    expect(await screen.findByText(/The stock could not be loaded/)).toBeVisible();
    expect(screen.queryByText(/No parts yet/)).toBeNull();
  });
});

describe("receiving a delivery", () => {
  it("lets staff record it once, and shows the new stock", async () => {
    const state = backend({ roles: ["Staff"] });
    renderApp("/stock");
    await receive("10", "49.90");

    expect(await screen.findByText("Received: 10 × Screen (SCR-14). On hand now: 13.")).toBeVisible();
    expect(state.sent).toEqual([
      { path: "receipts", body: { submissionId: expect.stringMatching(/^[0-9a-f-]{36}$/), partId: SCREEN_ID, quantity: 10, unitCost: 49.9 } },
    ]);
    await waitFor(async () => expect(cells(await rowOf(/Screen/))[0]).toBe("13"));
    expect(screen.queryByRole("button", { name: "Receive stock" })).toBeNull();
  });

  it.each([
    ["", "1"],
    ["0", "1"],
    ["1.5", "1"],
    ["-3", "1"],
    ["1000001", "1"],
    ["1", ""],
    ["1", "1,000.00"],
    ["1", "1.005"],
  ])("sends nothing for a quantity of '%s' at a cost of '%s'", async (quantity, cost) => {
    const state = backend();
    renderApp("/stock");
    await press("Receive Screen (SCR-14)");
    expect(screen.getByLabelText("Quantity")).toHaveFocus();
    if (quantity) await type("Quantity", quantity);
    if (cost) await type("Cost of one unit (USD)", cost);
    await press("Receive stock");

    expect(document.querySelectorAll(".field-error")).toHaveLength(1);
    expect(state.sent).toEqual([]);
  });

  it("sends the very same entry again when its answer was lost, so that the delivery counts once", async () => {
    const state = backend();
    state.answers = [lost];
    renderApp("/stock");
    await receive("10", "50");

    expect(await screen.findByText(/this entry may or may not have been saved/)).toBeVisible();
    expect(screen.getByLabelText("Quantity")).toBeDisabled();
    expect(screen.getByLabelText("Cost of one unit (USD)")).toBeDisabled();
    await press("Send again");

    // The stock was 3. The first attempt was in fact saved, and the second added nothing.
    expect(await screen.findByText("Received: 10 × Screen (SCR-14). On hand now: 13.")).toBeVisible();
    expect(state.sent).toHaveLength(2);
    expect(state.sent[1]).toEqual(state.sent[0]);
  });

  it("keeps an unanswered entry locked until an answer is about the entry itself", async () => {
    const state = backend();
    state.answers = [() => problem(500, "Broken"), () => problem(401, "Signed out")];
    renderApp("/stock");
    await receive("10", "50");
    await press("Send again");
    await waitFor(() => expect(state.sent).toHaveLength(2));

    expect(await screen.findByRole("button", { name: "Send again" })).toBeEnabled();
    expect(screen.getByLabelText("Quantity")).toBeDisabled();

    await press("Send again");
    expect(await screen.findByText(/On hand now: 13/)).toBeVisible();
    expect(new Set(state.sent.map(({ body }) => body.submissionId)).size).toBe(1);
  });

  it("gives up on an answer that does not come, instead of saving for ever", async () => {
    const state = backend();
    renderApp("/stock");
    await rowOf(/Screen/);
    const limit = new AbortController();
    const timeout = vi.spyOn(AbortSignal, "timeout").mockReturnValue(limit.signal);
    server.use(
      http.post("*/api/inventory/receipts", async () => {
        limit.abort();
        await delay("infinite");
      }),
    );
    await receive("10", "50");

    expect(await screen.findByText(/this entry may or may not have been saved/)).toBeVisible();
    expect(timeout).toHaveBeenCalledWith(15_000);
    timeout.mockRestore();
    expect(state.sent).toEqual([]);
  });

  it("says so when there is no connection, instead of waiting to send the entry later", async () => {
    const state = backend();
    renderApp("/stock");
    await rowOf(/Screen/);
    state.answers = [lost];
    act(() => onlineManager.setOnline(false));
    try {
      await receive("10", "50");
      expect(await screen.findByText(/this entry may or may not have been saved/)).toBeVisible();
    } finally {
      act(() => onlineManager.setOnline(true));
    }
  });

  it("shows a refusal in the server's words and lets the entry be corrected", async () => {
    const state = backend();
    state.answers = [() => problem(409, "This part is archived, so it takes no new stock.", "urn:snapfix:problem:part-archived")];
    renderApp("/stock");
    await receive("10", "50");

    expect(await screen.findByText("This part is archived, so it takes no new stock.")).toBeVisible();
    expect(screen.queryByText(/may or may not have been saved/)).toBeNull();
    expect(screen.getByLabelText("Quantity")).toBeEnabled();
  });

  it("gives every new form an ID of its own, and opens one form at a time", async () => {
    const state = backend();
    renderApp("/stock");
    await receive("1", "50");
    await screen.findByText(/On hand now: 4/);
    await receive("1", "50");
    await screen.findByText(/On hand now: 5/);
    expect(new Set(state.sent.map(({ body }) => body.submissionId)).size).toBe(2);

    await press("Receive Screen (SCR-14)");
    expect(screen.getByRole("button", { name: "Receive Battery (BAT-9)" })).toBeDisabled();
    await press("Cancel");
    expect(screen.getByRole("button", { name: "Receive Battery (BAT-9)" })).toBeEnabled();
  });
});

describe("a part, for its owner", () => {
  const open = async (state = backend()) => {
    renderApp(`/stock/${SCREEN_ID}`);
    await screen.findByRole("heading", { name: "Screen" });
    return state;
  };
  const choose = (label: string) => userEvent.selectOptions(screen.getByLabelText("What happened"), label);

  it("counts down and writes off with a reason and no cost, and counts up with both", async () => {
    const state = await open();
    await choose("I found fewer than recorded");
    expect(screen.queryByLabelText("Cost of one unit (USD)")).toBeNull();
    await type("Quantity", "1");
    await press("Save the count");
    expect(screen.getByText("Say why, in a few words.")).toBeVisible();
    expect(state.sent).toEqual([]);

    await type("Reason", "  Shelf count  ");
    await press("Save the count");
    await screen.findByText("Counted down: 1 × Screen (SCR-14). On hand now: 2.");

    await choose("Damaged, lost or thrown away");
    await type("Quantity", "1");
    await type("Reason", "Cracked");
    await press("Write off stock");
    await screen.findByText("Written off: 1 × Screen (SCR-14). On hand now: 1.");

    await choose("I found more than recorded");
    await type("Quantity", "2");
    await type("Cost of one unit (USD)", "50");
    await type("Reason", "Behind the bench");
    await press("Save the count");
    await screen.findByText("Counted up: 2 × Screen (SCR-14). On hand now: 3.");

    const submissionId = expect.any(String) as unknown;
    expect(state.sent).toEqual([
      { path: "count-down", body: { submissionId, quantity: 1, reason: "Shelf count", unitCost: null } },
      { path: "write-off", body: { submissionId, quantity: 1, reason: "Cracked", unitCost: null } },
      { path: "count-up", body: { submissionId, quantity: 2, reason: "Behind the bench", unitCost: 50 } },
    ]);
    expect(new Set(state.sent.map(({ body }) => body.submissionId)).size).toBe(3);
  });

  it("tells its history in plain words, with who did it, why and for which work order", async () => {
    const state = backend();
    const movement = (kind: string, values: Partial<StockMovement>): StockMovement => ({
      id: kind,
      kind,
      quantity: 2,
      unitCost: null,
      valueDelta: 0,
      valueAfter: 0,
      onHandAfter: 3,
      reason: null,
      occurredAt: "2027-01-01T15:00:00Z",
      actorEmail: "owner@northside.test",
      workOrderId: null,
      consumptionId: null,
      ...values,
    });
    state.movements = [
      movement("WriteOff", { valueDelta: -101, reason: "Cracked" }),
      movement("Reserve", { actorEmail: null, workOrderId: WORK_ORDER }),
      movement("Receipt", { unitCost: 50.5, valueDelta: 101 }),
    ];
    await open(state);

    const rows = within(await screen.findByRole("table", { name: "History" })).getAllByRole("row").slice(1);
    expect(rows.map((row) => cells(row).slice(1))).toEqual([
      ["Written off", "2", "–", "-$101.00", "3", "owner@northside.testCracked"],
      ["Reserved for a work order", "2", "–", "$0.00", "3", "SnapFix"],
      ["Received", "2", "$50.50", "$101.00", "3", "owner@northside.test"],
    ]);
    expect(screen.getByRole("link", { name: "work order" })).toHaveAttribute("href", `/work-orders/${WORK_ORDER}`);
  });

  it("keeps what was typed when someone else changed the part first, until the owner loads what is saved", async () => {
    const state = await open();
    const versions: unknown[] = [];
    server.use(
      http.put("*/api/inventory/parts/:id", async ({ request }) => {
        const body = (await request.json()) as { version: number; name: string; reorderLevel: number | null };
        versions.push(body);
        if (body.version !== 7) {
          state.parts = [BATTERY_PART, { ...SCREEN_PART, name: "Screen OLED", version: 7 }];
          return problem(409, "The part changed since you opened it. Reload it and try again.", STALE_EDIT);
        }
        state.parts = [BATTERY_PART, { ...SCREEN_PART, ...body, version: 8 }];
        return HttpResponse.json(state.parts[1]);
      }),
    );
    await type("Name", "Screen 14");
    await press("Save details");

    expect(await screen.findByText(/The part changed since you opened it/)).toBeVisible();
    expect(await screen.findByRole("heading", { name: "Screen OLED" })).toBeVisible();
    expect(screen.getByLabelText("Name")).toHaveValue("Screen 14");

    await press("Load what is saved now");
    expect(screen.getByLabelText("Name")).toHaveValue("Screen OLED");
    await userEvent.clear(screen.getByLabelText("Low stock at (optional)"));
    await press("Save details");
    expect(await screen.findByText("Details saved.")).toBeVisible();
    expect(versions).toEqual([
      { version: 3, name: "Screen 14", reorderLevel: 2 },
      { version: 7, name: "Screen OLED", reorderLevel: null },
    ]);
  });

  it("saves an edit against the version it began with, even when the page has read a newer one since", async () => {
    const state = await open();
    const versions: number[] = [];
    server.use(
      http.put("*/api/inventory/parts/:id", async ({ request }) => {
        versions.push(((await request.json()) as { version: number }).version);
        return problem(409, "The part changed since you opened it. Reload it and try again.", STALE_EDIT);
      }),
    );
    await type("Name", "Screen 14");

    // A colleague renames the part, and a count makes this page read it again.
    state.parts = [BATTERY_PART, { ...SCREEN_PART, name: "Screen OLED", version: 7 }];
    await choose("I found fewer than recorded");
    await type("Quantity", "1");
    await type("Reason", "Shelf count");
    await press("Save the count");
    expect(await screen.findByRole("heading", { name: "Screen OLED" })).toBeVisible();
    expect(screen.getByLabelText("Name")).toHaveValue("Screen 14");

    await press("Save details");
    expect(await screen.findByText(/The part changed since you opened it/)).toBeVisible();
    expect(versions).toEqual([3]);
  });

  it("archives a part only after asking, offers it no delivery, and restores it", async () => {
    const state = await open();
    await press("Archive part");
    await press("Keep it");
    expect(state.parts.every((part) => !part.archived)).toBe(true);

    await press("Archive part");
    await press("Archive it");
    expect(await screen.findByText("Archived")).toBeVisible();
    expect(within(screen.getByLabelText("What happened")).queryByText("A delivery arrived")).toBeNull();

    await press("Restore part");
    await waitFor(() => expect(screen.queryByText("Archived")).toBeNull());
    expect(within(screen.getByLabelText("What happened")).getByText("A delivery arrived")).toBeVisible();
  });

  it("keeps an unanswered entry and its ID when the part is archived meanwhile, so that it still counts once", async () => {
    const state = await open();
    state.answers = [lost];
    await type("Quantity", "10");
    await type("Cost of one unit (USD)", "50");
    await press("Receive stock");
    await screen.findByText(/this entry may or may not have been saved/);

    await press("Archive part");
    await press("Archive it");
    expect(await screen.findByText("Archived")).toBeVisible();
    expect(screen.getByLabelText("What happened")).toHaveDisplayValue("A delivery arrived");
    expect(screen.getByLabelText("Quantity")).toBeDisabled();

    await press("Send again");
    expect(await screen.findByText("Received: 10 × Screen (SCR-14). On hand now: 13.")).toBeVisible();
    expect(state.sent).toHaveLength(2);
    expect(state.sent[1]).toEqual(state.sent[0]);
    expect(within(screen.getByLabelText("What happened")).queryByText("A delivery arrived")).toBeNull();
  });

  it("says that a part does not exist", async () => {
    backend();
    renderApp(`/stock/${WORK_ORDER}`);
    expect(await screen.findByText("This part does not exist.")).toBeVisible();
  });
});

describe("the owner's tools", () => {
  it("adds a part, and says when its SKU is taken", async () => {
    const state = backend();
    const sent: unknown[] = [];
    server.use(
      http.post("*/api/inventory/parts", async ({ request }) => {
        const body = (await request.json()) as { sku: string; name: string; reorderLevel: number | null };
        sent.push(body);
        if (body.sku === "SCR-14") return problem(409, "This shop already has a part with that SKU.", "urn:snapfix:problem:sku-taken");
        const part: Part = { ...body, id: WORK_ORDER, version: 1, archived: false };
        state.parts.push(part);
        state.levels.push(level(part, {}));
        return HttpResponse.json(part, { status: 201 });
      }),
    );
    renderApp("/stock");
    await press("Add a part");
    await type("SKU", "SCR-14");
    await type("Name", " Cable ");
    await type("Low stock at (optional)", "few");
    const submit = () => userEvent.click(within(screen.getByRole("form", { name: "Add a part" })).getByRole("button", { name: "Add part" }));
    await submit();
    expect(screen.getByText("Enter a whole number, or leave it empty.")).toBeVisible();
    expect(sent).toEqual([]);

    await type("Low stock at (optional)", "5");
    await submit();
    expect(await screen.findByText("This shop already has a part with that SKU.")).toBeVisible();

    await type("SKU", "CAB-1");
    await submit();
    expect(await screen.findByText("Added Cable (CAB-1). Receive its first delivery from the list.")).toBeVisible();
    expect(sent).toEqual([
      { sku: "SCR-14", name: "Cable", reorderLevel: 5 },
      { sku: "CAB-1", name: "Cable", reorderLevel: 5 },
    ]);
    expect(await rowOf(/Cable/)).toBeVisible();
  });

  it("lists archived parts on request, with links to them", async () => {
    backend({ parts: [BATTERY_PART, { ...SCREEN_PART, archived: true }] });
    renderApp("/stock");
    await press("Show archived parts");
    expect(await screen.findByRole("link", { name: "Screen (SCR-14)" })).toHaveAttribute("href", `/stock/${SCREEN_ID}`);
  });

  it("reports the check as the server found it", async () => {
    backend();
    const finding = { partId: SCREEN_ID, sku: "SCR-14", workOrderId: WORK_ORDER, problem: "reserved is 2; the ledger says 1" };
    let findings = [finding];
    server.use(http.get("*/api/inventory/reconciliation", () => HttpResponse.json({ balanced: findings.length === 0, findings })));
    renderApp("/stock");
    await press("Check the records");
    expect(await screen.findByText(/SCR-14: reserved is 2; the ledger says 1/)).toBeVisible();
    expect(screen.queryByText("Every figure agrees with its history.")).toBeNull();

    findings = [];
    await press("Check the records");
    expect(await screen.findByText("Every figure agrees with its history.")).toBeVisible();
  });
});

describe("the text rules", () => {
  it("reads whole quantities only", () => {
    expect(["1", " 20 ", "1000000"].map(parseQuantity)).toEqual([1, 20, 1_000_000]);
    expect(["", "0", "1e3", "2.0", "1,000", "1000001", "99999999"].map(parseQuantity)).toEqual(Array(7).fill(null));
    expect(["", " ", "0", "7", "x", "-1"].map(parseReorderLevel)).toEqual([null, null, 0, 7, undefined, undefined]);
  });

  it("does not match across a SKU and a name", () => {
    expect(matching([SCREEN_PART], "14s")).toEqual([]);
    expect(matching([SCREEN_PART], " scr ")).toEqual([SCREEN_PART]);
  });

  it("names every kind of movement the server has, and shows an unknown one as it is", () => {
    for (const kind of ["Receipt", "AdjustIn", "AdjustOut", "WriteOff", "Reserve", "Release", "Consume", "Return", "Waive"]) {
      expect(movementLabel(kind)).not.toBe(kind);
    }
    expect(movementLabel("Lost")).toBe("Lost");
  });

  it("knows when nobody can say whether an entry was saved", () => {
    const answer = (status: number) => new ApiError(status, "x");
    expect([new Error("x"), answer(0), answer(500), answer(503)].map((error) => isUnanswered(error, false))).toEqual(Array(4).fill(true));
    expect([400, 401, 403, 404, 409, 429].map((status) => isUnanswered(answer(status), false))).toEqual(Array(6).fill(false));
    expect([400, 401, 403, 404, 409, 429].map((status) => isUnanswered(answer(status), true))).toEqual([
      false, true, true, false, false, true,
    ]);
  });
});
