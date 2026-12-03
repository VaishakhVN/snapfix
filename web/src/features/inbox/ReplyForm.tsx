import { useState, type FormEvent } from "react";
import { useQueryClient } from "@tanstack/react-query";
import { useSignInAgain } from "../auth/session";
import { editAnyway, sendDraft, setText, useDraft } from "./drafts";

/** In UTF-16 units, as the server counts. */
const MAX_LENGTH = 2000;

export function ReplyForm({ conversationId, isOptedOut }: { conversationId: string; isOptedOut: boolean }) {
  const queryClient = useQueryClient();
  const signInAgain = useSignInAgain();
  const draft = useDraft(conversationId);
  const [isConfirmingEdit, setIsConfirmingEdit] = useState(false);
  const isTooLong = draft.text.length > MAX_LENGTH;
  const canSend = !isOptedOut && draft.state !== "sending" && draft.text.trim() !== "" && !isTooLong;

  function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!canSend) return;
    setIsConfirmingEdit(false);
    void sendDraft(conversationId, queryClient);
  }

  return (
    <form className="stack reply" aria-label="Reply" onSubmit={handleSubmit}>
      {isOptedOut && (
        <p className="advisory" role="status">
          The customer has opted out of messages. You cannot reply until they opt in again.
        </p>
      )}
      <label htmlFor="reply-text">Reply</label>
      <textarea
        id="reply-text"
        rows={4}
        value={draft.text}
        readOnly={draft.state !== "editing"}
        aria-invalid={isTooLong || undefined}
        aria-describedby={isTooLong ? "reply-length" : undefined}
        onChange={(event) => setText(conversationId, event.target.value)}
      />
      {isTooLong && (
        <p id="reply-length" className="field-error">
          {draft.text.length} of at most {MAX_LENGTH} characters.
        </p>
      )}
      {draft.error && (
        <p role="alert" className="form-error">
          {draft.error}
        </p>
      )}
      <div className="actions">
        <button type="submit" disabled={!canSend}>
          {draft.state === "sending" ? "Sending…" : draft.state === "uncertain" ? "Try again" : "Send reply"}
        </button>
        {draft.state === "uncertain" && !isConfirmingEdit && (
          <button type="button" className="secondary" onClick={() => setIsConfirmingEdit(true)}>
            Edit
          </button>
        )}
        {draft.isSignedOut && (
          <button type="button" className="secondary" onClick={signInAgain}>
            Sign in again
          </button>
        )}
      </div>
      {draft.state === "uncertain" && isConfirmingEdit && (
        <div role="alert" className="notice">
          <p>The first version may already have been sent. If you change it, the customer may get both.</p>
          <div className="actions">
            <button
              type="button"
              onClick={() => {
                setIsConfirmingEdit(false);
                editAnyway(conversationId);
              }}
            >
              Edit anyway
            </button>
            <button type="button" className="secondary" onClick={() => setIsConfirmingEdit(false)}>
              Keep it
            </button>
          </div>
        </div>
      )}
    </form>
  );
}
