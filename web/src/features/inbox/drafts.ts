import { useSyncExternalStore } from "react";
import type { QueryClient } from "@tanstack/react-query";
import { ApiError, apiFetch, type ReplyRequest } from "../../api/client";
import { CONTACT_OPTED_OUT } from "../../api/problemTypes";
import { inboxQueryKey, messagesQueryKey, repliesPath } from "./inbox";

const SEND_TIMEOUT_MS = 30_000;

/** Nobody knows whether it was saved while "uncertain". The text and ID are then kept exactly as sent. */
export interface Draft {
  readonly text: string;
  readonly state: "editing" | "sending" | "uncertain";
  readonly clientMessageId: string | null;
  readonly error: string | null;
  readonly isSignedOut: boolean;
  /** When the server refused a reply because of an opt-out. */
  readonly refusedAt: number | null;
}

const EMPTY: Draft = {
  text: "",
  state: "editing",
  clientMessageId: null,
  error: null,
  isSignedOut: false,
  refusedAt: null,
};

/** In memory only, so that customers' conversations never reach the browser's storage. */
let drafts = new Map<string, Draft>();
const listeners = new Set<() => void>();

export function useDraft(conversationId: string): Draft {
  return useSyncExternalStore(subscribe, () => getDraft(conversationId));
}

export function setText(conversationId: string, text: string): void {
  const draft = getDraft(conversationId);
  if (draft.state === "editing") set(conversationId, { ...draft, text, error: null });
}

/** Gives up on knowing what became of the first version. The next send is a new reply. */
export function editAnyway(conversationId: string): void {
  const draft = getDraft(conversationId);
  if (draft.state === "uncertain") set(conversationId, { ...EMPTY, text: draft.text });
}

/** The server has this reply after all. */
export function resolveSaved(conversationId: string, clientMessageId: string): void {
  if (getDraft(conversationId).clientMessageId === clientMessageId) set(conversationId, EMPTY);
}

/** For another user, or none. An answer that is still on its way is then ignored. */
export function clearDrafts(): void {
  drafts = new Map();
  listeners.forEach((listener) => listener());
}

/** Sends the draft, or sends it again with the same ID. Does nothing while it is being sent. */
export async function sendDraft(conversationId: string, queryClient: QueryClient): Promise<void> {
  const draft = getDraft(conversationId);
  if (draft.state === "sending") return;
  const clientMessageId = draft.clientMessageId ?? crypto.randomUUID();
  const sending: Draft = { ...EMPTY, text: draft.text, state: "sending", clientMessageId };
  set(conversationId, sending);

  let outcome: Draft;
  try {
    const body: ReplyRequest = { clientMessageId, text: draft.text };
    await apiFetch(repliesPath(conversationId), {
      method: "POST",
      body,
      signal: AbortSignal.timeout(SEND_TIMEOUT_MS),
    });
    outcome = EMPTY;
  } catch (error) {
    outcome = afterFailure(sending, draft.state === "uncertain", error);
  }

  // Signed out meanwhile, or found by a poll.
  if (drafts.get(conversationId) !== sending) return;
  set(conversationId, outcome);
  if (outcome === EMPTY || outcome.refusedAt !== null) {
    // Cancels a poll that started before this, so it cannot put older messages back.
    void queryClient.invalidateQueries({ queryKey: messagesQueryKey(conversationId) });
    void queryClient.invalidateQueries({ queryKey: inboxQueryKey });
  }
}

function afterFailure(sent: Draft, wasUncertain: boolean, error: unknown): Draft {
  const status = error instanceof ApiError ? error.status : 0;
  const isSignedOut = status === 401;
  if (error instanceof ApiError && error.type === CONTACT_OPTED_OUT) {
    // The server looks for the ID first, so this also says that no earlier attempt was saved.
    return { ...EMPTY, text: sent.text, error: error.title, refusedAt: Date.now() };
  }
  if (status === 400 && error instanceof ApiError && error.errors.text) {
    return { ...EMPTY, text: sent.text, error: error.errors.text[0] ?? error.title };
  }
  if (wasUncertain || status === 0 || status >= 500) {
    const message = isSignedOut ? "Your session has ended." : "The reply may not have been sent.";
    return { ...sent, state: "uncertain", error: message, isSignedOut };
  }
  const message = isSignedOut ? "Your session has ended. The reply was not sent." : "The reply was not sent.";
  return { ...EMPTY, text: sent.text, error: message, isSignedOut };
}

function getDraft(conversationId: string): Draft {
  return drafts.get(conversationId) ?? EMPTY;
}

function set(conversationId: string, draft: Draft): void {
  if (draft === EMPTY) drafts.delete(conversationId);
  else drafts.set(conversationId, draft);
  listeners.forEach((listener) => listener());
}

function subscribe(listener: () => void): () => void {
  listeners.add(listener);
  return () => listeners.delete(listener);
}
