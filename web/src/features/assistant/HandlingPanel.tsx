import { useMutation, useQueryClient } from "@tanstack/react-query";
import { apiFetch, type Handling, type Shop } from "../../api/client";
import { formatInstant } from "../../format";
import { inboxQueryKey, messagesQueryKey } from "../inbox/inbox";
import { useAssistantSettings } from "./assistant";

const REASONS: Readonly<Record<string, string>> = {
  StaffReply: "since a staff reply",
  Handoff: "the assistant handed it over",
  ProposalRejected: "a request was rejected",
};

interface HandlingPanelProps {
  conversationId: string;
  handling: Handling;
  shop: Shop | undefined;
}

/** Who answers the customer, and whether anything needs attention now. */
export function HandlingPanel({ conversationId, handling, shop }: HandlingPanelProps) {
  const settings = useAssistantSettings();
  const queryClient = useQueryClient();
  const resume = useMutation({
    mutationFn: () => apiFetch<undefined>(`/api/conversations/${conversationId}/resume`, { method: "POST" }),
    onSettled: () =>
      Promise.all([
        queryClient.invalidateQueries({ queryKey: messagesQueryKey(conversationId) }),
        queryClient.invalidateQueries({ queryKey: inboxQueryKey }),
      ]),
  });
  const isOn = settings.data?.enabled ?? false;
  const isStaff = handling.handledBy === "Staff";
  const canReturn = isStaff && isOn;
  const at = handling.hazardReportedAt;
  const reportedAt = at && shop ? ` on ${formatInstant(at, shop.timeZone, shop.locale)}` : "";

  return (
    <div role="group" aria-label="Who answers">
      {handling.hazardNeedsAttention && (
        <div role="alert" className="notice">
          <p>
            <strong>Possible hazard: needs attention now.</strong> Reported{reportedAt}.
          </p>
        </div>
      )}
      {!handling.hazardNeedsAttention && at && (
        <p className="hint">A possible hazard was reported earlier{reportedAt}. Staff have dealt with it.</p>
      )}
      {!handling.hazardNeedsAttention && handling.needsAttention && (
        <p>
          <strong className="tag">Needs attention</strong>
        </p>
      )}
      {isOn && !isStaff && <p>The assistant answers.</p>}
      {isStaff && <p>Staff answer{handling.reason && `: ${REASONS[handling.reason] ?? handling.reason}`}.</p>}
      {(canReturn || handling.needsAttention) && (
        <button type="button" className="secondary" disabled={resume.isPending} onClick={() => resume.mutate()}>
          {canReturn ? "Let the assistant answer again" : "Mark as dealt with"}
        </button>
      )}
      {resume.isError && <p role="alert">Could not save this. Try again.</p>}
    </div>
  );
}
