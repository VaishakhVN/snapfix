import { useEffect, useEffectEvent, useId, useState, type FormEvent, type ReactNode } from "react";
import { useQuery } from "@tanstack/react-query";
import { ApiError, type CounterBooking } from "../../api/client";
import { SERVICE_UNAVAILABLE, SLOT_UNAVAILABLE } from "../../api/problemTypes";
import { describeDuration } from "../services/serviceDraft";
import {
  describeFailure,
  fieldErrors,
  findTimes,
  listServices,
  newSubmissionId,
  POLL_MS,
  readSession,
  recordIntake,
  requestTime,
  startSession,
  type CounterOffer,
  type CounterService,
  type CounterSession,
} from "./counter";

/** What names the session in every call. Kept in memory only. */
export interface Ticket {
  readonly id: string;
  readonly reference: string;
}

export interface Draft {
  readonly device: string;
  readonly problem: string;
}

export type Screen =
  | { kind: "start" }
  | { kind: "details"; ticket: Ticket; draft: Draft; errors: Record<string, string> }
  | { kind: "safety"; ticket: Ticket; draft: Draft }
  | { kind: "handoff"; ticket: Ticket; text: string }
  | { kind: "service"; ticket: Ticket; notice?: string | undefined }
  | { kind: "time"; ticket: Ticket; service: CounterService; offers: CounterOffer[]; notice?: string | undefined }
  | {
      kind: "contact";
      ticket: Ticket;
      service: CounterService;
      offers: CounterOffer[];
      offer: CounterOffer;
      submissionId: string;
    }
  | { kind: "sent"; ticket: Ticket; session: CounterSession }
  | { kind: "ended" };

export interface Flow {
  go: (screen: Screen) => void;
  /** Shows the screen for the session's stage on the server. */
  settle: (ticket: Ticket, session: CounterSession) => void;
  /** Closes the session and starts over with nothing of this customer's. */
  finish: () => void;
  /** True if the flow took care of the error: an ended session, a signed-out tablet or a stage that moved on. */
  handle: (ticket: Ticket | null, error: unknown) => boolean;
}

const MAX_TEXT = 1000;
const MAX_NAME = 100;

/** Runs one call at a time and keeps the error the flow did not take care of. */
function useAction(flow: Flow, ticket: Ticket | null) {
  const [isBusy, setIsBusy] = useState(false);
  const [error, setError] = useState<unknown>(null);

  async function run(action: () => Promise<void>) {
    setIsBusy(true);
    setError(null);
    try {
      await action();
    } catch (failure) {
      if (!flow.handle(ticket, failure)) setError(failure);
    } finally {
      setIsBusy(false);
    }
  }

  return { isBusy, error, setError, run };
}

export function Page({ title, children }: { title: string; children: ReactNode }) {
  const titleId = useId();
  return (
    <section className="card counter-card" aria-labelledby={titleId}>
      <h1 id={titleId}>{title}</h1>
      {children}
    </section>
  );
}

export function Failure({ error }: { error: unknown }) {
  return error ? <p role="alert">{describeFailure(error)}</p> : null;
}

function FinishButton({ flow, label = "Cancel" }: { flow: Flow; label?: string }) {
  return (
    <button type="button" className="secondary" onClick={flow.finish}>
      {label}
    </button>
  );
}

export function StartScreen({ flow, signOut }: { flow: Flow; signOut: ReactNode }) {
  const { isBusy, error, run } = useAction(flow, null);
  const start = () =>
    run(async () => {
      const session = await startSession();
      flow.settle({ id: session.sessionId, reference: session.reference }, session);
    });

  return (
    <>
      <Page title="Book a repair">
        <p>Tell us about your device and choose a time. Staff confirm every appointment.</p>
        <Failure error={error} />
        <div className="actions">
          <button type="button" className="large" disabled={isBusy} onClick={() => void start()}>
            Start
          </button>
        </div>
      </Page>
      <div className="counter-staff">{signOut}</div>
    </>
  );
}

export function DetailsScreen(props: { flow: Flow; ticket: Ticket; draft: Draft; errors: Record<string, string> }) {
  const { flow, ticket } = props;
  const [device, setDevice] = useState(props.draft.device);
  const [problem, setProblem] = useState(props.draft.problem);
  const [errors, setErrors] = useState(props.errors);

  function next(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const found: Record<string, string> = {};
    if (!device.trim()) found.device = "Please name the device.";
    if (!problem.trim()) found.problem = "Please say what is wrong.";
    setErrors(found);
    if (Object.keys(found).length === 0) flow.go({ kind: "safety", ticket, draft: { device, problem } });
  }

  return (
    <Page title="Your device">
      <form className="stack" onSubmit={next} noValidate>
        <TextField
          label="Device"
          hint="For example: iPhone 13, Galaxy S22, a laptop"
          value={device}
          onChange={setDevice}
          error={errors.device}
          maxLength={MAX_TEXT}
        />
        <TextField
          label="What is wrong?"
          value={problem}
          onChange={setProblem}
          error={errors.problem}
          maxLength={MAX_TEXT}
          multiline
        />
        <div className="actions">
          <button type="submit" className="large">
            Next
          </button>
          <FinishButton flow={flow} />
        </div>
      </form>
    </Page>
  );
}

