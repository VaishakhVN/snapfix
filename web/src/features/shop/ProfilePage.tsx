import { useState, type FormEvent, type ReactNode } from "react";
import { PageLayout } from "../../app/PageLayout";
import { ApiError, type Shop } from "../../api/client";
import { useSession } from "../auth/session";
import {
  changedFields,
  PROFILE_FIELDS,
  rebase,
  toDraft,
  toRequest,
  validate,
  type FieldErrors,
  type ProfileEdit,
  type ProfileField,
} from "./profileDraft";
import { useFetchLatestShop, usePricedServices, useShop, useUpdateShop } from "./shop";

/** Match ProblemTypes on the server. */
const STALE_EDIT = "urn:snapfix:problem:stale-edit";
const CURRENCY_IN_USE = "urn:snapfix:problem:currency-in-use";

const CAPACITY_HELP =
  "How many benches can be in use at the same time. Availability does not account for bookings yet.";

export function ProfilePage() {
  const session = useSession();
  const shop = useShop();
  const isOwner = session.data?.roles.includes("Owner") ?? false;

  return (
    <PageLayout>
      {shop.isPending && <p role="status">Loading shop…</p>}
      {/* A failed background refetch must not take the form, and the draft in it, off the screen. */}
      {shop.isError && !shop.data && <p role="alert">Could not load your shop.</p>}
      {shop.data && (
        <section className="card" aria-labelledby="profile-title">
          <h1 id="profile-title">Shop profile</h1>
          {isOwner ? <ProfileEditor shop={shop.data} /> : <ProfileDetails shop={shop.data} />}
        </section>
      )}
    </PageLayout>
  );
}

function ProfileDetails({ shop }: { shop: Shop }) {
  const values = toDraft(shop);
  return (
    <>
      <p className="hint">Only the shop owner can change these settings.</p>
      <dl className="settings">
        {PROFILE_FIELDS.map(({ field, label }) => (
          <div key={field} className="settings-row">
            <dt>{label}</dt>
            <dd>{values[field]}</dd>
          </div>
        ))}
      </dl>
      <p className="hint">{CAPACITY_HELP}</p>
    </>
  );
}

type Notice =
  | { kind: "saved" | "already-saved" }
  | { kind: "stale"; latest: Shop | null }
  | { kind: "currency-in-use" }
  | { kind: "error"; message: string };

