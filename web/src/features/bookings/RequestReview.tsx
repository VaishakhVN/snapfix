import { useState } from "react";
import { Link } from "react-router";
import {
  apiFetch,
  type BookingInterval,
  type ConfirmProposalRequest,
  type ConfirmResult,
  type Proposal,
  type Shop,
} from "../../api/client";
import { formatInstant } from "../../format";
import { PollNotice } from "../inbox/PollNotice";
import { useServices } from "../services/services";
import { useShop } from "../shop/shop";
import {
  describeInterval,
  describeTerms,
  isSameTerms,
  readRefusal,
  termsOf,
  useProposals,
  useRefreshBookings,
} from "./bookings";
import { TimePicker, type Choice } from "./TimePicker";

/** The requests that await staff, with everything needed to decide them. The same wherever it is shown. */
export function Requests({ conversationId }: { conversationId?: string }) {
  const shop = useShop().data;
  const query = useProposals(conversationId);
  const [result, setResult] = useState("");

  return (
    <section className="card" aria-labelledby="requests-title">
      <h2 id="requests-title">Requests</h2>
      {query.isPending && <p role="status">Loading requests…</p>}
      {query.error && (
        <PollNotice error={query.error} hasData={query.data !== undefined} retry={() => void query.refetch()} />
      )}
      {result && <p role="status">{result}</p>}
      {query.data?.items.length === 0 && <p>No request is waiting.</p>}
      {shop && query.data && query.data.items.length > 0 && (
        <ul className="review" aria-label="Requests">
          {query.data.items.map((proposal) => (
            <li key={proposal.id}>
              <RequestReview
                proposal={proposal}
                shop={shop}
                showsCustomer={conversationId === undefined}
                onDecided={setResult}
              />
            </li>
          ))}
        </ul>
      )}
      {query.data?.hasMore && <p className="hint">There are more requests than can be shown here.</p>}
    </section>
  );
}

interface RequestReviewProps {
  proposal: Proposal;
  shop: Shop;
  showsCustomer: boolean;
  onDecided: (message: string) => void;
}

