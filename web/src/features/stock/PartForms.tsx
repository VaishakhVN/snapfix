import { useId, useState } from "react";
import { ApiError, type Part } from "../../api/client";
import { STALE_EDIT } from "../../api/problemTypes";
import { Refusal } from "../workOrders/WorkOrderActions";
import { useCreatePart, useUpdatePart } from "./stock";
import { parseReorderLevel } from "./stockText";

const LEVEL_ERROR = "Enter a whole number, or leave it empty.";

interface FieldsProps {
  readonly name: string;
  readonly level: string;
  readonly levelError: boolean;
  readonly onName: (name: string) => void;
  readonly onLevel: (level: string) => void;
}

function PartFields({ name, level, levelError, onName, onLevel }: FieldsProps) {
  const ids = useId();
  return (
    <>
      <label htmlFor={`${ids}-name`}>Name</label>
      <input id={`${ids}-name`} value={name} maxLength={120} autoComplete="off" onChange={(e) => onName(e.target.value)} />
      <label htmlFor={`${ids}-level`}>Low stock at (optional)</label>
      <input
        id={`${ids}-level`}
        value={level}
        inputMode="numeric"
        autoComplete="off"
        aria-invalid={levelError}
        aria-describedby={`${ids}-level-hint`}
        onChange={(e) => onLevel(e.target.value)}
      />
      <p id={`${ids}-level-hint`} className={levelError ? "field-error" : "hint"}>
        {levelError ? LEVEL_ERROR : "SnapFix marks the part as low when this many or fewer are available."}
      </p>
    </>
  );
}

/** A new part. It has no price: staff enter the price on each estimate (ADR 0027, decision 1). */
export function AddPartForm({ onAdded, onClose }: { readonly onAdded: (part: Part) => void; readonly onClose: () => void }) {
  const ids = useId();
  const create = useCreatePart();
  const [sku, setSku] = useState("");
  const [name, setName] = useState("");
  const [level, setLevel] = useState("");
  const [levelError, setLevelError] = useState(false);

  return (
    <form
      className="stack"
      aria-label="Add a part"
      onSubmit={(event) => {
        event.preventDefault();
        const reorderLevel = parseReorderLevel(level);
        setLevelError(reorderLevel === undefined);
        if (reorderLevel === undefined) return;
        create.mutate({ sku: sku.trim(), name: name.trim(), reorderLevel }, { onSuccess: onAdded });
      }}
    >
      <label htmlFor={`${ids}-sku`}>SKU</label>
      <input
        id={`${ids}-sku`}
        value={sku}
        maxLength={40}
        autoComplete="off"
        aria-describedby={`${ids}-sku-hint`}
        onChange={(event) => setSku(event.target.value)}
      />
      <p id={`${ids}-sku-hint`} className="hint">
        Your own code for the part, such as SCR-14: letters, digits and hyphens. It can never be changed.
      </p>
      <PartFields name={name} level={level} levelError={levelError} onName={setName} onLevel={setLevel} />
      <Refusal error={create.error} />
      <div className="actions">
        <button type="submit" disabled={sku.trim() === "" || name.trim() === "" || create.isPending}>
          Add part
        </button>
        <button type="button" className="secondary" disabled={create.isPending} onClick={onClose}>
          Cancel
        </button>
      </div>
    </form>
  );
}

interface Draft {
  readonly version: Part["version"];
  readonly name: string;
  readonly level: string;
}

const draftOf = (part: Part): Draft => ({
  version: part.version,
  name: part.name,
  level: part.reorderLevel === null ? "" : String(part.reorderLevel),
});

/**
 * Changes a part's name and reorder level. An edit keeps the version it began with: if someone else changes the part first, the
 * server refuses it, and what was typed stays until the person chooses to load what is saved.
 */
export function EditPartForm({ part }: { readonly part: Part }) {
  const update = useUpdatePart(part.id);
  const [draft, setDraft] = useState<Draft | null>(null);
  const [levelError, setLevelError] = useState(false);
  const { version, name, level } = draft ?? draftOf(part);
  const edit = (change: Partial<Draft>) => setDraft({ version, name, level, ...change });
  const isStale = update.error instanceof ApiError && update.error.type === STALE_EDIT;

  return (
    <form
      className="stack"
      aria-label="Part details"
      onSubmit={(event) => {
        event.preventDefault();
        const reorderLevel = parseReorderLevel(level);
        setLevelError(reorderLevel === undefined);
        if (!draft || reorderLevel === undefined) return;
        update.mutate({ version, name: name.trim(), reorderLevel }, { onSuccess: () => setDraft(null) });
      }}
    >
      <PartFields
        name={name}
        level={level}
        levelError={levelError}
        onName={(value) => edit({ name: value })}
        onLevel={(value) => edit({ level: value })}
      />
      <Refusal error={update.error} />
      <div className="actions">
        <button type="submit" disabled={!draft || name.trim() === "" || update.isPending}>
          Save details
        </button>
        {isStale && (
          <button
            type="button"
            className="secondary"
            onClick={() => {
              setDraft(null);
              update.reset();
            }}
          >
            Load what is saved now
          </button>
        )}
      </div>
      {update.isSuccess && !draft && <p role="status">Details saved.</p>}
    </form>
  );
}
