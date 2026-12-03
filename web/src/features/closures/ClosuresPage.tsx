import { useState, type ReactNode } from "react";
import { PageLayout } from "../../app/PageLayout";
import { ApiError, type Closure } from "../../api/client";
import { STALE_EDIT } from "../../api/problemTypes";
import { useIsOwner } from "../auth/session";
import { useShop } from "../shop/shop";
import { ClosureForm } from "./ClosureForm";
import {
  changes,
  describeDraft,
  describeWhen,
  draftAsText,
  EMPTY_DRAFT,
  isChanged,
  rebase,
  toDraft,
  toRequest,
  validate,
  type ClosureDraft,
  type ClosureEdit,
  type ClosureErrors,
} from "./closureDraft";
import { useClosures, useCreateClosure, useDeleteClosure, useFetchLatestClosures, useUpdateClosure } from "./closures";

export function ClosuresPage() {
  const isOwner = useIsOwner();
  const shop = useShop();
  const closures = useClosures();
  const locale = shop.data?.locale ?? "en";

  return (
    <PageLayout>
      {closures.isPending && <p role="status">Loading closures…</p>}
      {/* Never shown as "no closures": a failed load says so. A failed refetch must not remove a draft. */}
      {closures.isError && !closures.data && <p role="alert">Could not load your closures.</p>}
      {closures.data && (
        <section className="card" aria-labelledby="closures-title">
          <h1 id="closures-title">Closures</h1>
          {shop.data && (
            <p className="hint">Dates and times are in the shop’s time zone, {shop.data.timeZone}.</p>
          )}
          {isOwner ? (
            <ClosuresEditor closures={closures.data} locale={locale} />
          ) : (
            <>
              <p className="hint">Only the shop owner can change closures.</p>
              <ClosureList closures={closures.data} locale={locale} />
            </>
          )}
        </section>
      )}
    </PageLayout>
  );
}

interface ClosureListProps {
  closures: readonly Closure[];
  locale: string;
  actions?: (closure: Closure, description: string) => ReactNode;
}

/** Every record on its own line, however much they overlap. */
function ClosureList({ closures, locale, actions }: ClosureListProps) {
  if (closures.length === 0) return <p>No closures.</p>;
  return (
    <ul className="review" aria-label="Closures">
      {closures.map((closure) => {
        const description = describeWhen(closure, locale);
        return (
          <li key={closure.id} className="closure">
            <div>
              <div>{description}</div>
              {closure.reason && <div className="hint">Internal reason: {closure.reason}</div>}
            </div>
            {actions && <div className="actions">{actions(closure, description)}</div>}
          </li>
        );
      })}
    </ul>
  );
}

/** What the owner is doing. One thing at a time, so no draft is lost by starting another. */
type Task =
  | { kind: "none"; message: string | null }
  | { kind: "create"; draft: ClosureDraft }
  | { kind: "edit"; edit: ClosureEdit }
  | { kind: "edit-stale"; edit: ClosureEdit; latest: Closure | null }
  | { kind: "edit-gone"; draft: ClosureDraft }
  | { kind: "delete"; closure: Closure }
  | { kind: "delete-stale"; closure: Closure; latest: Closure | null };

