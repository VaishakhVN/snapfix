import { PageLayout } from "../../app/PageLayout";
import { useIsOwner } from "../auth/session";
import { useAssistantSettings, useSwitchAssistant } from "./assistant";

export function AssistantPage() {
  const isOwner = useIsOwner();
  const settings = useAssistantSettings();
  const change = useSwitchAssistant();

  return (
    <PageLayout>
      <section className="card" aria-labelledby="assistant-title">
        <h1 id="assistant-title">Assistant</h1>
        {settings.isPending && <p role="status">Loading…</p>}
        {settings.isError && <p role="alert">Could not load the assistant’s setting.</p>}
        {settings.data && (
          <>
            <p role="status">The assistant is {settings.data.enabled ? "on" : "off"}.</p>
            {!settings.data.isAvailable && (
              <p className="advisory">This installation has no assistant, so nothing is answered.</p>
            )}
            <p className="hint">
              It answers with approved texts, notes what customers report and passes on their requests. Staff confirm
              every appointment. A staff reply stops it in that conversation.
            </p>
            {!isOwner && <p className="hint">Only the shop owner can change this.</p>}
            {isOwner && (settings.data.isAvailable || settings.data.enabled) && (
              <button type="button" disabled={change.isPending} onClick={() => change.mutate(!settings.data.enabled)}>
                {settings.data.enabled ? "Turn the assistant off" : "Turn the assistant on"}
              </button>
            )}
            {change.isError && <p role="alert">Could not save this. Try again.</p>}
          </>
        )}
      </section>
    </PageLayout>
  );
}
