import { act, fireEvent, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { delay, http, HttpResponse } from "msw";
import type { ConversationSummary, Message, ReplyRequest } from "../../api/client";
import { CONTACT_OPTED_OUT } from "../../api/problemTypes";
import { problem, server, session, signedIn, TOKEN } from "../../test/server";
import { renderApp } from "../../test/render";
import { clearDrafts } from "./drafts";
import { inboxQueryKey, MAX_FILL_PAGES, messagesQueryKey, POLL_MS } from "./inbox";

const A = "0198a1b2-0000-7000-8000-00000000000a";
const B = "0198a1b2-0000-7000-8000-00000000000b";

const handling = {
  handledBy: "Assistant",
  reason: null,
  needsAttention: false,
  hazardReportedAt: null,
  hazardNeedsAttention: false,
};

const conversation = (id: string, values: Partial<ConversationSummary> = {}): ConversationSummary => ({
  id,
  contactAddress: `+1555${id.slice(-4)}`,
  isOptedOut: false,
  lastActivityAt: "2026-12-03T18:30:00Z",
  latestMessage: { direction: "Inbound", text: `preview ${id}`, photoCount: 0, status: null },
  handling,
  ...values,
});

const message = (id: string, values: Partial<Message> = {}): Message => ({
  id,
  direction: "Inbound",
  text: `text ${id}`,
  at: "2026-12-03T18:30:00Z",
  status: null,
  clientMessageId: null,
  origin: null,
  photos: [],
  ...values,
});

/** Keeps conversations, newest message first, like the real server. */
function backend() {
  const state = {
    messages: { [A]: [message("1")], [B]: [message("b1")] } as Record<string, Message[]>,
    isOptedOut: false,
    replies: [] as ReplyRequest[],
    polls: 0,
    links: 0,
    linkLifetimeMs: 300_000,
    /** Replaces the answer to a poll or reply. */
    onPoll: null as null | ((id: string) => Response | Promise<Response | undefined> | undefined),
    onReply: null as null | (() => Response | Promise<Response | undefined> | undefined),
  };
  server.use(
    ...signedIn,
    http.post("*/api/auth/logout", () => new HttpResponse(null, { status: 204 })),
    http.post("*/api/auth/login", () => HttpResponse.json(session)),
    http.get("*/api/conversations", () =>
      HttpResponse.json({ items: [conversation(A), conversation(B)], nextCursor: null }),
    ),
    http.get("*/api/conversations/:id/messages", async ({ params }) => {
      const id = String(params.id);
      state.polls += 1;
      const answer = await state.onPoll?.(id);
      if (answer) return answer;
      const items = state.messages[id];
      if (!items) return problem(404, "Conversation not found.");
      return HttpResponse.json({ contactAddress: `+1${id.slice(-4)}`, isOptedOut: state.isOptedOut, handling, items, nextCursor: null });
    }),
    http.post("*/api/conversations/:id/replies", async ({ params, request }) => {
      if (request.headers.get(TOKEN.headerName) !== TOKEN.token) return problem(400, "No antiforgery token.");
      const body = (await request.json()) as ReplyRequest;
      state.replies.push(body);
      const answer = await state.onReply?.();
      if (answer) return answer;
      const saved = message(`r${state.replies.length}`, {
        direction: "Outbound",
        text: body.text,
        status: "Queued",
        clientMessageId: body.clientMessageId,
      });
      state.messages[String(params.id)]?.unshift(saved);
      return HttpResponse.json({ messageId: saved.id }, { status: 201 });
    }),
    http.get("*/api/conversations/:id/photos/:photoId/link", () => {
      state.links += 1;
      return HttpResponse.json({
        url: `https://storage.test/${state.links}`,
        expiresAt: new Date(Date.now() + state.linkLifetimeMs).toISOString(),
      });
    }),
  );
  return state;
}

const open = async (id = A) => {
  const app = renderApp(`/inbox/${id}`);
  await screen.findByRole("region", { name: "Messages" });
  return {
    ...app,
    poll: () => act(() => app.queryClient.refetchQueries({ queryKey: messagesQueryKey(id) })),
  };
};
const box = () => screen.getByLabelText<HTMLTextAreaElement>("Reply", { selector: "textarea" });
const send = () => userEvent.click(screen.getByRole("button", { name: "Send reply" }));
const button = (name: string) => screen.getByRole("button", { name });

afterEach(() => {
  clearDrafts();
  vi.useRealTimers();
});

describe("inbox", () => {
  it("shows each conversation in the shop's time zone, without repeating one that moved between pages", async () => {
    backend();
    const cursors: (string | null)[] = [];
    server.use(
      http.get("*/api/conversations", ({ request }) => {
        const cursor = new URL(request.url).searchParams.get("cursor");
        cursors.push(cursor);
        return HttpResponse.json(
          cursor
            ? { items: [conversation(A), conversation("c")], nextCursor: null }
            : {
                items: [
                  conversation(A, {
                    isOptedOut: true,
                    latestMessage: { direction: "Outbound", text: "ok", photoCount: 2, status: "Blocked" },
                  }),
                  conversation(B),
                ],
                nextCursor: "next+1",
              },
        );
      }),
    );
    renderApp("/inbox");

    expect(await screen.findByText("You: ok · 2 photos")).toBeInTheDocument();
    expect(screen.getByText("Opted out")).toBeInTheDocument();
    expect(screen.getByText("Blocked: the customer opted out")).toBeInTheDocument();
    expect((await screen.findAllByText("Dec 3, 2026, 12:30 PM", { exact: false })).length).toBe(2);
    await userEvent.click(button("Load more"));
    expect(await screen.findByText("preview c")).toBeInTheDocument();
    expect(screen.getAllByRole("listitem")).toHaveLength(3);
    expect(cursors).toEqual([null, "next+1"]);
    expect(screen.queryByRole("button", { name: "Load more" })).not.toBeInTheDocument();
  });

  it("says when there are none, and when they could not be loaded", async () => {
    backend();
    let fails = true;
    server.use(
      http.get("*/api/conversations", () =>
        fails ? problem(500, "Broken") : HttpResponse.json({ items: [], nextCursor: null }),
      ),
    );
    renderApp("/inbox");
    expect(screen.getByRole("status")).toHaveTextContent("Loading");
    expect(await screen.findByText("Could not load the messages.")).toBeInTheDocument();
    fails = false;
    await userEvent.click(button("Try again"));
    expect(await screen.findByText("No messages yet.")).toBeInTheDocument();
  });

  it("loads every page, and a poll reads only the newest", async () => {
    backend();
    const reads: string[] = [];
    server.use(
      http.get("*/api/conversations", ({ request }) => {
        const page = Number(new URL(request.url).searchParams.get("cursor") ?? "0");
        reads.push(String(page));
        return HttpResponse.json({ items: [conversation(`page${page}`)], nextCursor: page < 9 ? String(page + 1) : null });
      }),
    );
    const app = renderApp("/inbox");
    for (let page = 1; page <= 9; page++) {
      await userEvent.click(await screen.findByRole("button", { name: "Load more" }));
      await screen.findByText(`preview page${page}`);
    }
    expect(screen.queryByRole("button", { name: "Load more" })).not.toBeInTheDocument();

    reads.length = 0;
    await act(() => app.queryClient.refetchQueries({ queryKey: inboxQueryKey }));
    expect(reads).toEqual(["0"]);
    expect(screen.getAllByText(/^preview page/)).toHaveLength(10);
    // Everything is still loaded: the poll does not offer the older pages again.
    expect(screen.queryByRole("button", { name: "Load more" })).not.toBeInTheDocument();
  });

  it("neither skips nor repeats a conversation when newer ones arrive", async () => {
    backend();
    const at = (minute: number) => `2026-12-03T18:${String(minute).padStart(2, "0")}:00Z`;
    // Newest first, two to a page, like the server: B moves to the top when it has news.
    let all = [conversation("A", { lastActivityAt: at(5) }), conversation("B", { lastActivityAt: at(4) })];
    all.push(conversation("C", { lastActivityAt: at(3) }), conversation("D", { lastActivityAt: at(2) }));
    server.use(
      http.get("*/api/conversations", ({ request }) => {
        const start = Number(new URL(request.url).searchParams.get("cursor") ?? "0");
        return HttpResponse.json({
          items: all.slice(start, start + 2),
          nextCursor: start + 2 < all.length ? String(start + 2) : null,
        });
      }),
    );
    const app = renderApp("/inbox");
    await userEvent.click(await screen.findByRole("button", { name: "Load more" }));
    await screen.findByText("preview D");

    // Three new conversations push A and B onto the second page, and D has news.
    all = [
      conversation("D", { lastActivityAt: at(9) }),
      conversation("G", { lastActivityAt: at(8) }),
      conversation("F", { lastActivityAt: at(7) }),
      conversation("E", { lastActivityAt: at(6) }),
      ...all.slice(0, 3),
    ];
    await act(() => app.queryClient.refetchQueries({ queryKey: inboxQueryKey }));

    await waitFor(() =>
      expect(screen.getAllByText(/^preview /).map((e) => e.textContent)).toEqual(
        ["D", "G", "F", "E", "A", "B", "C"].map((id) => `preview ${id}`),
      ),
    );
  });

  it("starts again from the newest rather than skip what a long gap hides", async () => {
    backend();
    let all = [conversation("old")];
    server.use(
      http.get("*/api/conversations", ({ request }) => {
        const start = Number(new URL(request.url).searchParams.get("cursor") ?? "0");
        return HttpResponse.json({ items: all.slice(start, start + 1), nextCursor: start + 1 < all.length ? String(start + 1) : null });
      }),
    );
    const app = renderApp("/inbox");
    await screen.findByText("preview old");
    all = [...Array.from({ length: MAX_FILL_PAGES + 2 }, (_, i) => conversation(`new${i}`)), ...all];

    await act(() => app.queryClient.refetchQueries({ queryKey: inboxQueryKey }));

    expect(await screen.findByText(/the list starts again from the newest/)).toBeInTheDocument();
    expect(screen.queryByText("preview old")).not.toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Load more" })).toBeInTheDocument();
  });

  it("keeps what is shown when more cannot be loaded", async () => {
    backend();
    server.use(
      http.get("*/api/conversations", ({ request }) =>
        new URL(request.url).searchParams.has("cursor")
          ? problem(500, "Broken")
          : HttpResponse.json({ items: [conversation(A)], nextCursor: "x" }),
      ),
    );
    renderApp("/inbox");
    await userEvent.click(await screen.findByRole("button", { name: "Load more" }));
    expect(await screen.findByText("Could not load more conversations.")).toBeInTheDocument();
    expect(screen.getByText(`preview ${A}`)).toBeInTheDocument();
  });
});

it.each([
  ["/inbox", "Load more", { items: [conversation(A)], nextCursor: "x" }],
  [`/inbox/${A}`, "Load older messages", { contactAddress: "+1", isOptedOut: false, handling, items: [message("1")], nextCursor: "x" }],
])("says that the session ended when it does so while loading more (%s)", async (path, name, page) => {
  backend();
  const answer = ({ request }: { request: Request }) =>
    new URL(request.url).searchParams.has("cursor") ? problem(401, "Unauthorized") : HttpResponse.json(page);
  server.use(http.get("*/api/conversations", answer), http.get("*/api/conversations/:id/messages", answer));
  renderApp(path);
  await userEvent.click(await screen.findByRole("button", { name }));
  expect(await screen.findByText("Your session has ended.")).toBeInTheDocument();
  expect(button("Sign in again")).toBeInTheDocument();
});

describe("polling", () => {
  const useFakeInterval = () => vi.useFakeTimers({ toFake: ["setInterval", "clearInterval"] });
  const tick = (times = 1) => act(async () => void (await vi.advanceTimersByTimeAsync(POLL_MS * times)));
  /** Real time, so that requests that were started can be answered. */
  const settle = () => act(() => new Promise<void>((resolve) => setTimeout(resolve, 50)));

  it("reads again every interval while visible, and not while hidden", async () => {
    useFakeInterval();
    const state = backend();
    await open();
    state.messages[A]?.unshift(message("2"));
    await tick();
    expect(await screen.findByText("text 2")).toBeInTheDocument();
    expect(state.polls).toBe(2);

    const visibility = vi.spyOn(document, "visibilityState", "get").mockReturnValue("hidden");
    await tick(3);
    await settle();
    expect(state.polls).toBe(2);
    visibility.mockReturnValue("visible");
    await tick();
    await waitFor(() => expect(state.polls).toBe(3));
  });

  it("has only one request at a time, however slow", async () => {
    useFakeInterval();
    const state = backend();
    await open();
    let answer = () => {};
    const held = new Promise<undefined>((resolve) => {
      answer = () => resolve(undefined);
    });
    state.onPoll = () => held;
    await tick(4);
    await settle();
    expect(state.polls).toBe(2);
    state.onPoll = null;
    answer();
    await settle();
    await tick();
    await settle();
    expect(state.polls).toBe(3);
  });

  it.each([401, 404])("stops after a %i", async (status) => {
    useFakeInterval();
    const state = backend();
    await open();
    state.onPoll = () => problem(status, "No");
    await tick();
    await settle();
    const polls = state.polls;
    await tick(3);
    await settle();
    expect(state.polls).toBe(polls);
  });

  it("goes on after other failures, keeping the messages, the draft and the focus", async () => {
    useFakeInterval();
    const state = backend();
    await open();
    fireEvent.change(box(), { target: { value: "half a rep" } });
    box().focus();
    state.onPoll = () => problem(503, "Down");
    await tick();
    expect(await screen.findByText(/may be out of date/)).toBeInTheDocument();
    expect(screen.getByText("text 1")).toBeInTheDocument();
    state.onPoll = null;
    state.messages[A]?.unshift(message("2"));
    await tick();
    expect(await screen.findByText("text 2")).toBeInTheDocument();
    expect(screen.queryByText(/may be out of date/)).not.toBeInTheDocument();
    expect(box()).toHaveValue("half a rep");
    expect(box()).toHaveFocus();
  });

  it("never shows a late answer in another conversation", async () => {
    const state = backend();
    let answer = () => {};
    const held = new Promise<undefined>((resolve) => {
      answer = () => resolve(undefined);
    });
    const { queryClient } = await open();
    state.onPoll = (id) => (id === A ? held : undefined);
    void queryClient.refetchQueries({ queryKey: messagesQueryKey(A) });
    await waitFor(() => expect(state.polls).toBe(2));
    state.messages[A]?.unshift(message("late"));

    await userEvent.click(screen.getByRole("link", { name: "Back to the inbox" }));
    await userEvent.click(await screen.findByRole("link", { name: `+1555${B.slice(-4)}` }));
    await screen.findByText("text b1");
    answer();
    await settle();

    expect(screen.getByRole("heading", { level: 1 })).toHaveTextContent(`+1${B.slice(-4)}`);
    expect(screen.queryByText("text late")).not.toBeInTheDocument();
    expect(queryClient.getQueryState(messagesQueryKey(A))?.data).not.toEqual(
      expect.objectContaining({ pages: [expect.objectContaining({ items: expect.arrayContaining([message("late")]) })] }),
    );
  });
});

describe("conversation", () => {
  it("shows messages oldest first, as plain text, with every status", async () => {
    const state = backend();
    state.messages[A] = [
      ...["Cancelled", "Blocked", "Failed", "Sent", "Queued"].map((status) =>
        message(status, { direction: "Outbound", status, text: `reply ${status}` }),
      ),
      message("1", { text: "<b>bold</b>\nhttps://example.test" }),
    ];
    const { container } = await open();

    const items = within(screen.getByRole("region", { name: "Messages" })).getAllByRole("listitem");
    expect(items[0]).toHaveTextContent("Customer, Dec 3, 2026, 12:30 PM");
    expect(items[0]).toHaveTextContent("<b>bold</b>");
    expect(container.querySelector(".messages b, .messages a")).toBeNull();
    expect(items.slice(1).map((item) => item.querySelector(".tag")?.textContent)).toEqual([
      "Queued",
      "Sent",
      "Failed: not delivered",
      "Blocked: the customer opted out",
      "Not sent: withdrawn before delivery",
    ]);
  });

  it("loads every older message above, without a limit", async () => {
    backend();
    server.use(
      http.get("*/api/conversations/:id/messages", ({ request }) => {
        const page = Number(new URL(request.url).searchParams.get("cursor") ?? "0");
        return HttpResponse.json({
          contactAddress: "+1",
          isOptedOut: false,
          handling,
          items: [message(`p${page}`)],
          nextCursor: page < 6 ? String(page + 1) : null,
        });
      }),
    );
    await open();
    for (let page = 1; page <= 6; page++) {
      await userEvent.click(button("Load older messages"));
      await screen.findByText(`text p${page}`);
    }
    expect(screen.queryByRole("button", { name: "Load older messages" })).not.toBeInTheDocument();
    const texts = screen.getAllByText(/^text p/).map((element) => element.textContent);
    expect(texts).toEqual(["text p6", "text p5", "text p4", "text p3", "text p2", "text p1", "text p0"]);
  });

  it("says when it does not exist", async () => {
    backend();
    renderApp("/inbox/nothing");
    expect(await screen.findByRole("heading", { name: "Conversation not found" })).toBeInTheDocument();
  });

  it("announces new messages once, and offers them to a reader who is further up", async () => {
    const state = backend();
    const { poll } = await open();
    const list = screen.getByRole("region", { name: "Messages" });
    Object.defineProperties(list, { scrollHeight: { value: 1000 }, clientHeight: { value: 200 } });
    list.scrollTop = 100;
    fireEvent.scroll(list);
    state.messages[A]?.unshift(message("2"));
    await poll();
    await poll();

    expect(screen.getByText("1 new message since you opened this conversation")).toBeInTheDocument();
    expect(list.scrollTop).toBe(100);
    await userEvent.click(button("New messages"));
    expect(list.scrollTop).toBe(1000);
    expect(screen.queryByRole("button", { name: "New messages" })).not.toBeInTheDocument();
  });

  it("keeps the draft when the session ends, and goes on once signed in elsewhere", async () => {
    const state = backend();
    const { poll } = await open();
    await userEvent.type(box(), "unsent");
    state.onPoll = () => problem(401, "Unauthorized");
    await poll();
    expect(await screen.findByText("Your session has ended.")).toBeInTheDocument();
    expect(box()).toHaveValue("unsent");
    state.onPoll = null;
    await userEvent.click(button("Try again"));
    await waitFor(() => expect(screen.queryByText("Your session has ended.")).not.toBeInTheDocument());
    expect(box()).toHaveValue("unsent");
  });

  it("can go to the sign-in page when the session has ended", async () => {
    const state = backend();
    const { poll } = await open();
    state.onPoll = () => problem(401, "Unauthorized");
    await poll();
    server.use(http.get("*/api/auth/me", () => problem(401, "Unauthorized")));
    await userEvent.click(await screen.findByRole("button", { name: "Sign in again" }));
    expect(await screen.findByRole("heading", { name: "Sign in to SnapFix" })).toBeInTheDocument();
  });
});

describe("replying", () => {
  it("sends once, however often it is clicked, and shows the reply", async () => {
    const state = backend();
    state.onReply = async () => void (await delay(50));
    await open();
    await userEvent.type(box(), "Hello");
    const form = screen.getByRole("form", { name: "Reply" });
    fireEvent.submit(form);
    fireEvent.submit(form);

    expect(await screen.findByText("Queued")).toBeInTheDocument();
    expect(state.replies).toHaveLength(1);
    expect(state.replies[0]).toMatchObject({ text: "Hello" });
    expect(box()).toHaveValue("");
  });

  it("needs text within the limit, counted as the server counts", async () => {
    backend();
    await open();
    expect(button("Send reply")).toBeDisabled();
    fireEvent.change(box(), { target: { value: " \n " } });
    expect(button("Send reply")).toBeDisabled();
    fireEvent.change(box(), { target: { value: "📱".repeat(1000) } });
    expect(button("Send reply")).toBeEnabled();
    fireEvent.change(box(), { target: { value: `${"📱".repeat(1000)}x` } });
    expect(button("Send reply")).toBeDisabled();
    expect(screen.getByText("2001 of at most 2000 characters.")).toBeInTheDocument();
  });

  it.each([
    ["a lost connection", () => HttpResponse.error()],
    ["a server error", () => problem(500, "Broken")],
  ])("tries again with the same ID after %s", async (_, answer) => {
    const state = backend();
    await open();
    await userEvent.type(box(), "Hello");
    state.onReply = answer;
    await send();
    expect(await screen.findByText("The reply may not have been sent.")).toBeInTheDocument();
    expect(box()).toHaveAttribute("readonly");
    state.onReply = null;
    await userEvent.click(button("Try again"));
    await waitFor(() => expect(box()).toHaveValue(""));

    expect(state.replies).toHaveLength(2);
    expect(state.replies[1]).toEqual(state.replies[0]);
  });

  it("takes a new ID to edit, after a warning", async () => {
    const state = backend();
    await open();
    await userEvent.type(box(), "Hello");
    state.onReply = () => problem(500, "Broken");
    await send();
    await userEvent.click(await screen.findByRole("button", { name: "Edit" }));
    expect(screen.getByText(/may already have been sent/)).toBeInTheDocument();
    await userEvent.click(button("Edit anyway"));
    await userEvent.type(box(), " again");
    state.onReply = null;
    await send();
    await waitFor(() => expect(state.replies).toHaveLength(2));

    expect(state.replies[1]?.text).toBe("Hello again");
    expect(state.replies[1]?.clientMessageId).not.toBe(state.replies[0]?.clientMessageId);
  });

  it("finds out from a poll that the reply was saved after all", async () => {
    const state = backend();
    const { poll } = await open();
    await userEvent.type(box(), "Hello");
    state.onReply = () => {
      state.messages[A]?.unshift(
        message("saved", { direction: "Outbound", status: "Sent", clientMessageId: state.replies[0]?.clientMessageId ?? null }),
      );
      return HttpResponse.error();
    };
    await send();
    await screen.findByText("The reply may not have been sent.");
    await poll();
    await waitFor(() => expect(box()).toHaveValue(""));
    expect(screen.queryByText("The reply may not have been sent.")).not.toBeInTheDocument();
  });

  it("stays uncertain when the session ends before the second attempt", async () => {
    const state = backend();
    await open();
    await userEvent.type(box(), "Hello");
    state.onReply = () => HttpResponse.error();
    await send();
    state.onReply = () => problem(401, "Unauthorized");
    await userEvent.click(await screen.findByRole("button", { name: "Try again" }));
    await screen.findByText("Your session has ended.");
    expect(box()).toHaveAttribute("readonly");
    state.onReply = null;
    await userEvent.click(button("Try again"));
    await waitFor(() => expect(box()).toHaveValue(""));
    expect(new Set(state.replies.map((reply) => reply.clientMessageId)).size).toBe(1);
  });

  it("keeps the draft but does not send to a customer who opted out, until they opt in", async () => {
    const state = backend();
    const { poll } = await open();
    await userEvent.type(box(), "Hello");
    state.isOptedOut = true;
    await poll();
    expect(await screen.findByText(/has opted out of messages\. You cannot/)).toBeInTheDocument();
    expect(button("Send reply")).toBeDisabled();
    fireEvent.submit(screen.getByRole("form", { name: "Reply" }));
    expect(state.replies).toHaveLength(0);
    expect(box()).toHaveValue("Hello");
    state.isOptedOut = false;
    await poll();
    await waitFor(() => expect(button("Send reply")).toBeEnabled());
  });

  it("stops at an opt-out that the server reports first", async () => {
    const state = backend();
    await open();
    await userEvent.type(box(), "Hello");
    state.onReply = () => {
      state.isOptedOut = true;
      return problem(409, "The customer has opted out of messages.", CONTACT_OPTED_OUT);
    };
    await send();
    expect(await screen.findByText(/You cannot reply until/)).toBeInTheDocument();
    expect(button("Send reply")).toBeDisabled();
    expect(box()).toHaveValue("Hello");
    expect(box()).not.toHaveAttribute("readonly");
  });

  it("keeps the text and can be edited after any other conflict", async () => {
    const state = backend();
    await open();
    await userEvent.type(box(), "Hello");
    state.onReply = () => problem(409, "Used.", "urn:snapfix:problem:reply-id-reused");
    await send();
    expect(await screen.findByText("The reply was not sent.")).toBeInTheDocument();
    state.onReply = null;
    await send();
    await waitFor(() => expect(box()).toHaveValue(""));
    expect(state.replies[1]?.clientMessageId).not.toBe(state.replies[0]?.clientMessageId);
  });

  it("keeps each conversation's draft apart, and drops them all on sign-out", async () => {
    backend();
    await open();
    await userEvent.type(box(), "for A");
    const go = async (id: string) => {
      await userEvent.click(screen.getByRole("link", { name: "Back to the inbox" }));
      await userEvent.click(await screen.findByRole("link", { name: `+1555${id.slice(-4)}` }));
      await screen.findByRole("region", { name: "Messages" });
    };
    await go(B);
    expect(box()).toHaveValue("");
    await userEvent.type(box(), "for B");
    await go(A);
    expect(box()).toHaveValue("for A");

    expect([localStorage.length, sessionStorage.length]).toEqual([0, 0]);

    await userEvent.click(button("Sign out"));
    await userEvent.type(await screen.findByLabelText("Email"), "owner@northside.test");
    await userEvent.type(screen.getByLabelText("Password"), "x");
    await userEvent.click(button("Sign in"));
    await userEvent.click(await screen.findByRole("link", { name: "Inbox" }));
    await userEvent.click(await screen.findByRole("link", { name: `+1555${A.slice(-4)}` }));
    await screen.findByRole("region", { name: "Messages" });
    expect(box()).toHaveValue("");
  });
});

describe("photos", () => {
  const withPhoto = () => {
    const state = backend();
    state.messages[A] = [message("1", { text: null, photos: [{ id: "p1", width: 4, height: 3 }] })];
    return state;
  };
  const image = () => screen.findByRole("img", { name: "Photo 1 from the customer" });

  it("asks for a link only on demand, and keeps it out of the page's polling", async () => {
    const state = withPhoto();
    const { poll } = await open();
    expect(state.links).toBe(0);
    await userEvent.click(button("Show photo 1"));
    expect(await image()).toHaveAttribute("src", "https://storage.test/1");
    await poll();
    expect(await image()).toHaveAttribute("src", "https://storage.test/1");
    expect(state.links).toBe(1);
  });

  it.each([
    ["reuses a link", 300_000, 1],
    ["renews a link that is about to expire", 20_000, 2],
  ])("%s when the conversation is opened again", async (_, lifetime, links) => {
    const state = withPhoto();
    state.linkLifetimeMs = lifetime;
    await open();
    await userEvent.click(button("Show photo 1"));
    await image();
    await userEvent.click(screen.getByRole("link", { name: "Back to the inbox" }));
    await userEvent.click(await screen.findByRole("link", { name: `+1555${A.slice(-4)}` }));
    await userEvent.click(await screen.findByRole("button", { name: "Show photo 1" }));
    expect(await image()).toHaveAttribute("src", `https://storage.test/${links}`);
    expect(state.links).toBe(links);
  });

  it("gets one new link when the photo fails, then offers to try again", async () => {
    const state = withPhoto();
    await open();
    await userEvent.click(button("Show photo 1"));
    fireEvent.error(await image());
    await waitFor(async () => expect(await image()).toHaveAttribute("src", "https://storage.test/2"));
    fireEvent.error(await image());
    expect(await screen.findByText("Could not show photo 1.")).toBeInTheDocument();
    expect(state.links).toBe(2);
    await userEvent.click(button("Try again"));
    expect(await image()).toHaveAttribute("src", "https://storage.test/3");
  });
});

it("the inbox is read again after a reply", async () => {
  backend();
  const { queryClient } = await open();
  queryClient.setQueryData(inboxQueryKey, { head: { items: [], nextCursor: null }, items: [], olderCursor: null, restarted: false });
  await userEvent.type(box(), "Hello");
  await send();
  await waitFor(() => expect(queryClient.getQueryState(inboxQueryKey)?.isInvalidated).toBe(true));
});