function ClosuresEditor({ closures, locale }: { closures: readonly Closure[]; locale: string }) {
  const create = useCreateClosure();
  const update = useUpdateClosure();
  const remove = useDeleteClosure();
  const fetchLatest = useFetchLatestClosures();
  const [task, setTask] = useState<Task>({ kind: "none", message: null });
  const [errors, setErrors] = useState<ClosureErrors>({});
  const [failure, setFailure] = useState<string | null>(null);

  function start(next: Task) {
    setTask(next);
    setErrors({});
    setFailure(null);
  }

  const finish = (message: string | null) => start({ kind: "none", message });

  function fail(error: unknown) {
    if (!(error instanceof ApiError)) {
      setFailure("Something went wrong. Please try again.");
      return;
    }
    setErrors(toFieldErrors(error));
    setFailure(error.title);
  }

  /** The closure as it is saved now, or null when it no longer exists. Throws when that is unknown. */
  async function fetchOne(id: string): Promise<Closure | null> {
    return (await fetchLatest()).find((closure) => closure.id === id) ?? null;
  }

  function isValid(draft: ClosureDraft): boolean {
    const found = validate(draft);
    setErrors(found);
    setFailure(null);
    return Object.keys(found).length === 0;
  }

  async function saveNew(draft: ClosureDraft) {
    if (!isValid(draft)) return;
    try {
      await create.mutateAsync(toRequest(draft));
      finish("Closure added.");
    } catch (error) {
      fail(error);
    }
  }

  async function saveEdit(edit: ClosureEdit) {
    if (!isValid(edit.draft)) return;
    const { id, version } = edit.baseline;
    try {
      await update.mutateAsync({ id, request: { ...toRequest(edit.draft), version } });
      finish("Closure saved.");
    } catch (error) {
      if (error instanceof ApiError && error.type === STALE_EDIT) await reviewEdit(edit);
      else if (error instanceof ApiError && error.status === 404) await editGone(edit.draft);
      else fail(error);
    }
  }

  async function reviewEdit(edit: ClosureEdit) {
    let latest: Closure | null;
    try {
      latest = await fetchOne(edit.baseline.id);
    } catch {
      start({ kind: "edit-stale", edit, latest: null });
      return;
    }

    if (!latest) start({ kind: "edit-gone", draft: edit.draft });
    // For example, the save succeeded but its response was lost.
    else if (!isChanged(edit.draft, latest)) finish("Your changes are already reflected in the saved closure.");
    else start({ kind: "edit-stale", edit, latest });
  }

  async function editGone(draft: ClosureDraft) {
    start({ kind: "edit-gone", draft });
    await fetchLatest().catch(() => undefined); // only refreshes the list
  }

  async function confirmDelete(closure: Closure) {
    setFailure(null);
    try {
      await remove.mutateAsync(closure);
      finish(`Deleted: ${describeWhen(closure, locale)}.`);
    } catch (error) {
      if (error instanceof ApiError && error.type === STALE_EDIT) await reviewDelete(closure);
      else if (error instanceof ApiError && error.status === 404) await deleteGone();
      else fail(error);
    }
  }

  async function reviewDelete(closure: Closure) {
    try {
      const latest = await fetchOne(closure.id);
      if (latest) start({ kind: "delete-stale", closure, latest });
      else await deleteGone();
    } catch {
      start({ kind: "delete-stale", closure, latest: null });
    }
  }

  async function deleteGone() {
    finish("That closure had already been deleted.");
    await fetchLatest().catch(() => undefined);
  }

  const failed = failure && (
    <p role="alert" className="form-error">
      {failure}
    </p>
  );
  const isIdle = task.kind === "none";

  return (
    <>
      {task.kind === "none" && task.message && <p role="status">{task.message}</p>}
      {isIdle && (
        <div className="actions">
          <button type="button" onClick={() => start({ kind: "create", draft: EMPTY_DRAFT })}>
            Add closure
          </button>
        </div>
      )}

      {task.kind === "create" && (
        <ClosureForm
          title="Add a closure"
          submitLabel="Add closure"
          draft={task.draft}
          errors={errors}
          isSaving={create.isPending}
          canSave
          onChange={(draft) => setTask({ kind: "create", draft })}
          onSubmit={() => void saveNew(task.draft)}
          onCancel={() => finish(null)}
        >
          {failed}
        </ClosureForm>
      )}

      {task.kind === "edit" && (
        <ClosureForm
          title={`Edit ${describeWhen(task.edit.baseline, locale)}`}
          submitLabel="Save closure"
          draft={task.edit.draft}
          errors={errors}
          isSaving={update.isPending}
          canSave={isChanged(task.edit.draft, task.edit.baseline)}
          onChange={(draft) => setTask({ kind: "edit", edit: { baseline: task.edit.baseline, draft } })}
          onSubmit={() => void saveEdit(task.edit)}
          onCancel={() => finish(null)}
        >
          {failed}
        </ClosureForm>
      )}

      {task.kind === "edit-stale" && (
        <StaleEdit
          edit={task.edit}
          latest={task.latest}
          locale={locale}
          onRetry={() => void reviewEdit(task.edit)}
          onKeep={(latest) => start({ kind: "edit", edit: rebase(task.edit, latest) })}
          onDiscard={() => finish(null)}
        />
      )}

      {task.kind === "edit-gone" && (
        <div className="notice">
          <div role="alert">
            <h2>This closure was deleted elsewhere</h2>
            <p>Nothing was saved. Your draft is below, so you can copy it.</p>
          </div>
          <label htmlFor="closure-draft">Your draft</label>
          <textarea
            id="closure-draft"
            readOnly
            rows={3}
            value={draftAsText(task.draft, locale)}
            onFocus={(event) => event.target.select()}
          />
          <div className="actions">
            <button type="button" onClick={() => start({ kind: "create", draft: task.draft })}>
              Use as a new closure
            </button>
            <button type="button" className="secondary" onClick={() => finish(null)}>
              Discard my draft
            </button>
          </div>
        </div>
      )}

      {task.kind === "delete" && (
        <div role="alertdialog" aria-labelledby="delete-title" aria-describedby="delete-what" className="notice">
          <h2 id="delete-title">Delete this closure?</h2>
          <div id="delete-what">
            <p>
              <strong>{describeWhen(task.closure, locale)}</strong>
            </p>
            {task.closure.reason && <p>Internal reason: {task.closure.reason}</p>}
            <p>This cannot be undone. Other closures stay in force.</p>
          </div>
          {failed}
          <div className="actions">
            <button type="button" disabled={remove.isPending} onClick={() => void confirmDelete(task.closure)}>
              {remove.isPending ? "Deleting…" : "Delete closure"}
            </button>
            <button type="button" className="secondary" disabled={remove.isPending} onClick={() => finish(null)}>
              Keep it
            </button>
          </div>
        </div>
      )}

      {task.kind === "delete-stale" && (
        <StaleDelete
          closure={task.closure}
          latest={task.latest}
          locale={locale}
          onRetry={() => void reviewDelete(task.closure)}
          onReviewed={(latest) => start({ kind: "delete", closure: latest })}
          onKeep={() => finish(null)}
        />
      )}

      <ClosureList
        closures={closures}
        locale={locale}
        actions={(closure, description) =>
          isIdle && (
            <>
              <button
                type="button"
                className="secondary"
                aria-label={`Edit ${description}`}
                onClick={() => start({ kind: "edit", edit: { baseline: closure, draft: toDraft(closure) } })}
              >
                Edit
              </button>
              <button
                type="button"
                className="secondary"
                aria-label={`Delete ${description}`}
                onClick={() => start({ kind: "delete", closure })}
              >
                Delete
              </button>
            </>
          )
        }
      />
    </>
  );
}

