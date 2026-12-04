import { useState } from "react";
import { ApiError, type IntakeField, type Shop } from "../../api/client";
import { formatInstant } from "../../format";
import { PollNotice } from "../inbox/PollNotice";
import { useCorrectIntake, useIntake } from "./assistant";

const LABELS: Readonly<Record<string, string>> = {
  Device: "Device",
  Symptoms: "Symptoms",
  PhotoObservation: "Seen in a photo",
};

const MAX_LENGTH = 1000;

interface IntakePanelProps {
  conversationId: string;
  shop: Shop | undefined;
}

/** Staff corrections stay beside what the assistant noted, also after an appointment is confirmed. */
export function IntakePanel({ conversationId, shop }: IntakePanelProps) {
  const query = useIntake(conversationId);
  return (
    <section className="card" aria-labelledby="intake-title">
      <h2 id="intake-title">What the customer reported</h2>
      {query.isPending && <p role="status">Loading…</p>}
      {query.error && (
        <PollNotice error={query.error} hasData={query.data !== undefined} retry={() => void query.refetch()} />
      )}
      <ul className="review" aria-label="Intake">
        {query.data?.fields.map((field) => (
          <li key={field.field}>
            <Field conversationId={conversationId} field={field} shop={shop} />
          </li>
        ))}
      </ul>
    </section>
  );
}

function Field({ conversationId, field, shop }: IntakePanelProps & { field: IntakeField }) {
  const correct = useCorrectIntake(conversationId);
  const [edit, setEdit] = useState<{ text: string; from: string | null } | null>(null);
  const label = LABELS[field.field] ?? field.field;
  const id = `intake-${field.field}`;

  const save = (value: string | null) =>
    correct.mutate({ field: field.field, value }, { onSuccess: () => setEdit(null) });

  return (
    <div role="group" aria-label={label}>
      <p>
        <strong>{label}</strong>{" "}
        {field.isUnverified && (
          <span className="tag">
            {field.field === "PhotoObservation"
              ? "AI observation, unverified"
              : field.author === "Customer"
                ? "Typed by the customer at the counter, unverified"
                : "Noted by the assistant, unverified"}
          </span>
        )}
        {field.author === "Staff" && <span className="tag">From staff</span>}
      </p>
      <p className="message-text">
        {field.value ?? (field.author === "Staff" ? "Cleared by staff" : "Nothing recorded")}
      </p>
      {field.author === "Staff" && field.assistantValue !== null && (
        <p className="hint">The assistant noted: {field.assistantValue}</p>
      )}

      {edit ? (
        <form
          onSubmit={(event) => {
            event.preventDefault();
            save(edit.text);
          }}
        >
          <label htmlFor={id}>Correct: {label}</label>
          <textarea
            id={id}
            rows={2}
            maxLength={MAX_LENGTH}
            value={edit.text}
            onChange={(event) => setEdit({ ...edit, text: event.target.value })}
          />
          {edit.from !== field.value && (
            <p role="alert">This has changed since you began. Saving replaces it, and it stays in the history.</p>
          )}
          {correct.error && (
            <p role="alert">
              {correct.error instanceof ApiError && correct.error.status === 400
                ? `Enter 1 to ${MAX_LENGTH} characters.`
                : "Could not save this. Try again."}
            </p>
          )}
          <div className="actions">
            <button type="submit" disabled={correct.isPending || edit.text.trim() === ""}>
              Save
            </button>
            <button type="button" className="secondary" disabled={correct.isPending} onClick={() => save(null)}>
              Clear the field
            </button>
            <button type="button" className="secondary" disabled={correct.isPending} onClick={() => setEdit(null)}>
              Stop editing
            </button>
          </div>
        </form>
      ) : (
        <button
          type="button"
          className="secondary"
          onClick={() => setEdit({ text: field.value ?? "", from: field.value })}
        >
          Correct {label.toLowerCase()}
        </button>
      )}

      {field.history.length > 0 && (
        <details>
          <summary>History ({field.history.length})</summary>
          <ol aria-label={`History of ${label}`}>
            {field.history.map((entry, index) => (
              <li key={index}>
                {entry.value ?? "Cleared"}
                <span className="hint">
                  {" "}
                  {entry.author === "Staff"
                    ? (entry.staffEmail ?? "Staff (account removed)")
                    : entry.author === "Customer"
                      ? "Customer at the counter"
                      : "Assistant"}
                  {shop && `, ${formatInstant(entry.recordedAt, shop.timeZone, shop.locale)}`}
                </span>
              </li>
            ))}
          </ol>
        </details>
      )}
    </div>
  );
}
