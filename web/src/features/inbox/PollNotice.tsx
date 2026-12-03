import { useSignInAgain } from "../auth/session";
import { statusOf } from "./inbox";

/** Says that what is shown may be old, or that nothing could be loaded. */
export function PollNotice({ error, hasData, retry }: { error: Error; hasData: boolean; retry: () => void }) {
  const signInAgain = useSignInAgain();
  const isSignedOut = statusOf(error) === 401;
  return (
    <div role="alert" className="notice">
      <p>
        {isSignedOut
          ? "Your session has ended."
          : hasData
            ? "Could not refresh. What is shown may be out of date."
            : "Could not load the messages."}
      </p>
      {isSignedOut && <p>To keep what you have written, sign in in another tab, then choose “Try again”.</p>}
      <div className="actions">
        <button type="button" onClick={retry}>
          Try again
        </button>
        {isSignedOut && (
          <button type="button" className="secondary" onClick={signInAgain}>
            Sign in again
          </button>
        )}
      </div>
    </div>
  );
}
