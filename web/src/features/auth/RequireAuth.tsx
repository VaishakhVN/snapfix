import { Navigate, Outlet, useLocation } from "react-router";
import { useSession } from "./session";

/** Renders nested routes only for a signed-in user; otherwise redirects to the login page. */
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

  return <Outlet />;
}
