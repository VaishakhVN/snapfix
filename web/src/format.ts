/** Dates and times as the shop's locale writes them. The API sends local dates and minutes after midnight. */

export const END_OF_DAY = 1440;

/** "HH:MM", as time inputs use it. */
export function timeText(minute: number): string {
  return `${String(Math.floor(minute / 60)).padStart(2, "0")}:${String(minute % 60).padStart(2, "0")}`;
}

export function parseTime(text: string): number | null {
  const match = /^([01]\d|2[0-3]):([0-5]\d)$/.exec(text);
  return match ? Number(match[1]) * 60 + Number(match[2]) : null;
}

/** A time of day. The end of the day reads "midnight", unlike an opening at 00:00. */
export function formatMinute(minute: number, locale: string): string {
  if (minute === END_OF_DAY) return "midnight";
  return format(Date.UTC(2026, 0, 1, 0, minute), locale, { hour: "numeric", minute: "2-digit" });
}

/** A calendar date such as "2026-06-01". It has no time zone, so none is applied. */
export function formatDate(date: string, locale: string): string {
  return format(Date.parse(`${date}T00:00:00Z`), locale, {
    weekday: "short",
    year: "numeric",
    month: "short",
    day: "numeric",
  });
}

function format(time: number, locale: string, options: Intl.DateTimeFormatOptions): string {
  let formatter: Intl.DateTimeFormat;
  try {
    formatter = new Intl.DateTimeFormat(locale, { ...options, timeZone: "UTC" });
  } catch {
    formatter = new Intl.DateTimeFormat("en", { ...options, timeZone: "UTC" });
  }
  // ICU separates "9:00" and "AM" with a narrow no-break space.
  return formatter.format(time).replaceAll(String.fromCharCode(0x202f), " ");
}
