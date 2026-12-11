import { useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { Link } from "react-router";
import { ApiError, apiFetch, type Appointment, type CheckInResponse, type Intake } from "../../api/client";
import { ALREADY_CHECKED_IN, APPOINTMENT_CANCELLED, DEVICE_MISSING, INTAKE_CHANGED } from "../../api/problemTypes";
import { useIntake } from "../assistant/assistant";
import { workOrdersQueryKey } from "./workOrders";

const PROBLEMS = new Map<string, string>([
  [INTAKE_CHANGED, "The intake changed after you opened it. Review the new version, then check in."],
  [DEVICE_MISSING, "No device is recorded yet. Record it in the conversation, then check in."],
  [ALREADY_CHECKED_IN, "This appointment already has a work order from another review."],
  [APPOINTMENT_CANCELLED, "This appointment was cancelled, so it cannot be checked in."],
]);

const fieldValue = (intake: Intake, field: string): string | null =>
  intake.fields.find((f) => f.field === field)?.value ?? null;

function describeProblem(error: unknown): string {
  if (error instanceof ApiError) {
    const known = error.type === undefined ? undefined : PROBLEMS.get(error.type);
    if (known) {
      return known;
    }
    if (error.status === 404) {
      return "This appointment no longer exists.";
    }
  }
  return "Could not tell whether this was checked in. Checking in again is safe.";
}

/**
 * Staff check a confirmed appointment in after reviewing its intake. The work order keeps exactly the review shown here
 * (ADR 0024), and checking in again with the same review is safe.
 */
export function CheckInButton({ appointment }: { appointment: Appointment }) {
  const [isReviewing, setIsReviewing] = useState(false);
  const [checkedIn, setCheckedIn] = useState<CheckInResponse | null>(null);

  if (checkedIn) {
    return (
      <p role="status">
        Checked in. <Link to={`/work-orders/${checkedIn.id}`}>Open the work order</Link>
      </p>
    );
  }
  if (!isReviewing) {
    return (
      <button type="button" className="secondary" onClick={() => setIsReviewing(true)}>
        Check in…
      </button>
    );
  }
  return <CheckInReview appointment={appointment} onCheckedIn={setCheckedIn} onClose={() => setIsReviewing(false)} />;
}

function CheckInReview({
  appointment,
  onCheckedIn,
  onClose,
}: {
  appointment: Appointment;
  onCheckedIn: (result: CheckInResponse) => void;
  onClose: () => void;
}) {
  const queryClient = useQueryClient();
  const intake = useIntake(appointment.conversationId);
  const [isBusy, setIsBusy] = useState(false);
  const [problem, setProblem] = useState("");

  const device = intake.data ? fieldValue(intake.data, "Device") : null;
  const hasDevice = (device?.trim() ?? "") !== "";

  async function checkIn(reviewed: Intake) {
    setIsBusy(true);
    setProblem("");
    try {
      // The revision is the one on screen: the server refuses the check-in if a newer one exists.
      const result = await apiFetch<CheckInResponse>(`/api/appointments/${appointment.id}/check-in`, {
        method: "POST",
        body: { reviewedThrough: Number(reviewed.revision) },
      });
      await queryClient.invalidateQueries({ queryKey: workOrdersQueryKey });
      onCheckedIn(result);
    } catch (error) {
      setProblem(describeProblem(error));
      setIsBusy(false);
      if (error instanceof ApiError && error.type === INTAKE_CHANGED) {
        void intake.refetch();
      }
    }
  }

  return (
    <div role="alertdialog" aria-label="Check in the appointment" className="notice">
      {intake.isPending && <p role="status">Loading the intake…</p>}
      {intake.error && <p role="alert">The intake could not be loaded. Close this and try again.</p>}
      {intake.data && (
        <>
          <p>Review what the customer reported. The work order keeps exactly this review.</p>
          <dl>
            <dt>Device</dt>
            <dd>{hasDevice ? device : "Not recorded"}</dd>
            <dt>Symptoms</dt>
            <dd>{fieldValue(intake.data, "Symptoms") ?? "Not recorded"}</dd>
          </dl>
          {!hasDevice && <p className="hint">Record the device in the conversation before checking in.</p>}
        </>
      )}
      {problem && <p role="alert">{problem}</p>}
      <div className="actions">
        <button
          type="button"
          disabled={!intake.data || !hasDevice || isBusy}
          onClick={() => {
            if (intake.data) {
              void checkIn(intake.data);
            }
          }}
        >
          Check in
        </button>
        <button type="button" className="secondary" disabled={isBusy} onClick={onClose}>
          Not now
        </button>
      </div>
    </div>
  );
}
