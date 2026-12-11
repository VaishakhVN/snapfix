import { useState } from "react";
import { Link } from "react-router";
import { ApiError, apiFetch, type Appointment, type CancelResult } from "../../api/client";
import { PollNotice } from "../inbox/PollNotice";
import { useShop } from "../shop/shop";
import { CheckInButton } from "../workOrders/CheckInButton";
import {
  describeConfirmation,
  describeInterval,
  describeTerms,
  describeWarning,
  useAppointments,
  useRefreshBookings,
} from "./bookings";

/** The confirmed appointments that have not ended. The same wherever it is shown. */
export function Appointments({ conversationId }: { conversationId?: string }) {
  const locale = useShop().data?.locale ?? "en";
  const query = useAppointments(conversationId);
  const [result, setResult] = useState("");

  return (
    <section className="card" aria-labelledby="appointments-title">
      <h2 id="appointments-title">Appointments</h2>
      {query.isPending && <p role="status">Loading appointments…</p>}
      {query.error && (
        <PollNotice error={query.error} hasData={query.data !== undefined} retry={() => void query.refetch()} />
      )}
      {result && <p role="status">{result}</p>}
      {query.data?.items.length === 0 && <p>No upcoming appointments.</p>}
      {query.data && query.data.items.length > 0 && (
        <ul className="review" aria-label="Appointments">
          {query.data.items.map((appointment) => (
            <li key={appointment.id}>
              {conversationId === undefined && (
                <p>
                  <Link to={`/inbox/${appointment.conversationId}`}>{appointment.contactAddress}</Link>
                </p>
              )}
              <p>
                {describeInterval(appointment.time, locale)}
                <br />
                {describeTerms(appointment.terms, locale)}
              </p>
              <p>
                <span className="tag">{describeConfirmation(appointment.confirmation)}</span>
              </p>
              {appointment.warnings.length > 0 && (
                <p className="advisory">{appointment.warnings.map(describeWarning).join(" · ")}</p>
              )}
              <CheckInButton appointment={appointment} />
              <CancelAppointment appointment={appointment} onCancelled={setResult} />
            </li>
          ))}
        </ul>
      )}
      {query.data?.hasMore && <p className="hint">There are more appointments than can be shown here.</p>}
    </section>
  );
}

interface CancelAppointmentProps {
  appointment: Appointment;
  onCancelled: (message: string) => void;
}

function CancelAppointment({ appointment, onCancelled }: CancelAppointmentProps) {
  const refresh = useRefreshBookings();
  const [isAsking, setIsAsking] = useState(false);
  const [isBusy, setIsBusy] = useState(false);
  const [problem, setProblem] = useState("");

  async function cancel() {
    setIsBusy(true);
    setProblem("");
    try {
      const result = await apiFetch<CancelResult>(`/api/appointments/${appointment.id}/cancel`, { method: "POST" });
      onCancelled(
        result.customerMayHaveConfirmation
          ? `Cancelled. ${appointment.contactAddress} may have the confirmation, and no message tells them: contact them yourself.`
          : `Cancelled. ${appointment.contactAddress} got no confirmation, and no message is sent.`,
      );
    } catch (error) {
      setProblem(
        error instanceof ApiError && error.status === 404
          ? "This appointment no longer exists."
          : "Could not tell whether this was cancelled. Cancelling again is safe.",
      );
    }
    await refresh();
    setIsBusy(false);
  }

  if (!isAsking) {
    return (
      <button type="button" className="secondary" onClick={() => setIsAsking(true)}>
        Cancel appointment…
      </button>
    );
  }
  return (
    <div role="alertdialog" aria-label="Cancel the appointment" className="notice">
      <p>The time becomes free again. No message is sent to the customer, who may already have the confirmation.</p>
      {problem && <p role="alert">{problem}</p>}
      <div className="actions">
        <button type="button" disabled={isBusy} onClick={() => void cancel()}>
          Cancel the appointment
        </button>
        <button type="button" className="secondary" disabled={isBusy} onClick={() => setIsAsking(false)}>
          Keep it
        </button>
      </div>
    </div>
  );
}
