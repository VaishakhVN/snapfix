import { screen } from "@testing-library/react";
import { http } from "msw";
import { problem, server, shop, signedIn } from "../../test/server";
import { renderApp } from "../../test/render";

describe("RequireAuth", () => {
  it("redirects anonymous users to the login page", async () => {
    renderApp("/");

    expect(await screen.findByRole("heading", { name: "Sign in to SnapFix" })).toBeInTheDocument();
  });

  it("renders the protected page for a signed-in user", async () => {
    server.use(...signedIn);
    renderApp("/");

    expect(await screen.findByRole("heading", { name: shop.name })).toBeInTheDocument();
    expect(screen.getByText("America/Chicago")).toBeInTheDocument();
  });

  it("shows an error instead of the login page when the API is down", async () => {
    server.use(http.get("*/api/auth/me", () => problem(503, "Service Unavailable")));
    renderApp("/");

    expect(await screen.findByRole("alert")).toHaveTextContent("SnapFix is unavailable");
    expect(screen.queryByRole("heading", { name: "Sign in to SnapFix" })).not.toBeInTheDocument();
  });
});
