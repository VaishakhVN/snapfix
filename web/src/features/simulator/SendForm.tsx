import { useEffect, useRef, useState, type FormEvent } from "react";
import { useQueryClient } from "@tanstack/react-query";
import type { SimulatorContact, SimulatorEndpoint } from "../../api/client";
import { useSignInAgain } from "../auth/session";
import { inboxQueryKey } from "../inbox/inbox";
import {
  checkPhoto,
  contactsQueryKey,
  endpointsQueryKey,
  isAddress,
  MAX_PHOTOS,
  MAX_TEXT,
  PHOTO_TYPES,
  sendMessage,
  type SendOutcome,
  type SentMessage,
} from "./simulator";

const NEW = "new";

type Phase =
  | { kind: "editing" }
  | { kind: "sending" }
  /** The fields are locked, and "Try again" sends exactly this. */
  | { kind: "uncertain"; sent: SentMessage };

interface SendFormProps {
  endpoints: readonly SimulatorEndpoint[];
  contacts: readonly SimulatorContact[];
  /** Of the customer, complete or not. */
  address: string;
  onAddress: (address: string) => void;
}

export function SendForm({ endpoints, contacts, address, onAddress }: SendFormProps) {
  const queryClient = useQueryClient();
  const signInAgain = useSignInAgain();
  const [isNew, setIsNew] = useState(true);
  const [chosenEndpoint, setChosenEndpoint] = useState("");
  const [text, setText] = useState("");
  const [photos, setPhotos] = useState<readonly File[]>([]);
  const [photoError, setPhotoError] = useState<string | null>(null);
  const [phase, setPhase] = useState<Phase>({ kind: "editing" });
  const [problem, setProblem] = useState<Exclude<SendOutcome, { kind: "stored" }> | null>(null);
  const [wasSent, setWasSent] = useState(false);
  const [isConfirmingEdit, setIsConfirmingEdit] = useState(false);
  const isBusy = useRef(false);
  const isMounted = useRef(true);

  useEffect(() => {
    isMounted.current = true;
    return () => {
      isMounted.current = false;
    };
  }, []);

  const to = endpoints.length === 1 ? (endpoints[0]?.address ?? "") : chosenEndpoint;
  const isLocked = phase.kind !== "editing";
  const isTooLong = text.length > MAX_TEXT;
  const errors = problem?.kind === "refused" ? problem.errors : {};
  const canSend =
    phase.kind === "uncertain" ||
    (phase.kind === "editing" &&
      isAddress(address) &&
      endpoints.some((e) => e.address === to) &&
      !isTooLong &&
      (text.trim() !== "" || photos.length > 0));

  // A new customer is in the list once it has been read again.
  const addresses = contacts.map((c) => c.address);
  const options = isNew || addresses.includes(address) ? addresses : [address, ...addresses];

  function changed() {
    setProblem(null);
    setWasSent(false);
  }

  function addPhotos(files: FileList | null) {
    const added = [...(files ?? [])];
    if (added.length === 0) return;
    changed();
    const error =
      photos.length + added.length > MAX_PHOTOS
        ? `At most ${MAX_PHOTOS} photos can be sent with a message.`
        : (added.map((file) => ({ file, error: checkPhoto(file) })).find((checked) => checked.error) ?? null);
    if (error === null) {
      setPhotoError(null);
      setPhotos([...photos, ...added]);
    } else {
      setPhotoError(typeof error === "string" ? error : `${error.file.name}: ${error.error}`);
    }
  }

  async function send() {
    if (isBusy.current) return;
    isBusy.current = true;
    const before = phase;
    setPhase({ kind: "sending" });
    changed();
    setIsConfirmingEdit(false);
    try {
      let sent: SentMessage;
      if (before.kind === "uncertain") {
        sent = before.sent;
      } else {
        try {
          const copies = await Promise.all(
            photos.map(async (file) => new Blob([await file.arrayBuffer()], { type: file.type })),
          );
          sent = { providerMessageId: crypto.randomUUID(), from: address, to, text, photos: copies };
        } catch {
          if (!isMounted.current) return;
          setPhase({ kind: "editing" });
          setPhotoError("A photo could not be read. Remove it and choose it again.");
          return;
        }
      }

      const outcome = await sendMessage(sent, before.kind === "uncertain");
      if (!isMounted.current) return;
      if (outcome.kind === "stored") {
        setPhase({ kind: "editing" });
        setText("");
        setPhotos([]);
        setPhotoError(null);
        setIsNew(false);
        setWasSent(true);
        void queryClient.invalidateQueries({ queryKey: contactsQueryKey });
        void queryClient.invalidateQueries({ queryKey: inboxQueryKey });
      } else {
        setProblem(outcome);
        setPhase(outcome.kind === "uncertain" ? { kind: "uncertain", sent } : { kind: "editing" });
        if (outcome.kind === "refused" && Object.keys(outcome.errors).length === 0) {
          void queryClient.invalidateQueries({ queryKey: endpointsQueryKey }); // it may be gone
        }
      }
    } finally {
      isBusy.current = false;
    }
  }

  function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (canSend) void send();
  }

  const fieldError = (name: string) =>
    errors[name]?.map((message) => (
      <p key={message} role="alert" className="field-error">
        {message}
      </p>
    ));
  const shown = new Set(["from", "to", "text", "photos", ...photos.map((_, index) => `photos[${index}]`)]);
  const otherErrors = Object.entries(errors).flatMap(([name, messages]) => (shown.has(name) ? [] : messages));

  return (
    <form className="stack" aria-label="Send as a customer" onSubmit={handleSubmit}>
      <fieldset className="stack" disabled={isLocked}>
        <label htmlFor="simulator-customer">Customer</label>
        <select
          id="simulator-customer"
          value={isNew ? NEW : address}
          onChange={(event) => {
            changed();
            setIsNew(event.target.value === NEW);
            onAddress(event.target.value === NEW ? "" : event.target.value);
          }}
        >
          <option value={NEW}>New customer</option>
          {options.map((option) => (
            <option key={option} value={option}>
              {option}
            </option>
          ))}
        </select>
        {isNew && (
          <>
            <label htmlFor="simulator-address">Phone number</label>
            <input
              id="simulator-address"
              autoComplete="off"
              value={address}
              aria-describedby="simulator-address-hint"
              aria-invalid={(address !== "" && !isAddress(address)) || undefined}
              onChange={(event) => {
                changed();
                onAddress(event.target.value);
              }}
            />
            <p id="simulator-address-hint" className="hint">
              + and 2 to 15 digits, not starting with 0, without spaces. For example +15550100.
            </p>
          </>
        )}
        {fieldError("from")}

        {endpoints.length > 1 && (
          <>
            <label htmlFor="simulator-endpoint">To</label>
            <select
              id="simulator-endpoint"
              value={chosenEndpoint}
              onChange={(event) => {
                changed();
                setChosenEndpoint(event.target.value);
              }}
            >
              <option value="" disabled>
                Choose the shop’s address
              </option>
              {endpoints.map((endpoint) => (
                <option key={endpoint.address} value={endpoint.address}>
                  {endpoint.address}
                </option>
              ))}
            </select>
          </>
        )}
        {fieldError("to")}

        <label htmlFor="simulator-text">Message</label>
        <textarea
          id="simulator-text"
          rows={4}
          value={text}
          aria-invalid={isTooLong || undefined}
          onChange={(event) => {
            changed();
            setText(event.target.value);
          }}
        />
        {isTooLong && (
          <p className="field-error">
            {text.length} of at most {MAX_TEXT} characters.
          </p>
        )}
        {fieldError("text")}

        <label htmlFor="simulator-photos">Add photos</label>
        <input
          id="simulator-photos"
          type="file"
          multiple
          accept={PHOTO_TYPES.join(",")}
          aria-describedby="simulator-photos-hint"
          onChange={(event) => {
            addPhotos(event.target.files);
            event.target.value = ""; // the same file can be chosen again
          }}
        />
        <p id="simulator-photos-hint" className="hint">
          Up to {MAX_PHOTOS} JPEG, PNG or WebP photos of 10 MB each.
        </p>
        {photoError && (
          <p role="alert" className="field-error">
            {photoError}
          </p>
        )}
        {fieldError("photos")}
        {photos.length > 0 && (
          <ul className="review" aria-label="Photos">
            {photos.map((photo, index) => (
              <li key={index}>
                {photo.name}, {describeSize(photo.size)}{" "}
                <button
                  type="button"
                  className="secondary"
                  aria-label={`Remove photo ${index + 1}`}
                  onClick={() => {
                    changed();
                    setPhotoError(null);
                    setPhotos(photos.filter((_, other) => other !== index));
                  }}
                >
                  Remove
                </button>
                {fieldError(`photos[${index}]`)}
              </li>
            ))}
          </ul>
        )}
      </fieldset>

      {problem?.kind === "uncertain" && (
        <p role="alert" className="form-error">
          {problem.message}
        </p>
      )}
      {problem?.kind === "refused" && (problem.message ?? otherErrors.length > 0) && (
        <p role="alert" className="form-error">
          {problem.message ?? otherErrors.join(" ")}
        </p>
      )}
      <p role="status">{wasSent && "Message sent."}</p>
      <div className="actions">
        <button type="submit" disabled={!canSend}>
          {phase.kind === "sending" ? "Sending…" : phase.kind === "uncertain" ? "Try again" : "Send as customer"}
        </button>
        {phase.kind === "uncertain" && !isConfirmingEdit && (
          <button type="button" className="secondary" onClick={() => setIsConfirmingEdit(true)}>
            Edit
          </button>
        )}
        {problem?.isSignedOut && (
          <button type="button" className="secondary" onClick={signInAgain}>
            Sign in again
          </button>
        )}
      </div>
      {phase.kind === "uncertain" && isConfirmingEdit && (
        <div role="alert" className="notice">
          <p>The first version may already have been sent. If you change it, the shop may get both.</p>
          <div className="actions">
            <button
              type="button"
              onClick={() => {
                setIsConfirmingEdit(false);
                setProblem(null);
                setPhase({ kind: "editing" });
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

function describeSize(bytes: number): string {
  return bytes >= 1024 * 1024 ? `${(bytes / 1024 / 1024).toFixed(1)} MB` : `${Math.ceil(bytes / 1024)} KB`;
}
