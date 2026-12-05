import { screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { http, HttpResponse } from "msw";
import { problem, server, signedIn } from "../../test/server";
import { renderApp } from "../../test/render";

async function fill(current: string, next: string, again = next) {
  await userEvent.type(await screen.findByLabelText("Current password"), current);
  await userEvent.type(screen.getByLabelText("New password (at least 12 characters)"), next);
  await userEvent.type(screen.getByLabelText("New password again"), again);
  await userEvent.click(screen.getByRole("button", { name: "Change password" }));
}

describe("ChangePasswordPage", () => {
  beforeEach(() => server.use(...signedIn));

  it("checks the fields without calling the API", async () => {
    const change = vi.fn();
    server.use(http.post("*/api/auth/password", () => change()));
    renderApp("/account/password");

    await fill("current-one", "a-new-password-1", "a-different-one-1");

    expect(screen.getByText("The two new passwords differ.")).toBeInTheDocument();
    expect(change).not.toHaveBeenCalled();
  });

  it("sends the current and the new password, and clears the form", async () => {
    let body: unknown;
    server.use(
      http.post("*/api/auth/password", async ({ request }) => {
        body = await request.json();
        return new HttpResponse(null, { status: 204 });
      }),
    );
    renderApp("/account/password");

    await fill("current-password-1", "a-new-password-1");

    expect(await screen.findByRole("status")).toHaveTextContent("Your password was changed.");
    await waitFor(() =>
      expect(body).toEqual({
        currentPassword: "current-password-1",
        newPassword: "a-new-password-1",
      }),
    );
    expect(screen.getByLabelText("Current password")).toHaveValue("");
  });

  it("shows the server's rule for the new password next to it", async () => {
    server.use(
      http.post("*/api/auth/password", () =>
        HttpResponse.json(
          {
            status: 400,
            title: "One or more validation errors occurred.",
            errors: {
              newPassword: ["Passwords must be at least 12 characters."],
            },
          },
          {
            status: 400,
            headers: { "Content-Type": "application/problem+json" },
          },
        ),
      ),
    );
    renderApp("/account/password");

    await fill("current-password-1", "short");

    expect(await screen.findByText("Passwords must be at least 12 characters.")).toBeInTheDocument();
    expect(screen.getByLabelText("New password (at least 12 characters)")).toHaveAttribute("aria-invalid", "true");
  });

  it("shows a wrong current password, and too many attempts", async () => {
    server.use(
      http.post("*/api/auth/password", () =>
        problem(400, "The current password is not correct, or the account is locked for a while."),
      ),
    );
    renderApp("/account/password");
    await fill("wrong-password", "a-new-password-1");
    expect(await screen.findByRole("alert")).toHaveTextContent("The current password is not correct");

    server.use(http.post("*/api/auth/password", () => problem(429, "Too Many Requests")));
    await userEvent.click(screen.getByRole("button", { name: "Change password" }));
    expect(await screen.findByRole("alert")).toHaveTextContent("Too many attempts.");
  });
});
