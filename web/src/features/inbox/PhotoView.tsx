import { useState } from "react";
import type { Photo } from "../../api/client";
import { photoPath } from "./inbox";

type State = { kind: "hidden" } | { kind: "shown"; attempt: number } | { kind: "failed"; attempt: number };

/**
 * Loaded only when asked for: there are no small versions, and a photo can have 20 MB. The API serves the photo itself,
 * to a signed-in owner or staff member only, and never lets it be cached (ADR 0022).
 */
export function PhotoView({ conversationId, photo, number }: { conversationId: string; photo: Photo; number: number }) {
  const [state, setState] = useState<State>({ kind: "hidden" });

  switch (state.kind) {
    case "hidden":
      return (
        <button type="button" className="secondary" onClick={() => setState({ kind: "shown", attempt: 0 })}>
          Show photo {number}
        </button>
      );
    case "failed":
      // Also a photo from before the current photo store, which is not kept (ADR 0022).
      return (
        <div role="alert">
          <p>Photo {number} is not available.</p>
          <button
            type="button"
            className="secondary"
            onClick={() => setState({ kind: "shown", attempt: state.attempt + 1 })}
          >
            Try again
          </button>
        </div>
      );
    case "shown":
      return (
        <img
          // A new element for each attempt, so that the browser asks again.
          key={state.attempt}
          className="photo"
          src={photoPath(conversationId, photo.id)}
          width={photo.width}
          height={photo.height}
          alt={`Photo ${number} from the customer`}
          onError={() => setState({ kind: "failed", attempt: state.attempt })}
        />
      );
  }
}