type Answer = boolean | null;

/** The texts follow the API's descriptions. They are part of the hazard wording that needs a qualified review (ADR 0013). */
const QUESTIONS = [
  { key: "urgentSigns", text: "Right now, is there smoke, fire, sparks, a burning smell, hissing or extreme heat?" },
  { key: "batteryProblem", text: "Is the battery swollen, damaged or overheating?" },
  { key: "liquidContact", text: "Has the device been wet, or had any liquid on it?" },
] as const;

type SafetyKey = (typeof QUESTIONS)[number]["key"];

export function SafetyScreen({ flow, ticket, draft }: { flow: Flow; ticket: Ticket; draft: Draft }) {
  // No default: every answer is the customer's.
  const [answers, setAnswers] = useState<Record<SafetyKey, Answer>>({
    urgentSigns: null,
    batteryProblem: null,
    liquidContact: null,
  });
  const { isBusy, error, run } = useAction(flow, ticket);
  const { urgentSigns, batteryProblem, liquidContact } = answers;
  const isAnswered = urgentSigns !== null && batteryProblem !== null && liquidContact !== null;

  function send(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (urgentSigns === null || batteryProblem === null || liquidContact === null) return;
    void run(async () => {
      try {
        const session = await recordIntake(ticket.id, {
          device: draft.device,
          problem: draft.problem,
          urgentSigns,
          batteryProblem,
          liquidContact,
        });
        flow.settle(ticket, session);
      } catch (failure) {
        const errors = fieldErrors(failure);
        if (Object.keys(errors).length === 0) throw failure;
        flow.go({ kind: "details", ticket, draft, errors });
      }
    });
  }

  return (
    <Page title="A few safety questions">
      <form className="stack" onSubmit={send} noValidate>
        {QUESTIONS.map((question) => (
          <fieldset key={question.key} className="question">
            <legend>{question.text}</legend>
            {[true, false].map((value) => (
              <label key={String(value)} className="choice">
                <input
                  type="radio"
                  name={question.key}
                  checked={answers[question.key] === value}
                  onChange={() => setAnswers({ ...answers, [question.key]: value })}
                />
                {value ? "Yes" : "No"}
              </label>
            ))}
          </fieldset>
        ))}
        {!isAnswered && <p className="hint">Please answer all three questions.</p>}
        <Failure error={error} />
        <div className="actions">
          <button type="submit" className="large" disabled={!isAnswered || isBusy}>
            Continue
          </button>
          <button
            type="button"
            className="secondary"
            disabled={isBusy}
            onClick={() => flow.go({ kind: "details", ticket, draft, errors: {} })}
          >
            Back
          </button>
          <FinishButton flow={flow} />
        </div>
      </form>
    </Page>
  );
}

/** The server's fixed text, as it is: never one written here or by a model. */
export function HandoffScreen({ flow, text }: { flow: Flow; text: string }) {
  return (
    <Page title="Please wait for staff">
      <p className="handoff">{text}</p>
      <div className="actions">
        <FinishButton flow={flow} label="Finish" />
      </div>
    </Page>
  );
}

export function ServiceScreen({ flow, ticket, notice }: { flow: Flow; ticket: Ticket; notice?: string | undefined }) {
  const services = useQuery({
    queryKey: ["counter", "services"],
    queryFn: listServices,
    staleTime: 0,
    gcTime: 0,
    retry: false,
  });
  const { isBusy, error, setError, run } = useAction(flow, ticket);
  const [refused, setRefused] = useState(notice);

  const choose = (service: CounterService) =>
    run(async () => {
      try {
        const offers = await findTimes(ticket.id, service);
        flow.go({ kind: "time", ticket, service, offers });
      } catch (failure) {
        if (!(failure instanceof ApiError && failure.type === SERVICE_UNAVAILABLE)) throw failure;
        setError(null);
        setRefused("This service is not available any more. Please choose another.");
        await services.refetch();
      }
    });

  return (
    <Page title="Choose a service">
      {refused && <p role="alert">{refused}</p>}
      {services.isPending && <p role="status">Loading services…</p>}
      {services.isError && (
        <div role="alert">
          <p>{describeFailure(services.error)}</p>
          <button type="button" className="secondary" onClick={() => void services.refetch()}>
            Try again
          </button>
        </div>
      )}
      {services.data?.length === 0 && <p>No service can be booked here right now. Please ask staff.</p>}
      {services.data && services.data.length > 0 && (
        <ul className="choices" aria-label="Services">
          {services.data.map((service) => (
            <li key={service.id}>
              <button type="button" className="choice-button" disabled={isBusy} onClick={() => void choose(service)}>
                <strong>{service.terms.name}</strong>
                <span>
                  {describeDuration(service.terms.durationMinutes)} · {service.estimateText}
                </span>
              </button>
            </li>
          ))}
        </ul>
      )}
      {isBusy && <p role="status">Finding times…</p>}
      <Failure error={error} />
      <div className="actions">
        <FinishButton flow={flow} />
      </div>
    </Page>
  );
}

