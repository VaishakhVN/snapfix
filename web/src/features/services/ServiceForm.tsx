import type { FormEvent, ReactNode } from "react";
import { exampleAmount } from "../../money";
import {
  decimalsHint,
  describeDraftPrice,
  draftPrice,
  hasAmount,
  PRICE_LABELS,
  type PriceContext,
  type PriceKind,
  type ServiceDraft,
  type ServiceErrors,
} from "./serviceDraft";

interface ServiceFormProps {
  title: string;
  submitLabel: string;
  draft: ServiceDraft;
  context: PriceContext;
  errors: ServiceErrors;
  advisory: string | null;
  isSaving: boolean;
  canSave: boolean;
  onChange: (draft: ServiceDraft) => void;
  onSubmit: () => void;
  onCancel: () => void;
  children?: ReactNode;
}

const KINDS: readonly { kind: PriceKind; hint: string }[] = [
  { kind: "on-request", hint: "No price is shown. Staff quote it." },
  { kind: "free", hint: "The customer pays nothing." },
  { kind: "fixed", hint: "One exact price." },
  { kind: "range", hint: "A lowest and a highest price." },
];

/** Only one of these is on the page at a time, so its ids are fixed. */
export function ServiceForm(props: ServiceFormProps) {
  const { draft, context, errors, onChange } = props;
  const set = (values: Partial<ServiceDraft>) => onChange({ ...draft, ...values });
  const price = draftPrice(draft, context);

  function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    props.onSubmit();
  }

  function textField(name: Exclude<keyof ServiceDraft, "priceKind">, label: string, mode: "text" | "numeric" | "decimal", hint?: string) {
    const id = `service-${name}`;
    const error = errors[name];
    const describedBy = [hint && `${id}-hint`, error && `${id}-error`].filter(Boolean).join(" ");
    return (
      <div className="field">
        <label htmlFor={id}>{label}</label>
        <input
          id={id}
          type="text"
          inputMode={mode}
          autoComplete="off"
          value={draft[name]}
          onChange={(event) => set({ [name]: event.target.value })}
          aria-invalid={error ? true : undefined}
          aria-describedby={describedBy || undefined}
        />
        {hint && (
          <p id={`${id}-hint`} className="hint">
            {hint}
          </p>
        )}
        {error && (
          <p id={`${id}-error`} className="field-error">
            {error}
          </p>
        )}
      </div>
    );
  }

  const amountHint = `Such as ${exampleAmount(context.currency, context.locale)}, with ${decimalsHint(context.currency)}.`;

  return (
    <form className="notice neutral" onSubmit={handleSubmit} noValidate aria-label={props.title}>
      <h2>{props.title}</h2>
      <fieldset className="stack" disabled={props.isSaving}>
        {textField("name", "Service name", "text")}
        {textField("duration", "Duration in minutes", "numeric", "How long one bench is in use.")}
        {props.advisory && (
          <p role="status" className="advisory">
            {props.advisory} You can still save it.
          </p>
        )}

        <fieldset className="day" aria-describedby={errors.priceKind ? "service-priceKind-error" : undefined}>
          <legend>Price</legend>
          {KINDS.map(({ kind, hint }) => (
            <div key={kind}>
              <label className="check">
                <input
                  type="radio"
                  name="service-priceKind"
                  checked={draft.priceKind === kind}
                  onChange={() => set({ priceKind: kind })}
                />
                {PRICE_LABELS[kind]}
              </label>
              <p className="hint">{hint}</p>
            </div>
          ))}
          {errors.priceKind && (
            <p id="service-priceKind-error" className="field-error">
              {errors.priceKind}
            </p>
          )}
        </fieldset>

        {draft.priceKind === "fixed" && textField("fixed", `Price in ${context.currency}`, "decimal", amountHint)}
        {draft.priceKind === "range" && (
          <>
            {textField("min", `Lowest price in ${context.currency}`, "decimal", amountHint)}
            {textField("max", `Highest price in ${context.currency}`, "decimal")}
          </>
        )}
        {hasAmount(draft) && price !== "invalid" && (
          <p className="summary">Reads as: {describeDraftPrice({ draft, context })}</p>
        )}
      </fieldset>

      {props.children}

      <div className="actions">
        <button type="submit" disabled={props.isSaving || !props.canSave}>
          {props.isSaving ? "Saving…" : props.submitLabel}
        </button>
        <button type="button" className="secondary" onClick={props.onCancel} disabled={props.isSaving}>
          Cancel
        </button>
      </div>
    </form>
  );
}
