import { useEffect, useId, useRef, useState, type FormEvent } from "react";
import type { Shop } from "../../api/client";
import { exampleAmount, parseAmount } from "../../money";
import { newSubmissionId } from "../counter/counter";
import { Refusal } from "../workOrders/WorkOrderActions";
import { isUnanswered, useStockChange, type ChangeKind, type StockChange } from "./stock";
import { parseQuantity } from "./stockText";

const KINDS: Record<ChangeKind, { readonly label: string; readonly button: string; readonly done: string }> = {
  receipt: { label: "A delivery arrived", button: "Receive stock", done: "Received" },
  "count-up": { label: "I found more than recorded", button: "Save the count", done: "Counted up" },
  "count-down": { label: "I found fewer than recorded", button: "Save the count", done: "Counted down" },
  "write-off": { label: "Damaged, lost or thrown away", button: "Write off stock", done: "Written off" },
};

interface Props {
  readonly part: { readonly id: string; readonly sku: string; readonly name: string };
  /** What this person may choose from. With one kind there is nothing to choose. */
  readonly kinds: readonly [ChangeKind, ...ChangeKind[]];
  readonly shop: Shop;
  readonly onSaved: (message: string) => void;
  /** Also puts the cursor in the form, because pressing a button opened it. */
  readonly onClose?: () => void;
}

/**
 * One entry for the shelf. The form keeps one ID for its whole life. When no answer comes, nobody knows whether the entry was
 * saved, so its fields are locked and it can only be sent again as it was, which the server records once (ADR 0027, C1).
 */
export function StockChangeForm({ part, kinds, shop, onSaved, onClose }: Props) {
  const ids = useId();
  const first = useRef<HTMLInputElement>(null);
  const change = useStockChange();
  const [submissionId] = useState(newSubmissionId);
  const [chosen, setChosen] = useState<ChangeKind>(kinds[0]);
  const [quantity, setQuantity] = useState("");
  const [unitCost, setUnitCost] = useState("");
  const [reason, setReason] = useState("");
  const [errors, setErrors] = useState<Partial<Record<"quantity" | "unitCost" | "reason", string>>>({});
  const [unanswered, setUnanswered] = useState(false);
  const isOpened = onClose !== undefined;
  // What was sent stays as it is until it is answered, even when the part no longer offers that choice.
  const isLocked = change.isPending || unanswered;
  const kind = isLocked || kinds.includes(chosen) ? chosen : kinds[0];

  useEffect(() => {
    if (isOpened) first.current?.focus();
  }, [isOpened]);

  const hasCost = kind === "receipt" || kind === "count-up";

  /** The entry, or null after showing what is wrong with it. */
  function read(): StockChange | null {
    const units = parseQuantity(quantity);
    const cost = hasCost ? parseAmount(unitCost, shop.locale, shop.currency) : null;
    const why = reason.trim();
    const found = {
      ...(units === null ? { quantity: "Enter a whole number from 1 to 1,000,000." } : {}),
      ...(cost && "error" in cost ? { unitCost: cost.error } : {}),
      ...(kind !== "receipt" && why === "" ? { reason: "Say why, in a few words." } : {}),
    };
    setErrors(found);
    if (units === null || Object.keys(found).length > 0) return null;

    const entry = { partId: part.id, submissionId, quantity: units };
    if (kind === "count-down" || kind === "write-off") return { ...entry, kind, reason: why };
    if (!cost || "error" in cost) return null;
    const amount = Number(cost.amount);
    return kind === "receipt" ? { ...entry, kind, unitCost: amount } : { ...entry, kind, unitCost: amount, reason: why };
  }

  function submit(event: FormEvent) {
    event.preventDefault();
    const entry = read();
    if (!entry || change.isPending) return;
    change.mutate(entry, {
      onSuccess: (level) =>
        onSaved(`${KINDS[kind].done}: ${entry.quantity} × ${part.name} (${part.sku}). On hand now: ${level.onHand}.`),
      onError: (error) => setUnanswered((was) => isUnanswered(error, was)),
    });
  }

  const field = (name: "quantity" | "unitCost" | "reason") => ({
    id: `${ids}-${name}`,
    "aria-invalid": errors[name] !== undefined,
    "aria-describedby": errors[name] ? `${ids}-${name}-error` : undefined,
  });
  const problem = (name: "quantity" | "unitCost" | "reason") =>
    errors[name] && (
      <p id={`${ids}-${name}-error`} className="field-error">
        {errors[name]}
      </p>
    );

  return (
    <form className="stack" aria-label={`Change the stock of ${part.name} (${part.sku})`} onSubmit={submit} noValidate>
      <fieldset className="stack" disabled={isLocked}>
        {kinds.length > 1 && (
          <>
            <label htmlFor={`${ids}-kind`}>What happened</label>
            <select
              id={`${ids}-kind`}
              value={kind}
              onChange={(event) => {
                setChosen(event.target.value as ChangeKind);
                setErrors({});
              }}
            >
              {(kinds.includes(kind) ? kinds : [kind, ...kinds]).map((option) => (
                <option key={option} value={option}>
                  {KINDS[option].label}
                </option>
              ))}
            </select>
          </>
        )}
        <label htmlFor={`${ids}-quantity`}>Quantity</label>
        <input
          {...field("quantity")}
          ref={first}
          inputMode="numeric"
          autoComplete="off"
          value={quantity}
          onChange={(event) => setQuantity(event.target.value)}
        />
        {problem("quantity")}
        {hasCost && (
          <>
            <label htmlFor={`${ids}-unitCost`}>Cost of one unit ({shop.currency})</label>
            <input
              {...field("unitCost")}
              inputMode="decimal"
              autoComplete="off"
              placeholder={exampleAmount(shop.currency, shop.locale)}
              value={unitCost}
              onChange={(event) => setUnitCost(event.target.value)}
            />
            {problem("unitCost")}
          </>
        )}
        {kind !== "receipt" && (
          <>
            <label htmlFor={`${ids}-reason`}>Reason</label>
            <input
              {...field("reason")}
              maxLength={200}
              autoComplete="off"
              value={reason}
              onChange={(event) => setReason(event.target.value)}
            />
            {problem("reason")}
          </>
        )}
      </fieldset>
      {unanswered && !change.isPending ? (
        <p role="alert" className="form-error">
          No answer came back, so this entry may or may not have been saved. Send it again: SnapFix counts it only once. If you
          leave this form instead, check the stock on hand before you enter it again.
        </p>
      ) : (
        <Refusal error={change.isPending ? null : change.error} />
      )}
      <div className="actions">
        <button type="submit" disabled={change.isPending}>
          {change.isPending ? "Saving…" : unanswered ? "Send again" : KINDS[kind].button}
        </button>
        {onClose && (
          <button type="button" className="secondary" disabled={change.isPending} onClick={onClose}>
            {unanswered ? "Close without sending" : "Cancel"}
          </button>
        )}
      </div>
    </form>
  );
}
