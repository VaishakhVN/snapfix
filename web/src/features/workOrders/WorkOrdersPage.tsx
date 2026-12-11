import { Link } from "react-router";
import { PageLayout } from "../../app/PageLayout";
import { formatInstant } from "../../format";
import { PollNotice } from "../inbox/PollNotice";
import { useShop } from "../shop/shop";
import { describeWhen, useWorkOrders } from "./workOrders";

/** The work orders that check-in made, newest check-in first. */
export function WorkOrdersPage() {
  const shop = useShop().data;
  const locale = shop?.locale ?? "en";
  const query = useWorkOrders();

  return (
    <PageLayout>
      <h1>Work orders</h1>
      {query.isPending && <p role="status">Loading work orders…</p>}
      {query.error && (
        <PollNotice error={query.error} hasData={query.data !== undefined} retry={() => void query.refetch()} />
      )}
      {query.data?.items.length === 0 && <p>No work orders yet. Staff make one by checking in an appointment.</p>}
      {query.data && query.data.items.length > 0 && (
        <ul className="review" aria-label="Work orders">
          {query.data.items.map((order) => (
            <li key={order.id}>
              <p>
                <Link to={`/work-orders/${order.id}`}>{order.customerAddress}</Link>
              </p>
              <p>
                {describeWhen(order.startsAt, locale)}
                <br />
                Checked in {shop ? formatInstant(order.checkedInAt, shop.timeZone, locale) : order.checkedInAt}
              </p>
              <p>
                <span className="tag">{order.status}</span>
              </p>
            </li>
          ))}
        </ul>
      )}
      {query.data?.hasMore && <p className="hint">There are more work orders than can be shown here.</p>}
    </PageLayout>
  );
}
