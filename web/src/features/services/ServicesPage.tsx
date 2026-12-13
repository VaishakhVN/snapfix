import { useState, type ReactNode } from "react";
import { PageLayout } from "../../app/PageLayout";
import { ApiError, type Service, type Shop } from "../../api/client";
import { CURRENCY_CHANGED, STALE_EDIT } from "../../api/problemTypes";
import { useIsOwner } from "../auth/session";
import { useHours } from "../hours/hours";
import { useFetchLatestShop, useShop } from "../shop/shop";
import { PricingTermsForm } from "../estimates/PricingTermsForm";
import { ServiceForm } from "./ServiceForm";
import {
  changes,
  describeAmount,
  describeDraftPrice,
  describeDuration,
  describePrice,
  describeService,
  draftAsText,
  EMPTY_DRAFT,
  hasAmount,
  hoursAdvisory,
  isChanged,
  parseDuration,
  PRICE_LABELS,
  priceKind,
  priceOf,
  rebase,
  savedChanges,
  toDraft,
  toRequest,
  validate,
  type PriceContext,
  type ServiceDraft,
  type ServiceEdit,
  type ServiceErrors,
} from "./serviceDraft";
import {
  useCreateService,
  useDeleteService,
  useFetchLatestServices,
  useServices,
  useUpdateService,
} from "./services";

export function ServicesPage() {
  const isOwner = useIsOwner();
  const shop = useShop();
  const services = useServices();

  return (
    <PageLayout>
      {(services.isPending || shop.isPending) && <p role="status">Loading services…</p>}
      {/* Never shown as "no services": a failed load says so. A failed refetch must not remove a draft. */}
      {((services.isError && !services.data) || (shop.isError && !shop.data)) && (
        <p role="alert">Could not load your services.</p>
      )}
      {services.data && shop.data && (
        <section className="card" aria-labelledby="services-title">
          <h1 id="services-title">Services</h1>
          {isOwner ? (
            <ServicesEditor services={services.data} shop={shop.data} />
          ) : (
            <>
              <p className="hint">Only the shop owner can change services.</p>
              <ServiceList services={services.data} locale={shop.data.locale} />
            </>
          )}
        </section>
      )}
      {isOwner && <PricingTermsForm />}
    </PageLayout>
  );
}

interface ServiceListProps {
  services: readonly Service[];
  locale: string;
  actions?: (service: Service, description: string) => ReactNode;
}

function ServiceList({ services, locale, actions }: ServiceListProps) {
  const hours = useHours();
  if (services.length === 0) return <p>No services.</p>;
  return (
    <ul className="review" aria-label="Services">
      {services.map((service) => {
        const price = priceOf(service);
        const kind = priceKind(price);
        const amount = describeAmount(price, locale);
        const advisory = hoursAdvisory(service.durationMinutes, hours.data);
        return (
          <li key={service.id} className="closure">
            <div>
              <div>
                <strong className="service-name">{service.name}</strong>
              </div>
              <div>
                {describeDuration(service.durationMinutes)} <span className={`price ${kind}`}>{PRICE_LABELS[kind]}</span>{" "}
                {amount}
              </div>
              {advisory && <div className="advisory">{advisory}</div>}
            </div>
            {actions && <div className="actions">{actions(service, describeService(service, locale))}</div>}
          </li>
        );
      })}
    </ul>
  );
}

/** What the owner is doing. One thing at a time, so no draft is lost by starting another. */
type Task =
  | { kind: "none"; message: string | null }
  | { kind: "form"; edit: ServiceEdit; entered: EnteredPrice | null }
  | { kind: "currency-changed"; edit: ServiceEdit; shop: PriceContext | null }
  | { kind: "stale"; edit: ServiceEdit; latest: Service | null; shop: PriceContext }
  | { kind: "gone"; edit: ServiceEdit }
  | { kind: "delete"; service: Service }
  | { kind: "delete-stale"; service: Service; latest: Service | null };

/** The price as it was entered before the currency changed. It must be checked again before saving. */
interface EnteredPrice {
  readonly description: string;
  readonly currency: string;
  readonly isChecked: boolean;
}