function RequestReview({ proposal, shop, showsCustomer, onDecided }: RequestReviewProps) {
  const refresh = useRefreshBookings();
  const services = useServices();
  const [choice, setChoice] = useState<Choice | null>(null);
  const [isPicking, setIsPicking] = useState(false);
  const [isRejecting, setIsRejecting] = useState(false);
  const [isBusy, setIsBusy] = useState(false);
  const [problem, setProblem] = useState("");
  /** What was accepted, exactly. Anything that changes it afterwards needs to be accepted again. */
  const [accepted, setAccepted] = useState<string | null>(null);
  const [acknowledged, setAcknowledged] = useState<string | null>(null);
  /** The server saw a difference that cannot be seen here, such as another clock offset. */
  const [refusedAsChanged, setRefusedAsChanged] = useState<string | null>(null);

  const serviceId = choice?.serviceId ?? proposal.serviceId;
  const isOtherService = serviceId !== proposal.serviceId;
  const other = services.data?.find((service) => service.id === serviceId);
  const terms = isOtherService ? (other ? termsOf(other) : null) : proposal.currentTerms;
  const time: BookingInterval = choice?.time ?? proposal.time;
  const selection = JSON.stringify([serviceId, time, shop.timeZone, terms]);

  const differences: string[] = [];
  if (isOtherService) differences.push("another service");
  if (terms && !isSameTerms(terms, proposal.terms)) differences.push("the service’s terms");
  if (isOtherTime(time, proposal.time)) differences.push("another time");
  if (shop.timeZone !== proposal.time.timeZone) differences.push("the shop’s time zone");
  if (refusedAsChanged === selection && differences.length === 0) differences.push("the shop’s clock");
  const needsAcceptance = differences.length > 0;
  const isReady =
    terms !== null &&
    (!needsAcceptance || accepted === selection) &&
    (!proposal.isOptedOut || acknowledged === selection);

  async function run(action: () => Promise<string>) {
    setIsBusy(true);
    setProblem("");
    try {
      onDecided(await action());
    } catch (error) {
      const refusal = readRefusal(error);
      setAccepted(null);
      setAcknowledged(null);
      if (refusal.kind === "decided") onDecided(refusal.message);
      else setProblem(refusal.message);
      if (refusal.kind === "changes") setRefusedAsChanged(selection);
      if (refusal.kind === "service" || refusal.kind === "slot") setIsPicking(true);
    }
    await refresh(); // the latest terms are shown before anything can be accepted again
    setIsBusy(false);
  }

  function confirm(shown: NonNullable<typeof terms>) {
    const body: ConfirmProposalRequest = {
      serviceId,
      startsAt: time.startsAt,
      endsAt: time.endsAt,
      terms: shown,
      acceptsChanges: needsAcceptance,
      acknowledgesNoMessage: proposal.isOptedOut,
    };
    return run(async () => {
      const { messageQueued } = await apiFetch<ConfirmResult>(`/api/proposals/${proposal.id}/confirm`, {
        method: "POST",
        body,
      });
      return messageQueued
        ? `Booked for ${proposal.contactAddress}. The confirmation is on its way.`
        : `Booked for ${proposal.contactAddress}. No message is sent: tell the customer yourself.`;
    });
  }

  const reject = () =>
    run(async () => {
      await apiFetch<undefined>(`/api/proposals/${proposal.id}/reject`, { method: "POST" });
      return `Rejected the request of ${proposal.contactAddress}. No message is sent: answer the customer yourself.`;
    });

  return (
    <article aria-label={`Request of ${proposal.contactAddress}`}>
      <p>
        {showsCustomer && <Link to={`/inbox/${proposal.conversationId}`}>{proposal.contactAddress}</Link>}{" "}
        <span className="hint">Asked {formatInstant(proposal.createdAt, shop.timeZone, shop.locale)}</span>{" "}
        {proposal.isOptedOut && <span className="tag">Opted out</span>}
      </p>
      <dl className="settings">
        <div className="settings-row">
          <dt>The customer saw</dt>
          <dd>
            {describeTerms(proposal.terms, shop.locale)}
            <br />
            {describeInterval(proposal.time, shop.locale)}
          </dd>
        </div>
        <div className="settings-row">
          <dt>To be booked</dt>
          <dd>
            {terms ? describeTerms(terms, shop.locale) : "This service is not offered any more. Choose another."}
            <br />
            {describeInterval(time, shop.locale)}
            {shop.timeZone !== time.timeZone && (
              <>
                <br />
                Now {formatInstant(time.startsAt, shop.timeZone, shop.locale)}, {shop.timeZone}
              </>
            )}
          </dd>
        </div>
      </dl>

      <div className="actions">
        <button type="button" className="secondary" disabled={isBusy} onClick={() => setIsPicking(!isPicking)}>
          {isPicking ? "Close the times" : "Choose another service or time"}
        </button>
        {choice && (
          <button type="button" className="secondary" disabled={isBusy} onClick={() => setChoice(null)}>
            Back to what the customer asked for
          </button>
        )}
      </div>
      {isPicking && (
        <TimePicker
          serviceId={serviceId}
          locale={shop.locale}
          onChoose={(chosen) => {
            setChoice(chosen);
            setIsPicking(false);
            setProblem("");
          }}
        />
      )}

      {problem && <p role="alert">{problem}</p>}
      {needsAcceptance && terms && (
        <div className="notice">
          <p>Different from what the customer saw: {differences.join(", ")}.</p>
          <label className="check">
            <input
              type="checkbox"
              checked={accepted === selection}
              disabled={isBusy}
              onChange={(event) => setAccepted(event.target.checked ? selection : null)}
            />
            I accept exactly these terms and this time
          </label>
        </div>
      )}
      {proposal.isOptedOut && (
        <div className="notice">
          <p>The customer has opted out of messages.</p>
          <label className="check">
            <input
              type="checkbox"
              checked={acknowledged === selection}
              disabled={isBusy}
              onChange={(event) => setAcknowledged(event.target.checked ? selection : null)}
            />
            Book without a message: I will tell the customer myself
          </label>
        </div>
      )}

      {isRejecting ? (
        <div role="alertdialog" aria-label="Reject the request" className="notice">
          <p>No message is sent. The conversation will need an answer from staff.</p>
          <div className="actions">
            <button type="button" disabled={isBusy} onClick={() => void reject()}>
              Reject the request
            </button>
            <button type="button" className="secondary" disabled={isBusy} onClick={() => setIsRejecting(false)}>
              Keep it
            </button>
          </div>
        </div>
      ) : (
        <div className="actions">
          <button type="button" disabled={isBusy || !isReady} onClick={() => terms && void confirm(terms)}>
            Confirm appointment
          </button>
          <button type="button" className="secondary" disabled={isBusy} onClick={() => setIsRejecting(true)}>
            Reject…
          </button>
        </div>
      )}
    </article>
  );
}

const isOtherTime = (a: BookingInterval, b: BookingInterval) =>
  Date.parse(a.startsAt) !== Date.parse(b.startsAt) || Date.parse(a.endsAt) !== Date.parse(b.endsAt);
