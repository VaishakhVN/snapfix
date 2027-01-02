import type { ReactNode } from "react";
import { NavLink, useNavigate } from "react-router";
import { useIsOwner, useLogout, useSession } from "../features/auth/session";

/** The header and navigation shared by every signed-in page. */
export function PageLayout({ children }: { children: ReactNode }) {
  const session = useSession();
  const isOwner = useIsOwner();
  const mustChange = session.data?.mustChangePassword ?? false;
  const logout = useLogout();
  const navigate = useNavigate();

  function handleLogout() {
    logout.mutate(undefined, { onSettled: () => navigate("/login", { replace: true }) });
  }

  return (
    <main className="shop-page">
      <header className="topbar">
        <span className="brand">SnapFix</span>
        {/* Until a temporary password is replaced, nothing else is reachable (ADR 0019). */}
        {!mustChange && (
          <nav aria-label="Main">
            <NavLink to="/" end>
              Home
            </NavLink>
            <NavLink to="/inbox">Inbox</NavLink>
            <NavLink to="/bookings">Requests</NavLink>
            <NavLink to="/work-orders">Work orders</NavLink>
            <NavLink to="/stock">Stock</NavLink>
            <NavLink to="/availability">Availability</NavLink>
            <NavLink to="/settings/profile">Shop profile</NavLink>
            <NavLink to="/settings/hours">Weekly hours</NavLink>
            <NavLink to="/settings/closures">Closures</NavLink>
            <NavLink to="/settings/services">Services</NavLink>
            <NavLink to="/settings/assistant">Assistant</NavLink>
            {isOwner && <NavLink to="/settings/accounts">Accounts</NavLink>}
            {isOwner && <NavLink to="/settings/jobs">Background tasks</NavLink>}
            {session.data?.simulatorEnabled && <NavLink to="/simulator">Simulator</NavLink>}
            <NavLink to="/account/password">Change password</NavLink>
          </nav>
        )}
        <span className="user">{session.data?.email}</span>
        <button type="button" onClick={handleLogout} disabled={logout.isPending}>
          Sign out
        </button>
      </header>
      {children}
    </main>
  );
}