interface TimeScreenProps {
  flow: Flow;
  ticket: Ticket;
  service: CounterService;
  offers: CounterOffer[];
  notice?: string | undefined;
}

export function TimeScreen({ flow, ticket, service, offers, notice }: TimeScreenProps) {
  const choose = (offer: CounterOffer) =>
    flow.go({ kind: "contact", ticket, service, offers, offer, submissionId: newSubmissionId() });

  return (
    <Page title="Choose a time">
      <p>
        {service.terms.name} · {service.estimateText}
      </p>
      {notice && <p role="alert">{notice}</p>}
      {offers.length === 0 ? (
        <p>No time is free in the next week. Please ask staff.</p>
      ) : (
        <ul className="choices" aria-label="Times">
          {offers.map((offer) => (
            <li key={offer.offerId}>
              <button type="button" className="choice-button" onClick={() => choose(offer)}>
                {offer.booking.timeText}
              </button>
            </li>
          ))}
        </ul>
      )}
      <p className="hint">Staff confirm the time. Nothing is booked until they do.</p>
      <div className="actions">
        <button type="button" className="secondary" onClick={() => flow.go({ kind: "service", ticket })}>
          Another service
        </button>
        <FinishButton flow={flow} />
      </div>
    </Page>
  );
}

interface ContactScreenProps {
  flow: Flow;
  ticket: Ticket;
  service: CounterService;
  offers: CounterOffer[];
  offer: CounterOffer;
  /** One per chosen time: sending again after a failure sends the same, so a request is made once. */
  submissionId: string;
}

export function ContactScreen({ flow, ticket, service, offers, offer, submissionId }: ContactScreenProps) {
  const [name, setName] = useState("");
  const [phone, setPhone] = useState("");
  const [errors, setErrors] = useState<Record<string, string>>({});
  const { isBusy, error, setError, run } = useAction(flow, ticket);

  function send(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const found: Record<string, string> = {};
    if (!name.trim()) found.name = "Please give your name.";
    if (phone.replace(/\D/g, "").length < 5) found.phone = "Please give a phone number staff can call.";
    setErrors(found);
    if (Object.keys(found).length > 0) return;

    void run(async () => {
      try {
        const session = await requestTime(ticket.id, { submissionId, offerId: offer.offerId, name, phone });
        flow.settle(ticket, session);
      } catch (failure) {
        const invalid = fieldErrors(failure);
        if (Object.keys(invalid).length > 0) {
          setErrors(invalid);
          return;
        }
        if (!(failure instanceof ApiError && failure.type === SLOT_UNAVAILABLE)) throw failure;
        setError(null);
        const fresh = await findTimes(ticket.id, service);
        flow.go({
          kind: "time",
          ticket,
          service,
          offers: fresh,
          notice: "That time was just taken. Please choose another.",
        });
      }
    });
  }

  return (
    <Page title="Your details">
      <Booking booking={offer.booking} />
      <form className="stack" onSubmit={send} noValidate>
        <TextField label="Name" value={name} onChange={setName} error={errors.name} maxLength={MAX_NAME} />
        <TextField
          label="Phone"
          hint="Staff call this number if they need to."
          value={phone}
          onChange={setPhone}
          error={errors.phone}
          maxLength={30}
          type="tel"
        />
        <Failure error={error} />
        <div className="actions">
          <button type="submit" className="large" disabled={isBusy}>
            Send request
          </button>
          <button
            type="button"
            className="secondary"
            disabled={isBusy}
            onClick={() => flow.go({ kind: "time", ticket, service, offers })}
          >
            Another time
          </button>
          <FinishButton flow={flow} />
        </div>
      </form>
    </Page>
  );
}

const PENDING = { title: "Waiting for staff", text: "Staff will confirm your appointment. Nothing is booked yet." };

