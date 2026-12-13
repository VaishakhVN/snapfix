import { Link, useSearchParams } from "react-router";
import { PageLayout } from "../../app/PageLayout";
import { formatInstant } from "../../format";
import { PollNotice } from "../inbox/PollNotice";
import { useShop } from "../shop/shop";
import { statusLabel } from "./workOrderText";
import {
  describeWhen,
  filterFromParams,
  paramsFromFilter,
  technicianFromParam,
  technicianParam,
  useTechnicians,
  useWorkOrders,
  WORK_ORDER_STATUSES,
  type WorkOrderFilter,
  type WorkOrderStatus,
} from "./workOrders";

/** The statuses after one is ticked or unticked, kept in lifecycle order. */
function toggleStatus(current: readonly WorkOrderStatus[], status: WorkOrderStatus): WorkOrderStatus[] {
  return WORK_ORDER_STATUSES.filter((known) => (known === status ? !current.includes(known) : current.includes(known)));
}

/** The work orders, filtered by status and by technician. The filters live in the address, so going back keeps them. */
export function WorkOrdersPage() {
  const shop = useShop().data;
  const locale = shop?.locale ?? "en";
  const [params, setParams] = useSearchParams();
  const filter = filterFromParams(params);
  const query = useWorkOrders(filter);
  const technicians = useTechnicians();
  const isDefault = filter.statuses.length === 0 && filter.technician === "anyone" && !filter.awaitingApproval;

  const choose = (next: WorkOrderFilter) => setParams(paramsFromFilter(next));

  return (
    <PageLayout>
      <h1>Work orders</h1>
      <section className="card" aria-label="Filters">
        <fieldset>
          <legend>Status</legend>
          {WORK_ORDER_STATUSES.map((status) => (
            <label key={status} className="inline">
              <input
                type="checkbox"
                checked={filter.statuses.includes(status)}
                onChange={() => choose({ ...filter, statuses: toggleStatus(filter.statuses, status) })}
              />{" "}
              {statusLabel(status)}
            </label>
          ))}
          <p className="hint">Leave every status unticked to see them all.</p>
        </fieldset>
        <label htmlFor="technician-filter">Technician</label>
        <select
          id="technician-filter"
          value={technicianParam(filter.technician)}
          onChange={(event) => choose({ ...filter, technician: technicianFromParam(event.target.value) })}
        >
          <option value="anyone">Anyone</option>
          <option value="assignedToMe">Assigned to me</option>
          <option value="unassigned">Unassigned</option>
          {technicians.data?.items.map((technician) => (
            <option key={technician.id} value={technician.id}>
              {technician.email}
            </option>
          ))}
        </select>
        <label className="inline">
          <input
            type="checkbox"
            checked={filter.awaitingApproval}
            onChange={() => choose({ ...filter, awaitingApproval: !filter.awaitingApproval })}
          />{" "}
          Waiting for the customer to approve
        </label>
      </section>

      {query.isPending && <p role="status">Loading work orders…</p>}
      {query.error && (
        <PollNotice error={query.error} hasData={query.data !== undefined} retry={() => void query.refetch()} />
      )}
      {query.data?.items.length === 0 && (
        <p>
          {isDefault
            ? "No work orders yet. Staff make one by checking in an appointment."
            : "No work orders match these filters."}
        </p>
      )}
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
                <span className="tag">{statusLabel(order.status)}</span>{" "}
                <span className="hint">{order.technician?.email ?? "Unassigned"}</span>
              </p>
            </li>
          ))}
        </ul>
      )}
      {query.data?.hasMore && (
        <p className="hint">There are more work orders than can be shown here. Narrow the filters to see the rest.</p>
      )}
    </PageLayout>
  );
}
