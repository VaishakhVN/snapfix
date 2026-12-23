import { screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { http, HttpResponse } from "msw";
import { renderApp } from "../../test/render";
import { asStaff } from "../../test/estimateFixtures";
import { server, signedIn } from "../../test/server";

const TERMS = {
  configured: true,
  pricingVersion: 2,
  taxMode: "Exclusive",
  taxRateBasisPoints: 2000,
  taxLabel: "VAT",
  currency: "USD",
};

/** A validation problem as the server returns it, with the field messages it found. */
const refusal = (errors: Record<string, string[]>) =>
  HttpResponse.json(
    {
      type: "https://tools.ietf.org/html/rfc9110#section-15.5.1",
      title: "One or more validation errors occurred.",
      status: 400,
      errors,
    },
    { status: 400, headers: { "Content-Type": "application/problem+json" } },
  );

// server.use puts its handlers first, so the defaults go in before the overrides for this file.
describe("the owner's pricing terms", () => {
  it("shows the current terms, and saves a change with the version it was based on", async () => {
    const sent: unknown[] = [];
    server.use(...signedIn);
    server.use(
      http.get("*/api/shop/pricing-terms", () => HttpResponse.json(TERMS)),
      http.put("*/api/shop/pricing-terms", async ({ request }) => {
        sent.push(await request.json());
        return HttpResponse.json({ ...TERMS, pricingVersion: 3, taxLabel: "Sales tax" });
      }),
    );

    renderApp("/settings/services");

    expect(await screen.findByText("VAT, added to the price, at 20 percent.")).toBeVisible();
    expect(screen.getByLabelText("Tax rate, percent")).toHaveValue("20");
    const name = screen.getByLabelText("Tax name");
    await userEvent.clear(name);
    await userEvent.type(name, "Sales tax");
    await userEvent.click(screen.getByRole("button", { name: "Save pricing terms" }));

    await waitFor(() =>
      expect(sent).toEqual([{ version: 2, taxMode: "Exclusive", taxRateBasisPoints: 2000, taxLabel: "Sales tax" }]),
    );
  });

  it("shows the reasons the server refuses a change", async () => {
    server.use(...signedIn);
    server.use(
      http.get("*/api/shop/pricing-terms", () => HttpResponse.json(TERMS)),
      http.put("*/api/shop/pricing-terms", () =>
        refusal({ taxRateBasisPoints: ["The rate must be between 0 and 100 percent."] }),
      ),
    );

    renderApp("/settings/services");

    await userEvent.click(await screen.findByRole("button", { name: "Save pricing terms" }));

    expect(await screen.findByRole("alert")).toHaveTextContent("The rate must be between 0 and 100 percent.");
  });

  it("gives staff no pricing form", async () => {
    server.use(...signedIn);
    asStaff();

    renderApp("/settings/services");

    expect(await screen.findByRole("heading", { name: "Services" })).toBeVisible();
    expect(screen.queryByRole("button", { name: "Save pricing terms" })).toBeNull();
  });
});
