import { useId, useState } from "react";
import { useQuery } from "@tanstack/react-query";
import type { Availability, AvailableSlot, BookingInterval } from "../../api/client";
import { formatDate } from "../../format";
import {
  describeSlot,
  fetchAvailability,
  nextPage,
  previousPage,
  startDate,
  type AvailabilityRequest,
} from "../availability/availability";
import { describeDuration } from "../services/serviceDraft";
import { useServices } from "../services/services";

export interface Choice {
  readonly serviceId: string;
  readonly time: BookingInterval;
}

interface TimePickerProps {
  serviceId: string;
  locale: string;
  onChoose: (choice: Choice) => void;
}

/** Every time is calculated by the server, and judged again when it is booked. */
export function TimePicker({ serviceId, locale, onChoose }: TimePickerProps) {
  const selectId = useId();
  const services = useServices();
  const [request, setRequest] = useState<AvailabilityRequest>({ serviceId, range: null, earlier: [] });
  const isOffered = services.data?.some((service) => service.id === request.serviceId) ?? false;
  const query = useQuery({
    queryKey: ["times", request],
    queryFn: () => fetchAvailability(request),
    enabled: isOffered,
    staleTime: 0,
    gcTime: 0,
    retry: false,
  });
  const answer = query.isFetching || query.isError ? undefined : query.data;
  const previous = answer ? previousPage(request, answer) : null;
  const next = answer ? nextPage(request, answer) : null;

  return (
    <div className="notice neutral">
      <div className="field">
        <label htmlFor={selectId}>Service</label>
        <select
          id={selectId}
          value={isOffered ? request.serviceId : ""}
          onChange={(event) => setRequest({ serviceId: event.target.value, range: null, earlier: [] })}
        >
          <option value="" disabled>
            Choose a service
          </option>
          {services.data?.map((service) => (
            <option key={service.id} value={service.id}>
              {service.name}, {describeDuration(service.durationMinutes)}
            </option>
          ))}
        </select>
      </div>
      {services.isError && <p role="alert">Could not load your services.</p>}
      {query.isFetching && <p role="status">Calculating times…</p>}
      {query.isError && !query.isFetching && (
        <div role="alert">
          <p>Could not calculate the times.</p>
          <button type="button" className="secondary" onClick={() => void query.refetch()}>
            Try again
          </button>
        </div>
      )}
      {answer && (
        <>
          <Times answer={answer} locale={locale} onChoose={onChoose} />
          <div className="actions">
            <button type="button" className="secondary" disabled={!previous} onClick={() => previous && setRequest(previous)}>
              Earlier dates
            </button>
            <button type="button" className="secondary" disabled={!next} onClick={() => next && setRequest(next)}>
              Later dates
            </button>
          </div>
        </>
      )}
    </div>
  );
}

interface TimesProps {
  answer: Availability;
  locale: string;
  onChoose: (choice: Choice) => void;
}

function Times({ answer, locale, onChoose }: TimesProps) {
  const choose = (slot: AvailableSlot) =>
    onChoose({
      serviceId: answer.serviceId,
      time: { startsAt: slot.start, endsAt: slot.end, timeZone: answer.timeZone },
    });
  const dates = [...new Set(answer.slots.map(startDate))];
  if (dates.length === 0) return <p>No times on these dates.</p>;
  return dates.map((date) => (
    <div key={date} className="slot-date">
      <h3>{formatDate(date, locale)}</h3>
      <div className="slots">
        {answer.slots
          .filter((slot) => startDate(slot) === date)
          .map((slot) => (
            <button key={slot.start} type="button" className="secondary" onClick={() => choose(slot)}>
              {describeSlot(slot, locale)}
            </button>
          ))}
      </div>
    </div>
  ));
}
