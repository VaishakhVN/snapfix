import { act, fireEvent, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { http, HttpResponse } from "msw";
import type { SimulatorContact, SimulatorDelivery } from "../../api/client";
import { problem, server, session, signedIn, TOKEN } from "../../test/server";
import { renderApp } from "../../test/render";
import { POLL_MS } from "../inbox/inbox";
import { deliveriesQueryKey, isAddress } from "./simulator";

const ANN: SimulatorContact = { id: "ann", address: "+15550101" };
const BOB: SimulatorContact = { id: "bob", address: "+15550102" };
const NEW = "+15550199";

interface Sent {
  fields: Record<string, string>;
  photos: { name: string; type: string; text: string }[];
  headers: Headers;
}

const delivery = (id: string): SimulatorDelivery => ({
  messageId: id,
  text: `reply ${id}`,
  deliveredAt: "2026-12-03T18:30:00Z",
});

/** The sends are answered here rather than by MSW, which cannot read a browser's form in this environment. */
function backend() {
  const state = {
    contacts: [ANN, BOB],
    endpoints: [{ address: "sim-shop" }],
    deliveries: { ann: [delivery("a1")], bob: [delivery("b1")] } as Record<string, SimulatorDelivery[]>,
    polls: [] as string[],
    onPoll: null as null | ((id: string) => Promise<undefined> | Response | undefined),
    sends: [] as Sent[],
    onSend: () => stored() as Response | Promise<Response>,
  };
  const enabled = { ...session, simulatorEnabled: true };
  server.use(
    http.get("*/api/auth/me", () => HttpResponse.json(enabled)),
    http.post("*/api/auth/logout", () => new HttpResponse(null, { status: 204 })),
    http.post("*/api/auth/login", () => HttpResponse.json(enabled)),
    http.get("*/api/simulator/endpoints", () => HttpResponse.json(state.endpoints)),
    http.get("*/api/simulator/contacts", () => HttpResponse.json(state.contacts)),
    http.get("*/api/simulator/contacts/:id/deliveries", async ({ params }) => {
      const id = String(params.id);
      state.polls.push(id);
      return (await state.onPoll?.(id)) ?? HttpResponse.json(state.deliveries[id] ?? []);
    }),
    ...signedIn,
  );
  const real = globalThis.fetch;
  vi.spyOn(globalThis, "fetch").mockImplementation(async (input, init) => {
    if (!String(input).endsWith("/api/simulator/messages")) return real(input, init);
    const sent: Sent = { fields: {}, photos: [], headers: new Headers(init?.headers) };
    for (const [name, value] of (init?.body as FormData).entries()) {
      if (typeof value === "string") sent.fields[name] = value;
      else sent.photos.push({ name: `${name}/${value.name}`, type: value.type, text: await value.text() });
    }
    state.sends.push(sent);
    return state.onSend();
  });
  return state;
}

const stored = (messageId: string | null = "m1", isDuplicate = false) =>
  HttpResponse.json({ messageId, isDuplicate }, { status: isDuplicate ? 200 : 201 });
const invalid = (errors: Record<string, string[]>) =>
  HttpResponse.json({ status: 400, title: "Invalid", errors }, { status: 400 });
const photo = (name = "holiday.jpg", type = "image/jpeg", content = `bytes of ${name}`) => new File([content], name, { type });
const button = (name: string) => screen.getByRole("button", { name });
const customer = () => screen.getByLabelText<HTMLSelectElement>("Customer");
const text = () => screen.getByLabelText<HTMLTextAreaElement>("Message");
const choose = (address: string) => userEvent.selectOptions(customer(), address);
const attach = (...files: File[]) => fireEvent.change(screen.getByLabelText("Add photos"), { target: { files } });
const send = () => userEvent.click(button("Send as customer"));

async function open() {
  const app = renderApp("/simulator");
  await screen.findByRole("form", { name: "Send as a customer" });
  return app;
}

async function openWith(message: string, address = ANN.address) {
  const app = await open();
  await choose(address);
  await userEvent.type(text(), message);
  return app;
}

afterEach(() => vi.useRealTimers());

describe("access", () => {
  it("does not exist when the server has it switched off", async () => {
    server.use(...signedIn);
    renderApp("/simulator");
    expect(await screen.findByRole("heading", { name: "Northside Phone Repair" })).toBeInTheDocument();
    expect(screen.queryByRole("link", { name: "Simulator" })).not.toBeInTheDocument();
  });

  it("is linked and labelled when it is on", async () => {
    backend();
    await open();
    expect(screen.getByRole("link", { name: "Simulator" })).toBeInTheDocument();
    expect(screen.getByText(/writing as a customer\. Use invented data only/)).toBeInTheDocument();
  });

  it("offers to try again when it cannot be loaded", async () => {
    backend();
    server.use(http.get("*/api/simulator/contacts", () => problem(500, "Broken"), { once: true }));
    renderApp("/simulator");
    await userEvent.click(await screen.findByRole("button", { name: "Try again" }));
    expect(await screen.findByRole("form", { name: "Send as a customer" })).toBeInTheDocument();
  });
});

describe("sending", () => {
  it("sends a new customer's text and photos, without the files' names, and then shows their replies", async () => {
    const state = backend();
    await open();
    await userEvent.type(screen.getByLabelText("Phone number"), NEW);
    await userEvent.type(text(), "Cracked");
    attach(photo("IMG home.jpg"), photo("b.png", "image/png"));
    state.onSend = () => {
      state.contacts = [{ id: "new", address: NEW }, ...state.contacts];
      state.deliveries.new = [delivery("n1")];
      return stored();
    };
    await send();

    expect(await screen.findByText("Message sent.")).toBeInTheDocument();
    expect(await screen.findByText("reply n1")).toBeInTheDocument();
    expect(customer()).toHaveValue(NEW);
    expect(text()).toHaveValue("");
    expect(screen.queryByRole("list", { name: "Photos" })).not.toBeInTheDocument();
    const [sent] = state.sends;
    expect(sent?.fields).toEqual({
      providerMessageId: expect.stringMatching(/^[0-9a-f-]{36}$/),
      from: NEW,
      to: "sim-shop",
      text: "Cracked",
    });
    expect(sent?.photos).toEqual([
      { name: "photos/photo", type: "image/jpeg", text: "bytes of IMG home.jpg" },
      { name: "photos/photo", type: "image/png", text: "bytes of b.png" },
    ]);
    expect(sent?.headers.get(TOKEN.headerName)).toBe(TOKEN.token);
    expect(sent?.headers.has("Content-Type")).toBe(false); // the browser adds it, with the boundary
  });

  it("can send a photo without text", async () => {
    const state = backend();
    await open();
    await choose(BOB.address);
    expect(button("Send as customer")).toBeDisabled();
    attach(photo());
    await send();
    await screen.findByText("Message sent.");
    expect(state.sends[0]?.fields).not.toHaveProperty("text");
  });

  it.each([
    ["+15550100", true],
    ["+1", false],
    ["15550100", false],
    ["+0155501", false],
    ["+1 555 0100", false],
    ["+1234567890123456", false],
    ["+123456789012345", true],
  ])("takes %s as an address: %s", (address, expected) => {
    expect(isAddress(address)).toBe(expected);
  });

  it("needs a valid address and text within the limit", async () => {
    backend();
    await open();
    fireEvent.change(text(), { target: { value: "x" } });
    fireEvent.change(screen.getByLabelText("Phone number"), { target: { value: "555" } });
    expect(button("Send as customer")).toBeDisabled();
    fireEvent.change(screen.getByLabelText("Phone number"), { target: { value: NEW } });
    expect(button("Send as customer")).toBeEnabled();
    fireEvent.change(text(), { target: { value: "x".repeat(4001) } });
    expect(button("Send as customer")).toBeDisabled();
    expect(screen.getByText("4001 of at most 4000 characters.")).toBeInTheDocument();
  });

  it("asks which of several endpoints to use", async () => {
    const state = backend();
    state.endpoints = [{ address: "sim-1" }, { address: "sim-2" }];
    await openWith("Hi");
    expect(button("Send as customer")).toBeDisabled();
    await userEvent.selectOptions(screen.getByLabelText("To"), "sim-2");
    await send();
    await screen.findByText("Message sent.");
    expect(state.sends[0]?.fields.to).toBe("sim-2");
  });

  it("refuses too many, too large or unsupported photos, and lets one be removed", async () => {
    backend();
    await open();
    attach(photo("a.heic", "image/heic"));
    expect(screen.getByText("a.heic: Only JPEG, PNG and WebP photos are supported.")).toBeInTheDocument();
    const big = photo("big.jpg");
    Object.defineProperty(big, "size", { value: 10 * 1024 * 1024 + 1 });
    attach(big);
    expect(screen.getByText("big.jpg: A photo can be at most 10 MB.")).toBeInTheDocument();
    attach(photo("1.jpg"), photo("2.jpg"), photo("3.jpg"), photo("4.jpg"));
    expect(screen.getByText("At most 3 photos can be sent with a message.")).toBeInTheDocument();
    expect(screen.queryByRole("list", { name: "Photos" })).not.toBeInTheDocument();

    attach(photo("1.jpg"), photo("2.jpg"), photo("3.jpg"));
    await userEvent.click(button("Remove photo 2"));
    const items = within(screen.getByRole("list", { name: "Photos" })).getAllByRole("listitem");
    expect(items.map((item) => item.textContent?.slice(0, 5))).toEqual(["1.jpg", "3.jpg"]);
  });

  it("shows the server's answer beside the photo or field it names, and can be corrected", async () => {
    const state = backend();
    await openWith("Hi");
    attach(photo("1.jpg"), photo("2.jpg"));
    state.onSend = () => invalid({ "photos[1]": ["The photo is damaged or incomplete."], body: ["Malformed."] });
    await send();
    const items = await screen.findAllByRole("listitem");
    expect(items.find((item) => item.textContent?.includes("2.jpg"))).toHaveTextContent("damaged or incomplete");
    expect(screen.getByText("Malformed.")).toBeInTheDocument();
    await userEvent.click(button("Remove photo 2"));
    expect(screen.queryByText(/damaged/)).not.toBeInTheDocument();
    state.onSend = () => stored();
    await send();
    await screen.findByText("Message sent.");
    expect(state.sends[1]?.fields.providerMessageId).not.toBe(state.sends[0]?.fields.providerMessageId);
  });

  it.each([
    [404, "The shop’s address no longer exists."],
    [413, "The message is too large."],
    [403, "The message was not sent."],
  ])("keeps the message and can be edited after a %i", async (status, message) => {
    const state = backend();
    await openWith("Hi");
    state.onSend = () => problem(status, "No");
    await send();
    expect(await screen.findByText(message)).toBeInTheDocument();
    expect(text()).toBeEnabled();
    expect(text()).toHaveValue("Hi");
  });

  it("offers to sign in again when the session has ended", async () => {
    const state = backend();
    await openWith("Hi");
    state.onSend = () => problem(401, "Unauthorized");
    await send();
    expect(await screen.findByText(/session has ended/)).toBeInTheDocument();
    expect(text()).toHaveValue("Hi");
    expect(button("Sign in again")).toBeInTheDocument();
  });

  it("sends once, however often it is clicked", async () => {
    const state = backend();
    let answer = () => {};
    state.onSend = () =>
      new Promise<Response>((resolve) => {
        answer = () => resolve(stored());
      });
    await openWith("Hi");
    const form = screen.getByRole("form", { name: "Send as a customer" });
    fireEvent.submit(form);
    fireEvent.submit(form);
    await waitFor(() => expect(state.sends).toHaveLength(1));
    expect(button("Sending…")).toBeDisabled();
    answer();
    await screen.findByText("Message sent.");
    expect(state.sends).toHaveLength(1);
  });

  it("refreshes a stale antiforgery token and sends the same form again", async () => {
    const state = backend();
    await openWith("Hi");
    attach(photo());
    state.onSend = () =>
      state.sends.length === 1 ? problem(400, "Stale", "urn:snapfix:problem:antiforgery") : stored();
    await send();
    await screen.findByText("Message sent.");
    expect(state.sends[1]?.fields).toEqual(state.sends[0]?.fields);
    expect(state.sends[1]?.photos).toEqual(state.sends[0]?.photos);
  });
});

describe("an unknown outcome", () => {
  it.each([
    ["a lost connection", () => Promise.reject(new TypeError("lost"))],
    ["a 408", () => problem(408, "Timeout")],
    ["a 429", () => problem(429, "Busy")],
    ["a 503", () => problem(503, "Storage")],
  ])("is tried again with everything that was sent, after %s", async (_, failure) => {
    const state = backend();
    state.endpoints = [{ address: "sim-1" }, { address: "sim-2" }];
    const { queryClient } = await openWith("Hi");
    await userEvent.selectOptions(screen.getByLabelText("To"), "sim-2");
    attach(photo("1.jpg"), photo("2.jpg"));
    state.onSend = failure;
    await send();
    await screen.findByRole("button", { name: "Try again" });
    for (const label of ["Customer", "To", "Message", "Add photos"]) expect(screen.getByLabelText(label)).toBeDisabled();

    // The lists change meanwhile, and what was sent does not.
    state.contacts = [BOB];
    state.endpoints = [];
    await act(() => queryClient.refetchQueries({ queryKey: ["simulator"] }));
    expect(await screen.findByText("This shop has no simulated address.")).toBeInTheDocument();
    state.onSend = () => stored("m1", true); // it had been stored
    await userEvent.click(button("Try again"));

    expect(await screen.findByText("Message sent.")).toBeInTheDocument();
    expect(state.sends).toHaveLength(2);
    expect(state.sends[1]?.fields).toEqual(state.sends[0]?.fields);
    expect(state.sends[0]?.fields).toMatchObject({ from: ANN.address, to: "sim-2", text: "Hi" });
    expect(state.sends[1]?.photos).toEqual(state.sends[0]?.photos);
    expect(state.sends[1]?.photos).toHaveLength(2);
  });

  it("stays unknown when the next attempt is refused for another reason", async () => {
    const state = backend();
    await openWith("Hi");
    state.onSend = () => problem(503, "Storage");
    await send();
    for (const status of [401, 404]) {
      state.onSend = () => problem(status, "No");
      await userEvent.click(await screen.findByRole("button", { name: "Try again" }));
      await waitFor(() => expect(button("Try again")).toBeEnabled());
      expect(text()).toBeDisabled();
    }
    expect(new Set(state.sends.map((sent) => sent.fields.providerMessageId)).size).toBe(1);
  });

  it("takes a new ID to edit, after a warning", async () => {
    const state = backend();
    await openWith("Hi");
    state.onSend = () => problem(503, "Storage");
    await send();
    await userEvent.click(await screen.findByRole("button", { name: "Edit" }));
    expect(screen.getByText(/the shop may get both/)).toBeInTheDocument();
    await userEvent.click(button("Edit anyway"));
    await userEvent.type(text(), " again");
    state.onSend = () => stored();
    await send();
    await screen.findByText("Message sent.");
    expect(state.sends[1]?.fields.text).toBe("Hi again");
    expect(state.sends[1]?.fields.providerMessageId).not.toBe(state.sends[0]?.fields.providerMessageId);
  });

  it("does not count as sent when another customer's message has the ID", async () => {
    const state = backend();
    await openWith("Hi");
    state.onSend = () => stored(null, true);
    await send();
    expect(await screen.findByText(/another customer’s message had the same ID/)).toBeInTheDocument();
    expect(screen.queryByText("Message sent.")).not.toBeInTheDocument();
    expect(text()).toHaveValue("Hi");
  });
});

describe("replies", () => {
  const settle = () => act(() => new Promise<void>((resolve) => setTimeout(resolve, 50)));

  it("are read again every interval, one request at a time, and kept when that fails", async () => {
    vi.useFakeTimers({ toFake: ["setInterval", "clearInterval"] });
    const tick = (times = 1) => act(async () => void (await vi.advanceTimersByTimeAsync(POLL_MS * times)));
    const state = backend();
    await open();
    fireEvent.change(customer(), { target: { value: ANN.address } });
    expect(await screen.findByText("reply a1")).toBeInTheDocument();
    expect(await screen.findByText("Dec 3, 2026, 12:30 PM")).toBeInTheDocument();

    let answer = () => {};
    const held = new Promise<undefined>((resolve) => {
      answer = () => resolve(undefined);
    });
    state.onPoll = () => held;
    await tick(3);
    await settle();
    expect(state.polls).toHaveLength(2);
    state.onPoll = () => problem(503, "Down");
    answer();
    await settle();
    await tick();
    expect(await screen.findByText(/may be out of date/)).toBeInTheDocument();
    expect(screen.getByText("reply a1")).toBeInTheDocument();

    state.onPoll = () => problem(401, "Unauthorized");
    await tick();
    expect(await screen.findByText("Your session has ended.")).toBeInTheDocument();
    const polls = state.polls.length;
    await tick(3);
    await settle();
    expect(state.polls).toHaveLength(polls);
  });

  it("never appear under another customer, however late they come", async () => {
    const state = backend();
    let answer = () => {};
    const held = new Promise<undefined>((resolve) => {
      answer = () => resolve(undefined);
    });
    state.onPoll = (id) => (id === "ann" ? held : undefined);
    const { queryClient } = await open();
    await choose(ANN.address);
    await screen.findByText("Loading replies…");
    await choose(BOB.address);
    await screen.findByText("reply b1");
    answer();
    await settle();

    expect(screen.getByRole("heading", { name: `Replies to ${BOB.address}` })).toBeInTheDocument();
    expect(screen.queryByText("reply a1")).not.toBeInTheDocument();
    expect(queryClient.getQueryData(deliveriesQueryKey("bob"))).toEqual([delivery("b1")]);
  });

  it("of the last customer are not shown while the next one's are loading", async () => {
    const state = backend();
    await open();
    await choose(ANN.address);
    await screen.findByText("reply a1");
    state.onPoll = () => new Promise<undefined>(() => {});
    await choose(BOB.address);
    expect(await screen.findByText("Loading replies…")).toBeInTheDocument();
    expect(screen.queryByText("reply a1")).not.toBeInTheDocument();
    await userEvent.selectOptions(customer(), "New customer");
    expect(screen.queryByRole("heading", { name: /Replies to/ })).not.toBeInTheDocument();
  });

  it("and everything typed are gone after signing out and in", async () => {
    const state = backend();
    await openWith("secret");
    await screen.findByText("reply a1");
    await userEvent.click(button("Sign out"));
    await userEvent.type(await screen.findByLabelText("Email"), "other@northside.test");
    await userEvent.type(screen.getByLabelText("Password"), "x");
    state.onPoll = () => new Promise<undefined>(() => {});
    await userEvent.click(button("Sign in"));
    await userEvent.click(await screen.findByRole("link", { name: "Simulator" }));
    await screen.findByRole("form", { name: "Send as a customer" });
    expect(text()).toHaveValue("");
    expect(customer()).toHaveValue("new");
    await choose(ANN.address);
    expect(await screen.findByText("Loading replies…")).toBeInTheDocument();
    expect(screen.queryByText("reply a1")).not.toBeInTheDocument();
  });
});
