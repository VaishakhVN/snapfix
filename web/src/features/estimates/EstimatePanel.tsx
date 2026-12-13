import { useState } from "react";
import type { EditEstimateRequest, Estimate, EstimateLine, Service, WorkOrderDetail } from "../../api/client";
import { formatInstant } from "../../format";
import { formatMoney } from "../../money";
import { useSession } from "../auth/session";
import { useShop } from "../shop/shop";
import { useServices } from "../services/services";
import { Refusal } from "../workOrders/WorkOrderActions";
import {
  ESTIMATE_OPEN_REASON,
  estimateStatusLabel,
  openEstimate,
  useCancelApproval,
  useConfirmEstimate,
  useCounterDevices,
  useDiscardEstimate,
  useDraftEstimate,
  useEditEstimate,
  useEstimates,
  useStartApproval,
  useWithdrawEstimate,
} from "./estimates";

/** The statuses in which an estimate may be drafted, edited, confirmed, withdrawn or discarded (ADR 0026, section 9). */
const CHANGEABLE = ["Diagnosing", "InRepair"];

interface Context {
  readonly order: WorkOrderDetail;
  readonly locale: string;
  readonly timeZone: string;
  readonly isOwner: boolean;
}

/** The work order's estimates, with the staff actions the work order's status and the caller's role allow. */
export function EstimatePanel({ order }: { readonly order: WorkOrderDetail }) {
  const shop = useShop().data;
  const session = useSession().data;
  const context: Context = {
    order,
    locale: shop?.locale ?? "en-US",
    timeZone: shop?.timeZone ?? "UTC",
    isOwner: session?.roles.includes("Owner") ?? false,
  };
  const estimates = useEstimates(order.id);
  const items = estimates.data?.items ?? [];
  const open = openEstimate(items);
  const changeable = CHANGEABLE.includes(order.status);
  const draft = useDraftEstimate(order.id);

  return (
    <section className="card" aria-labelledby="estimates-title">
      <h3 id="estimates-title">Estimates</h3>
      {estimates.isPending && <p role="status">Loading the estimates…</p>}
      {estimates.isError && <p role="alert">The estimates could not be loaded. Reload the page to try again.</p>}
      {open?.status === "Draft" && order.status === "ReadyForCollection" && (
        <p className="advisory">{ESTIMATE_OPEN_REASON}</p>
      )}
      {estimates.data && items.length === 0 && <p>No estimate yet.</p>}
      {!changeable && items.length === 0 && (
        <p className="hint">An estimate is drafted while the device is being diagnosed or repaired.</p>
      )}
      {changeable && estimates.data && !open && (
        <button type="button" disabled={draft.isPending} onClick={() => draft.mutate({ expectedVersion: order.version })}>
          Draft an estimate
        </button>
      )}
      <Refusal error={draft.error} />
      {items.length > 0 && (
        <ul className="review" aria-label="Estimates">
          {items.map((estimate) => (
            <li key={estimate.id}>
              <EstimateCard estimate={estimate} context={context} />
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}

function EstimateCard({ estimate, context }: { readonly estimate: Estimate; readonly context: Context }) {
  const changeable = CHANGEABLE.includes(context.order.status);
  const editable = estimate.status === "Draft" && changeable;
  return (
    <>
      <h4>
        Estimate {estimate.number}: {estimateStatusLabel(estimate.status)}
      </h4>
      {editable ? <DraftEditor estimate={estimate} context={context} /> : <EstimateDetail estimate={estimate} context={context} />}
      {estimate.status === "Confirmed" && <ConfirmedActions estimate={estimate} context={context} />}
    </>
  );
}

/** A read-only view: the lines, and the totals once the estimate has them. */
function EstimateDetail({ estimate, context }: { readonly estimate: Estimate; readonly context: Context }) {
  const { locale, timeZone } = context;
  const currency = estimate.currency;
  const total = currency !== null && estimate.payableMin !== null && estimate.payableMax !== null;
  return (
    <>
      {estimate.lines.length > 0 && (
        <table aria-label={`Lines of estimate ${estimate.number}`}>
          <thead>
            <tr>
              <th scope="col">Line</th>
              <th scope="col">Quantity</th>
              <th scope="col">Each</th>
              <th scope="col">Total</th>
            </tr>
          </thead>
          <tbody>
            {estimate.lines.map((line) => (
              <tr key={line.position}>
                <td>{line.description}</td>
                <td>{line.quantity}</td>
                <td>{range(line.unitMin, line.unitMax, currency, locale)}</td>
                <td>{range(line.lineMin, line.lineMax, currency, locale)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
      {total && (
        <p>
          Total {range(estimate.payableMin, estimate.payableMax, currency, locale)}
          {estimate.taxLabel ? `, ${estimate.taxLabel}` : ""}
        </p>
      )}
      {estimate.chargeMode === "NoCharge" && (
        <p>No charge{estimate.noChargeReason ? `: ${estimate.noChargeReason}` : ""}</p>
      )}
      {estimate.validUntil && (
        <p>
          Valid until {formatInstant(estimate.validUntil, timeZone, locale)}
          {estimate.expired ? ". It has passed this date." : "."}
        </p>
      )}
    </>
  );
}

/** Money as the shop's locale shows it. A value the estimate does not have yet reads as not set. */
function money(amount: number | string, currency: string, locale: string): string {
  return formatMoney(Number(amount).toFixed(2), currency, locale);
}

function range(
  min: number | string | null,
  max: number | string | null,
  currency: string | null,
  locale: string,
): string {
  if (min === null || max === null || currency === null) return "Not set";
  return Number(min) === Number(max)
    ? money(min, currency, locale)
    : `${money(min, currency, locale)} to ${money(max, currency, locale)}`;
}

interface DraftLine {
  /** A labour line names a service, and copies its name and, when the service has one, its price (ADR 0026, section 6). */
  readonly kind: "Labour" | "Other";
  readonly serviceId: string | null;
  readonly description: string;
  readonly quantity: string;
  readonly unitMin: string;
  readonly unitMax: string;
}

/** A labour line for a service: its name, and its price when it has one. Staff enter the price of a service with none. */
function labourLine(service: Service): DraftLine {
  return {
    kind: "Labour",
    serviceId: service.id,
    description: service.name,
    quantity: "1",
    unitMin: service.priceMin ?? "",
    unitMax: service.priceMax ?? "",
  };
}

interface DraftState {
  readonly chargeMode: "Charge" | "NoCharge";
  readonly noChargeReason: string;
  readonly noChargeNote: string;
  readonly lines: readonly DraftLine[];
}

function draftFrom(estimate: Estimate): DraftState {
  return {
    chargeMode: estimate.chargeMode === "NoCharge" ? "NoCharge" : "Charge",
    noChargeReason: estimate.noChargeReason ?? "",
    noChargeNote: estimate.noChargeNote ?? "",
    lines: estimate.lines.map((line: EstimateLine) => ({
      kind: line.kind === "Labour" ? "Labour" : "Other",
      serviceId: line.serviceId ?? null,
      description: line.description,
      quantity: String(line.quantity),
      unitMin: line.unitMin === null ? "" : String(line.unitMin),
      unitMax: line.unitMax === null ? "" : String(line.unitMax),
    })),
  };
}

/** What is wrong with a line, in staff's words, or null. The server checks the amounts again and refuses what it cannot keep. */
function lineProblem(line: DraftLine): string | null {
  if (line.description.trim() === "") return "Each line needs a description.";
  const quantity = Number(line.quantity);
  if (!Number.isInteger(quantity) || quantity < 1) return "A quantity is a whole number of at least 1.";
  const min = Number(line.unitMin);
  const max = Number(line.unitMax);
  if (line.unitMin.trim() === "" || line.unitMax.trim() === "" || min < 0 || max < min) {
    return "Each line needs a lowest and a highest price, with the highest not below the lowest.";
  }
  return null;
}

function editRequest(order: WorkOrderDetail, estimate: Estimate, draft: DraftState): EditEstimateRequest {
  const noCharge = draft.chargeMode === "NoCharge";
  return {
    expectedVersion: order.version,
    estimateVersion: estimate.version,
    chargeMode: draft.chargeMode,
    noChargeReason: noCharge && draft.noChargeReason !== "" ? draft.noChargeReason : null,
    noChargeNote: noCharge && draft.noChargeNote.trim() !== "" ? draft.noChargeNote.trim() : null,
    lines: draft.lines.map((line) => ({
      kind: line.kind,
      serviceId: line.kind === "Labour" ? line.serviceId : null,
      description: line.description.trim(),
      quantity: Number(line.quantity),
      unitMin: Number(line.unitMin),
      unitMax: Number(line.unitMax),
    })),
  };
}

/** Fourteen days from today, in the browser's calendar: the default date an estimate is valid until. */
function defaultValidUntil(now: Date): string {
  const later = new Date(now.getFullYear(), now.getMonth(), now.getDate() + 14);
  const pad = (value: number) => String(value).padStart(2, "0");
  return `${later.getFullYear()}-${pad(later.getMonth() + 1)}-${pad(later.getDate())}`;
}

/** The end of a calendar day in the browser's zone, as an instant. */
const endOfDay = (date: string): string => new Date(`${date}T23:59:59`).toISOString();

/** A draft is edited here: its typed lines, and the labour lines a service picker adds (ADR 0026, section 6). */
function DraftEditor({ estimate, context }: { readonly estimate: Estimate; readonly context: Context }) {
  const { order } = context;
  const [draft, setDraft] = useState<DraftState>(() => draftFrom(estimate));
  const [validUntil, setValidUntil] = useState(() => defaultValidUntil(new Date()));
  const initial = JSON.stringify(draftFrom(estimate));
  const dirty = JSON.stringify(draft) !== initial;
  const problems = draft.lines.map(lineProblem);
  const invalid = problems.some((problem) => problem !== null) || draft.lines.length === 0;
  const save = useEditEstimate();
  const confirm = useConfirmEstimate();
  const discard = useDiscardEstimate();
  const services = useServices();
  const [serviceChoice, setServiceChoice] = useState("");
  const ids = { charge: `charge-${estimate.id}`, reason: `reason-${estimate.id}`, note: `note-${estimate.id}` };
  // A labour line's name is copied from its service, and so is its price when the service has one; the server copies them again.
  const copiedPrice = (line: DraftLine) =>
    line.kind === "Labour" && (services.data?.some((service) => service.id === line.serviceId && service.priceMin !== null) ?? false);

  const setLine = (index: number, change: Partial<DraftLine>) =>
    setDraft({ ...draft, lines: draft.lines.map((line, at) => (at === index ? { ...line, ...change } : line)) });

  return (
    <form
      onSubmit={(event) => {
        event.preventDefault();
        if (!invalid && dirty) save.mutate({ estimateId: estimate.id, request: editRequest(order, estimate, draft) });
      }}
    >
      <fieldset>
        <legend>Charge</legend>
        <label htmlFor={`${ids.charge}-charge`}>
          <input
            id={`${ids.charge}-charge`}
            type="radio"
            name={ids.charge}
            value="Charge"
            checked={draft.chargeMode === "Charge"}
            onChange={() => setDraft({ ...draft, chargeMode: "Charge" })}
          />{" "}
          Charge the customer
        </label>
        <label htmlFor={`${ids.charge}-nocharge`}>
          <input
            id={`${ids.charge}-nocharge`}
            type="radio"
            name={ids.charge}
            value="NoCharge"
            checked={draft.chargeMode === "NoCharge"}
            onChange={() => setDraft({ ...draft, chargeMode: "NoCharge" })}
          />{" "}
          No charge
        </label>
      </fieldset>
      {draft.chargeMode === "NoCharge" && (
        <>
          <label htmlFor={ids.reason}>Reason for no charge</label>
          <select id={ids.reason} value={draft.noChargeReason} onChange={(event) => setDraft({ ...draft, noChargeReason: event.target.value })}>
            <option value="">Choose a reason</option>
            <option value="Warranty">Warranty</option>
            <option value="Goodwill">Goodwill</option>
            <option value="Other">Other</option>
          </select>
          <label htmlFor={ids.note}>Note</label>
          <input id={ids.note} value={draft.noChargeNote} maxLength={500} onChange={(event) => setDraft({ ...draft, noChargeNote: event.target.value })} />
        </>
      )}
      {draft.lines.map((line, index) => (
        <div key={index} className="actions">
          <label>
            Line {index + 1} description
            <input
              aria-label={`Line ${index + 1} description`}
              value={line.description}
              maxLength={300}
              readOnly={line.kind === "Labour"}
              onChange={(event) => setLine(index, { description: event.target.value })}
            />
          </label>
          <label>
            Line {index + 1} quantity
            <input aria-label={`Line ${index + 1} quantity`} inputMode="numeric" value={line.quantity} onChange={(event) => setLine(index, { quantity: event.target.value })} />
          </label>
          <label>
            Line {index + 1} lowest price each
            <input
              aria-label={`Line ${index + 1} lowest price`}
              inputMode="decimal"
              value={line.unitMin}
              readOnly={copiedPrice(line)}
              onChange={(event) => setLine(index, { unitMin: event.target.value })}
            />
          </label>
          <label>
            Line {index + 1} highest price each
            <input
              aria-label={`Line ${index + 1} highest price`}
              inputMode="decimal"
              value={line.unitMax}
              readOnly={copiedPrice(line)}
              onChange={(event) => setLine(index, { unitMax: event.target.value })}
            />
          </label>
          <button type="button" className="secondary" onClick={() => setDraft({ ...draft, lines: draft.lines.filter((_, at) => at !== index) })}>
            Remove line {index + 1}
          </button>
          {problems[index] && <p className="hint">{problems[index]}</p>}
        </div>
      ))}
      <button
        type="button"
        className="secondary"
        onClick={() =>
          setDraft({
            ...draft,
            lines: [...draft.lines, { kind: "Other", serviceId: null, description: "", quantity: "1", unitMin: "", unitMax: "" }],
          })
        }
      >
        Add a line
      </button>
      <div className="actions">
        <label htmlFor={`service-${estimate.id}`}>Service for a labour line</label>
        <select id={`service-${estimate.id}`} value={serviceChoice} onChange={(event) => setServiceChoice(event.target.value)}>
          <option value="">Choose a service</option>
          {services.data?.map((service) => (
            <option key={service.id} value={service.id}>
              {service.name}
            </option>
          ))}
        </select>
        <button
          type="button"
          className="secondary"
          disabled={serviceChoice === ""}
          onClick={() => {
            const service = services.data?.find((candidate) => candidate.id === serviceChoice);
            if (service) setDraft({ ...draft, lines: [...draft.lines, labourLine(service)] });
            setServiceChoice("");
          }}
        >
          Add a labour line
        </button>
      </div>
      <div className="actions">
        <button type="submit" disabled={!dirty || invalid || save.isPending}>
          Save changes
        </button>
        <button
          type="button"
          disabled={dirty || invalid || confirm.isPending || validUntil === ""}
          onClick={() =>
            confirm.mutate({
              estimateId: estimate.id,
              request: { expectedVersion: order.version, estimateVersion: estimate.version, validUntil: endOfDay(validUntil) },
            })
          }
        >
          Confirm estimate
        </button>
        <button
          type="button"
          className="secondary"
          disabled={discard.isPending}
          onClick={() =>
            discard.mutate({ estimateId: estimate.id, request: { expectedVersion: order.version, estimateVersion: estimate.version } })
          }
        >
          Discard draft
        </button>
      </div>
      <label htmlFor={`valid-${estimate.id}`}>Valid until</label>
      <input id={`valid-${estimate.id}`} type="date" value={validUntil} onChange={(event) => setValidUntil(event.target.value)} />
      {dirty && <p className="hint">Save the changes before confirming the estimate.</p>}
      <Refusal error={save.error ?? confirm.error ?? discard.error} />
      {confirm.isSuccess && <p role="status">Estimate confirmed. The customer can now be asked to approve it.</p>}
    </form>
  );
}

function ConfirmedActions({ estimate, context }: { readonly estimate: Estimate; readonly context: Context }) {
  const { order } = context;
  const changeable = CHANGEABLE.includes(order.status);
  const withdraw = useWithdrawEstimate();
  const [reason, setReason] = useState("");
  const reasonId = `withdraw-reason-${estimate.id}`;
  return (
    <>
      {changeable && (
        <form
          onSubmit={(event) => {
            event.preventDefault();
            const trimmed = reason.trim();
            if (trimmed === "") return;
            withdraw.mutate({
              estimateId: estimate.id,
              request: { expectedVersion: order.version, estimateVersion: estimate.version, reason: trimmed },
            });
          }}
        >
          <label htmlFor={reasonId}>Reason for withdrawing</label>
          <input id={reasonId} value={reason} maxLength={200} onChange={(event) => setReason(event.target.value)} />
          <button type="submit" className="secondary" disabled={reason.trim() === "" || withdraw.isPending}>
            Withdraw estimate
          </button>
          <Refusal error={withdraw.error} />
        </form>
      )}
      {estimate.expired ? (
        <p className="advisory">This estimate has passed its valid-until date, so it cannot be approved.</p>
      ) : (
        <ApprovalControls estimate={estimate} context={context} />
      )}
    </>
  );
}

/**
 * Starts and cancels an approval on a counter device. Starting needs the counter device's account ID, which the server lists
 * to the owner only, so staff who are not the owner are told that rather than shown a control that cannot work.
 */
function ApprovalControls({ estimate, context }: { readonly estimate: Estimate; readonly context: Context }) {
  const { order, isOwner } = context;
  const devices = useCounterDevices(isOwner);
  const start = useStartApproval();
  const cancel = useCancelApproval();
  const [device, setDevice] = useState("");
  const selectId = `device-${estimate.id}`;

  return (
    <div>
      {isOwner ? (
        <form
          onSubmit={(event) => {
            event.preventDefault();
            if (device !== "") {
              start.mutate({
                estimateId: estimate.id,
                request: { expectedVersion: order.version, counterDeviceUserId: device },
              });
            }
          }}
        >
          <label htmlFor={selectId}>Counter device</label>
          <select id={selectId} value={device} onChange={(event) => setDevice(event.target.value)}>
            <option value="">Choose a counter device</option>
            {devices.data?.map((account) => (
              <option key={account.id} value={account.id}>
                {account.email}
              </option>
            ))}
          </select>
          <button type="submit" disabled={device === "" || start.isPending}>
            Start approval on the counter
          </button>
          <Refusal error={start.error} />
          {start.isSuccess && <p role="status">Approval started. The counter device shows this estimate to the customer.</p>}
        </form>
      ) : (
        <p className="hint">Only the owner starts an approval, because the counter devices are chosen from the owner's accounts.</p>
      )}
      {estimate.approvalSessionOpen && (
        <button
          type="button"
          className="secondary"
          disabled={cancel.isPending}
          onClick={() => cancel.mutate({ estimateId: estimate.id, request: { expectedVersion: order.version } })}
        >
          Cancel the approval
        </button>
      )}
      {/* Outside the condition: a cancel the server refuses, because the session closed first, stays visible. */}
      <Refusal error={cancel.error} />
    </div>
  );
}