function ServicesEditor({ services, shop }: { services: readonly Service[]; shop: Shop }) {
  const create = useCreateService();
  const update = useUpdateService();
  const remove = useDeleteService();
  const fetchLatest = useFetchLatestServices();
  const fetchShop = useFetchLatestShop();
  const hours = useHours();
  const [task, setTask] = useState<Task>({ kind: "none", message: null });
  const [errors, setErrors] = useState<ServiceErrors>({});
  const [failure, setFailure] = useState<string | null>(null);

  const { locale } = shop;
  const context: PriceContext = { currency: shop.currency, locale };

  function start(next: Task) {
    setTask(next);
    setErrors({});
    setFailure(null);
  }

  const finish = (message: string | null) => start({ kind: "none", message });
  const openForm = (edit: ServiceEdit, entered: EnteredPrice | null = null) => start({ kind: "form", edit, entered });

  function fail(error: unknown) {
    if (!(error instanceof ApiError)) {
      setFailure("Something went wrong. Please try again.");
      return;
    }
    setErrors(toFieldErrors(error));
    setFailure(error.title);
  }

  /** The service as it is saved now, or null when it no longer exists. Throws when that is unknown. */
  async function fetchOne(id: string): Promise<Service | null> {
    return (await fetchLatest()).find((service) => service.id === id) ?? null;
  }

  async function fetchContext(): Promise<PriceContext> {
    const latest = await fetchShop();
    return { currency: latest.currency, locale: latest.locale };
  }

  async function save(edit: ServiceEdit) {
    const found = validate(edit);
    setErrors(found);
    setFailure(null);
    if (Object.keys(found).length > 0) return;

    const { baseline } = edit;
    try {
      if (baseline) {
        await update.mutateAsync({
          id: baseline.id,
          request: { ...toRequest(edit), version: baseline.version },
        });
        finish("Service saved.");
      } else {
        await create.mutateAsync(toRequest(edit));
        finish("Service added.");
      }
    } catch (error) {
      if (!(error instanceof ApiError)) fail(error);
      else if (error.type === CURRENCY_CHANGED) await currencyChanged(edit);
      else if (baseline && error.type === STALE_EDIT) await review(edit, baseline);
      else if (baseline && error.status === 404) await gone(edit);
      else fail(error);
    }
  }

  async function currencyChanged(edit: ServiceEdit) {
    try {
      start({ kind: "currency-changed", edit, shop: await fetchContext() });
    } catch {
      start({ kind: "currency-changed", edit, shop: null });
    }
  }

  /** Back to the form in the new currency. The text is kept, and an amount must be checked before saving. */
  function reviewInNewCurrency(edit: ServiceEdit, latest: PriceContext) {
    const entered = hasAmount(edit.draft)
      ? { description: describeDraftPrice(edit), currency: edit.context.currency, isChecked: false }
      : null;
    // The typed text keeps the locale it was typed in.
    openForm({ ...edit, context: { currency: latest.currency, locale: edit.context.locale } }, entered);
  }

  async function review(edit: ServiceEdit, baseline: Service) {
    let latest: Service | null;
    let latestShop: PriceContext;
    try {
      latest = await fetchOne(baseline.id);
      latestShop = await fetchContext();
    } catch {
      start({ kind: "stale", edit, latest: null, shop: context });
      return;
    }

    if (!latest) start({ kind: "gone", edit });
    // For example, the save succeeded but its response was lost.
    else if (!isChanged(edit, latest)) finish("Your changes are already reflected in the saved service.");
    else start({ kind: "stale", edit, latest, shop: latestShop });
  }

  async function gone(edit: ServiceEdit) {
    start({ kind: "gone", edit });
    await fetchLatest().catch(() => undefined); // only refreshes the list
  }

  async function confirmDelete(service: Service) {
    setFailure(null);
    try {
      await remove.mutateAsync(service);
      finish(`Deleted: ${describeService(service, locale)}.`);
    } catch (error) {
      if (error instanceof ApiError && error.type === STALE_EDIT) await reviewDelete(service);
      else if (error instanceof ApiError && error.status === 404) await deleteGone();
      else fail(error);
    }
  }

  async function reviewDelete(service: Service) {
    try {
      const latest = await fetchOne(service.id);
      if (latest) start({ kind: "delete-stale", service, latest });
      else await deleteGone();
    } catch {
      start({ kind: "delete-stale", service, latest: null });
    }
  }

  async function deleteGone() {
    finish("That service had already been deleted.");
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
          <button type="button" onClick={() => openForm({ baseline: null, context, draft: EMPTY_DRAFT })}>
            Add service
          </button>
        </div>
      )}

      {task.kind === "form" && (
        <ServiceForm
          title={task.edit.baseline ? `Edit ${task.edit.baseline.name}` : "Add a service"}
          submitLabel={task.edit.baseline ? "Save service" : "Add service"}
          draft={task.edit.draft}
          context={task.edit.context}
          errors={errors}
          advisory={hoursAdvisory(parseDuration(task.edit.draft.duration), hours.data)}
          isSaving={create.isPending || update.isPending}
          canSave={canSave(task.edit, task.entered)}
          onChange={(draft) => {
            setErrors(stillRelevant(errors, task.edit.draft, draft));
            setTask({
              kind: "form",
              edit: { ...task.edit, draft },
              // A changed amount has to be checked again.
              entered:
                task.entered && priceText(draft) !== priceText(task.edit.draft)
                  ? { ...task.entered, isChecked: false }
                  : task.entered,
            });
          }}
          // Checked here too: a disabled button alone does not stop every way of submitting a form.
          onSubmit={() => canSave(task.edit, task.entered) && void save(task.edit)}
          onCancel={() => finish(null)}
        >
          {task.entered && hasAmount(task.edit.draft) && (
            <div className="advisory">
              <p>
                You entered this as {task.entered.description} in {task.entered.currency}. The amount was not converted.
              </p>
              <label className="check">
                <input
                  type="checkbox"
                  checked={task.entered.isChecked}
                  onChange={(event) =>
                    task.entered &&
                    setTask({ ...task, entered: { ...task.entered, isChecked: event.target.checked } })
                  }
                />
                I have checked the price in {task.edit.context.currency}
              </label>
            </div>
          )}
          {failed}
        </ServiceForm>
      )}

      {task.kind === "currency-changed" && (
        <CurrencyChanged
          edit={task.edit}
          shop={task.shop}
          onRetry={() => void currencyChanged(task.edit)}
          onReview={(latest) => reviewInNewCurrency(task.edit, latest)}
          onDiscard={() => finish(null)}
        />
      )}

      {task.kind === "stale" && (
        <StaleService
          edit={task.edit}
          latest={task.latest}
          locale={task.shop.locale}
          onRetry={() => task.edit.baseline && void review(task.edit, task.edit.baseline)}
          onKeep={(latest) => openForm(rebase(task.edit, latest, task.shop))}
          onDiscard={() => finish(null)}
        />
      )}

      {task.kind === "gone" && (
        <div className="notice">
          <div role="alert">
            <h2>This service was deleted elsewhere</h2>
            <p>Nothing was saved. Your draft is below, so you can copy it.</p>
          </div>
          <label htmlFor="service-draft">Your draft</label>
          <textarea
            id="service-draft"
            readOnly
            rows={4}
            value={draftAsText(task.edit)}
            onFocus={(event) => event.target.select()}
          />
          <div className="actions">
            <button type="button" onClick={() => openForm({ ...task.edit, baseline: null })}>
              Use as a new service
            </button>
            <button type="button" className="secondary" onClick={() => finish(null)}>
              Discard my draft
            </button>
          </div>
        </div>
      )}

      {task.kind === "delete" && (
        <div role="alertdialog" aria-labelledby="delete-title" aria-describedby="delete-what" className="notice">
          <h2 id="delete-title">Delete this service?</h2>
          <div id="delete-what">
            <p>
              <strong>{describeService(task.service, locale)}</strong>
            </p>
            <p>This is permanent and cannot be undone. Appointments and requests keep the details they recorded.</p>
          </div>
          {failed}
          <div className="actions">
            <button type="button" disabled={remove.isPending} onClick={() => void confirmDelete(task.service)}>
              {remove.isPending ? "Deleting…" : "Delete service"}
            </button>
            <button type="button" className="secondary" disabled={remove.isPending} onClick={() => finish(null)}>
              Keep it
            </button>
          </div>
        </div>
      )}

      {task.kind === "delete-stale" && (
        <StaleDelete
          service={task.service}
          latest={task.latest}
          locale={locale}
          onRetry={() => void reviewDelete(task.service)}
          onReviewed={(latest) => start({ kind: "delete", service: latest })}
          onKeep={() => finish(null)}
        />
      )}

      <ServiceList
        services={services}
        locale={locale}
        actions={(service, description) =>
          isIdle && (
            <>
              <button
                type="button"
                className="secondary"
                aria-label={`Edit ${description}`}
                onClick={() => openForm({ baseline: service, context, draft: toDraft(service, locale) })}
              >
                Edit
              </button>
              <button
                type="button"
                className="secondary"
                aria-label={`Delete ${description}`}
                onClick={() => start({ kind: "delete", service })}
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

function priceText({ priceKind: kind, fixed, min, max }: ServiceEdit["draft"]): string {
  return JSON.stringify(kind === "fixed" ? [kind, fixed] : kind === "range" ? [kind, min, max] : [kind]);
}

/** Drops the messages about what was just changed. The price fields are checked together. */
function stillRelevant(errors: ServiceErrors, before: ServiceDraft, after: ServiceDraft): ServiceErrors {
  const isPriceChanged = priceText(before) !== priceText(after);
  const isStale: Record<keyof ServiceDraft, boolean> = {
    name: before.name !== after.name,
    duration: before.duration !== after.duration,
    priceKind: isPriceChanged,
    fixed: isPriceChanged,
    min: isPriceChanged,
    max: isPriceChanged,
  };
  return Object.fromEntries(Object.entries(errors).filter(([field]) => !isStale[field as keyof ServiceDraft]));
}

function canSave(edit: ServiceEdit, entered: EnteredPrice | null): boolean {
  if (entered && hasAmount(edit.draft) && !entered.isChecked) return false;
  return !edit.baseline || isChanged(edit, edit.baseline);
}

interface CurrencyChangedProps {
  edit: ServiceEdit;
  shop: PriceContext | null;
  onRetry: () => void;
  onReview: (shop: PriceContext) => void;
  onDiscard: () => void;
}

function CurrencyChanged({ edit, shop, onRetry, onReview, onDiscard }: CurrencyChangedProps) {
  const saw = edit.context.currency;
  return (
    <div className="notice">
      <div role="alert">
        <h2>The shop’s currency changed while you were editing</h2>
        <p>
          Nothing was saved, and your draft is kept. You entered <strong>{describeDraftPrice(edit)}</strong> when the
          shop used {saw}. {shop ? `It now uses ${shop.currency}.` : "The new currency could not be loaded."}
        </p>
        <p>Amounts are never converted.</p>
      </div>
      <div className="actions">
        {shop ? (
          <button type="button" onClick={() => onReview(shop)}>
            Review the price in {shop.currency}
          </button>
        ) : (
          <button type="button" onClick={onRetry}>
            Load the shop’s currency
          </button>
        )}
        <button type="button" className="secondary" onClick={onDiscard}>
          Discard my changes
        </button>
      </div>
    </div>
  );
}

interface StaleServiceProps {
  edit: ServiceEdit;
  latest: Service | null;
  locale: string;
  onRetry: () => void;
  onKeep: (latest: Service) => void;
  onDiscard: () => void;
}

function StaleService({ edit, latest, locale, onRetry, onKeep, onDiscard }: StaleServiceProps) {
  if (!latest || !edit.baseline) {
    return (
      <div role="alert" className="notice">
        <h2>The service was changed since you opened it</h2>
        <p>Nothing was saved, and your draft is kept. The latest service could not be loaded.</p>
        <div className="actions">
          <button type="button" onClick={onRetry}>
            Load the latest service
          </button>
        </div>
      </div>
    );
  }

  const mine = changes(edit, edit.baseline);
  const theirs = savedChanges(edit.baseline, latest);
  const duration = parseDuration(edit.draft.duration);
  const rows = [
    { label: "Service name", draft: edit.draft.name.trim(), saved: latest.name, field: "name" as const },
    {
      label: "Duration",
      draft: duration === null ? edit.draft.duration : describeDuration(duration),
      saved: describeDuration(latest.durationMinutes),
      field: "duration" as const,
    },
    {
      label: "Price",
      draft: describeDraftPrice(edit),
      saved: describePrice(priceOf(latest), locale),
      field: "price" as const,
    },
  ];
  return (
    <div className="notice">
      <div role="alert">
        <h2>The service was changed since you opened it</h2>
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
                {row.draft} {mine[row.field] && <span className="tag">your change</span>}
              </td>
              <td>
                {row.saved} {theirs[row.field] && <span className="tag">changed elsewhere</span>}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
      <p>
        Keeping your changes puts them on top of the saved service and leaves everything else as it is saved now. You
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
  service: Service;
  latest: Service | null;
  locale: string;
  onRetry: () => void;
  onReviewed: (latest: Service) => void;
  onKeep: () => void;
}

/** Leads back to the confirmation with the latest values. It never deletes by itself. */
function StaleDelete({ service, latest, locale, onRetry, onReviewed, onKeep }: StaleDeleteProps) {
  return (
    <div className="notice">
      <div role="alert">
        <h2>The service was changed since you chose to delete it</h2>
        <p>Nothing was deleted.{latest ? " Check what it is now." : " The latest service could not be loaded."}</p>
      </div>
      {latest && (
        <dl className="settings">
          <dt>You chose</dt>
          <dd>{describeService(service, locale)}</dd>
          <dt>Saved now</dt>
          <dd>{describeService(latest, locale)}</dd>
        </dl>
      )}
      <div className="actions">
        {latest ? (
          <button type="button" onClick={() => onReviewed(latest)}>
            Review deletion again
          </button>
        ) : (
          <button type="button" onClick={onRetry}>
            Load the latest service
          </button>
        )}
        <button type="button" className="secondary" onClick={onKeep}>
          Keep it
        </button>
      </div>
    </div>
  );
}

/** The server's field names beside the inputs they belong to. Price fields are already checked here. */
function toFieldErrors({ errors }: ApiError): ServiceErrors {
  const found: ServiceErrors = {};
  const name = errors.name?.[0];
  const duration = errors.durationMinutes?.[0];
  const price = errors.priceMin?.[0] ?? errors.priceMax?.[0] ?? errors.currency?.[0];
  if (name) found.name = name;
  if (duration) found.duration = duration;
  if (price) found.priceKind = price;
  return found;
}
