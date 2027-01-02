import { useState } from "react";
import { Link, useParams } from "react-router";
import { PageLayout } from "../../app/PageLayout";
import type { Part, Shop, StockMovement } from "../../api/client";
import { formatInstant } from "../../format";
import { useIsOwner } from "../auth/session";
import { useShop } from "../shop/shop";
import { Refusal } from "../workOrders/WorkOrderActions";
import { EditPartForm } from "./PartForms";
import { StockChangeForm } from "./StockChangeForm";
import { useArchivePart, useMovements, usePart, useStock } from "./stock";
import { amountText, movementActor, movementLabel } from "./stockText";

/** The server sends at most this many movements of a part. */
const NEWEST_MOVEMENTS = 200;

/**
 * One part for its owner (ADR 0027): what it cost, what changed it, and the corrections only an owner makes. Nothing is requested for
 * anyone else, whom the server would refuse.
 */
export function PartPage() {
  const { id = "" } = useParams();
  const isOwner = useIsOwner();
  return (
    <PageLayout>
      <div className="stock-page">
        <p>
          <Link to="/stock">All stock</Link>
        </p>
        {isOwner ? <PartView key={id} id={id} /> : <p className="hint">Only the shop owner can open a part.</p>}
      </div>
    </PageLayout>
  );
}

function PartView({ id }: { readonly id: string }) {
  const shop = useShop();
  const part = usePart(id);

  if (part.data === null) return <p role="alert">This part does not exist.</p>;
  if (part.data && shop.data) return <PartSections part={part.data} shop={shop.data} />;
  if (part.isError || shop.isError) {
    return <p role="alert">The part could not be loaded. Reload the page to try again.</p>;
  }
  return <p role="status">Loading the part…</p>;
}

function PartSections({ part, shop }: { readonly part: Part; readonly shop: Shop }) {
  return (
    <>
      <section className="card" aria-labelledby="part-title">
        <h1 id="part-title">{part.name}</h1>
        <p>
          SKU {part.sku} {part.archived && <span className="tag">Archived</span>}
        </p>
        <Figures part={part} shop={shop} />
      </section>
      <ChangeSection part={part} shop={shop} />
      <section className="card" aria-labelledby="details-title">
        <h2 id="details-title">Details</h2>
        <EditPartForm part={part} />
      </section>
      <ArchiveSection part={part} />
      <History part={part} shop={shop} />
    </>
  );
}

function Figures({ part, shop }: { readonly part: Part; readonly shop: Shop }) {
  const stock = useStock(true);
  const row = stock.data?.find((candidate) => candidate.partId === part.id);
  if (part.archived) return <p className="hint">The stock list leaves out archived parts. The history below shows what is left.</p>;
  if (!row) return stock.isError ? <p role="alert">The stock could not be loaded.</p> : null;
  return (
    <dl className="settings">
      <dt>On hand</dt>
      <dd>{row.onHand}</dd>
      <dt>Reserved</dt>
      <dd>{row.reserved}</dd>
      <dt>Available</dt>
      <dd>
        {row.available} {row.low && <span className="tag">Low</span>}
      </dd>
      <dt>Average cost</dt>
      <dd>{amountText(row.averageCost ?? 0, shop.currency, shop.locale)}</dd>
      <dt>Value</dt>
      <dd>{amountText(row.value ?? 0, shop.currency, shop.locale)}</dd>
    </dl>
  );
}

function ChangeSection({ part, shop }: { readonly part: Part; readonly shop: Shop }) {
  // Only a saved entry starts a new form, and with it a new one-time ID. Archiving must not: an unanswered entry would be lost.
  const [saved, setSaved] = useState<{ readonly count: number; readonly message: string | null }>({ count: 0, message: null });
  return (
    <section className="card" aria-labelledby="change-title">
      <h2 id="change-title">Change the stock</h2>
      {part.archived && <p className="hint">An archived part takes no delivery. Restore it first.</p>}
      {saved.message && <p role="status">{saved.message}</p>}
      <StockChangeForm
        key={saved.count}
        part={part}
        kinds={part.archived ? ["count-down", "count-up", "write-off"] : ["receipt", "count-down", "count-up", "write-off"]}
        shop={shop}
        onSaved={(message) => setSaved({ count: saved.count + 1, message })}
      />
    </section>
  );
}