function ProfileEditor({ shop }: { shop: Shop }) {
  const update = useUpdateShop();
  const fetchLatest = useFetchLatestShop();
  // Null until the first change. From then on it holds the profile it was based on, so a background
  // refetch can update `shop` without moving the draft's version.
  const [edit, setEdit] = useState<ProfileEdit | null>(null);
  const [errors, setErrors] = useState<FieldErrors>({});
  const [confirmingZone, setConfirmingZone] = useState(false);
  const [notice, setNotice] = useState<Notice | null>(null);

  const current: ProfileEdit = edit ?? { baseline: shop, draft: toDraft(shop) };
  const { baseline, draft } = current;
  const changed = changedFields(draft, baseline);
  const isStale = notice?.kind === "stale";

  function setField(field: ProfileField, value: string) {
    setEdit({ baseline, draft: { ...draft, [field]: value } });
    setErrors((previous) => Object.fromEntries(Object.entries(previous).filter(([key]) => key !== field)));
    setConfirmingZone(false);
    if (!isStale) setNotice(null);
  }

  function discard() {
    setEdit(null);
    setErrors({});
    setConfirmingZone(false);
    setNotice(null);
  }

  function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const found = validate(draft);
    setErrors(found);
    if (Object.keys(found).length > 0) return;

    if (changed.includes("timeZone")) {
      setConfirmingZone(true);
    } else {
      void save();
    }
  }

  async function save() {
    setConfirmingZone(false);
    setNotice(null);
    try {
      await update.mutateAsync(toRequest(current));
      setEdit(null);
      setNotice({ kind: "saved" });
    } catch (error) {
      await handleFailure(error);
    }
  }

  async function handleFailure(error: unknown) {
    if (!(error instanceof ApiError)) {
      setNotice({ kind: "error", message: "Could not save. Please try again." });
    } else if (error.type === STALE_EDIT) {
      // Pin the draft to what it was based on before the latest profile arrives.
      setEdit(current);
      await loadLatest();
    } else if (error.type === CURRENCY_IN_USE) {
      setNotice({ kind: "currency-in-use" });
    } else {
      setErrors(toFieldErrors(error));
      setNotice({ kind: "error", message: error.title });
    }
  }

  async function loadLatest() {
    let latest: Shop;
    try {
      latest = await fetchLatest();
    } catch {
      setNotice({ kind: "stale", latest: null });
      return;
    }

    if (changedFields(draft, latest).length === 0) {
      // For example, the save succeeded but its response was lost.
      setEdit(null);
      setNotice({ kind: "already-saved" });
    } else {
      setNotice({ kind: "stale", latest });
    }
  }

  function keepMyChanges(latest: Shop) {
    setEdit(rebase(current, latest));
    setErrors({});
    setNotice(null);
  }

  function field(name: ProfileField, label: string, hint: string | null, input: (props: InputProps) => ReactNode) {
    const error = errors[name];
    const describedBy = [hint && `${name}-hint`, error && `${name}-error`].filter(Boolean).join(" ");
    return (
      <>
        <label htmlFor={name}>{label}</label>
        {input({
          id: name,
          value: draft[name],
          onChange: (event) => setField(name, event.target.value),
          "aria-invalid": error ? true : undefined,
          "aria-describedby": describedBy || undefined,
        })}
        {hint && (
          <p id={`${name}-hint`} className="hint">
            {hint}
          </p>
        )}
        {error && (
          <p id={`${name}-error`} className="field-error">
            {error}
          </p>
        )}
      </>
    );
  }

  return (
    <form onSubmit={handleSubmit} noValidate aria-labelledby="profile-title">
      <fieldset className="stack" disabled={update.isPending || confirmingZone}>
        {field("name", "Shop name", null, (props) => (
          <input type="text" autoComplete="organization" {...props} />
        ))}
        {field("timeZone", "Time zone", null, (props) => (
          <select {...props}>
            {timeZones(draft.timeZone, baseline.timeZone).map((zone) => (
              <option key={zone} value={zone}>
                {zone}
              </option>
            ))}
          </select>
        ))}
        {field("currency", "Currency", "A three-letter code, such as USD.", (props) => (
          <input
            type="text"
            autoComplete="off"
            maxLength={3}
            {...props}
            onChange={(event) => setField("currency", event.target.value.toUpperCase())}
          />
        ))}
        {field("locale", "Locale", "How dates and prices are written, such as en-US.", (props) => (
          <input type="text" autoComplete="off" {...props} />
        ))}
        {field("capacity", "Capacity", CAPACITY_HELP, (props) => (
          <input type="text" inputMode="numeric" autoComplete="off" {...props} />
        ))}
      </fieldset>

      {confirmingZone && (
        <ZoneWarning
          from={baseline.timeZone}
          to={draft.timeZone}
          onConfirm={() => void save()}
          onCancel={() => setConfirmingZone(false)}
        />
      )}
      {notice?.kind === "stale" && (
        <StaleNotice
          edit={current}
          latest={notice.latest}
          onRetry={() => void loadLatest()}
          onKeep={keepMyChanges}
          onDiscard={discard}
        />
      )}
      {notice?.kind === "currency-in-use" && (
        <CurrencyInUseNotice
          wanted={draft.currency}
          saved={baseline.currency}
          onKeepCurrency={() => setField("currency", baseline.currency)}
        />
      )}
      {notice?.kind === "error" && (
        <p role="alert" className="form-error">
          {notice.message}
        </p>
      )}
      {notice?.kind === "saved" && <p role="status">Shop profile saved.</p>}
      {notice?.kind === "already-saved" && (
        <p role="status">Your changes are already reflected in the saved profile.</p>
      )}

      {!confirmingZone && !isStale && (
        <div className="actions">
          <button type="submit" disabled={update.isPending || changed.length === 0}>
            {update.isPending ? "Saving…" : "Save"}
          </button>
          {changed.length > 0 && (
            <button type="button" className="secondary" onClick={discard} disabled={update.isPending}>
              Discard changes
            </button>
          )}
        </div>
      )}
    </form>
  );
}

interface InputProps {
  id: string;
  value: string;
  onChange: (event: { target: { value: string } }) => void;
  "aria-invalid": true | undefined;
  "aria-describedby": string | undefined;
}

