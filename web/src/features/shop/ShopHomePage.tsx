import { useQuery } from "@tanstack/react-query";
import { useNavigate } from "react-router";
import { apiFetch, type Shop } from "../../api/client";
import { useLogout, useSession } from "../auth/session";

export function ShopHomePage() {
  const session = useSession();
  const logout = useLogout();
  const navigate = useNavigate();
  const shop = useQuery({ queryKey: ["shop"], queryFn: () => apiFetch<Shop>("/api/shop") });

  function handleLogout() {
    logout.mutate(undefined, { onSettled: () => navigate("/login", { replace: true }) });
  }

  return (
    <main className="shop-page">
      <header className="topbar">
        <span className="brand">SnapFix</span>
        <span className="user">{session.data?.email}</span>
        <button type="button" onClick={handleLogout} disabled={logout.isPending}>
          Sign out
        </button>
      </header>

      {shop.isPending && <p role="status">Loading shop…</p>}
      {shop.isError && <p role="alert">Could not load your shop.</p>}
      {shop.data && (
        <section className="card" aria-labelledby="shop-name">
          <h1 id="shop-name">{shop.data.name}</h1>
          <dl className="settings">
            <dt>Time zone</dt>
            <dd>{shop.data.timeZone}</dd>
            <dt>Currency</dt>
            <dd>{shop.data.currency}</dd>
            <dt>Locale</dt>
            <dd>{shop.data.locale}</dd>
          </dl>
        </section>
      )}
    </main>
  );
}
