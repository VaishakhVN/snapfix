import { http, HttpResponse } from "msw";
import { problem, server, TOKEN } from "../test/server";
import { ApiError, apiFetch } from "./client";

describe("apiFetch", () => {
  it("sends the antiforgery header on mutating requests", async () => {
    let header: string | null = null;
    server.use(
      http.post("*/api/things", ({ request }) => {
        header = request.headers.get(TOKEN.headerName);
        return new HttpResponse(null, { status: 204 });
      }),
    );

    await apiFetch("/api/things", { method: "POST" });

    expect(header).toBe(TOKEN.token);
  });

  it("does not request a token for GET requests", async () => {
    const tokenRequested = vi.fn();
    server.use(
      http.get("*/api/auth/antiforgery", () => {
        tokenRequested();
        return HttpResponse.json(TOKEN);
      }),
      http.get("*/api/things", () => HttpResponse.json({ ok: true })),
    );

    await expect(apiFetch("/api/things")).resolves.toEqual({ ok: true });
    expect(tokenRequested).not.toHaveBeenCalled();
  });

  it("refreshes a stale antiforgery token and retries once", async () => {
    let tokenVersion = 0;
    const seen: string[] = [];
    server.use(
      http.get("*/api/auth/antiforgery", () => HttpResponse.json({ ...TOKEN, token: `token-${++tokenVersion}` })),
      http.post("*/api/things", ({ request }) => {
        const token = request.headers.get(TOKEN.headerName) ?? "";
        seen.push(token);
        return token === "token-1"
          ? problem(400, "Missing or invalid antiforgery token.", "urn:snapfix:problem:antiforgery")
          : new HttpResponse(null, { status: 204 });
      }),
    );

    await apiFetch("/api/things", { method: "POST" });

    expect(seen).toEqual(["token-1", "token-2"]);
  });

  it("turns problem details into an ApiError", async () => {
    server.use(http.get("*/api/things", () => problem(404, "Shop profile not found.")));

    const error = await apiFetch("/api/things").catch((e: unknown) => e);

    expect(error).toBeInstanceOf(ApiError);
    expect(error).toMatchObject({ status: 404, title: "Shop profile not found." });
  });
});
