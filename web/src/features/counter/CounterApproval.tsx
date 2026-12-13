import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { type ReactNode, useState } from "react";
import { ApiError, type CounterApproval, type CounterApprovalLine } from "../../api/client";
import { ESTIMATE_CHANGED } from "../../api/problemTypes";
import { formatInstant } from "../../format";
import { formatMoney } from "../../money";
import { closeApproval, decideApproval, describeFailure, isEnded, newSubmissionId, POLL_MS, readApproval } from "./counter";
import { Page, StartScreen, type Flow } from "./CounterScreens";

/** The one approval this device may show. The counter reads nothing else about the shop's estimates. */
const APPROVAL_KEY = ["counter", "approval"] as const;

type Decision = "approve" | "decline";

/** The tax treatment as the customer reads it: the label, and whether the tax is added to the price or included in it. */
function taxTreatment(approval: CounterApproval): string {
  if (approval.taxMode === "None") return "No tax";
  const placement = approval.taxMode === "Inclusive" ? "included in the price" : "added to the price";
  return `${approval.taxLabel}, ${placement}`;
}

/**
 * The start screen, unless an estimate is waiting for the customer's answer on this device. While nothing is waiting the
 * device asks again on a timer; once an estimate is on screen the timer stops and it is not replaced by the next poll.
 */
export function StartOrApproval({ flow, signOut }: { readonly flow: Flow; readonly signOut: ReactNode }) {
  const approval = useQuery({
    queryKey: APPROVAL_KEY,
    queryFn: ({ signal }) => readApproval(signal),
    refetchInterval: (query) => (query.state.data ? false : POLL_MS),
    refetchOnWindowFocus: false,
    retry: false,
  });

  if (approval.data) {
    return <ApprovalScreen key={approval.data.sessionId} approval={approval.data} />;
  }
  return <StartScreen flow={flow} signOut={signOut} />;
}

/** The estimate and the two answers. What it shows is what the digest covers, and the answer sends that digest back. */
function ApprovalScreen({ approval }: { readonly approval: CounterApproval }) {
  const queryClient = useQueryClient();
  // One submission per estimate on screen: a retry of the same answer gets the answer already recorded.
  const [submissionId] = useState(newSubmissionId);
  const decide = useMutation({
    mutationFn: (decision: Decision) =>
      decideApproval(approval.sessionId, { decision, digest: approval.digest, submissionId }),
  });
  const back = () => void queryClient.invalidateQueries({ queryKey: APPROVAL_KEY });
  // Closing without a decision ends the session on the server, so the screen returns to Start. A session that already ended is the same.
  const close = useMutation({
    mutationFn: () => closeApproval(approval.sessionId),
    onSuccess: () => back(),
    onError: (error: unknown) => {
      if (isEnded(error)) back();
    },
  });

  if (decide.isSuccess && decide.variables) {
    return (
      <Page title={decide.variables === "approve" ? "Approved" : "Declined"}>
        <p>Your answer is recorded for estimate {approval.number}.</p>
        <button type="button" onClick={back}>
          Done
        </button>
      </Page>
    );
  }

  const failure = decide.error;
  const ended = failure instanceof ApiError && (failure.status === 404 || (failure.status === 409 && failure.type !== ESTIMATE_CHANGED));
  const changed = failure instanceof ApiError && failure.type === ESTIMATE_CHANGED;

  return (
    <Page title="Approve this estimate?">
      <p>Estimate {approval.number}</p>
      <LinesTable approval={approval} />
      <Totals approval={approval} />
      <div className="actions">
        <button type="button" disabled={decide.isPending} onClick={() => decide.mutate("approve")}>
          Approve
        </button>
        <button type="button" className="secondary" disabled={decide.isPending} onClick={() => decide.mutate("decline")}>
          Decline
        </button>
      </div>
      <button type="button" className="secondary" disabled={close.isPending || decide.isPending} onClick={() => close.mutate()}>
        Close without a decision
      </button>
      {close.isError && !isEnded(close.error) && <p role="alert">{describeFailure(close.error)}</p>}
      {failure && (
        <div role="alert">
          <p>
            {changed ? "The estimate changed while it was on screen. Check it again before answering." : failure.message}
          </p>
          {changed || ended ? (
            <button type="button" className="secondary" onClick={back}>
              {changed ? "Look again" : "Done"}
            </button>
          ) : (
            <button
              type="button"
              className="secondary"
              disabled={decide.isPending}
              onClick={() => {
                if (decide.variables) decide.mutate(decide.variables);
              }}
            >
              Try again
            </button>
          )}
        </div>
      )}
    </Page>
  );
}

/** Money as this device shows it: the browser's locale and the estimate's currency. */
const money = (amount: number | string, currency: string): string =>
  formatMoney(Number(amount).toFixed(2), currency, navigator.language);

function range(min: number | string | null, max: number | string | null, currency: string): string {
  if (min === null || max === null) return "Not set";
  return Number(min) === Number(max) ? money(min, currency) : `${money(min, currency)} to ${money(max, currency)}`;
}

function LinesTable({ approval }: { readonly approval: CounterApproval }) {
  const currency = approval.currency;
  return (
    <table aria-label="Lines">
      <thead>
        <tr>
          <th scope="col">Line</th>
          <th scope="col">Quantity</th>
          <th scope="col">Each</th>
          <th scope="col">Total</th>
        </tr>
      </thead>
      <tbody>
        {approval.lines.map((line: CounterApprovalLine, index) => (
          <tr key={index}>
            <td>{line.description}</td>
            <td>{line.quantity}</td>
            <td>{range(line.unitMin, line.unitMax, currency)}</td>
            <td>{range(line.lineMin, line.lineMax, currency)}</td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}

function Totals({ approval }: { readonly approval: CounterApproval }) {
  const currency = approval.currency;
  const locale = navigator.language;
  const timeZone = Intl.DateTimeFormat().resolvedOptions().timeZone;
  return (
    <dl>
      <dt>Subtotal</dt>
      <dd>{range(approval.subtotalMin, approval.subtotalMax, currency)}</dd>
      <dt>Tax</dt>
      <dd>
        {range(approval.taxMin, approval.taxMax, currency)}, {taxTreatment(approval)}
      </dd>
      <dt>Amount payable</dt>
      <dd>{range(approval.payableMin, approval.payableMax, currency)}</dd>
      {approval.chargeMode === "NoCharge" && (
        <>
          <dt>Charge</dt>
          <dd>No charge{approval.noChargeReason ? `: ${approval.noChargeReason}` : ""}</dd>
        </>
      )}
      {approval.noChargeNote && (
        <>
          <dt>Note</dt>
          <dd>{approval.noChargeNote}</dd>
        </>
      )}
      <dt>Valid until</dt>
      <dd>{formatInstant(approval.validUntil, timeZone, locale)}</dd>
    </dl>
  );
}
