import { Link, useParams } from "react-router";
import { PageLayout } from "../../app/PageLayout";
import { ApiError } from "../../api/client";
import { formatInstant } from "../../format";
import { photoPath } from "../inbox/inbox";
import { useShop } from "../shop/shop";
import { describeWhen, useWorkOrder } from "./workOrders";

/** One work order: who and when, the review made at check-in, and the photos it links. */
export function WorkOrderPage() {
  const { id = "" } = useParams();
  const shop = useShop().data;
  const locale = shop?.locale ?? "en";
  const query = useWorkOrder(id);
  const order = query.data;
  const missing = query.error instanceof ApiError && query.error.status === 404;

  return (
    <PageLayout>
      <h1>Work order</h1>
      <p>
        <Link to="/work-orders">All work orders</Link>
      </p>
      {query.isPending && <p role="status">Loading the work order…</p>}
      {missing && <p role="alert">This work order does not exist.</p>}
      {query.error && !missing && (
        <p role="alert">The work order could not be loaded. Reload the page to try again.</p>
      )}
      {order && (
        <section className="card" aria-labelledby="work-order-title">
          <h2 id="work-order-title">{order.customerAddress}</h2>
          {order.isOptedOut && <p className="advisory">This customer has opted out of messages.</p>}
          <dl>
            <dt>Starts</dt>
            <dd>{describeWhen(order.startsAt, locale)}</dd>
            <dt>Ends</dt>
            <dd>{describeWhen(order.endsAt, locale)}</dd>
            <dt>Checked in</dt>
            <dd>
              {shop ? formatInstant(order.checkedInAt, shop.timeZone, locale) : order.checkedInAt}
              {order.checkedInBy ? `, by ${order.checkedInBy}` : ""}
            </dd>
            <dt>Status</dt>
            <dd>{order.status}</dd>
            <dt>Device</dt>
            <dd>{order.device ?? "Not recorded"}</dd>
            <dt>Symptoms</dt>
            <dd>{order.symptoms ?? "Not recorded"}</dd>
          </dl>
          <p>
            <Link to={`/inbox/${order.conversationId}`}>Open the conversation</Link>
          </p>
          <h3>Photos</h3>
          <p className="hint">
            Every photo in this conversation when the work order was checked in. Staff did not review each photo individually.
          </p>
          {order.photos.length === 0 && <p>No photos.</p>}
          {order.photos.length > 0 && (
            <ul aria-label="Photos">
              {order.photos.map((photo, index) => (
                <li key={photo.id}>
                  <img
                    src={photoPath(order.conversationId, photo.id)}
                    alt={`Photo ${index + 1}`}
                    width={photo.width}
                    height={photo.height}
                    style={{ maxWidth: "100%", height: "auto" }}
                  />
                </li>
              ))}
            </ul>
          )}
        </section>
      )}
    </PageLayout>
  );
}
