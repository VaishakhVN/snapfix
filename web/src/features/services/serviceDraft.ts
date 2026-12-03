import type { CreateServiceRequest, Service, WeeklyHours } from "../../api/client";
import { decimalPlaces, exact, formatMoney, parseAmount, toLocaleText } from "../../money";

export const MAX_DURATION = 1440;
export const NAME_MAX_LENGTH = 200;

export type PriceKind = "on-request" | "free" | "fixed" | "range";

/** The form's values. Amounts are text in the shop's locale. Nothing is chosen for the owner. */
export interface ServiceDraft {
  name: string;
  duration: string;
  priceKind: PriceKind | "";
  fixed: string;
  min: string;
  max: string;
}

/**
 * What the amounts in a draft mean. It is fixed when the form opens: if the shop's currency or locale changes
 * meanwhile, the typed text must not silently become a different price.
 */
export interface PriceContext {
  readonly currency: string;
  readonly locale: string;
}

/** A draft with what it was based on. They only ever move together. The baseline is null for a new service. */
export interface ServiceEdit {
  readonly baseline: Service | null;
  readonly context: PriceContext;
  readonly draft: ServiceDraft;
}

export const EMPTY_DRAFT: ServiceDraft = { name: "", duration: "", priceKind: "", fixed: "", min: "", max: "" };

interface Price {
  min: string;
  max: string;
  currency: string;
}

export function priceOf({ priceMin, priceMax, currency }: Service): Price | null {
  return priceMin !== null && priceMax !== null && currency !== null ? { min: priceMin, max: priceMax, currency } : null;
}

export function priceKind(price: Price | null): PriceKind {
  if (!price) return "on-request";
  if (exact(price.min) !== exact(price.max)) return "range";
  return exact(price.min) === 0n ? "free" : "fixed";
}

export function toDraft(service: Service, locale: string): ServiceDraft {
  const price = priceOf(service);
  const kind = priceKind(price);
  const text = (amount: string) => toLocaleText(amount, locale);
  return {
    name: service.name,
    duration: String(service.durationMinutes),
    priceKind: kind,
    fixed: price && kind === "fixed" ? text(price.min) : "",
    min: price && kind === "range" ? text(price.min) : "",
    max: price && kind === "range" ? text(price.max) : "",
  };
}

function amountOf(text: string, { locale, currency }: PriceContext): string | null {
  const parsed = parseAmount(text, locale, currency);
  return "amount" in parsed ? parsed.amount : null;
}

/** The price a draft stands for, "invalid" while it cannot be read, or null for price on request. */
export function draftPrice(draft: ServiceDraft, context: PriceContext): Price | null | "invalid" {
  const { currency } = context;
  switch (draft.priceKind) {
    case "on-request":
      return null;
    case "free":
      return { min: "0", max: "0", currency };
    case "fixed": {
      const amount = amountOf(draft.fixed, context);
      return amount === null ? "invalid" : { min: amount, max: amount, currency };
    }
    case "range": {
      const min = amountOf(draft.min, context);
      const max = amountOf(draft.max, context);
      return min === null || max === null ? "invalid" : { min, max, currency };
    }
    default:
      return "invalid";
  }
}

// --- Validation ---

export type ServiceErrors = Partial<Record<keyof ServiceDraft, string>>;

export function parseDuration(text: string): number | null {
  const trimmed = text.trim();
  return /^\d+$/.test(trimmed) ? Number(trimmed) : null;
}

export function validate({ draft, context }: Pick<ServiceEdit, "draft" | "context">): ServiceErrors {
  const errors: ServiceErrors = {};
  const name = draft.name.trim();
  if (!name) errors.name = "Enter a service name.";
  else if (name.length > NAME_MAX_LENGTH) errors.name = `The name must be at most ${NAME_MAX_LENGTH} characters.`;

  const duration = parseDuration(draft.duration);
  if (duration === null || duration < 1 || duration > MAX_DURATION) {
    errors.duration = `Enter a whole number of minutes from 1 to ${MAX_DURATION}.`;
  }

  const read = (field: "fixed" | "min" | "max"): string | null => {
    const parsed = parseAmount(draft[field], context.locale, context.currency);
    if ("error" in parsed) {
      errors[field] = parsed.error;
      return null;
    }
    return parsed.amount;
  };

  if (draft.priceKind === "") {
    errors.priceKind = "Choose how this service is priced.";
  } else if (draft.priceKind === "fixed") {
    const amount = read("fixed");
    if (amount !== null && exact(amount) === 0n) errors.fixed = "For no charge, choose Free.";
  } else if (draft.priceKind === "range") {
    const min = read("min");
    const max = read("max");
    if (min !== null && max !== null) {
      if (exact(max) < exact(min)) errors.max = "The highest price must not be below the lowest.";
      else if (exact(max) === exact(min)) errors.max = "The prices are the same. Choose Fixed price instead.";
    }
  }
  return errors;
}

/** A validated draft as the API takes it: exact decimal strings and the currency the owner saw. */
export function toRequest({ draft, context }: Pick<ServiceEdit, "draft" | "context">): CreateServiceRequest {
  const price = draftPrice(draft, context);
  if (price === "invalid") throw new Error("Only a valid draft can be sent.");
  return {
    name: draft.name.trim(),
    durationMinutes: Number(draft.duration.trim()),
    priceMin: price?.min ?? null,
    priceMax: price?.max ?? null,
    currency: price?.currency ?? null,
  };
}

