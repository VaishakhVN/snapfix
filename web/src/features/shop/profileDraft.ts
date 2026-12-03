import type { Shop, UpdateShopRequest } from "../../api/client";

/** The form's text values. Capacity stays text until it is validated. */
export interface ProfileDraft {
  name: string;
  timeZone: string;
  currency: string;
  locale: string;
  capacity: string;
}

export type ProfileField = keyof ProfileDraft;

/** A draft together with the exact data and version it was based on. They only ever move together. */
export interface ProfileEdit {
  readonly baseline: Shop;
  readonly draft: ProfileDraft;
}

export const PROFILE_FIELDS: readonly { field: ProfileField; label: string }[] = [
  { field: "name", label: "Shop name" },
  { field: "timeZone", label: "Time zone" },
  { field: "currency", label: "Currency" },
  { field: "locale", label: "Locale" },
  { field: "capacity", label: "Capacity" },
];

export function toDraft(shop: Shop): ProfileDraft {
  return {
    name: shop.name,
    timeZone: shop.timeZone,
    currency: shop.currency,
    locale: shop.locale,
    capacity: String(shop.capacity),
  };
}

/** The same small clean-up the server does, so equal values compare as equal. */
function normalize(field: ProfileField, value: string): string {
  const text = value.trim();
  if (field === "locale") return text.toLowerCase();
  if (field === "capacity") return /^\d+$/.test(text) ? String(Number(text)) : text;
  return text;
}

/** The fields in which the draft differs from a saved profile. */
export function changedFields(draft: ProfileDraft, saved: Shop): ProfileField[] {
  const other = toDraft(saved);
  return PROFILE_FIELDS.map(({ field }) => field).filter(
    (field) => normalize(field, draft[field]) !== normalize(field, other[field]),
  );
}

/**
 * Carries the owner's own changes over to a newer saved profile. Fields they did not touch take the newer
 * value, so keeping a draft never undoes someone else's change. Baseline and version advance together.
 */
export function rebase(edit: ProfileEdit, latest: Shop): ProfileEdit {
  const draft = toDraft(latest);
  for (const field of changedFields(edit.draft, edit.baseline)) {
    draft[field] = edit.draft[field];
  }
  return { baseline: latest, draft };
}

export function toRequest({ baseline, draft }: ProfileEdit): UpdateShopRequest {
  return {
    name: draft.name.trim(),
    timeZone: draft.timeZone,
    currency: draft.currency.trim(),
    locale: draft.locale.trim(),
    capacity: Number(draft.capacity),
    version: baseline.version,
  };
}

export type FieldErrors = Partial<Record<ProfileField, string>>;

/** Only what the server could not report per field. Everything else is the server's decision. */
export function validate(draft: ProfileDraft): FieldErrors {
  const errors: FieldErrors = {};
  if (!draft.name.trim()) errors.name = "Enter a shop name.";
  const capacity = draft.capacity.trim();
  if (!/^\d+$/.test(capacity) || Number(capacity) < 1 || Number(capacity) > 100) {
    errors.capacity = "Enter a whole number from 1 to 100.";
  }
  return errors;
}
