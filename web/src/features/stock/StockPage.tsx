import { useState } from "react";
import { Link } from "react-router";
import { PageLayout } from "../../app/PageLayout";
import type { Shop } from "../../api/client";
import { useIsOwner } from "../auth/session";
import { useShop } from "../shop/shop";
import { Refusal } from "../workOrders/WorkOrderActions";
import { AddPartForm } from "./PartForms";
import { StockChangeForm } from "./StockChangeForm";
import { useArchivedParts, useStock, useStockCheck, type StockRow } from "./stock";
import { amountText, matching } from "./stockText";

/** A shop may have 2,000 parts. The list shows this many at a time, and the search finds the rest. */
const SHOWN_AT_ONCE = 100;

/**
 * The shop's parts and what is on the shelf (ADR 0027). Staff see quantities and receive deliveries. An owner also sees costs, adds
 * parts and opens a part. What is shown decides nothing: the server refuses what a person may not do, and never sends staff a cost.
 */
export function StockPage() {
  const isOwner = useIsOwner();
  const shop = useShop();
  const stock = useStock(isOwner);

  return (
    <PageLayout>
      <div className="stock-page">
        {(stock.isPending || shop.isPending) && <p role="status">Loading the stock…</p>}
        {((stock.isError && !stock.data) || (shop.isError && !shop.data)) && (
          <p role="alert">The stock could not be loaded. Reload the page to try again.</p>
        )}
        {stock.data && shop.data && (
          <section className="card" aria-labelledby="stock-title">
            <h1 id="stock-title">Stock</h1>
            {stock.isError && <p role="alert">The stock could not be refreshed, so these figures may be old.</p>}
            <StockList rows={stock.data} isOwner={isOwner} shop={shop.data} />
          </section>
        )}
        {isOwner && <ArchivedParts />}
        {isOwner && <StockCheckSection />}
      </div>
    </PageLayout>
  );
}

/** One thing at a time, so that opening another form never throws away an entry whose answer did not come. */
type Task =
  | { readonly kind: "none"; readonly message: string | null }
  | { readonly kind: "receive"; readonly row: StockRow }
  | { readonly kind: "add" };

interface StockListProps {
  readonly rows: readonly StockRow[];
  readonly isOwner: boolean;
  readonly shop: Shop;
}

