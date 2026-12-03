import type { Closure, CreateClosureRequest } from "../../api/client";
import { END_OF_DAY, formatDate, formatMinute, parseTime, timeText } from "../../format";

export const MAX_DATES = 366;
export const REASON_MAX_LENGTH = 200;

export type ClosureKind = "all-day" | "partial";

/** The form's values. Nothing is chosen for the owner: the kind starts empty. */
export interface ClosureDraft {
  kind: ClosureKind | "";
  /** The first date, or the only date of a partial closure. */
  firstDate: string;
  lastDate: string;
  starts: string;
  ends: string;
  /** Ending at 24:00, which a time input cannot express. */
  untilMidnight: boolean;
  reason: string;
}

/** A draft together with the exact closure and version it was based on. They only ever move together. */
export interface ClosureEdit {
  readonly baseline: Closure;
  readonly draft: ClosureDraft;
}

export const EMPTY_DRAFT: ClosureDraft = {
  kind: "",
  firstDate: "",
  lastDate: "",
  starts: "",
  ends: "",
  untilMidnight: false,
  reason: "",
};

export function toDraft(closure: Closure): ClosureDraft {
  const { startMinute, endMinute } = closure;
  const isPartial = startMinute !== null && endMinute !== null;
  return {
    kind: isPartial ? "partial" : "all-day",
    firstDate: closure.firstDate,
    lastDate: closure.lastDate,
    starts: isPartial ? timeText(startMinute) : "",
    ends: isPartial && endMinute !== END_OF_DAY ? timeText(endMinute) : "",
    untilMidnight: endMinute === END_OF_DAY,
    reason: closure.reason ?? "",
  };
}

type When = Pick<Closure, "firstDate" | "lastDate" | "startMinute" | "endMinute">;

/** When a validated draft is closed. A partial closure is always on one date. */
function toWhen(draft: ClosureDraft): When {
  if (draft.kind === "partial") {
    return {
      firstDate: draft.firstDate,
      lastDate: draft.firstDate,
      startMinute: parseTime(draft.starts),
      endMinute: draft.untilMidnight ? END_OF_DAY : parseTime(draft.ends),
    };
  }
  return { firstDate: draft.firstDate, lastDate: draft.lastDate, startMinute: null, endMinute: null };
}

function toReason(draft: ClosureDraft): string | null {
  return draft.reason.trim() || null;
}

export function toRequest(draft: ClosureDraft): CreateClosureRequest {
  return { ...toWhen(draft), reason: toReason(draft) };
}

// --- Validation: the same rules as the server ---

export type ClosureErrors = Partial<Record<keyof ClosureDraft, string>>;

function dayNumber(date: string): number {
  return Date.parse(`${date}T00:00:00Z`) / 86_400_000;
}

export function dateCount(firstDate: string, lastDate: string): number {
  return dayNumber(lastDate) - dayNumber(firstDate) + 1;
}

export function validate(draft: ClosureDraft): ClosureErrors {
  const errors: ClosureErrors = {};
  if (draft.kind === "") {
    errors.kind = "Choose all day or part of one day.";
  } else if (!draft.firstDate) {
    errors.firstDate = draft.kind === "all-day" ? "Enter the first closed date." : "Enter the date.";
  }

  if (draft.kind === "all-day") {
    if (!draft.lastDate) {
      errors.lastDate = "Enter the last closed date. Use the same date for a single day.";
    } else if (draft.firstDate) {
      const count = dateCount(draft.firstDate, draft.lastDate);
      if (count < 1) errors.lastDate = "The last date must not be before the first.";
      else if (count > MAX_DATES) errors.lastDate = `A closure can cover at most ${MAX_DATES} dates.`;
    }
  }

  if (draft.kind === "partial") {
    const { startMinute, endMinute } = toWhen(draft);
    if (startMinute === null) errors.starts = "Enter when the closure starts.";
    if (endMinute === null) {
      errors.ends = "Enter when the closure ends.";
    } else if (endMinute === 0) {
      errors.ends = "To end at the end of the day, tick “Ends at midnight”.";
    } else if (startMinute !== null && startMinute >= endMinute) {
      errors.ends = "The end must be after the start, on the same day.";
    }
  }

  if (draft.reason.trim().length > REASON_MAX_LENGTH) {
    errors.reason = `The reason must be at most ${REASON_MAX_LENGTH} characters.`;
  }
  return errors;
}

// --- Describing a closure exactly ---

export function describeWhen(when: When, locale: string): string {
  const first = formatDate(when.firstDate, locale);
  if (when.startMinute !== null && when.endMinute !== null) {
    return `${first}, ${formatMinute(when.startMinute, locale)} – ${formatMinute(when.endMinute, locale)}`;
  }
  if (when.firstDate === when.lastDate) return `${first}, all day`;
  const count = dateCount(when.firstDate, when.lastDate);
  return `${first} – ${formatDate(when.lastDate, locale)}, all day (${count} dates)`;
}

export function describeDraft(draft: ClosureDraft, locale: string): string {
  return describeWhen(toWhen(draft), locale);
}

/** Plain text of a validated draft, for copying. */
export function draftAsText(draft: ClosureDraft, locale: string): string {
  const reason = toReason(draft);
  return reason ? `${describeDraft(draft, locale)}\nInternal reason: ${reason}` : describeDraft(draft, locale);
}

// --- Reviewing a stale edit ---

function sameWhen(a: When, b: When): boolean {
  return (
    a.firstDate === b.firstDate &&
    a.lastDate === b.lastDate &&
    a.startMinute === b.startMinute &&
    a.endMinute === b.endMinute
  );
}

export interface ClosureChanges {
  readonly when: boolean;
  readonly reason: boolean;
}

/** What differs. Dates and times count as one: mixing two people's halves would invent a closure. */
export function changes(draft: ClosureDraft, saved: Closure): ClosureChanges {
  return { when: !sameWhen(toWhen(draft), saved), reason: toReason(draft) !== saved.reason };
}

export function isChanged(draft: ClosureDraft, saved: Closure): boolean {
  const { when, reason } = changes(draft, saved);
  return when || reason;
}

/**
 * Puts the owner's own changes on top of the latest closure and leaves the rest as it is saved now.
 * Baseline and version advance together.
 */
export function rebase({ baseline, draft }: ClosureEdit, latest: Closure): ClosureEdit {
  const mine = changes(draft, baseline);
  const saved = toDraft(latest);
  return {
    baseline: latest,
    draft: {
      ...(mine.when ? draft : saved),
      reason: mine.reason ? draft.reason : saved.reason,
    },
  };
}

/** The server's order: earliest first. */
export function compareClosures(a: Closure, b: Closure): number {
  return (
    a.firstDate.localeCompare(b.firstDate) ||
    (a.startMinute ?? 0) - (b.startMinute ?? 0) ||
    a.id.localeCompare(b.id)
  );
}
