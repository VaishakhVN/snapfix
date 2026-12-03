import type { FormEvent, ReactNode } from "react";
import type { ClosureDraft, ClosureErrors, ClosureKind } from "./closureDraft";

interface ClosureFormProps {
  title: string;
  submitLabel: string;
  draft: ClosureDraft;
  errors: ClosureErrors;
  isSaving: boolean;
  canSave: boolean;
  onChange: (draft: ClosureDraft) => void;
  onSubmit: () => void;
  onCancel: () => void;
  children?: ReactNode;
}

const KINDS: readonly { kind: ClosureKind; label: string; hint: string }[] = [
  { kind: "all-day", label: "All day", hint: "One or more whole dates. The first and last dates are both closed." },
  { kind: "partial", label: "Part of one day", hint: "From one time to another on a single date." },
];

/** Only one of these is on the page at a time, so its ids are fixed. */
export function ClosureForm(props: ClosureFormProps) {
  const { draft, errors, onChange } = props;
  const set = (values: Partial<ClosureDraft>) => onChange({ ...draft, ...values });

  function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    props.onSubmit();
  }

  function field(name: keyof ClosureErrors, label: string, input: (props: FieldProps) => ReactNode, hint?: string) {
    const id = `closure-${name}`;
    const error = errors[name];
    const describedBy = [hint && `${id}-hint`, error && `${id}-error`].filter(Boolean).join(" ");
    return (
      <div className="field">
        <label htmlFor={id}>{label}</label>
        {input({ id, "aria-invalid": error ? true : undefined, "aria-describedby": describedBy || undefined })}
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

  const dateField = (name: "firstDate" | "lastDate", label: string) =>
    field(name, label, (attributes) => (
      <input
        type="date"
        {...attributes}
        value={draft[name]}
        onChange={(event) => set({ [name]: event.target.value })}
      />
    ));

  return (
    <form className="notice neutral" onSubmit={handleSubmit} noValidate aria-label={props.title}>
      <h2>{props.title}</h2>
      <fieldset className="stack" disabled={props.isSaving}>
        <fieldset className="day" aria-describedby={errors.kind ? "closure-kind-error" : undefined}>
          <legend>What is closed?</legend>
          {KINDS.map(({ kind, label, hint }) => (
            <div key={kind}>
              <label className="check">
                <input
                  type="radio"
                  name="closure-kind"
                  checked={draft.kind === kind}
                  onChange={() => set({ kind })}
                />
                {label}
              </label>
              <p className="hint">{hint}</p>
            </div>
          ))}
          {errors.kind && (
            <p id="closure-kind-error" className="field-error">
              {errors.kind}
            </p>
          )}
        </fieldset>

        {draft.kind === "all-day" && (
          <div className="period">
            {dateField("firstDate", "First closed date")}
            {dateField("lastDate", "Last closed date (included)")}
          </div>
        )}
        {draft.kind === "partial" && (
          <>
            {dateField("firstDate", "Date")}
            <div className="period">
              {field("starts", "Starts", (attributes) => (
                <input
                  type="time"
                  {...attributes}
                  value={draft.starts}
                  onChange={(event) => set({ starts: event.target.value })}
                />
              ))}
              {draft.untilMidnight ? (
                <div className="field">
                  <span className="label">Ends</span>
                  <span className="fixed-time">midnight</span>
                </div>
              ) : (
                field("ends", "Ends", (attributes) => (
                  <input
                    type="time"
                    {...attributes}
                    value={draft.ends}
                    onChange={(event) => set({ ends: event.target.value })}
                  />
                ))
              )}
              <label className="check">
                <input
                  type="checkbox"
                  checked={draft.untilMidnight}
                  onChange={(event) => set({ untilMidnight: event.target.checked })}
                />
                Ends at midnight
              </label>
            </div>
          </>
        )}

        {field(
          "reason",
          "Internal reason (optional)",
          (attributes) => (
            <input
              type="text"
              autoComplete="off"
              {...attributes}
              value={draft.reason}
              onChange={(event) => set({ reason: event.target.value })}
            />
          ),
          "Seen only by shop staff, never by customers. Please leave out health or personal details.",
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

interface FieldProps {
  id: string;
  "aria-invalid": true | undefined;
  "aria-describedby": string | undefined;
}