interface StaleEditProps {
  edit: ClosureEdit;
  latest: Closure | null;
  locale: string;
  onRetry: () => void;
  onKeep: (latest: Closure) => void;
  onDiscard: () => void;
}

function StaleEdit({ edit, latest, locale, onRetry, onKeep, onDiscard }: StaleEditProps) {
  if (!latest) {
    return (
      <div role="alert" className="notice">
        <h2>The closure was changed since you opened it</h2>
        <p>Nothing was saved, and your draft is kept. The latest closure could not be loaded.</p>
        <div className="actions">
          <button type="button" onClick={onRetry}>
            Load the latest closure
          </button>
        </div>
      </div>
    );
  }

  const mine = changes(edit.draft, edit.baseline);
  const theirs = changes(toDraft(edit.baseline), latest);
  const rows = [
    {
      label: "When",
      draft: describeDraft(edit.draft, locale),
      saved: describeWhen(latest, locale),
      mine: mine.when,
      theirs: theirs.when,
    },
    {
      label: "Internal reason",
      draft: edit.draft.reason.trim() || "None",
      saved: latest.reason ?? "None",
      mine: mine.reason,
      theirs: theirs.reason,
    },
  ];
  return (
    <div className="notice">
      <div role="alert">
        <h2>The closure was changed since you opened it</h2>
        <p>Nothing was saved, and your draft is kept. Compare it with what is saved now.</p>
      </div>
      <table>
        <thead>
          <tr>
            <th scope="col">Setting</th>
            <th scope="col">Your draft</th>
            <th scope="col">Saved now</th>
          </tr>
        </thead>
        <tbody>
          {rows.map((row) => (
            <tr key={row.label}>
              <th scope="row">{row.label}</th>
              <td>
                {row.draft} {row.mine && <span className="tag">your change</span>}
              </td>
              <td>
                {row.saved} {row.theirs && <span className="tag">changed elsewhere</span>}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
      <p>
        Keeping your changes puts them on top of the saved closure and leaves everything else as it is saved now. You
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

interface StaleDeleteProps {
  closure: Closure;
  latest: Closure | null;
  locale: string;
  onRetry: () => void;
  onReviewed: (latest: Closure) => void;
  onKeep: () => void;
}

/** Leads back to the confirmation with the latest values. It never deletes by itself. */
function StaleDelete({ closure, latest, locale, onRetry, onReviewed, onKeep }: StaleDeleteProps) {
  return (
    <div className="notice">
      <div role="alert">
        <h2>The closure was changed since you chose to delete it</h2>
        <p>Nothing was deleted.{latest ? " Check what it is now." : " The latest closure could not be loaded."}</p>
      </div>
      {latest && (
        <dl className="settings">
          <dt>You chose</dt>
          <dd>{withReason(closure, locale)}</dd>
          <dt>Saved now</dt>
          <dd>{withReason(latest, locale)}</dd>
        </dl>
      )}
      <div className="actions">
        {latest ? (
          <button type="button" onClick={() => onReviewed(latest)}>
            Review deletion again
          </button>
        ) : (
          <button type="button" onClick={onRetry}>
            Load the latest closure
          </button>
        )}
        <button type="button" className="secondary" onClick={onKeep}>
          Keep it
        </button>
      </div>
    </div>
  );
}

function withReason(closure: Closure, locale: string): string {
  const when = describeWhen(closure, locale);
  return closure.reason ? `${when} (${closure.reason})` : when;
}

/** The server's field names beside the inputs they belong to. */
function toFieldErrors({ errors }: ApiError): ClosureErrors {
  const found: ClosureErrors = {};
  const first = (field: string) => errors[field]?.[0];
  const lastDate = first("lastDate");
  const ends = first("endMinute");
  const reason = first("reason");
  if (lastDate) found.lastDate = lastDate;
  if (ends) found.ends = ends;
  if (reason) found.reason = reason;
  return found;
}
