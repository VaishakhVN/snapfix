import type { WorkOrderDetail } from "../../api/client";
import { formatInstant } from "../../format";
import { useShop } from "../shop/shop";
import { describeEvent } from "./workOrderText";

function byVersion(a: { readonly version: number | string }, b: { readonly version: number | string }): number {
  return Number(a.version) - Number(b.version);
}

/**
 * The notes and the timeline, oldest first. The timeline holds no note text: a note's words appear only among the notes.
 */
export function WorkOrderHistory({ order }: { readonly order: WorkOrderDetail }) {
  const shop = useShop().data;
  const locale = shop?.locale ?? "en";
  const when = (instant: string) => (shop ? formatInstant(instant, shop.timeZone, locale) : instant);
  const notes = [...order.notes].sort(byVersion);
  const events = [...order.events].sort(byVersion);

  return (
    <section className="card" aria-labelledby="history-title">
      <h3 id="history-title">History</h3>
      <h4>Notes</h4>
      {notes.length === 0 && <p>No notes yet.</p>}
      {notes.length > 0 && (
        <ul className="review" aria-label="Notes">
          {notes.map((note) => (
            <li key={note.id}>
              <p>
                <span className="tag">{note.kind}</span> {note.authorEmail ?? "Unknown author"}, {when(note.createdAt)}
              </p>
              <p style={{ whiteSpace: "pre-wrap" }}>{note.body}</p>
            </li>
          ))}
        </ul>
      )}
      <h4>Timeline</h4>
      <ol aria-label="Timeline">
        {events.map((event) => (
          <li key={String(event.version)}>
            {describeEvent(event, locale)} {event.actorEmail ? `By ${event.actorEmail}, ` : ""}
            {when(event.occurredAt)}
          </li>
        ))}
      </ol>
    </section>
  );
}
