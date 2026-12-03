import { useQuery } from "@tanstack/react-query";
import {
  ApiError,
  apiFetch,
  type SimulatorContact,
  type SimulatorDelivery,
  type SimulatorEndpoint,
  type SimulatorMessageResult,
} from "../../api/client";
import { polling, withTimeout } from "../inbox/inbox";

/** The server's limits. It decides, by the actual bytes. */
export const MAX_TEXT = 4000;
export const MAX_PHOTOS = 3;
export const PHOTO_TYPES = ["image/jpeg", "image/png", "image/webp"];
const MAX_PHOTO_BYTES = 10 * 1024 * 1024;

/** Includes waiting for the server's only photo slot. */
const SEND_TIMEOUT_MS = 4 * 60_000;

export const endpointsQueryKey = ["simulator", "endpoints"] as const;
export const contactsQueryKey = ["simulator", "contacts"] as const;
export const deliveriesQueryKey = (contactId: string) => ["simulator", "deliveries", contactId] as const;

export const useEndpoints = () =>
  useQuery({
    queryKey: endpointsQueryKey,
    queryFn: ({ signal }) => apiFetch<SimulatorEndpoint[]>("/api/simulator/endpoints", { signal: withTimeout(signal) }),
  });

export const useContacts = () =>
  useQuery({
    queryKey: contactsQueryKey,
    queryFn: ({ signal }) => apiFetch<SimulatorContact[]>("/api/simulator/contacts", { signal: withTimeout(signal) }),
  });

/** Each customer has its own key, so an answer cannot appear under another. */
export const useDeliveries = (contactId: string) =>
  useQuery({
    queryKey: deliveriesQueryKey(contactId),
    queryFn: ({ signal }) =>
      apiFetch<SimulatorDelivery[]>(`/api/simulator/contacts/${encodeURIComponent(contactId)}/deliveries`, {
        signal: withTimeout(signal),
      }),
    ...polling,
  });

export const isAddress = (text: string) => /^\+[1-9][0-9]{1,14}$/.test(text);

export function checkPhoto(file: File): string | null {
  // Some systems give no type. The server looks at the bytes.
  if (file.type !== "" && !PHOTO_TYPES.includes(file.type)) return "Only JPEG, PNG and WebP photos are supported.";
  if (file.size > MAX_PHOTO_BYTES) return "A photo can be at most 10 MB.";
  return null;
}

/** Everything that was sent. Sending it again repeats all of it, and the server stores it once. */
export interface SentMessage {
  readonly providerMessageId: string;
  readonly from: string;
  readonly to: string;
  readonly text: string;
  /** Copies, so that a file changed on disk meanwhile cannot change the message. */
  readonly photos: readonly Blob[];
}

export type SendOutcome =
  | { kind: "stored" }
  /** Nobody knows whether it was stored. */
  | { kind: "uncertain"; message: string; isSignedOut: boolean }
  | { kind: "refused"; message: string | null; errors: Readonly<Record<string, readonly string[]>>; isSignedOut: boolean };

export async function sendMessage(message: SentMessage, wasUncertain: boolean): Promise<SendOutcome> {
  const form = new FormData();
  form.append("providerMessageId", message.providerMessageId);
  form.append("from", message.from);
  form.append("to", message.to);
  if (message.text.trim() !== "") form.append("text", message.text);
  // A fixed name: the real one may say something about its owner.
  for (const photo of message.photos) form.append("photos", photo, "photo");

  try {
    const result = await apiFetch<SimulatorMessageResult>("/api/simulator/messages", {
      method: "POST",
      body: form,
      signal: AbortSignal.timeout(SEND_TIMEOUT_MS),
    });
    return result.messageId !== null
      ? { kind: "stored" }
      : refused("The message was not stored, because another customer’s message had the same ID. Send it again.");
  } catch (error) {
    return afterFailure(error, wasUncertain);
  }
}

function afterFailure(error: unknown, wasUncertain: boolean): SendOutcome {
  const status = error instanceof ApiError ? error.status : 0;
  if (error instanceof ApiError && status === 400 && Object.keys(error.errors).length > 0) {
    return { kind: "refused", message: null, errors: error.errors, isSignedOut: false }; // always, for the same message
  }
  if (status === 413) return refused("The message is too large.");
  const isSignedOut = status === 401;
  if (wasUncertain || status === 0 || status === 408 || status === 429 || status >= 500) {
    const message = isSignedOut
      ? "Your session has ended."
      : status === 429 && !wasUncertain
        ? "Too many photo messages are being sent. Try again shortly."
        : "The message may not have been sent.";
    return { kind: "uncertain", message, isSignedOut };
  }
  if (status === 404) return refused("The shop’s address no longer exists.");
  return refused(isSignedOut ? "Your session has ended. The message was not sent." : "The message was not sent.", isSignedOut);
}

const refused = (message: string, isSignedOut = false): SendOutcome => ({ kind: "refused", message, errors: {}, isSignedOut });
