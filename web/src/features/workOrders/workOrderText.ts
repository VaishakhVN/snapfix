import type { WorkOrderEvent } from "../../api/client";
import { formatMoney } from "../../money";
import { WORK_ORDER_STATUSES, type WorkOrderStatus } from "./workOrders";

const STATUS_LABELS: Record<WorkOrderStatus, string> = {
  Intake: "Intake",
  Diagnosing: "Diagnosing",
  InRepair: "In repair",
  ReadyForCollection: "Ready for collection",
  Collected: "Collected",
  Closed: "Closed",
};

/** How an approval closed without a decision was closed, as the timeline names it (ADR 0026, section 15). */
const APPROVAL_CLOSED_BY: Readonly<Record<string, string>> = {
  Closed: "closed by the counter device",
  Cancelled: "cancelled by staff",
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

/** An estimate as the timeline names it. Events never carry its lines, only its number. */
function estimateName(event: WorkOrderEvent): string {
  return event.estimateNumber === null ? "An estimate" : `Estimate ${event.estimateNumber}`;
}

/** The version an edit or a draft names, if the event has one. */
function versionOf(event: WorkOrderEvent): string {
  return event.estimateVersion === null ? "" : ` (version ${event.estimateVersion})`;
}

/** The price limit an event names, once the estimate has a currency and a total. */
function limitOf(event: WorkOrderEvent, locale: string): string {
  if (event.estimateCurrency === null || event.estimatePayableMax === null) return "";
  return `, up to ${formatMoney(Number(event.estimatePayableMax).toFixed(2), event.estimateCurrency, locale)}`;
}

/** The estimate this one replaced, if the event names it. */
function replacesOf(event: WorkOrderEvent): string {
  return event.estimateSupersededNumber === null ? "" : ` It replaces estimate ${event.estimateSupersededNumber}.`;
}

/**
 * One line of the timeline. Events carry no note text: the words of a note are only in the notes. An estimate's event names
 * its number, its version and its price limit, and never its lines.
 */
export function describeEvent(event: WorkOrderEvent, locale = "en-US"): string {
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
    case "EstimateDrafted":
      return `${estimateName(event)} was drafted.`;
    case "EstimateChanged":
      return `${estimateName(event)} was changed${versionOf(event)}.`;
    case "EstimateDiscarded":
      return `${estimateName(event)} was discarded.`;
    case "EstimateConfirmed":
      return `${estimateName(event)} was confirmed${limitOf(event, locale)}.${replacesOf(event)}`;
    case "EstimateApproved":
      return `${estimateName(event)} was approved at the counter${limitOf(event, locale)}.${replacesOf(event)}`;
    case "EstimateDeclined":
      return `${estimateName(event)} was declined at the counter.`;
    case "EstimateWithdrawn":
      return `${estimateName(event)} was withdrawn.`;
    case "ApprovalSent":
      return `An approval was started for ${estimateName(event)} on a counter device.`;
    case "ApprovalClosed":
      return `The approval for ${estimateName(event)} was ${APPROVAL_CLOSED_BY[event.closedReason ?? ""] ?? "closed without a decision"}.`;
    default:
      return event.kind;
  }
}
