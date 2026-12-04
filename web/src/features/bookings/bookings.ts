import { useQuery, useQueryClient } from "@tanstack/react-query";
import {
  ApiError,
  apiFetch,
  type AppointmentList,
  type BookingInterval,
  type BookingTerms,
  type ProposalList,
  type Service,
} from "../../api/client";
import {
  CHANGES_NOT_ACCEPTED,
  CONTACT_OPTED_OUT,
  PROPOSAL_DECIDED,
  SERVICE_UNAVAILABLE,
  SHOP_CONFIGURATION,
  SLOT_UNAVAILABLE,
  TERMS_CHANGED,
} from "../../api/problemTypes";
import { formatDate, formatMinute } from "../../format";
import { parseLocalTime } from "../availability/availability";
import { polling, withTimeout } from "../inbox/inbox";
import { describeDuration, describePrice } from "../services/serviceDraft";
import { servicesQueryKey } from "../services/services";
import { shopQueryKey } from "../shop/shop";

const bookingsQueryKey = ["bookings"] as const;

/** The shop's, or one conversation's. */
const filter = (conversationId: string | undefined) =>
  conversationId === undefined ? "" : `?conversationId=${encodeURIComponent(conversationId)}`;

export function useProposals(conversationId: string | undefined) {
  return useQuery({
    queryKey: [...bookingsQueryKey, "proposals", conversationId ?? null],
    queryFn: ({ signal }) =>
      apiFetch<ProposalList>(`/api/proposals${filter(conversationId)}`, { signal: withTimeout(signal) }),
    ...polling,
  });
}

export function useAppointments(conversationId: string | undefined) {
  return useQuery({
    queryKey: [...bookingsQueryKey, "appointments", conversationId ?? null],
    queryFn: ({ signal }) =>
      apiFetch<AppointmentList>(`/api/appointments${filter(conversationId)}`, { signal: withTimeout(signal) }),
    ...polling,
  });
}

/** Reads everything that a decision depends on again, and waits for it. */
export function useRefreshBookings() {
  const queryClient = useQueryClient();
  return () =>
    Promise.all(
      [bookingsQueryKey, servicesQueryKey, shopQueryKey].map((queryKey) => queryClient.invalidateQueries({ queryKey })),
    );
}

// --- Terms and times ---

export const termsOf = (service: Service): BookingTerms => ({
  name: service.name,
  durationMinutes: service.durationMinutes,
  estimateKind: service.priceMin === null ? "Unpriced" : "Priced",
  estimateMin: service.priceMin,
  estimateMax: service.priceMax,
  estimateCurrency: service.currency,
});

export const isSameTerms = (a: BookingTerms, b: BookingTerms) =>
  a.name === b.name &&
  a.durationMinutes === b.durationMinutes &&
  a.estimateKind === b.estimateKind &&
  a.estimateMin === b.estimateMin &&
  a.estimateMax === b.estimateMax &&
  a.estimateCurrency === b.estimateCurrency;

export function describeTerms(terms: BookingTerms, locale: string): string {
  const { estimateMin: min, estimateMax: max, estimateCurrency: currency } = terms;
  const price = min !== null && max !== null && currency !== null ? { min, max, currency } : null;
  return `${terms.name}, ${describeDuration(terms.durationMinutes)}, ${describePrice(price, locale)}`;
}

/** As recorded, with the offsets that the shop's clock had. Never converted. */
export function describeInterval({ startsAt, endsAt, timeZone }: BookingInterval, locale: string): string {
  const start = parseLocalTime(startsAt);
  const end = parseLocalTime(endsAt);
  const clock = ({ minute, offset }: typeof start) => `${formatMinute(minute, locale)} (UTC${offset.replace("-", "−")})`;
  const endDate = end.date === start.date ? "" : `${formatDate(end.date, locale)}, `;
  return `${formatDate(start.date, locale)}, ${clock(start)} – ${endDate}${clock(end)}, ${timeZone}`;
}

// --- What the server answered ---

export type Refusal = "decided" | "service" | "slot" | "terms" | "changes" | "opted-out" | "other";

/** Why a confirmation was refused, and what to do about it. */
export function readRefusal(error: unknown): { kind: Refusal; message: string } {
  const { status, type } = error instanceof ApiError ? error : { status: 0, type: undefined };
  if (status === 404) return { kind: "decided", message: "This request no longer exists." };
  if (status === 401) return { kind: "other", message: "Your session has ended. Sign in again." };
  switch (type) {
    case PROPOSAL_DECIDED:
      return { kind: "decided", message: "This request was already decided, or the customer replaced it." };
    case SERVICE_UNAVAILABLE:
      return { kind: "service", message: "This service is not offered any more. Choose another." };
    case SLOT_UNAVAILABLE:
      return { kind: "slot", message: "This time is not available any more. Choose another." };
    case TERMS_CHANGED:
      return { kind: "terms", message: "The service changed while you were reviewing. Check the latest terms." };
    case CHANGES_NOT_ACCEPTED:
      return { kind: "changes", message: "This differs from what the customer saw. Nothing was booked." };
    case CONTACT_OPTED_OUT:
      return { kind: "opted-out", message: "The customer has opted out of messages. Nothing was booked." };
    case SHOP_CONFIGURATION:
      return { kind: "other", message: "The shop’s settings have an error. Nothing was booked." };
    default:
      return {
        kind: "other",
        message: "Could not tell whether this was saved. Trying again is safe: nothing is booked twice.",
      };
  }
}

export function describeConfirmation(confirmation: string): string {
  switch (confirmation) {
    case "None":
      return "Booked without a message";
    case "Queued":
      return "Confirmation queued";
    case "MayBeDelivered":
      return "Confirmation may have been delivered";
    case "Sent":
      return "Confirmation sent";
    case "NotSent":
      return "Confirmation not sent";
    default:
      return confirmation;
  }
}

const WARNINGS: Readonly<Record<string, string>> = {
  OutsideHours: "Outside the opening hours now",
  Closed: "The shop is closed then",
  OverCapacity: "More appointments than benches",
  TimeZoneChanged: "The shop’s time zone has changed since",
  OffsetChanged: "The shop’s clock at that time has changed since",
  ServiceArchived: "This service is not offered any more",
  ServiceChanged: "The service has changed since",
};

export const describeWarning = (warning: string) => WARNINGS[warning] ?? warning;
