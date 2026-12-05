import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { http, HttpResponse } from "msw";
import type { Account } from "../../api/client";
import { problem, server, session, signedIn } from "../../test/server";
import { renderApp } from "../../test/render";

const staff: Account = {
  id: "0198a1b2-0000-7000-8000-000000000011",
  email: "sam@northside.test",
  role: "Staff",
  disabled: false,
  mustChangePassword: false,
  lockedOut: false,
};

const device: Account = {
  id: "0198a1b2-0000-7000-8000-000000000012",
  email: "counter@northside.test",
  role: "Counter",
  disabled: true,
  mustChangePassword: false,
  lockedOut: true,
};

describe("AccountsPage", () => {
  beforeEach(() =>
    server.use(
      ...signedIn,
      http.get("*/api/accounts", () => HttpResponse.json([device, staff])),
    ),
  );

  it("lists the shop's staff and devices with their state", async () => {
    renderApp("/settings/accounts");

    const list = await screen.findByRole("list", { name: "Accounts" });
    expect(within(list).getByText("sam@northside.test")).toBeInTheDocument();
    expect(within(list).getByText("Counter device")).toBeInTheDocument();
    expect(within(list).getByText(/Disabled: cannot sign in; locked out/)).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Enable counter@northside.test" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Disable sam@northside.test" })).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Accounts" })).toBeInTheDocument();
  });

  it("asks nothing for staff, who see no link either", async () => {
    const list = vi.fn();
    server.use(
      http.get("*/api/auth/me", () => HttpResponse.json({ ...session, roles: ["Staff"] })),
      http.get("*/api/accounts", () => {
        list();
        return HttpResponse.json([]);
      }),
    );
    renderApp("/settings/accounts");

    expect(await screen.findByText("Only the shop owner can manage accounts.")).toBeInTheDocument();
    expect(screen.queryByRole("link", { name: "Accounts" })).not.toBeInTheDocument();
    expect(list).not.toHaveBeenCalled();
  });

  it("creates a staff member or a device and shows it", async () => {
    let body: unknown;
    server.use(
      http.post("*/api/accounts", async ({ request }) => {
        body = await request.json();
        return HttpResponse.json(
          { ...staff, id: "new", email: "new@northside.test", role: "Counter" },
          { status: 201 },
        );
      }),
    );
    renderApp("/settings/accounts");

    await userEvent.type(await screen.findByLabelText("Email"), " new@northside.test ");
    await userEvent.selectOptions(screen.getByLabelText("Kind"), "Counter");
    await userEvent.type(screen.getByLabelText("First password (at least 12 characters)"), "a-device-password");
    await userEvent.type(screen.getByLabelText("First password again"), "a-device-password");
    await userEvent.click(screen.getByRole("button", { name: "Create account" }));

    expect(await screen.findByText("new@northside.test was created.")).toBeInTheDocument();
    expect(body).toEqual({ email: "new@northside.test", role: "Counter", password: "a-device-password" });
    expect(within(screen.getByRole("list", { name: "Accounts" })).getByText("new@northside.test")).toBeInTheDocument();
    expect(screen.getByLabelText("First password (at least 12 characters)")).toHaveValue("");
  });

  it("checks the repeated password before calling the API", async () => {
    const create = vi.fn();
    server.use(http.post("*/api/accounts", () => create()));
    renderApp("/settings/accounts");

    await userEvent.type(await screen.findByLabelText("Email"), "new@northside.test");
    await userEvent.type(screen.getByLabelText("First password (at least 12 characters)"), "a-staff-password");
    await userEvent.type(screen.getByLabelText("First password again"), "another-password");
    await userEvent.click(screen.getByRole("button", { name: "Create account" }));

    expect(screen.getByText("The two passwords differ.")).toBeInTheDocument();
    expect(create).not.toHaveBeenCalled();
  });

  it("shows the server's refusal", async () => {
    server.use(http.post("*/api/accounts", () => problem(409, "This email cannot be used for a new account.")));
    renderApp("/settings/accounts");

    await userEvent.type(await screen.findByLabelText("Email"), "taken@northside.test");
    await userEvent.type(screen.getByLabelText("First password (at least 12 characters)"), "a-staff-password");
    await userEvent.type(screen.getByLabelText("First password again"), "a-staff-password");
    await userEvent.click(screen.getByRole("button", { name: "Create account" }));

    expect(await screen.findByRole("alert")).toHaveTextContent("This email cannot be used for a new account.");
  });

  it("disables an account and says that it was signed out", async () => {
    const disable = vi.fn();
    server.use(
      http.post("*/api/accounts/:id/disable", ({ params }) => {
        disable(params.id);
        return HttpResponse.json({ ...staff, disabled: true });
      }),
    );
    renderApp("/settings/accounts");

    await userEvent.click(await screen.findByRole("button", { name: "Disable sam@northside.test" }));

    expect(await screen.findByRole("status")).toHaveTextContent("sam@northside.test is disabled and was signed out");
    expect(disable).toHaveBeenCalledWith(staff.id);
    expect(screen.getByRole("button", { name: "Enable sam@northside.test" })).toBeInTheDocument();
  });

  it("resets a staff password, which must then be changed", async () => {
    let body: unknown;
    server.use(
      http.post("*/api/accounts/:id/password", async ({ request }) => {
        body = await request.json();
        return HttpResponse.json({ ...staff, mustChangePassword: true });
      }),
    );
    renderApp("/settings/accounts");

    await userEvent.click(await screen.findByRole("button", { name: "Reset the password of sam@northside.test" }));
    const form = screen.getByRole("form", { name: "New password for sam@northside.test" });
    await userEvent.type(within(form).getByLabelText("New password (at least 12 characters)"), "a-temporary-one");
    await userEvent.type(within(form).getByLabelText("New password again"), "a-temporary-one");
    await userEvent.click(within(form).getByRole("button", { name: "Set password" }));

    expect(await screen.findByRole("status")).toHaveTextContent("must choose a new password at the next sign-in");
    expect(body).toEqual({ password: "a-temporary-one" });
    expect(screen.queryByRole("form", { name: "New password for sam@northside.test" })).not.toBeInTheDocument();
  });

  it("shows the password rule next to the field", async () => {
    server.use(
      http.post("*/api/accounts/:id/password", () =>
        HttpResponse.json(
          { status: 400, title: "Invalid", errors: { password: ["Passwords must be at least 12 characters."] } },
          { status: 400, headers: { "Content-Type": "application/problem+json" } },
        ),
      ),
    );
    renderApp("/settings/accounts");

    await userEvent.click(await screen.findByRole("button", { name: "Reset the password of sam@northside.test" }));
    const form = screen.getByRole("form", { name: "New password for sam@northside.test" });
    await userEvent.type(within(form).getByLabelText("New password (at least 12 characters)"), "short");
    await userEvent.type(within(form).getByLabelText("New password again"), "short");
    await userEvent.click(within(form).getByRole("button", { name: "Set password" }));

    await waitFor(() =>
      expect(within(form).getByText("Passwords must be at least 12 characters.")).toBeInTheDocument(),
    );
  });
});

