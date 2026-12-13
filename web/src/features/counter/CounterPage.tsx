import { useCallback, useEffect, useEffectEvent, useState } from "react";
import { Link, Navigate, useLocation, useNavigate } from "react-router";
import { ApiError } from "../../api/client";
import { useLogout, useSession, useSignInAgain } from "../auth/session";
import { closeSession, COUNTER_STAGE, IDLE_MS, IDLE_WARNING_MS, isEnded, isSignedOut, readSession } from "./counter";
import type { CounterSession } from "./counter";
import { StartOrApproval } from "./CounterApproval";
import {
  ContactScreen,
  DetailsScreen,
  EndedScreen,
  HandoffScreen,
  SafetyScreen,
  SentScreen,
  ServiceScreen,
  TimeScreen,
  type Flow,
  type Screen,
  type Ticket,
} from "./CounterScreens";

/** True for an account that is only a counter device, as the server's CounterDevice policy requires. */
export const isCounterDevice = (roles: readonly string[]) =>
  roles.includes("Counter") && !roles.includes("Owner") && !roles.includes("Staff");

/** The counter tablet, for a signed-in counter device only. Decides only what is shown: the server decides what is allowed. */
export function CounterRoute() {
  const session = useSession();
  const location = useLocation();

  if (session.isPending) {
    return <p role="status">Loading…</p>;
  }

  if (session.isError && !session.data) {
    return <p role="alert">SnapFix is unavailable right now. Please try again shortly.</p>;
  }

  if (!session.data) {
    return <Navigate to="/login" replace state={{ from: location.pathname }} />;
  }

  if (!isCounterDevice(session.data.roles)) {
    return (
      <main className="auth-page">
        <section className="card" aria-labelledby="counter-only-title">
          <h1 id="counter-only-title">This page is for the counter tablet</h1>
          <p>Sign in with the shop’s counter device account to use it.</p>
          <Link to="/">Back to SnapFix</Link>
        </section>
      </main>
    );
  }

  return <CounterPage />;
}

/**
 * One customer at a time. Each customer gets a fresh flow: when it ends, the whole flow is discarded with everything the
 * customer typed or was shown, and the next one starts from nothing. The session ID lives only here, in memory, so a reload
 * never resumes a session.
 */
function CounterPage() {
  const [customer, setCustomer] = useState(0);
  const next = useCallback(() => setCustomer((count) => count + 1), []);
  return (
    <main className="counter-page">
      <header className="topbar">
        <span className="brand">SnapFix</span>
      </header>
      <CustomerFlow key={customer} onDone={next} />
    </main>
  );
}

function CustomerFlow({ onDone }: { onDone: () => void }) {
  const [screen, setScreen] = useState<Screen>({ kind: "start" });
  const signInAgain = useSignInAgain();
  const ticket = "ticket" in screen ? screen.ticket : null;

  const finish = () => {
    if (ticket) closeSession(ticket.id);
    onDone();
  };
  const idle = useIdle(screen.kind !== "start", finish);

  const settle = (current: Ticket, session: CounterSession) => {
    switch (session.stage) {
      case "Intake":
        setScreen({ kind: "details", ticket: current, draft: { device: "", problem: "" }, errors: {} });
        return;
      case "HandedToStaff":
        setScreen({ kind: "handoff", ticket: current, text: session.handoffText ?? "Please wait for staff." });
        return;
      case "ChooseTime":
        setScreen({ kind: "service", ticket: current });
        return;
      case "Submitted":
        setScreen({ kind: "sent", ticket: current, session });
        return;
      default:
        setScreen({ kind: "ended" });
    }
  };

  const flow: Flow = {
    go: setScreen,
    settle,
    finish,
    handle: (current, error) => {
      if (isEnded(error)) {
        setScreen({ kind: "ended" });
        return true;
      }
      if (isSignedOut(error)) {
        signInAgain();
        return true;
      }
      if (current && error instanceof ApiError && error.status === 409 && error.type === COUNTER_STAGE) {
        // Another tap got there first: show the session as the server has it.
        readSession(current.id).then(
          (session) => settle(current, session),
          () => setScreen({ kind: "ended" }),
        );
        return true;
      }
      return false;
    },
  };

  return (
    <div className="counter" onPointerDownCapture={idle.touched} onKeyDownCapture={idle.touched}>
      {idle.warning && (
        <p role="status" className="notice">
          Still there? Touch the screen to keep going.
        </p>
      )}
      <CurrentScreen screen={screen} flow={flow} />
    </div>
  );
}

function CurrentScreen({ screen, flow }: { screen: Screen; flow: Flow }) {
  switch (screen.kind) {
    case "start":
      return <StartOrApproval flow={flow} signOut={<SignOutTablet />} />;
    case "details":
      return <DetailsScreen flow={flow} ticket={screen.ticket} draft={screen.draft} errors={screen.errors} />;
    case "safety":
      return <SafetyScreen flow={flow} ticket={screen.ticket} draft={screen.draft} />;
    case "handoff":
      return <HandoffScreen flow={flow} text={screen.text} />;
    case "service":
      return <ServiceScreen flow={flow} ticket={screen.ticket} notice={screen.notice} />;
    case "time":
      return <TimeScreen flow={flow} ticket={screen.ticket} service={screen.service} offers={screen.offers} notice={screen.notice} />;
    case "contact":
      return (
        <ContactScreen
          flow={flow}
          ticket={screen.ticket}
          service={screen.service}
          offers={screen.offers}
          offer={screen.offer}
          submissionId={screen.submissionId}
        />
      );
    case "sent":
      return <SentScreen flow={flow} ticket={screen.ticket} initial={screen.session} />;
    case "ended":
      return <EndedScreen flow={flow} />;
  }
}

/**
 * Ends the flow after a while without a touch or a key. Only the customer's own input counts: a poll, or a screen the server
 * changed, keeps nothing open.
 */
function useIdle(active: boolean, onIdle: () => void) {
  const [warning, setWarning] = useState(false);
  const [touches, setTouches] = useState(0);
  const end = useEffectEvent(onIdle);

  useEffect(() => {
    if (!active) return;
    const warn = setTimeout(() => setWarning(true), IDLE_MS - IDLE_WARNING_MS);
    const stop = setTimeout(() => end(), IDLE_MS);
    return () => {
      clearTimeout(warn);
      clearTimeout(stop);
    };
  }, [active, touches]);

  const touched = useCallback(() => {
    setWarning(false);
    setTouches((count) => count + 1);
  }, []);

  return { warning: active && warning, touched };
}

/** For staff, on the Start screen only, behind a confirmation. */
function SignOutTablet() {
  const logout = useLogout();
  const navigate = useNavigate();
  const [isAsking, setIsAsking] = useState(false);

  if (!isAsking) {
    return (
      <button type="button" className="secondary small" onClick={() => setIsAsking(true)}>
        Sign out this tablet
      </button>
    );
  }

  return (
    <div role="alertdialog" aria-label="Sign out this tablet" className="notice">
      <p>Staff only: the tablet needs the device account to sign in again.</p>
      <div className="actions">
        <button
          type="button"
          disabled={logout.isPending}
          onClick={() => logout.mutate(undefined, { onSettled: () => navigate("/login", { replace: true }) })}
        >
          Sign out
        </button>
        <button type="button" className="secondary" onClick={() => setIsAsking(false)}>
          Cancel
        </button>
      </div>
    </div>
  );
}