interface ZoneWarningProps {
  from: string;
  to: string;
  onConfirm: () => void;
  onCancel: () => void;
}

function ZoneWarning({ from, to, onConfirm, onCancel }: ZoneWarningProps) {
  return (
    <div role="alert" className="notice">
      <h2>
        Change the time zone from {from} to {to}?
      </h2>
      <ul>
        <li>Weekly hours keep their wall-clock times.</li>
        <li>Closures keep their local dates and times.</li>
        <li>Availability is recalculated in the new zone.</li>
      </ul>
      <div className="actions">
        <button type="button" onClick={onConfirm}>
          Change time zone and save
        </button>
        <button type="button" className="secondary" onClick={onCancel}>
          Go back
        </button>
      </div>
    </div>
  );
}

interface StaleNoticeProps {
  edit: ProfileEdit;
  latest: Shop | null;
  onRetry: () => void;
  onKeep: (latest: Shop) => void;
  onDiscard: () => void;
}

/** The owner's draft beside what is saved now. Nothing is saved or thrown away until they choose. */
function StaleNotice({ edit, latest, onRetry, onKeep, onDiscard }: StaleNoticeProps) {
  if (!latest) {
    return (
      <div role="alert" className="notice">
        <h2>The shop profile was changed since you opened it</h2>
        <p>Nothing was saved, and your draft is still here. The latest profile could not be loaded.</p>
        <div className="actions">
          <button type="button" onClick={onRetry}>
            Load the latest profile
          </button>
        </div>
      </div>
    );
  }

  const mine = changedFields(edit.draft, edit.baseline);
  const theirs = changedFields(toDraft(edit.baseline), latest);
  const saved = toDraft(latest);
  return (
    <div role="alert" className="notice">
      <h2>The shop profile was changed since you opened it</h2>
      <p>Nothing was saved, and your draft is still here. Compare it with what is saved now.</p>
      <table>
        <thead>
          <tr>
            <th scope="col">Setting</th>
            <th scope="col">Your draft</th>
            <th scope="col">Saved now</th>
          </tr>
        </thead>
        <tbody>
          {PROFILE_FIELDS.map(({ field, label }) => (
            <tr key={field}>
              <th scope="row">{label}</th>
              <td>
                {edit.draft[field]} {mine.includes(field) && <span className="tag">your change</span>}
              </td>
              <td>
                {saved[field]} {theirs.includes(field) && <span className="tag">changed elsewhere</span>}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
      <p>
        Keeping your changes puts them on top of the saved profile and leaves everything else as it is saved now. You
        can review the result before saving.
      </p>
      <div className="actions">
        <button type="button" onClick={() => onKeep(latest)}>
          Keep my changes
        </button>
        <button type="button" className="secondary" onClick={onDiscard}>
          Discard my changes
        </button>
      </div>
    </div>
  );
}

interface CurrencyInUseNoticeProps {
  wanted: string;
  saved: string;
  onKeepCurrency: () => void;
}

function CurrencyInUseNotice({ wanted, saved, onKeepCurrency }: CurrencyInUseNoticeProps) {
  const services = usePricedServices(true);
  return (
    <div role="alert" className="notice">
      <h2>The currency cannot change to {wanted} while services have prices</h2>
      <p>
        Nothing was saved, and your draft is still here. Remove the price from every service, including free ones, and
        save again. Or keep {saved} and save your other changes.
      </p>
      {services.data && services.data.length > 0 && (
        <>
          <p>Services with a price:</p>
          <ul>
            {services.data.map((service) => (
              <li key={service.id}>{service.name}</li>
            ))}
          </ul>
        </>
      )}
      <div className="actions">
        <button type="button" onClick={onKeepCurrency}>
          Keep {saved}
        </button>
      </div>
    </div>
  );
}

/** The browser's zones plus any it does not list, such as an alias that is already saved. */
function timeZones(...used: string[]): string[] {
  return [...new Set([...Intl.supportedValuesOf("timeZone"), "UTC", ...used])].sort();
}

function toFieldErrors(error: ApiError): FieldErrors {
  const found: FieldErrors = {};
  for (const { field } of PROFILE_FIELDS) {
    const message = error.errors[field]?.[0];
    if (message) found[field] = message;
  }
  return found;
}