// --- Describing a service ---

export const PRICE_LABELS: Readonly<Record<PriceKind, string>> = {
  "on-request": "Price on request",
  free: "Free",
  fixed: "Fixed price",
  range: "Price range",
};

/** The amount, or null for the kinds that have none. */
export function describeAmount(price: Price | null, locale: string): string | null {
  if (!price) return null;
  const kind = priceKind(price);
  if (kind === "free") return null;
  const min = formatMoney(price.min, price.currency, locale);
  return kind === "fixed" ? min : `${min} – ${formatMoney(price.max, price.currency, locale)}`;
}

export function describePrice(price: Price | null, locale: string): string {
  const amount = describeAmount(price, locale);
  const label = PRICE_LABELS[priceKind(price)];
  return amount ? `${label} ${amount}` : label;
}

export function describeDuration(minutes: number): string {
  const hours = Math.floor(minutes / 60);
  const rest = minutes % 60;
  if (hours === 0) return `${rest} min`;
  return rest === 0 ? `${hours} h` : `${hours} h ${rest} min`;
}

export function describeService(service: Service, locale: string): string {
  return `${service.name}, ${describeDuration(service.durationMinutes)}, ${describePrice(priceOf(service), locale)}`;
}

/** What the draft's price says, in the currency and locale it was entered in. */
export function describeDraftPrice({ draft, context }: Pick<ServiceEdit, "draft" | "context">): string {
  const price = draftPrice(draft, context);
  return price === "invalid" ? "" : describePrice(price, context.locale);
}

export function draftAsText(edit: Pick<ServiceEdit, "draft" | "context">): string {
  const duration = parseDuration(edit.draft.duration);
  return [
    edit.draft.name.trim(),
    duration === null ? edit.draft.duration : describeDuration(duration),
    describeDraftPrice(edit),
  ].join("\n");
}

// --- The advisory about opening hours ---

/** Why no time can ever be offered, or null when one can or when the hours are unknown. Never blocks saving. */
export function hoursAdvisory(durationMinutes: number | null, hours: WeeklyHours | undefined): string | null {
  if (durationMinutes === null || !hours) return null;
  if (hours.periods.length === 0) return "No opening hours are set, so no times can be offered yet.";
  const longest = Math.max(...hours.periods.map((period) => period.closesMinute - period.opensMinute));
  return durationMinutes > longest
    ? `Longer than every opening period (the longest is ${describeDuration(longest)}), so no times can be offered.`
    : null;
}

// --- Reviewing a stale edit ---

function samePrice(a: Price | null | "invalid", b: Price | null | "invalid"): boolean {
  if (a === null || b === null || a === "invalid" || b === "invalid") return a === b;
  return a.currency === b.currency && exact(a.min) === exact(b.min) && exact(a.max) === exact(b.max);
}

export interface ServiceChanges {
  readonly name: boolean;
  readonly duration: boolean;
  readonly price: boolean;
}

/** What differs. A price counts as one: mixing two people's halves would invent a range. */
export function changes({ draft, context }: Pick<ServiceEdit, "draft" | "context">, saved: Service): ServiceChanges {
  return {
    name: draft.name.trim() !== saved.name,
    duration: parseDuration(draft.duration) !== saved.durationMinutes,
    price: !samePrice(draftPrice(draft, context), priceOf(saved)),
  };
}

export function isChanged(edit: Pick<ServiceEdit, "draft" | "context">, saved: Service): boolean {
  const { name, duration, price } = changes(edit, saved);
  return name || duration || price;
}

/** What changed between two saved versions. Both are exact, so no locale is involved. */
export function savedChanges(before: Service, after: Service): ServiceChanges {
  return {
    name: before.name !== after.name,
    duration: before.durationMinutes !== after.durationMinutes,
    price: !samePrice(priceOf(before), priceOf(after)),
  };
}

/**
 * Puts the owner's own changes on top of the latest service. Baseline and version advance together. A price
 * the owner entered keeps the currency and locale it was entered in; otherwise the latest price comes with
 * the shop's present ones.
 */
export function rebase(edit: ServiceEdit, latest: Service, shop: PriceContext): ServiceEdit {
  const mine = edit.baseline ? changes(edit, edit.baseline) : { name: true, duration: true, price: true };
  const context = mine.price ? edit.context : shop;
  const saved = toDraft(latest, context.locale);
  return {
    baseline: latest,
    context,
    draft: {
      ...(mine.price ? edit.draft : saved),
      name: mine.name ? edit.draft.name : saved.name,
      duration: mine.duration ? edit.draft.duration : saved.duration,
    },
  };
}

/** Whether the draft carries an amount that a currency change would reinterpret. Free is free in any currency. */
export function hasAmount(draft: ServiceDraft): boolean {
  return draft.priceKind === "fixed" || draft.priceKind === "range";
}

export function decimalsHint(currency: string): string {
  const decimals = decimalPlaces(currency);
  return decimals === 0 ? "no decimals" : `at most ${decimals} decimals`;
}

/** The server's order. */
export function compareServices(a: Service, b: Service): number {
  return a.name.localeCompare(b.name) || a.id.localeCompare(b.id);
}
