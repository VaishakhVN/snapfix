import { Link, useParams } from "react-router";
import { PageLayout } from "../../app/PageLayout";
import { ApiError } from "../../api/client";
import { formatInstant } from "../../format";
import { photoPath } from "../inbox/inbox";
import { useShop } from "../shop/shop";
import { EstimatePanel } from "../estimates/EstimatePanel";
import { WorkOrderActions } from "./WorkOrderActions";
import { WorkOrderHistory } from "./WorkOrderHistory";
import { outcomeLabel, statusLabel } from "./workOrderText";
import { describeWhen, useWorkOrder } from "./workOrders";

/** One work order: what it is, what has been done and what comes next, then the photos it links. */
export function WorkOrderPage() {
  const { id = "" } = useParams();
  const shop = useShop().data;
  const locale = shop?.locale ?? "en";
  const query = useWorkOrder(id);
  const order = query.data;
  const missing = query.error instanceof ApiError && query.error.status === 404;
  const when = (instant: string) => (shop ? formatInstant(instant, shop.timeZone, locale) : instant);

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
        <>
          <section className="card" aria-labelledby="work-order-title">
            <h2 id="work-order-title">{order.customerAddress}</h2>
            {order.isOptedOut && <p className="advisory">This customer has opted out of messages.</p>}
            <dl>
              <dt>Status</dt>
              <dd>{statusLabel(order.status)}</dd>
              <dt>Technician</dt>
              <dd>{order.technician?.email ?? "Not assigned"}</dd>
              <dt>Starts</dt>
              <dd>{describeWhen(order.startsAt, locale)}</dd>
              <dt>Ends</dt>
              <dd>{describeWhen(order.endsAt, locale)}</dd>
              <dt>Checked in</dt>
              <dd>
                {when(order.checkedInAt)}
                {order.checkedInBy ? `, by ${order.checkedInBy}` : ""}
              </dd>
              <dt>Device</dt>
              <dd>{order.device ?? "Not recorded"}</dd>
              <dt>Symptoms</dt>
              <dd>{order.symptoms ?? "Not recorded"}</dd>
              {order.outcome && (
                <>
                  <dt>Outcome</dt>
                  <dd>{outcomeLabel(order.outcome)}</dd>
                </>
              )}
              {order.collectedBy && (
                <>
                  <dt>Collected by</dt>
                  <dd>
                    {order.collectedBy}
                    {order.collectedAt ? `, ${when(order.collectedAt)}` : ""}
                  </dd>
                </>
              )}
            </dl>
            <p>
              <Link to={`/inbox/${order.conversationId}`}>Open the conversation</Link>
            </p>
          </section>

          <WorkOrderActions order={order} />
          <EstimatePanel order={order} />
          <WorkOrderHistory order={order} />

          <section className="card" aria-labelledby="photos-title">
            <h3 id="photos-title">Photos</h3>
            <p className="hint">
              Every photo in this conversation when the work order was checked in. Staff did not review each photo
              individually.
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
        </>
      )}
    </PageLayout>
  );
}
