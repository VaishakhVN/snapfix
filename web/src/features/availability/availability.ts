import { apiFetch, type Availability, type AvailableSlot, type Service } from "../../api/client";
import { formatDate, formatMinute } from "../../format";

export const PAGE_DATES = 7;

/** Shop-local dates, inclusive. */
export interface DateRange {
  readonly from: string;
  readonly to: string;
}

/** One question to the server. Without a range, the server decides which dates start today. */
export interface AvailabilityRequest {
  readonly serviceId: string;
  readonly range: DateRange | null;
  /** The pages Previous goes back through, nearest last. */
  readonly earlier: readonly DateRange[];
}

// Not cached: a slot from an earlier answer must never look current.

export const fetchServices = () => apiFetch<Service[]>("/api/shop/services");

export function fetchAvailability({ serviceId, range }: AvailabilityRequest): Promise<Availability> {
  const query = new URLSearchParams({ serviceId, ...range });
  return apiFetch<Availability>(`/api/availability?${query.toString()}`);
}

// --- Dates. Calendar arithmetic only: neither the browser's date nor its time zone is used. ---

export function addDays(date: string, days: number): string {
  const time = new Date(`${date}T00:00:00Z`);
  time.setUTCDate(time.getUTCDate() + days);
  return time.toISOString().slice(0, 10);
}

// ISO dates sort as text.
const later = (a: string, b: string) => (a > b ? a : b);
const sooner = (a: string, b: string) => (a < b ? a : b);

/** The requested dates inside the latest bookable window, or null when none is left. */
export function visibleRange(answer: Availability): DateRange | null {
  const from = later(answer.from, answer.bookableFrom);
  const to = sooner(answer.to, answer.bookableTo);
  return from <= to ? { from, to } : null;
}

export function datesIn({ from, to }: DateRange): string[] {
  const dates: string[] = [];
  for (let date = from; date <= to; date = addDays(date, 1)) dates.push(date);
  return dates;
}

export function nextPage(request: AvailabilityRequest, answer: Availability): AvailabilityRequest | null {
  if (answer.to >= answer.bookableTo) return null;
  const from = addDays(answer.to, 1);
  return {
    serviceId: request.serviceId,
    range: { from, to: sooner(addDays(from, PAGE_DATES - 1), answer.bookableTo) },
    earlier: [...request.earlier, { from: answer.from, to: answer.to }],
  };
}

/** The preceding page, unless every date on it has expired. */
export function previousPage(request: AvailabilityRequest, answer: Availability): AvailabilityRequest | null {
  const range = request.earlier.at(-1);
  if (!range || range.to < answer.bookableFrom) return null;
  return { serviceId: request.serviceId, range, earlier: request.earlier.slice(0, -1) };
}

// --- Times. Read from the server's text and never converted. ---

export interface LocalTime {
  readonly date: string;
  readonly minute: number;
  readonly offset: string;
}

export function parseLocalTime(text: string): LocalTime {
  const match = /^(\d{4}-\d{2}-\d{2})T(\d{2}):(\d{2}):00(?:\.0+)?(Z|[+-]\d{2}:\d{2})$/.exec(text);
  const [, date, hour, minute, offset] = match ?? [];
  if (!date || !hour || !minute || !offset) throw new Error(`Not a local time with an offset: ${text}`);
  return { date, minute: Number(hour) * 60 + Number(minute), offset: offset === "Z" ? "+00:00" : offset };
}

export function startDate(slot: AvailableSlot): string {
  return parseLocalTime(slot.start).date;
}

export function describeSlot(slot: AvailableSlot, locale: string): string {
  const start = parseLocalTime(slot.start);
  const end = parseLocalTime(slot.end);
  const endDate = end.date === start.date ? "" : ` ${formatDate(end.date, locale)}`;
  return `${describeTime(start, slot.startIsAmbiguous, locale)} – ${describeTime(end, slot.endIsAmbiguous, locale)}${endDate}`;
}

function describeTime(time: LocalTime, isAmbiguous: boolean, locale: string): string {
  const clock = formatMinute(time.minute, locale);
  return isAmbiguous ? `${clock} UTC${time.offset.replace("-", "−")}` : clock;
}

export function describeRange({ from, to }: DateRange, locale: string): string {
  return from === to ? formatDate(from, locale) : `${formatDate(from, locale)} – ${formatDate(to, locale)}`;
}
