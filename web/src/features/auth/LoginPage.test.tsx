import { screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { http, HttpResponse } from "msw";
import { problem, server, session, shop } from "../../test/server";
import { renderApp } from "../../test/render";

describe("LoginPage", () => {
  it("validates required fields without calling the API", async () => {
    const login = vi.fn();
    server.use(http.post("*/api/auth/login", () => login()));
    renderApp("/login");

    await userEvent.click(await screen.findByRole("button", { name: "Sign in" }));

    expect(screen.getByText("Email is required.")).toBeInTheDocument();
    expect(screen.getByText("Password is required.")).toBeInTheDocument();
    expect(screen.getByLabelText("Email")).toHaveAttribute("aria-invalid", "true");
    expect(login).not.toHaveBeenCalled();
  });

  it("shows the server's error message when sign-in fails", async () => {
    server.use(http.post("*/api/auth/login", () => problem(401, "Invalid email or password.")));
    renderApp("/login");

    await userEvent.type(await screen.findByLabelText("Email"), "owner@northside.test");
    await userEvent.type(screen.getByLabelText("Password"), "wrong-password");
    await userEvent.click(screen.getByRole("button", { name: "Sign in" }));

    expect(await screen.findByRole("alert")).toHaveTextContent("Invalid email or password.");
  });

  it("disables the submit button while signing in", async () => {
    let release!: () => void;
    const pending = new Promise<void>((resolve) => (release = resolve));
    server.use(
      http.post("*/api/auth/login", async () => {
        await pending;
        return HttpResponse.json(session);
      }),
      http.get("*/api/shop", () => HttpResponse.json(shop)),
    );
    renderApp("/login");

    await userEvent.type(await screen.findByLabelText("Email"), "owner@northside.test");
    await userEvent.type(screen.getByLabelText("Password"), "correct-password");
    await userEvent.click(screen.getByRole("button", { name: "Sign in" }));

    expect(await screen.findByRole("button", { name: "Signing in…" })).toBeDisabled();
    release();
    expect(await screen.findByRole("heading", { name: shop.name })).toBeInTheDocument();
  });

  it("signs in and lands on the shop page", async () => {
    let body: unknown;
    server.use(
      http.post("*/api/auth/login", async ({ request }) => {
        body = await request.json();
        return HttpResponse.json(session);
      }),
      http.get("*/api/shop", () => HttpResponse.json(shop)),
    );
    renderApp("/login");

    await userEvent.type(await screen.findByLabelText("Email"), "  owner@northside.test ");
    await userEvent.type(screen.getByLabelText("Password"), "correct-password");
    await userEvent.click(screen.getByRole("button", { name: "Sign in" }));

    expect(await screen.findByRole("heading", { name: shop.name })).toBeInTheDocument();
    await waitFor(() => expect(body).toEqual({ email: "owner@northside.test", password: "correct-password" }));
  });
});
