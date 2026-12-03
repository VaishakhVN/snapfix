import { useEffect, useRef, useState } from "react";
import { useQueryClient } from "@tanstack/react-query";
import { apiFetch, type Photo, type PhotoLink } from "../../api/client";
import { photoLinkPath } from "./inbox";

const EXPIRY_MARGIN_MS = 30_000;

type State = { kind: "hidden" } | { kind: "loading" } | { kind: "shown"; url: string } | { kind: "failed" };

/** Loaded only when asked for: there are no small versions, and a photo can have 20 MB. */
export function PhotoView({ conversationId, photo, number }: { conversationId: string; photo: Photo; number: number }) {
  const queryClient = useQueryClient();
  const [state, setState] = useState<State>({ kind: "hidden" });
  const [hasNewLink, setHasNewLink] = useState(false);
  const isMounted = useRef(true);

  useEffect(() => {
    isMounted.current = true;
    return () => {
      isMounted.current = false;
    };
  }, []);

  /** The link stays in memory. Anyone who has it can open the photo until it expires. */
  async function show(needsNewLink: boolean) {
    setHasNewLink(needsNewLink);
    setState({ kind: "loading" });
    let next: State;
    try {
      const link = await queryClient.fetchQuery({
        queryKey: ["photo-link", photo.id],
        queryFn: ({ signal }) => apiFetch<PhotoLink>(photoLinkPath(conversationId, photo.id), { signal }),
        staleTime: (query) =>
          needsNewLink || !query.state.data
            ? 0
            : Math.max(0, Date.parse(query.state.data.expiresAt) - EXPIRY_MARGIN_MS - query.state.dataUpdatedAt),
        retry: false,
        networkMode: "always",
      });
      next = { kind: "shown", url: link.url };
    } catch {
      next = { kind: "failed" };
    }
    if (isMounted.current) setState(next);
  }

  switch (state.kind) {
    case "hidden":
      return (
        <button type="button" className="secondary" onClick={() => void show(false)}>
          Show photo {number}
        </button>
      );
    case "loading":
      return <p role="status">Loading photo {number}…</p>;
    case "failed":
      return (
        <div role="alert">
          <p>Could not show photo {number}.</p>
          <button type="button" className="secondary" onClick={() => void show(true)}>
            Try again
          </button>
        </div>
      );
    case "shown":
      return (
        <img
          className="photo"
          src={state.url}
          width={photo.width}
          height={photo.height}
          alt={`Photo ${number} from the customer`}
          // The link may have expired or been refused: one new one, then give up.
          onError={() => (hasNewLink ? setState({ kind: "failed" }) : void show(true))}
        />
      );
  }
}
