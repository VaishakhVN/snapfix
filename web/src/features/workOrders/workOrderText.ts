import type { WorkOrderEvent } from "../../api/client";
import { WORK_ORDER_STATUSES, type WorkOrderStatus } from "./workOrders";

const STATUS_LABELS: Record<WorkOrderStatus, string> = {
  Intake: "Intake",
  Diagnosing: "Diagnosing",
  InRepair: "In repair",
  ReadyForCollection: "Ready for collection",
  Collected: "Collected",
  Closed: "Closed",
};

const OUTCOMES = ["Repaired", "NotRepaired"] as const;

export type Outcome = (typeof OUTCOMES)[number];

const OUTCOME_LABELS: Record<Outcome, string> = {
  Repaired: "Repaired",
  NotRepaired: "Not repaired",
};

function isStatus(value: string): value is WorkOrderStatus {
  return (WORK_ORDER_STATUSES as readonly string[]).includes(value);
}

function isOutcome(value: string): value is Outcome {
  return (OUTCOMES as readonly string[]).includes(value);
}

export function statusLabel(status: string): string {
  return isStatus(status) ? STATUS_LABELS[status] : status;
}

export function outcomeLabel(outcome: string): string {
  return isOutcome(outcome) ? OUTCOME_LABELS[outcome] : outcome;
}

/** The outcomes a move to ready for collection may record. A device returned without work was not repaired. */
export function outcomesFor(from: string): readonly Outcome[] {
  return from === "Intake" ? ["NotRepaired"] : OUTCOMES;
}

/** The button that makes a move, named for what the person is doing. */
export function transitionLabel(from: string, to: string): string {
  switch (to) {
    case "Diagnosing":
      return "Start diagnosis";
    case "InRepair":
      return from === "ReadyForCollection" ? "Reopen for repair" : "Start repair";
    case "ReadyForCollection":
      return "Mark ready for collection";
    case "Collected":
      return "Record collection";
    case "Closed":
      return "Close work order";
    default:
      return `Move to ${statusLabel(to)}`;
  }
}

/** Whether a move asks for details or is final, so it is confirmed on screen before it is sent. */
export function needsConfirmation(to: string): boolean {
  return to === "ReadyForCollection" || to === "Collected" || to === "Closed";
}

/** One line of the timeline. Events carry no note text: the words of a note are only in the notes. */
export function describeEvent(event: WorkOrderEvent): string {
  switch (event.kind) {
    case "CheckedIn":
      return "Checked in.";
    case "TechnicianAssigned":
      return event.technicianAfter ? `Assigned to ${event.technicianAfter}.` : "Assignment cleared.";
    case "NoteAdded":
      return "A note was added.";
    case "StatusChanged": {
      const change = `Status changed from ${statusLabel(event.fromStatus ?? "")} to ${statusLabel(event.toStatus ?? "")}.`;
      return event.outcome ? `${change} Outcome: ${outcomeLabel(event.outcome)}.` : change;
    }
    default:
      return event.kind;
  }
}
