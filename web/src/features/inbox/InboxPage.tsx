import { Link } from "react-router";
import { PageLayout } from "../../app/PageLayout";
import type { Handling, MessagePreview } from "../../api/client";
import { formatInstant } from "../../format";
import { useAssistantSettings } from "../assistant/assistant";
import { useShop } from "../shop/shop";
import { describeStatus, itemsOf, MAX_PAGES, pollErrorOf, useConversations } from "./inbox";
import { PollNotice } from "./PollNotice";

export function InboxPage() {
  const shop = useShop().data;
  const query = useConversations();
  const conversations = itemsOf(query.data);
  const pollError = pollErrorOf(query);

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
                {conversation.isOptedOut && <span className="tag">Opted out</span>}{" "}
                <HandlingTags handling={conversation.handling} />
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
        {query.isFetchNextPageError && !pollError && <p role="alert">Could not load more conversations.</p>}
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

/** A hazard that staff dealt with stays visible, and looks different from one that waits. */
function HandlingTags({ handling }: { handling: Handling }) {
  const isOn = useAssistantSettings().data?.enabled ?? false;
  return (
    <>
      {handling.hazardNeedsAttention && <strong className="tag">Possible hazard: needs attention now</strong>}
      {!handling.hazardNeedsAttention && handling.needsAttention && <strong className="tag">Needs attention</strong>}
      {!handling.hazardNeedsAttention && handling.hazardReportedAt && <span className="tag">Possible hazard earlier</span>}
      {isOn && <span className="tag">{handling.handledBy === "Staff" ? "Staff answer" : "Assistant answers"}</span>}
    </>
  );
}

function describePreview(message: MessagePreview): string {
  const photos = message.photoCount === 0 ? "" : message.photoCount === 1 ? "1 photo" : `${message.photoCount} photos`;
  const content = [message.text, photos].filter(Boolean).join(" · ");
  return message.direction === "Outbound" ? `You: ${content}` : content;
}
