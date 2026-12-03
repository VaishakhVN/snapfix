import { useState } from "react";
import { Navigate } from "react-router";
import { PageLayout } from "../../app/PageLayout";
import { formatInstant } from "../../format";
import { useSession } from "../auth/session";
import { PollNotice } from "../inbox/PollNotice";
import { useShop } from "../shop/shop";
import { SendForm } from "./SendForm";
import { useContacts, useDeliveries, useEndpoints } from "./simulator";

/** Decides only what is shown: without the flag the server has no such routes. */
export function SimulatorRoute() {
  return useSession().data?.simulatorEnabled ? <SimulatorPage /> : <Navigate to="/" replace />;
}

/** Nothing is kept after leaving the page, so neither is it after signing out. */
function SimulatorPage() {
  const endpoints = useEndpoints();
  const contacts = useContacts();
  const [address, setAddress] = useState("");
  const contact = contacts.data?.find((c) => c.address === address);
  const error = endpoints.error ?? contacts.error;

  return (
    <PageLayout>
      <section className="card" aria-labelledby="simulator-title">
        <h1 id="simulator-title">Customer simulator</h1>
        <p className="advisory">Simulator: you are writing as a customer. Use invented data only.</p>
        {error && (
          <PollNotice
            error={error}
            hasData={endpoints.data !== undefined && contacts.data !== undefined}
            retry={() => {
              void endpoints.refetch();
              void contacts.refetch();
            }}
          />
        )}
        {!error && (endpoints.isPending || contacts.isPending) && <p role="status">Loading…</p>}
        {endpoints.data?.length === 0 && <p>This shop has no simulated address.</p>}
        {endpoints.data && contacts.data && (
          <SendForm endpoints={endpoints.data} contacts={contacts.data} address={address} onAddress={setAddress} />
        )}
      </section>
      {contact && <Replies key={contact.id} contactId={contact.id} address={contact.address} />}
    </PageLayout>
  );
}

function Replies({ contactId, address }: { contactId: string; address: string }) {
  const shop = useShop().data;
  const query = useDeliveries(contactId);
  return (
    <section className="card" aria-labelledby="replies-title">
      <h2 id="replies-title">Replies to {address}</h2>
      <p className="hint">The 50 newest, newest first. The inbox shows the whole conversation.</p>
      {query.isPending && <p role="status">Loading replies…</p>}
      {query.error && (
        <PollNotice error={query.error} hasData={query.data !== undefined} retry={() => void query.refetch()} />
      )}
      {query.data?.length === 0 && <p>No replies yet.</p>}
      {query.data && query.data.length > 0 && (
        <ul className="review" aria-label="Replies">
          {query.data.map((reply) => (
            <li key={reply.messageId}>
              <p className="message-text">{reply.text}</p>
              <p className="hint">{shop && formatInstant(reply.deliveredAt, shop.timeZone, shop.locale)}</p>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}
