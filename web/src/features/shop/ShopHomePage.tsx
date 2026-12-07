import { PageLayout } from "../../app/PageLayout";
import { JobsAlert } from "../jobs/JobsPage";
import { useShop } from "./shop";

export function ShopHomePage() {
  const shop = useShop();

  return (
    <PageLayout>
      <JobsAlert />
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
    </PageLayout>
  );
}
