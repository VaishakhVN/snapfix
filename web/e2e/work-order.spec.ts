import { expect, test, type Page } from "@playwright/test";
import {
  createDisposableShop,
  openForBusiness,
  password,
} from "./disposableShop";
import { open, signIn } from "./pages";

test.setTimeout(90_000);

const device = "Pixel 7";
const symptoms = "Cracked screen";
const customer = { name: "Ada Lovelace", phone: "+1 555 0100" };

const heading = (page: Page, name: string) =>
  page.getByRole("heading", { name, level: 1 });

/** The counter flow up to a request waiting for staff. Returns the request's reference. */
async function requestAtCounter(page: Page, email: string): Promise<string> {
  await page.goto("/login");
  await page.getByLabel("Email").fill(email);
  await page.getByLabel("Password").fill(password);
  await page.getByRole("button", { name: "Sign in" }).click();
  await expect(heading(page, "Book a repair")).toBeVisible();

  await page.getByRole("button", { name: "Start" }).click();
  await expect(heading(page, "Your device")).toBeVisible();
  await page.getByLabel("Device", { exact: true }).fill(device);
  await page.getByLabel("What is wrong?", { exact: true }).fill(symptoms);
  await page.getByRole("button", { name: "Next" }).click();

  await expect(heading(page, "A few safety questions")).toBeVisible();
  for (const group of await page.getByRole("group").all()) {
    await group.getByRole("radio", { name: "No" }).check();
  }
  await page.getByRole("button", { name: "Continue" }).click();

  await expect(heading(page, "Choose a service")).toBeVisible();
  await page.getByRole("button", { name: /Screen repair/ }).click();
  await expect(heading(page, "Choose a time")).toBeVisible();
  const times = page.getByRole("list", { name: "Times" }).getByRole("button");
  await expect(times.first()).toBeVisible();
  await times.first().click();

  await expect(heading(page, "Your details")).toBeVisible();
  await page.getByLabel("Name", { exact: true }).fill(customer.name);
  await page.getByLabel("Phone", { exact: true }).fill(customer.phone);
  await page.getByRole("button", { name: "Send request" }).click();
  await expect(heading(page, "Request sent")).toBeVisible();
  const reference =
    (await page.locator(".reference").textContent())?.trim() ?? "";
  expect(reference).toMatch(/^K-[0-9A-Z]{8}$/);
  return reference;
}

test("a counter request, confirmed and checked in by staff, becomes a work order with its intake", async ({
  page,
  browser,
}) => {
  const shop = createDisposableShop();
  openForBusiness(shop);

  // The counter records the intake and asks for an appointment.
  const reference = await requestAtCounter(page, shop.counterEmail);

  // The owner confirms the proposal as it stands.
  const context = await browser.newContext();
  const staff = await context.newPage();
  await signIn(staff, shop.ownerEmail);
  await open(staff, "Requests");
  const request = staff.getByRole("article", {
    name: `Request of ${reference}`,
  });
  await request.getByRole("button", { name: "Confirm appointment" }).click();
  await expect(staff.getByText(/^Booked for/)).toBeVisible();

  // Check in from the appointments list, after reviewing the intake.
  const appointment = staff
    .getByRole("list", { name: "Appointments" })
    .getByRole("listitem")
    .filter({
      hasText: reference,
    });
  await appointment.getByRole("button", { name: "Check in…" }).click();
  const review = staff.getByRole("alertdialog", {
    name: "Check in the appointment",
  });
  await expect(review.getByText(device, { exact: true })).toBeVisible();
  await expect(review.getByText(symptoms, { exact: true })).toBeVisible();
  await review.getByRole("button", { name: "Check in", exact: true }).click();
  await expect(appointment.getByText("Checked in.")).toBeVisible();
  await appointment.getByRole("link", { name: "Open the work order" }).click();

  // The work order carries the customer, the device and the symptoms.
  await expect(heading(staff, "Work order")).toBeVisible();
  await expect(staff).toHaveURL(/\/work-orders\/[0-9a-f-]{36}$/);
  const orderPath = new URL(staff.url()).pathname;
  const card = staff.getByRole("region", { name: reference });
  await expect(
    card.getByRole("heading", { level: 2, name: reference }),
  ).toBeVisible();
  await expect(card.getByText(device, { exact: true })).toBeVisible();
  await expect(card.getByText(symptoms, { exact: true })).toBeVisible();

  // And it is listed, linking to the same work order.
  await open(staff, "Work orders");
  await expect(heading(staff, "Work orders")).toBeVisible();
  const link = staff
    .getByRole("list", { name: "Work orders" })
    .getByRole("link", { name: reference });
  await expect(link).toBeVisible();
  await expect(link).toHaveAttribute("href", orderPath);
  await context.close();
});