const OUTCOMES: Record<string, { title: string; text: string }> = {
  Pending: PENDING,
  Confirmed: { title: "Booked", text: "Your appointment is booked." },
  Rejected: { title: "Not accepted", text: "Staff could not accept this request. Please speak to staff." },
  Cancelled: { title: "Cancelled", text: "This appointment was cancelled. Please speak to staff." },
  Withdrawn: { title: "Withdrawn", text: "This request was withdrawn. Please speak to staff." },
};

/**
 * Shows what became of the request, asking again every so often. Asking is not a touch: it keeps neither the screen nor the
 * session open.
 */
export function SentScreen({ flow, ticket, initial }: { flow: Flow; ticket: Ticket; initial: CounterSession }) {
  const [session, setSession] = useState(initial);
  const [isStale, setIsStale] = useState(false);
  const failed = useEffectEvent((error: unknown) => {
    if (!flow.handle(ticket, error)) setIsStale(true);
  });

  useEffect(() => {
    const controller = new AbortController();
    const timer = setInterval(() => {
      readSession(ticket.id, controller.signal).then(
        (latest) => {
          if (controller.signal.aborted || latest.sessionId !== ticket.id) return;
          setSession(latest);
          setIsStale(false);
        },
        (error: unknown) => {
          if (!controller.signal.aborted) failed(error);
        },
      );
    }, POLL_MS);
    return () => {
      clearInterval(timer);
      controller.abort();
    };
  }, [ticket.id]);

  const outcome = session.outcome;
  const shown = (outcome && OUTCOMES[outcome.status]) ?? PENDING;
  const isChanged = outcome?.booked != null && !isSameBooking(outcome.booked, outcome.requested);

  return (
    <Page title="Request sent">
      <p>
        Your reference: <strong className="reference">{session.reference}</strong>
      </p>
      <section className="notice neutral" aria-label="Your appointment">
        <h2>{shown.title}</h2>
        <p>{shown.text}</p>
        {outcome?.status === "Confirmed" && outcome.booked ? (
          <>
            {isChanged && <p>Staff changed this from what you asked for. This is what is booked:</p>}
            <Booking booking={outcome.booked} />
          </>
        ) : (
          outcome?.status === "Pending" && <Booking booking={outcome.requested} />
        )}
      </section>
      {isStale && <p className="hint">Could not check for news. What is shown may be out of date.</p>}
      <div className="actions">
        <FinishButton flow={flow} label="Finish" />
      </div>
    </Page>
  );
}

export function EndedScreen({ flow }: { flow: Flow }) {
  return (
    <Page title="This session has ended">
      <p>Please start again, or ask staff for help.</p>
      <div className="actions">
        <button type="button" className="large" onClick={flow.finish}>
          Start again
        </button>
      </div>
    </Page>
  );
}

function Booking({ booking }: { booking: CounterBooking }) {
  return (
    <dl className="settings booking">
      <div className="settings-row">
        <dt>Service</dt>
        <dd>{booking.terms.name}</dd>
      </div>
      <div className="settings-row">
        <dt>Time</dt>
        <dd>{booking.timeText}</dd>
      </div>
      <div className="settings-row">
        <dt>Estimate</dt>
        <dd>{booking.estimateText}</dd>
      </div>
    </dl>
  );
}

const isSameBooking = (a: CounterBooking, b: CounterBooking) =>
  a.serviceId === b.serviceId && a.timeText === b.timeText && a.estimateText === b.estimateText;

interface TextFieldProps {
  label: string;
  hint?: string;
  value: string;
  onChange: (value: string) => void;
  error?: string | undefined;
  maxLength: number;
  multiline?: boolean;
  type?: "text" | "tel";
}

/** Never autocompleted: the browser must not offer one customer's details to the next. */
function TextField({ label, hint, value, onChange, error, maxLength, multiline, type = "text" }: TextFieldProps) {
  const id = useId();
  const hintId = `${id}-hint`;
  const errorId = `${id}-error`;
  const described = [hint ? hintId : null, error ? errorId : null].filter(Boolean).join(" ") || undefined;
  const common = {
    id,
    value,
    maxLength,
    autoComplete: "off",
    spellCheck: false,
    "aria-invalid": error ? true : undefined,
    "aria-describedby": described,
  } as const;

  return (
    <div className="field">
      <label htmlFor={id}>{label}</label>
      {hint && (
        <p id={hintId} className="hint">
          {hint}
        </p>
      )}
      {multiline ? (
        <textarea {...common} rows={4} onChange={(event) => onChange(event.target.value)} />
      ) : (
        <input {...common} type={type} onChange={(event) => onChange(event.target.value)} />
      )}
      {error && (
        <p id={errorId} className="field-error">
          {error}
        </p>
      )}
    </div>
  );
}
