import { Link } from "react-router";
import { PageLayout } from "../../app/PageLayout";
import type { MessagePreview } from "../../api/client";
import { formatInstant } from "../../format";
import { useShop } from "../shop/shop";
import { describeStatus, itemsOf, MAX_PAGES, useConversations } from "./inbox";
import { PollNotice } from "./PollNotice";

export function InboxPage() {
  const shop = useShop().data;
  const query = useConversations();
  const conversations = itemsOf(query.data);
  const pollError = query.isError && !query.isFetchNextPageError ? query.error : null;

  return (
    <PageLayout>
      <section className="card" aria-labelledby="inbox-title">
        <h1 id="inbox-title">Inbox</h1>
        {query.isPending && <p role="status">Loading conversations…</p>}
        {pollError && (
          <PollNotice error={pollError} hasData={query.data !== undefined} retry={() => void query.refetch()} />
        )}
        {query.data && conversations.length === 0 && <p>No messages yet.</p>}
        {conversations.length > 0 && (
          <ul className="review">
            {conversations.map((conversation) => (
              <li key={conversation.id}>
                <Link to={`/inbox/${conversation.id}`}>{conversation.contactAddress}</Link>{" "}
                {conversation.isOptedOut && <span className="tag">Opted out</span>}
                <p className="preview">{conversation.latestMessage && describePreview(conversation.latestMessage)}</p>
                <p className="hint">
                  {shop && formatInstant(conversation.lastActivityAt, shop.timeZone, shop.locale)}{" "}
                  {conversation.latestMessage?.status && (
                    <span className="tag">{describeStatus(conversation.latestMessage.status)}</span>
                  )}
                </p>
              </li>
            ))}
          </ul>
        )}
        {query.isFetchNextPageError && <p role="alert">Could not load more conversations.</p>}
        {query.hasNextPage &&
          (query.data && query.data.pages.length >= MAX_PAGES ? (
            <p className="hint">Older conversations cannot be shown here yet.</p>
          ) : (
            <button
              type="button"
              className="secondary"
              disabled={query.isFetchingNextPage}
              onClick={() => void query.fetchNextPage()}
            >
              Load more
            </button>
          ))}
      </section>
    </PageLayout>
  );
}

function describePreview(message: MessagePreview): string {
  const photos = message.photoCount === 0 ? "" : message.photoCount === 1 ? "1 photo" : `${message.photoCount} photos`;
  const content = [message.text, photos].filter(Boolean).join(" · ");
  return message.direction === "Outbound" ? `You: ${content}` : content;
}
