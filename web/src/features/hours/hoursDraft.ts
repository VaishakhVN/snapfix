import type { WeeklyHours, WeeklyPeriod } from "../../api/client";

export const END_OF_DAY = 1440;
export const MAX_PERIODS = 4;

/** ISO weekdays: 1 is Monday. */
export const WEEKDAYS = [
  { weekday: 1, name: "Monday" },
  { weekday: 2, name: "Tuesday" },
  { weekday: 3, name: "Wednesday" },
  { weekday: 4, name: "Thursday" },
  { weekday: 5, name: "Friday" },
  { weekday: 6, name: "Saturday" },
  { weekday: 7, name: "Sunday" },
] as const;

/** One row of the form. Times are "HH:MM", or empty while incomplete. */
export interface PeriodDraft {
  id: string;
  opens: string;
  closes: string;
  /** Closing at 24:00, which a time input cannot express. */
  untilMidnight: boolean;
}

export type WeekDraft = Readonly<Record<number, readonly PeriodDraft[]>>;

/** A draft together with the exact week and version it was based on. They only ever move together. */
export interface HoursEdit {
  readonly baseline: WeeklyHours;
  readonly draft: WeekDraft;
}

interface Range {
  opens: number;
  closes: number;
}

// --- Times ---

function toText(minute: number): string {
  return `${String(Math.floor(minute / 60)).padStart(2, "0")}:${String(minute % 60).padStart(2, "0")}`;
}

function toMinute(text: string): number | null {
  const match = /^([01]\d|2[0-3]):([0-5]\d)$/.exec(text);
  return match ? Number(match[1]) * 60 + Number(match[2]) : null;
}

/** A time as the shop's locale writes it. The end of the day reads "midnight", unlike an opening at 00:00. */
export function formatMinute(minute: number, locale: string): string {
  if (minute === END_OF_DAY) return "midnight";
  const options: Intl.DateTimeFormatOptions = { hour: "numeric", minute: "2-digit", timeZone: "UTC" };
  const date = Date.UTC(2026, 0, 1, 0, minute);
  let text: string;
  try {
    text = new Intl.DateTimeFormat(locale, options).format(date);
  } catch {
    text = new Intl.DateTimeFormat("en", options).format(date);
  }
  // ICU separates "9:00" and "AM" with a narrow no-break space.
  return text.replaceAll(String.fromCharCode(0x202f), " ");
}

export function formatRange({ opens, closes }: Range, locale: string): string {
  return `${formatMinute(opens, locale)} – ${formatMinute(closes, locale)}`;
}

// --- Days ---

export function savedRanges(periods: readonly WeeklyPeriod[], weekday: number): Range[] {
  return periods
    .filter((period) => period.weekday === weekday)
    .map((period) => ({ opens: period.opensMinute, closes: period.closesMinute }))
    .sort(byTime);
}

export function dayText(ranges: readonly Range[], locale: string): string {
  return ranges.length === 0 ? "Closed" : ranges.map((range) => formatRange(range, locale)).join(", ");
}

function byTime(a: Range, b: Range): number {
  return a.opens - b.opens || a.closes - b.closes;
}

function toRange(period: PeriodDraft): Range | null {
  const opens = toMinute(period.opens);
  const closes = period.untilMidnight ? END_OF_DAY : toMinute(period.closes);
  return opens === null || closes === null ? null : { opens, closes };
}

function draftRanges(periods: readonly PeriodDraft[]): Range[] {
  return periods
    .map(toRange)
    .filter((range) => range !== null)
    .sort(byTime);
}

/** A draft day in readable times, or null while it is closed, incomplete or has a period that ends too early. */
export function draftSummary(periods: readonly PeriodDraft[], locale: string): string | null {
  const ranges = draftRanges(periods);
  const isReadable = ranges.length === periods.length && ranges.every((range) => range.opens < range.closes);
  return isReadable && ranges.length > 0 ? dayText(ranges, locale) : null;
}

/** The ranges a validated draft day stands for, earliest first. */
export function rangesOf(draft: WeekDraft, weekday: number): Range[] {
  return draftRanges(draft[weekday] ?? []);
}

function sameDay(a: readonly Range[], b: readonly Range[]): boolean {
  return a.length === b.length && a.every((range, i) => range.opens === b[i]?.opens && range.closes === b[i]?.closes);
}

// --- Drafts ---

function toPeriodDrafts(ranges: readonly Range[], weekday: number): PeriodDraft[] {
  return ranges.map((range, index) => ({
    id: `${weekday}-${index}`,
    opens: toText(range.opens),
    closes: range.closes === END_OF_DAY ? "" : toText(range.closes),
    untilMidnight: range.closes === END_OF_DAY,
  }));
}

