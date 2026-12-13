import { useState } from "react";
import { ApiError, type TransitionWorkOrderRequest, type WorkOrderDetail } from "../../api/client";
import { needsConfirmation, outcomeLabel, outcomesFor, statusLabel, transitionLabel } from "./workOrderText";
import { gateFor, useEstimates } from "../estimates/estimates";
import { useAddWorkOrderNote, useAssignWorkOrder, useTechnicians, useTransitionWorkOrder } from "./workOrders";

type Version = WorkOrderDetail["version"];

/** A step that needs details. It is held until they are confirmed, and keeps the version the person saw when it opened. */
interface Step {
  readonly to: string;
  readonly version: Version;
  readonly outcome: string;
  readonly collectorName: string;
}

/** What this caller may do now. The server decides which steps are offered; this screen asks only for what each needs. */
export function WorkOrderActions({ order }: { readonly order: WorkOrderDetail }) {
  return (
    <>
      <AssignmentSection order={order} />
      <ProgressSection order={order} />
      <NotesSection order={order} />
    </>
  );
}

/** The refusal in the server's words, with the fields it names first. */
function refusalText(error: Error): string {
  if (!(error instanceof ApiError)) return "The change could not be saved. Reload the page to try again.";
  const fieldMessages = Object.values(error.errors).flat();
  return fieldMessages.length > 0 ? fieldMessages.join(" ") : error.title;
}

export function Refusal({ error }: { readonly error: Error | null }) {
  return error ? (
    <p role="alert" className="form-error">
      {refusalText(error)}
    </p>
  ) : null;
}

function AssignmentSection({ order }: { readonly order: WorkOrderDetail }) {
  const technicians = useTechnicians();
  const assign = useAssignWorkOrder(order.id);
  // A choice keeps the version it was made against: if someone else changes the order first, the server refuses it.
  const [choice, setChoice] = useState<{ readonly technicianId: string; readonly version: Version } | null>(null);
  const selected = choice?.technicianId ?? order.technician?.id ?? "";

  return (
    <section className="card" aria-labelledby="assignment-title">
      <h3 id="assignment-title">Technician</h3>
      {!order.canAssign && <p>{order.technician?.email ?? "Not assigned."}</p>}
      {order.canAssign && (
        <form
          onSubmit={(event) => {
            event.preventDefault();
            if (!choice) return;
            assign.mutate(
              {
                technicianUserId: choice.technicianId === "" ? null : choice.technicianId,
                expectedVersion: choice.version,
              },
              { onSuccess: () => setChoice(null) },
            );
          }}
        >
          <label htmlFor="assigned-technician">Assigned to</label>
          <select
            id="assigned-technician"
            value={selected}
            onChange={(event) => setChoice({ technicianId: event.target.value, version: order.version })}
          >
            <option value="">Unassigned</option>
            {technicians.data?.items.map((technician) => (
              <option key={technician.id} value={technician.id}>
                {technician.email}
              </option>
            ))}
          </select>
          <button type="submit" disabled={!choice || assign.isPending}>
            Save technician
          </button>
          <Refusal error={assign.error} />
          {assign.isSuccess && !choice && <p role="status">Technician saved.</p>}
        </form>
      )}
    </section>
  );
}

/** The request for a move: only the details that move needs are sent. */
function moveRequest(step: Step): TransitionWorkOrderRequest {
  return {
    to: step.to,
    expectedVersion: step.version,
    outcome: step.to === "ReadyForCollection" ? step.outcome : null,
    collectorName: step.to === "Collected" ? step.collectorName.trim() : null,
  };
}

function readyToConfirm(step: Step): boolean {
  if (step.to === "ReadyForCollection") return step.outcome !== "";
  if (step.to === "Collected") return step.collectorName.trim() !== "";
  return true;
}

function confirmationText(to: string): string {
  switch (to) {
    case "ReadyForCollection":
      return "Record the outcome. The customer can then collect the device.";
    case "Collected":
      return "Enter the name of the person collecting the device.";
    case "Closed":
      return "Closing is final: the work order takes no more changes.";
    default:
      return "";
  }
}

