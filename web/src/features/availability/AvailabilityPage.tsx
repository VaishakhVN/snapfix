import { useCallback, useEffect, useRef, useState } from "react";
import { Link } from "react-router";
import { PageLayout } from "../../app/PageLayout";
import { ApiError, type Availability, type Service } from "../../api/client";
import { SHOP_CONFIGURATION } from "../../api/problemTypes";
import { useIsOwner } from "../auth/session";
import { describeDuration } from "../services/serviceDraft";
import { useShop } from "../shop/shop";
import {
  datesIn,
  describeRange,
  describeSlot,
  fetchAvailability,
  fetchServices,
  nextPage,
  previousPage,
  startDate,
  visibleRange,
  type AvailabilityRequest,
  type DateRange,
} from "./availability";

type ServiceList = { kind: "loading" } | { kind: "failed" } | { kind: "ready"; services: readonly Service[] };

type Result =
  | { kind: "none" }
  | { kind: "loading"; request: AvailabilityRequest }
  | { kind: "failed"; request: AvailabilityRequest; message: string }
  | { kind: "ready"; request: AvailabilityRequest; answer: Availability; range: DateRange };

/** Numbers requests so that only the latest may update the screen, even for the same question. */
function useLatestRequest() {
  const latest = useRef(0);
  useEffect(
    () => () => {
      latest.current += 1; // leaving the page
    },
    [],
  );
  return useCallback(() => {
    const mine = ++latest.current;
    return () => mine === latest.current;
  }, []);
}

export function AvailabilityPage() {
  const isOwner = useIsOwner();
  const locale = useShop().data?.locale ?? "en";
  const startList = useLatestRequest();
  const startAvailability = useLatestRequest();
  const [list, setList] = useState<ServiceList>({ kind: "loading" });
  const [serviceId, setServiceId] = useState("");
  const [isGone, setIsGone] = useState(false);
  const [result, setResult] = useState<Result>({ kind: "none" });

  const loadList = useCallback(() => {
    const isLatest = startList();
    void fetchServices()
      .then((services): ServiceList => ({ kind: "ready", services }), (): ServiceList => ({ kind: "failed" }))
      .then((loaded) => {
        if (isLatest()) setList(loaded);
      });
  }, [startList]);

  useEffect(loadList, [loadList]);

  function reloadList() {
    setList({ kind: "loading" });
    loadList();
  }

  async function ask(request: AvailabilityRequest) {
    const isLatest = startAvailability();
    setResult({ kind: "loading", request });
    try {
      const answer = await fetchAvailability(request);
      if (!isLatest()) return;
      const range = visibleRange(answer);
      if (range) {
        answer.slots.forEach((slot) => describeSlot(slot, locale)); // an unreadable time is a failure, not a gap
        setResult({ kind: "ready", request, answer, range });
      } else if (request.range) {
        await ask({ serviceId: request.serviceId, range: null, earlier: [] }); // the whole page has expired
      } else {
        throw new Error("The server's own dates are outside its bookable window.");
      }
    } catch (error) {
      if (!isLatest()) return;
      if (error instanceof ApiError && error.status === 404) {
        setResult({ kind: "none" });
        setServiceId("");
        setIsGone(true);
        reloadList();
      } else {
        setResult({ kind: "failed", request, message: describeFailure(error) });
      }
    }
  }

  function choose(id: string) {
    setServiceId(id);
    setIsGone(false);
    void ask({ serviceId: id, range: null, earlier: [] });
  }

  /** Asks again about the same service and dates, including while an answer is still on its way. */
  function refresh() {
    if (result.kind === "none") return;
    const { request } = result;
    const range = result.kind === "ready" ? { from: result.answer.from, to: result.answer.to } : request.range;
    void ask({ ...request, range });
  }

  const previous = result.kind === "ready" ? previousPage(result.request, result.answer) : null;
  const next = result.kind === "ready" ? nextPage(result.request, result.answer) : null;
  const services = list.kind === "ready" ? list.services : [];

  return (
    <PageLayout>
      <section className="card" aria-labelledby="availability-title">
        <h1 id="availability-title">Availability</h1>
        <p className="hint">
          Times reflect opening hours, closures and services. They do not account for bookings. Each time is an
          alternative.
        </p>

        {isGone && (
          <p role="alert">
            This service no longer exists.{services.length > 0 && " Choose another."}
          </p>
        )}
        {list.kind === "loading" && <p role="status">Loading services…</p>}
        {list.kind === "failed" && (
          <div role="alert" className="notice">
            <p>Could not load your services.</p>
            <button type="button" onClick={reloadList}>
              Try again
            </button>
          </div>
        )}
        {list.kind === "ready" && services.length === 0 ? (
          <p>
            No services have been added yet. {isOwner && <Link to="/settings/services">Go to Services</Link>}
          </p>
        ) : (
          <div className="field">
            <label htmlFor="availability-service">Service</label>
            <select
              id="availability-service"
              value={serviceId}
              disabled={list.kind !== "ready"}
              onChange={(event) => choose(event.target.value)}
            >
              <option value="" disabled>
                Choose a service
              </option>
              {services.map((service) => (
                <option key={service.id} value={service.id}>
                  {service.name}, {describeDuration(service.durationMinutes)}
                </option>
              ))}
            </select>
          </div>
        )}

        {result.kind !== "none" && (
          <>
            <div className="actions">
              <button
                type="button"
                className="secondary"
                disabled={!previous}
                onClick={() => previous && void ask(previous)}
              >
                Previous
              </button>
              <button type="button" className="secondary" disabled={!next} onClick={() => next && void ask(next)}>
                Next
              </button>
              <button type="button" className="secondary" onClick={refresh}>
                Refresh
              </button>
            </div>
            <p className="hint">These times don’t update automatically. Refresh to recalculate.</p>
          </>
        )}
        {result.kind === "loading" && <p role="status">Calculating times…</p>}
        {result.kind === "failed" && (
          <div role="alert" className="notice">
            <p>{result.message}</p>
            <button type="button" onClick={refresh}>
              Try again
            </button>
          </div>
        )}
        {result.kind === "ready" && <Times answer={result.answer} range={result.range} locale={locale} />}
      </section>
    </PageLayout>
  );
}

function Times({ answer, range, locale }: { answer: Availability; range: DateRange; locale: string }) {
  const bookable = { from: answer.bookableFrom, to: answer.bookableTo };
  return (
    <>
      <div role="status">
        <h2>{describeRange(range, locale)}</h2>
      </div>
      <p className="hint">
        Times are in the shop’s time zone, {answer.timeZone}. Bookable dates: {describeRange(bookable, locale)}.
      </p>
      {answer.slots.length === 0 ? (
        <p>No times available</p>
      ) : (
        datesIn(range).map((date) => {
          const slots = answer.slots.filter((slot) => startDate(slot) === date);
          return (
            <section key={date} className="slot-date" aria-labelledby={`date-${date}`}>
              <h3 id={`date-${date}`}>{describeRange({ from: date, to: date }, locale)}</h3>
              {slots.length === 0 ? (
                <p>No times available</p>
              ) : (
                <ul className="slots">
                  {slots.map((slot) => (
                    <li key={slot.start}>{describeSlot(slot, locale)}</li>
                  ))}
                </ul>
              )}
            </section>
          );
        })
      )}
    </>
  );
}

function describeFailure(error: unknown): string {
  if (error instanceof ApiError && error.type === SHOP_CONFIGURATION) {
    return "The shop’s configuration prevents availability from being calculated.";
  }
  if (error instanceof ApiError && error.status === 0) return error.title;
  return "Could not calculate the times.";
}
