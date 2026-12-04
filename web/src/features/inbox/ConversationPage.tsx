import { useEffect, useLayoutEffect, useRef, useState } from "react";
import { Link, useParams } from "react-router";
import { PageLayout } from "../../app/PageLayout";
import type { Message, Shop } from "../../api/client";
import { formatInstant } from "../../format";
import { HandlingPanel } from "../assistant/HandlingPanel";
import { IntakePanel } from "../assistant/IntakePanel";
import { Appointments } from "../bookings/Appointments";
import { Requests } from "../bookings/RequestReview";
import { useShop } from "../shop/shop";
import { resolveSaved, useDraft } from "./drafts";
import { describeStatus, itemsOf, MAX_PAGES, pollErrorOf, statusOf, useMessages } from "./inbox";
import { PhotoView } from "./PhotoView";
import { PollNotice } from "./PollNotice";
import { ReplyForm } from "./ReplyForm";

/** Nothing of one conversation's state is kept for the next. */
export function ConversationRoute() {
  const id = useParams().id ?? "";
  return <ConversationPage key={id} id={id} />;
}

function ConversationPage({ id }: { id: string }) {
  const shop = useShop().data;
  const query = useMessages(id);
  const draft = useDraft(id);
  const newest = query.data?.pages[0];
  const messages = itemsOf(query.data).toReversed();
  const pollError = pollErrorOf(query);
  const isSaved = messages.some((m) => m.clientMessageId !== null && m.clientMessageId === draft.clientMessageId);

  useEffect(() => {
    if (isSaved && draft.state === "uncertain" && draft.clientMessageId) resolveSaved(id, draft.clientMessageId);
  }, [id, isSaved, draft]);

  if (statusOf(pollError) === 404) {
    return (
      <PageLayout>
        <section className="card">
          <h1>Conversation not found</h1>
          <Link to="/inbox">Back to the inbox</Link>
        </section>
      </PageLayout>
    );
  }

  const isOptedOut =
    newest !== undefined &&
    (newest.isOptedOut || (draft.refusedAt !== null && query.dataUpdatedAt <= draft.refusedAt));

  return (
    <PageLayout>
      <section className="card" aria-labelledby="conversation-title">
        <p>
          <Link to="/inbox">Back to the inbox</Link>
        </p>
        <h1 id="conversation-title">{newest ? newest.contactAddress : "Conversation"}</h1>
        {query.isPending && <p role="status">Loading messages…</p>}
        {pollError && <PollNotice error={pollError} hasData={newest !== undefined} retry={() => void query.refetch()} />}
        {newest && (
          <>
            <HandlingPanel conversationId={id} handling={newest.handling} shop={shop} />
            {query.isFetchNextPageError && !pollError && <p role="alert">Could not load older messages.</p>}
            <MessageList
              conversationId={id}
              messages={messages}
              shop={shop}
              older={!query.hasNextPage ? "none" : (query.data?.pages.length ?? 0) >= MAX_PAGES ? "limit" : "more"}
              isLoadingOlder={query.isFetchingNextPage}
              onLoadOlder={() => void query.fetchNextPage()}
            />
            <ReplyForm conversationId={id} isOptedOut={isOptedOut} />
          </>
        )}
      </section>
      {newest && (
        <>
          <Requests conversationId={id} />
          <Appointments conversationId={id} />
          <IntakePanel conversationId={id} shop={shop} />
        </>
      )}
    </PageLayout>
  );
}

const SENDERS: Readonly<Record<string, string>> = { Assistant: "Assistant", Confirmation: "Shop, confirmation" };

interface MessageListProps {
  conversationId: string;
  /** Oldest first. */
  messages: readonly Message[];
  shop: Shop | undefined;
  older: "none" | "more" | "limit";
  isLoadingOlder: boolean;
  onLoadOlder: () => void;
}

function MessageList({ conversationId, messages, shop, older, isLoadingOlder, onLoadOlder }: MessageListProps) {
  const list = useRef<HTMLDivElement>(null);
  const distanceFromEnd = useRef<number | null>(null);
  const oldestId = messages[0]?.id;
  const newestId = messages.at(-1)?.id;
  const [isAtEnd, setIsAtEnd] = useState(true);
  const [seenId, setSeenId] = useState(newestId);
  const [arrived, setArrived] = useState(0);
  const [hasUnseen, setHasUnseen] = useState(false);

  if (newestId !== seenId) {
    const added = messages.slice(messages.findIndex((m) => m.id === seenId) + 1);
    const fromCustomer = added.filter((m) => m.direction === "Inbound").length;
    setSeenId(newestId);
    setArrived(arrived + fromCustomer);
    if (!isAtEnd && fromCustomer > 0) setHasUnseen(true);
  }

  // Older messages are added above, so what is being read stays where it is.
  useLayoutEffect(() => {
    if (list.current && distanceFromEnd.current !== null) {
      list.current.scrollTop = list.current.scrollHeight - distanceFromEnd.current;
      distanceFromEnd.current = null;
    }
  }, [oldestId]);

  useLayoutEffect(() => {
    if (list.current && isAtEnd) list.current.scrollTop = list.current.scrollHeight;
  }, [newestId, isAtEnd]);

  function handleScroll() {
    if (!list.current) return;
    const atEnd = list.current.scrollHeight - list.current.scrollTop - list.current.clientHeight < 24;
    setIsAtEnd(atEnd);
    if (atEnd) setHasUnseen(false);
  }

  function loadOlder() {
    if (list.current) distanceFromEnd.current = list.current.scrollHeight - list.current.scrollTop;
    setIsAtEnd(false);
    onLoadOlder();
  }

  return (
    <>
      <div ref={list} className="messages" role="region" aria-label="Messages" tabIndex={0} onScroll={handleScroll}>
        {older === "limit" && <p className="hint">Older messages cannot be shown here yet.</p>}
        {older === "more" && (
          <button type="button" className="secondary" disabled={isLoadingOlder} onClick={loadOlder}>
            Load older messages
          </button>
        )}
        <ol>
          {messages.map((message) => (
            <li key={message.id} className={message.direction === "Outbound" ? "message outbound" : "message"}>
              <p className="hint">
                {message.direction === "Outbound" ? (SENDERS[message.origin ?? ""] ?? "Shop") : "Customer"}
                {shop && `, ${formatInstant(message.at, shop.timeZone, shop.locale)}`}
              </p>
              {message.text !== null && <p className="message-text">{message.text}</p>}
              {message.photos.map((photo, index) => (
                <PhotoView key={photo.id} conversationId={conversationId} photo={photo} number={index + 1} />
              ))}
              {message.status && <span className="tag">{describeStatus(message.status)}</span>}
            </li>
          ))}
        </ol>
      </div>
      {hasUnseen && (
        <button
          type="button"
          className="secondary"
          onClick={() => {
            setHasUnseen(false);
            setIsAtEnd(true);
          }}
        >
          New messages
        </button>
      )}
      <p role="status" className="visually-hidden">
        {arrived > 0 && `${arrived} new ${arrived === 1 ? "message" : "messages"} since you opened this conversation`}
      </p>
    </>
  );
}