function ProgressSection({ order }: { readonly order: WorkOrderDetail }) {
  const move = useTransitionWorkOrder(order.id);
  const estimates = useEstimates(order.id).data?.items;
  const [step, setStep] = useState<Step | null>(null);
  const technicianMissing = (to: string) => to === "Diagnosing" && order.technician === null;
  // The estimates say what the server would refuse. The server still decides, and a refusal it gives is shown in full.
  const gateOfMove = (to: string) => gateFor(to, estimates, "");
  const stepGate = step ? gateFor(step.to, estimates, step.outcome) : null;
  const blocked = order.availableTransitions.flatMap((to) => {
    const gate = gateOfMove(to);
    return gate ? [gate] : [];
  });

  return (
    <section className="card" aria-labelledby="progress-title">
      <h3 id="progress-title">Next step</h3>
      {order.availableTransitions.length === 0 && <p className="hint">No step can be taken from here.</p>}
      <div className="actions">
        {order.availableTransitions.map((to) => (
          <button
            key={to}
            type="button"
            disabled={move.isPending || technicianMissing(to) || gateOfMove(to) !== null}
            onClick={() =>
              needsConfirmation(to)
                ? setStep({ to, version: order.version, outcome: "", collectorName: "" })
                : move.mutate(moveRequest({ to, version: order.version, outcome: "", collectorName: "" }))
            }
          >
            {transitionLabel(order.status, to)}
          </button>
        ))}
      </div>
      {order.availableTransitions.some(technicianMissing) && (
        <p className="hint">Assign a technician before starting the diagnosis.</p>
      )}
      {blocked.map((gate) => (
        <p key={gate.problemType} className="advisory">
          {gate.reason}
        </p>
      ))}
      {step && (
        <form
          className="notice"
          aria-label={transitionLabel(order.status, step.to)}
          onSubmit={(event) => {
            event.preventDefault();
            if (readyToConfirm(step) && stepGate === null) {
              move.mutate(moveRequest(step), { onSuccess: () => setStep(null) });
            }
          }}
        >
          {step.to === "ReadyForCollection" && (
            <fieldset>
              <legend>Outcome</legend>
              {outcomesFor(order.status).map((outcome) => (
                <label key={outcome}>
                  <input
                    type="radio"
                    name="outcome"
                    value={outcome}
                    checked={step.outcome === outcome}
                    onChange={() => setStep({ ...step, outcome })}
                  />{" "}
                  {outcomeLabel(outcome)}
                </label>
              ))}
            </fieldset>
          )}
          {step.to === "Collected" && (
            <>
              <label htmlFor="collector-name">Collected by</label>
              <input
                id="collector-name"
                value={step.collectorName}
                maxLength={100}
                autoComplete="off"
                onChange={(event) => setStep({ ...step, collectorName: event.target.value })}
              />
            </>
          )}
          {stepGate && <p className="advisory">{stepGate.reason}</p>}
          <p className="hint">{confirmationText(step.to)}</p>
          <div className="actions">
            <button type="submit" disabled={!readyToConfirm(step) || stepGate !== null || move.isPending}>
              Confirm
            </button>
            <button type="button" className="secondary" onClick={() => setStep(null)}>
              Cancel
            </button>
          </div>
        </form>
      )}
      <Refusal error={move.error} />
      {move.data && !step && <p role="status">Status is now {statusLabel(move.data.status)}.</p>}
    </section>
  );
}

function NotesSection({ order }: { readonly order: WorkOrderDetail }) {
  const addNote = useAddWorkOrderNote(order.id);
  const kinds = order.canAddNote;
  const [chosen, setChosen] = useState("");
  const [body, setBody] = useState("");
  const kind = kinds.includes(chosen) ? chosen : (kinds[0] ?? "");

  return (
    <section className="card" aria-labelledby="notes-title">
      <h3 id="notes-title">Add a note</h3>
      {order.notesNeeded.map((needed) => (
        <p key={needed} className="advisory">
          {kinds.includes(needed)
            ? `Before the next step, add a ${needed.toLowerCase()} note.`
            : `The technician must add a ${needed.toLowerCase()} note before the next step.`}
        </p>
      ))}
      {order.status === "Intake" && kinds.includes("General") && (
        <p className="hint">To return the device without work, first add a general note with the reason.</p>
      )}
      {kinds.length === 0 && <p className="hint">No notes can be added to this work order now.</p>}
      {kinds.length > 0 && (
        <form
          onSubmit={(event) => {
            event.preventDefault();
            addNote.mutate({ kind, body, expectedVersion: order.version }, { onSuccess: () => setBody("") });
          }}
        >
          <label htmlFor="note-kind">Kind</label>
          <select id="note-kind" value={kind} onChange={(event) => setChosen(event.target.value)}>
            {kinds.map((option) => (
              <option key={option} value={option}>
                {option}
              </option>
            ))}
          </select>
          <label htmlFor="note-body">Note</label>
          <textarea
            id="note-body"
            value={body}
            maxLength={2000}
            rows={4}
            onChange={(event) => setBody(event.target.value)}
          />
          <button type="submit" disabled={body.trim() === "" || addNote.isPending}>
            Add note
          </button>
          <Refusal error={addNote.error} />
        </form>
      )}
    </section>
  );
}