describe("a temporary password", () => {
  it("sends the person to the password change and hides the rest until it is changed", async () => {
    let mustChange = true;
    // The first handler for a route wins, so this session comes before the signed-in defaults.
    server.use(
      http.get("*/api/auth/me", () =>
        HttpResponse.json({ ...session, roles: ["Staff"], mustChangePassword: mustChange }),
      ),
      http.post("*/api/auth/password", () => {
        mustChange = false;
        return new HttpResponse(null, { status: 204 });
      }),
      ...signedIn,
    );
    renderApp("/inbox");

    expect(await screen.findByRole("note")).toHaveTextContent("The shop owner set a temporary password for you.");
    expect(screen.queryByRole("navigation", { name: "Main" })).not.toBeInTheDocument();

    await userEvent.type(screen.getByLabelText("Current password"), "a-temporary-one");
    await userEvent.type(screen.getByLabelText("New password (at least 12 characters)"), "my-own-password-1");
    await userEvent.type(screen.getByLabelText("New password again"), "my-own-password-1");
    await userEvent.click(screen.getByRole("button", { name: "Change password" }));

    expect(await screen.findByRole("navigation", { name: "Main" })).toBeInTheDocument();
    expect(screen.queryByRole("note")).not.toBeInTheDocument();
  });
});