function StockList({ rows, isOwner, shop }: StockListProps) {
  const [task, setTask] = useState<Task>({ kind: "none", message: null });
  const [search, setSearch] = useState("");
  const [onlyLow, setOnlyLow] = useState(false);
  const low = rows.filter((row) => row.low).length;
  const found = matching(rows, search).filter((row) => !onlyLow || row.low);
  const isIdle = task.kind === "none";
  const finish = (message: string | null) => setTask({ kind: "none", message });

  return (
    <>
      <p className="hint">
        Available is what is on hand and not reserved for an approved repair.
        {!isOwner && " Only the shop owner can add parts, correct counts or see costs."}
      </p>
      {task.kind === "none" && task.message && <p role="status">{task.message}</p>}
      {isIdle && isOwner && (
        <div className="actions">
          <button type="button" onClick={() => setTask({ kind: "add" })}>
            Add a part
          </button>
        </div>
      )}
      {task.kind === "add" && (
        <section className="notice neutral" aria-labelledby="add-title">
          <h2 id="add-title">Add a part</h2>
          <AddPartForm
            onAdded={(part) => finish(`Added ${part.name} (${part.sku}). Receive its first delivery from the list.`)}
            onClose={() => finish(null)}
          />
        </section>
      )}
      {task.kind === "receive" && (
        <section className="notice neutral" aria-labelledby="receive-title">
          <h2 id="receive-title">
            Receive a delivery: {task.row.name} ({task.row.sku})
          </h2>
          <StockChangeForm
            part={{ id: task.row.partId, sku: task.row.sku, name: task.row.name }}
            kinds={["receipt"]}
            shop={shop}
            onSaved={finish}
            onClose={() => finish(null)}
          />
        </section>
      )}

      <div className="stack stock-search">
        <label htmlFor="stock-search">Find a part by SKU or name</label>
        <input
          id="stock-search"
          type="search"
          autoComplete="off"
          value={search}
          onChange={(event) => setSearch(event.target.value)}
        />
        <label className="check">
          <input type="checkbox" checked={onlyLow} onChange={(event) => setOnlyLow(event.target.checked)} /> Only low stock (
          {low})
        </label>
      </div>

      {rows.length === 0 && <p>{isOwner ? "No parts yet. Add the first one." : "No parts yet. The shop owner adds them."}</p>}
      {rows.length > 0 && found.length === 0 && <p>No part matches.</p>}
      {found.length > 0 && (
        <div className="table-scroll">
          <table className="stock-table" aria-label="Stock">
            <thead>
              <tr>
                <th scope="col">Part</th>
                <th scope="col">On hand</th>
                <th scope="col">Reserved</th>
                <th scope="col">Available</th>
                <th scope="col">Low at</th>
                {isOwner && <th scope="col">Average cost</th>}
                {isOwner && <th scope="col">Value</th>}
                <th scope="col" className="stock-action">
                  Delivery
                </th>
              </tr>
            </thead>
            <tbody>
              {found.slice(0, SHOWN_AT_ONCE).map((row) => (
                <tr key={row.partId}>
                  <th scope="row">
                    {isOwner ? <Link to={`/stock/${row.partId}`}>{row.name}</Link> : row.name}
                    <div className="hint">
                      {row.sku} {row.low && <span className="tag">Low</span>}
                    </div>
                  </th>
                  <td>{row.onHand}</td>
                  <td>{row.reserved}</td>
                  <td>{row.available}</td>
                  <td>{row.reorderLevel ?? "–"}</td>
                  {isOwner && <td>{amountText(row.averageCost ?? 0, shop.currency, shop.locale)}</td>}
                  {isOwner && <td>{amountText(row.value ?? 0, shop.currency, shop.locale)}</td>}
                  <td className="stock-action">
                    <button
                      type="button"
                      className="secondary"
                      disabled={!isIdle}
                      aria-label={`Receive ${row.name} (${row.sku})`}
                      onClick={() => setTask({ kind: "receive", row })}
                    >
                      Receive
                    </button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {found.length > SHOWN_AT_ONCE && (
        <p className="hint">
          Showing the first {SHOWN_AT_ONCE} of {found.length} parts. Search to find the others.
        </p>
      )}
    </>
  );
}

/** Archived parts keep their stock and history, but are in no list that staff work from. */
function ArchivedParts() {
  const [isShown, setIsShown] = useState(false);
  const parts = useArchivedParts(isShown);

  return (
    <section className="card" aria-labelledby="archived-title">
      <h2 id="archived-title">Archived parts</h2>
      {!isShown && (
        <button type="button" className="secondary" onClick={() => setIsShown(true)}>
          Show archived parts
        </button>
      )}
      {isShown && parts.isPending && <p role="status">Loading the archived parts…</p>}
      {isShown && parts.isError && !parts.data && <p role="alert">The archived parts could not be loaded.</p>}
      {isShown && parts.data?.length === 0 && <p>No archived parts.</p>}
      {isShown && parts.data && parts.data.length > 0 && (
        <ul aria-label="Archived parts">
          {parts.data.map((part) => (
            <li key={part.id}>
              <Link to={`/stock/${part.id}`}>
                {part.name} ({part.sku})
              </Link>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}

/** Compares every figure with the history that explains it (ADR 0027, R9). It changes nothing. */
function StockCheckSection() {
  const check = useStockCheck();
  return (
    <section className="card" aria-labelledby="check-title">
      <h2 id="check-title">Check the records</h2>
      <p className="hint">Compares every stock figure with its history. It changes nothing.</p>
      <button type="button" className="secondary" disabled={check.isPending} onClick={() => check.mutate()}>
        {check.isPending ? "Checking…" : "Check the records"}
      </button>
      <Refusal error={check.error} />
      {check.data?.balanced && <p role="status">Every figure agrees with its history.</p>}
      {check.data && !check.data.balanced && (
        <div role="alert" className="notice">
          <p>
            These figures do not agree with their history. Do not correct them with a count: keep this list, and have the cause
            looked at first.
          </p>
          <ul>
            {check.data.findings.map((finding) => (
              <li key={`${finding.partId}/${finding.workOrderId ?? ""}/${finding.problem}`}>
                {finding.sku}: {finding.problem}
                {finding.workOrderId && (
                  <>
                    {" "}
                    (<Link to={`/work-orders/${finding.workOrderId}`}>work order</Link>)
                  </>
                )}
              </li>
            ))}
          </ul>
        </div>
      )}
    </section>
  );
}
