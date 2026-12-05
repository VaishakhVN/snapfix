import { Navigate, Outlet, useLocation } from "react-router";
import { CHANGE_PASSWORD_PATH, useSession } from "./session";

/**
 * Renders nested routes only for a signed-in owner or staff member; otherwise redirects to the login page. A counter device
 * reaches nothing else (ADR 0013), so it goes to the counter before any staff page asks the server for anything. A person
 * with a temporary password goes to the password change.
 */
export function RequireAuth() {
  const session = useSession();
  const location = useLocation();

  if (session.isPending) {
    return <p role="status">Loading…</p>;
  }

  // Once signed in, a failed background check must not unmount a page with unsaved work.
  if (session.isError && !session.data) {
    return <p role="alert">SnapFix is unavailable right now. Please try again shortly.</p>;
  }

  if (!session.data) {
    return <Navigate to="/login" replace state={{ from: location.pathname }} />;
  }

  if (session.data.roles.includes("Counter")) {
    return <Navigate to="/counter" replace />;
  }

  // A temporary password the owner set must be replaced first (ADR 0019). The server refuses every other route anyway.
  if (session.data.mustChangePassword && location.pathname !== CHANGE_PASSWORD_PATH) {
    return <Navigate to={CHANGE_PASSWORD_PATH} replace />;
  }

  return <Outlet />;
}