function ArchiveSection({ part }: { readonly part: Part }) {
  const archive = useArchivePart(part.id);
  const [isAsking, setIsAsking] = useState(false);

  return (
    <section className="card" aria-labelledby="archive-title">
      <h2 id="archive-title">{part.archived ? "Restore this part" : "Archive this part"}</h2>
      <p className="hint">
        {part.archived
          ? "Restoring it lets it take deliveries again and be added to estimates."
          : "For a part the shop no longer buys. It can be restored at any time."}
      </p>
      {part.archived && (
        <button type="button" disabled={archive.isPending} onClick={() => archive.mutate(false)}>
          Restore part
        </button>
      )}
      {!part.archived && !isAsking && (
        <button type="button" className="secondary" onClick={() => setIsAsking(true)}>
          Archive part
        </button>
      )}
      {!part.archived && isAsking && (
        <div role="alertdialog" aria-labelledby="ask-title" aria-describedby="ask-what" className="notice">
          <h3 id="ask-title">Archive {part.name}?</h3>
          <p id="ask-what">
            It takes no new deliveries and cannot be added to an estimate. Its stock, its reservations and its history stay. A
            repair that waits for it stays blocked until you restore the part or waive what is missing.
          </p>
          <div className="actions">
            <button
              type="button"
              disabled={archive.isPending}
              onClick={() => archive.mutate(true, { onSuccess: () => setIsAsking(false) })}
            >
              Archive it
            </button>
            <button type="button" className="secondary" disabled={archive.isPending} onClick={() => setIsAsking(false)}>
              Keep it
            </button>
          </div>
        </div>
      )}
      <Refusal error={archive.error} />
    </section>
  );
}

function History({ part, shop }: { readonly part: Part; readonly shop: Shop }) {
  const movements = useMovements(part.id);
  const money = (amount: StockMovement["unitCost"]) =>
    amount === null ? "–" : amountText(amount, shop.currency, shop.locale);

  return (
    <section className="card" aria-labelledby="history-title">
      <h2 id="history-title">History</h2>
      {movements.isPending && <p role="status">Loading the history…</p>}
      {movements.isError && !movements.data && <p role="alert">The history could not be loaded.</p>}
      {movements.data?.length === 0 && <p>Nothing has happened to this part yet.</p>}
      {movements.data && movements.data.length > 0 && (
        <div className="table-scroll">
          <table className="stock-table" aria-label="History">
            <thead>
              <tr>
                <th scope="col">When</th>
                <th scope="col">What</th>
                <th scope="col">Units</th>
                <th scope="col">Unit cost</th>
                <th scope="col">Value change</th>
                <th scope="col">On hand after</th>
                <th scope="col">Who and why</th>
              </tr>
            </thead>
            <tbody>
              {movements.data.map((movement) => (
                <tr key={movement.id}>
                  <td>{formatInstant(movement.occurredAt, shop.timeZone, shop.locale)}</td>
                  <td>
                    {movementLabel(movement.kind)}
                    {movement.workOrderId && (
                      <>
                        {" "}
                        for a <Link to={`/work-orders/${movement.workOrderId}`}>work order</Link>
                      </>
                    )}
                  </td>
                  <td>{movement.quantity}</td>
                  <td>{money(movement.unitCost)}</td>
                  <td>{money(movement.valueDelta)}</td>
                  <td>{movement.onHandAfter}</td>
                  <td>
                    {movementActor(movement)}
                    {movement.reason && <div className="hint">{movement.reason}</div>}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {movements.data && movements.data.length >= NEWEST_MOVEMENTS && (
        <p className="hint">Only the newest {NEWEST_MOVEMENTS} are shown.</p>
      )}
    </section>
  );
}
