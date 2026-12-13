import { expect, type Browser, type Page } from "@playwright/test";
import { password, type DisposableShop } from "./disposableShop";
import { open, signIn } from "./pages";

export const device = "Pixel 7";
export const symptoms = "Cracked screen";
export const customer = { name: "Ada Lovelace", phone: "+1 555 0100" };

export const heading = (page: Page, name: string) =>
  page.getByRole("heading", { name, level: 1 });
export const timeline = (page: Page) => page.getByRole("list", { name: "Timeline" });
export const notes = (page: Page) => page.getByRole("list", { name: "Notes" });

/** The counter flow up to a request waiting for staff. Returns the request's reference. */
export async function requestAtCounter(page: Page, email: string): Promise<string> {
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

/** A page signed in as this account, in a browser context of its own, so that each person has their own session. */
export async function signedInPage(browser: Browser, email: string): Promise<Page> {
  const context = await browser.newContext();
  const page = await context.newPage();
  await signIn(page, email);
  return page;
}

/**
 * The owner confirms the request as it stands, checks the device in after reviewing the intake, and opens the work order.
 * Returns the work order's path.
 */
export async function checkInAndOpen(owner: Page, reference: string): Promise<string> {
  await open(owner, "Requests");
  const request = owner.getByRole("article", {
    name: `Request of ${reference}`,
  });
  await request.getByRole("button", { name: "Confirm appointment" }).click();
  await expect(owner.getByText(/^Booked for/)).toBeVisible();

  // Check in from the appointments list, after reviewing the intake.
  const appointment = owner
    .getByRole("list", { name: "Appointments" })
    .getByRole("listitem")
    .filter({
      hasText: reference,
    });
  await appointment.getByRole("button", { name: "Check in…" }).click();
  const review = owner.getByRole("alertdialog", {
    name: "Check in the appointment",
  });
  await expect(review.getByText(device, { exact: true })).toBeVisible();
  await expect(review.getByText(symptoms, { exact: true })).toBeVisible();
  await review.getByRole("button", { name: "Check in", exact: true }).click();
  await expect(appointment.getByText("Checked in.")).toBeVisible();
  await appointment.getByRole("link", { name: "Open the work order" }).click();

  await expect(heading(owner, "Work order")).toBeVisible();
  await expect(owner).toHaveURL(/\/work-orders\/[0-9a-f-]{36}$/);
  return new URL(owner.url()).pathname;
}

/** Adds a note of this kind to the open work order, and waits until it is listed. */
export async function addNote(page: Page, kind: string, body: string): Promise<void> {
  await page.getByLabel("Kind").selectOption(kind);
  await page.getByLabel("Note", { exact: true }).fill(body);
  await page.getByRole("button", { name: "Add note" }).click();
  await expect(notes(page).getByText(body)).toBeVisible();
}

/**
 * Records the shop's tax terms, which an estimate needs before it can be confirmed. No screen records them yet, so the test
 * does it through the same API the owner's screen would call.
 */
export async function recordPricingTerms(owner: Page): Promise<void> {
  const current = (await (await owner.request.get("/api/shop/pricing-terms")).json()) as {
    pricingVersion: number;
  };
  const token = (await (await owner.request.get("/api/auth/antiforgery")).json()) as {
    token: string;
    headerName: string;
  };
  const saved = await owner.request.put("/api/shop/pricing-terms", {
    headers: { [token.headerName]: token.token },
    data: { version: current.pricingVersion, taxMode: "None", taxRateBasisPoints: 0, taxLabel: "No tax" },
  });
  expect(saved.status()).toBe(200);
}

/**
 * The technician drafts an estimate of the work with one typed line, and saves it. The save is awaited on the wire: "Save
 * changes" is disabled while a save is pending, so its state alone cannot show that the save was recorded, and leaving the
 * page before it is recorded cancels it.
 */
export async function draftEstimate(
  technician: Page,
  orderPath: string,
  line: { readonly description: string; readonly lowest: string; readonly highest: string },
): Promise<void> {
  await technician.goto(orderPath);
  await technician.getByRole("button", { name: "Draft an estimate" }).click();
  await technician.getByRole("button", { name: "Add a line" }).click();
  await technician.getByLabel("Line 1 description").fill(line.description);
  await technician.getByLabel("Line 1 lowest price").fill(line.lowest);
  await technician.getByLabel("Line 1 highest price").fill(line.highest);
  const saved = technician.waitForResponse(
    (response) =>
      response.request().method() === "PUT" &&
      new URL(response.url()).pathname.startsWith("/api/estimates/"),
  );
  await technician.getByRole("button", { name: "Save changes" }).click();
  expect((await saved).status()).toBe(200);
}

/**
 * Staff confirm the saved draft, which becomes estimate `number`. The panel then names it as confirmed, and that is the
 * heading the page is checked for.
 */
export async function confirmEstimate(staff: Page, orderPath: string, number: number): Promise<void> {
  await staff.goto(orderPath);
  await staff.getByRole("button", { name: "Confirm estimate" }).click();
  await expect(
    staff.getByRole("heading", {
      name: `Estimate ${number}: Confirmed, waiting for the customer`,
      level: 4,
    }),
  ).toBeVisible();
}

/** The owner starts an approval for the confirmed estimate on the shop's counter device, by the device's account. */
export async function startApprovalAtCounter(
  owner: Page,
  orderPath: string,
  counterEmail: string,
): Promise<void> {
  await owner.goto(orderPath);
  const choice = owner.getByLabel("Counter device");
  await expect(owner.getByRole("option", { name: counterEmail })).toBeAttached();
  await choice.selectOption({ label: counterEmail });
  await owner.getByRole("button", { name: "Start approval on the counter" }).click();
  await expect(owner.getByText(/Approval started/)).toBeVisible();
}

/**
 * The counter tablet answers the estimate waiting on it. The tablet is reloaded, so the screen shows what the server has
 * waiting for this device.
 */
export async function answerAtCounter(counter: Page, answer: "Approve" | "Decline"): Promise<void> {
  await counter.reload();
  await expect(
    counter.getByRole("heading", { name: "Approve this estimate?", level: 1 }),
  ).toBeVisible();
  await counter.getByRole("button", { name: answer, exact: true }).click();
  await expect(
    counter.getByRole("heading", {
      name: answer === "Approve" ? "Approved" : "Declined",
      level: 1,
    }),
  ).toBeVisible();
}

/**
 * The intake to a diagnosis: the counter records the request, the owner checks the device in and gives it to the
 * technician, and the technician starts the diagnosis and records it. Returns the pages the story goes on with.
 */
export async function diagnosisAfterIntake(
  browser: Browser,
  counter: Page,
  shop: DisposableShop,
): Promise<{ owner: Page; technician: Page; orderPath: string }> {
  const reference = await requestAtCounter(counter, shop.counterEmail);
  const owner = await signedInPage(browser, shop.ownerEmail);
  const orderPath = await checkInAndOpen(owner, reference);

  await expect(owner.getByRole("option", { name: shop.staffEmail })).toBeAttached();
  await owner.getByLabel("Assigned to").selectOption({ label: shop.staffEmail });
  await owner.getByRole("button", { name: "Save technician" }).click();
  await expect(owner.getByText("Technician saved.")).toBeVisible();

  const technician = await signedInPage(browser, shop.staffEmail);
  await technician.goto(orderPath);
  await technician.getByRole("button", { name: "Start diagnosis" }).click();
  await expect(technician.getByText("Status is now Diagnosing.")).toBeVisible();
  await addNote(technician, "Diagnosis", "Cracked panel, board undamaged.");
  return { owner, technician, orderPath };
}