export function toDraft(hours: WeeklyHours): WeekDraft {
  return Object.fromEntries(
    WEEKDAYS.map(({ weekday }) => [weekday, toPeriodDrafts(savedRanges(hours.periods, weekday), weekday)]),
  );
}

export function isChanged({ baseline, draft }: HoursEdit): boolean {
  return WEEKDAYS.some(({ weekday }) => {
    const day = draft[weekday] ?? [];
    const ranges = draftRanges(day);
    // A row that is still incomplete is a change too: it must not be dropped silently.
    return ranges.length !== day.length || !sameDay(ranges, savedRanges(baseline.periods, weekday));
  });
}

export function toPeriods(draft: WeekDraft): WeeklyPeriod[] {
  return WEEKDAYS.flatMap(({ weekday }) =>
    rangesOf(draft, weekday).map(({ opens, closes }) => ({ weekday, opensMinute: opens, closesMinute: closes })),
  );
}

// --- Validation: the same rules as the server, said per day ---

export type DayErrors = Readonly<Record<number, readonly string[]>>;

export function validate(draft: WeekDraft, locale: string): DayErrors {
  const errors: Record<number, string[]> = {};
  for (const { weekday, name } of WEEKDAYS) {
    const found = dayErrors(draft[weekday] ?? [], name, locale);
    if (found.length > 0) errors[weekday] = found;
  }
  return errors;
}

function dayErrors(periods: readonly PeriodDraft[], name: string, locale: string): string[] {
  const errors: string[] = [];
  const valid: Range[] = [];
  periods.forEach((period, index) => {
    const range = toRange(period);
    if (!range) {
      errors.push(`${name}, period ${index + 1}: enter both an opening and a closing time.`);
    } else if (range.closes === 0) {
      errors.push(`${name}, period ${index + 1}: to close at the end of the day, tick “Closes at midnight”.`);
    } else if (range.opens >= range.closes) {
      errors.push(`${name}, period ${index + 1}: the closing time must be after the opening time, on the same day.`);
    } else {
      valid.push(range);
    }
  });

  if (periods.length > MAX_PERIODS) errors.push(`${name}: at most ${MAX_PERIODS} periods are allowed.`);

  // Every pair, because one long period can overlap several later ones.
  valid.sort(byTime);
  valid.forEach((a, i) => {
    for (const b of valid.slice(i + 1)) {
      if (b.opens < a.closes) {
        errors.push(`${name}: ${formatRange(a, locale)} overlaps ${formatRange(b, locale)}.`);
      } else if (b.opens === a.closes) {
        const combined = formatRange({ opens: a.opens, closes: b.closes }, locale);
        errors.push(
          `${name}: ${formatRange(a, locale)} and ${formatRange(b, locale)} touch. Combine them into one period, ${combined}.`,
        );
      }
    }
  });
  return errors;
}

// --- Reviewing a stale edit, weekday by weekday ---

export type DayOutcome = "unchanged" | "latest" | "draft" | "same" | "conflict";

export interface DayReview {
  readonly weekday: number;
  readonly name: string;
  readonly outcome: DayOutcome;
  readonly mine: readonly Range[];
  readonly latest: readonly Range[];
}

/** Compares what the draft was based on, what is saved now, and the draft, using sorted times. */
export function review({ baseline, draft }: HoursEdit, latest: WeeklyHours): DayReview[] {
  return WEEKDAYS.map(({ weekday, name }) => {
    const original = savedRanges(baseline.periods, weekday);
    const saved = savedRanges(latest.periods, weekday);
    const mine = rangesOf(draft, weekday);
    const iChanged = !sameDay(original, mine);
    const theyChanged = !sameDay(original, saved);

    let outcome: DayOutcome = "unchanged";
    if (iChanged && theyChanged) outcome = sameDay(mine, saved) ? "same" : "conflict";
    else if (iChanged) outcome = "draft";
    else if (theyChanged) outcome = "latest";

    return { weekday, name, outcome, mine, latest: saved };
  });
}

export type Choice = "mine" | "latest";

/**
 * The reviewed week. Baseline and version advance together to the week that was reviewed; otherwise an
 * accepted change would look like the owner's own in a second conflict. Every conflict needs a choice.
 */
export function resolve(
  days: readonly DayReview[],
  choices: Readonly<Record<number, Choice>>,
  latest: WeeklyHours,
): HoursEdit {
  const draft = Object.fromEntries(
    days.map((day) => {
      const choice = day.outcome === "conflict" ? choices[day.weekday] : day.outcome === "draft" ? "mine" : "latest";
      if (!choice) throw new Error(`No choice was made for ${day.name}.`);
      return [day.weekday, toPeriodDrafts(choice === "mine" ? day.mine : day.latest, day.weekday)];
    }),
  );
  return { baseline: latest, draft };
}
