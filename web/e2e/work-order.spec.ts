import { expect, test, type Browser, type Page } from "@playwright/test";
import {
  addStaffMember,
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
const timeline = (page: Page) => page.getByRole("list", { name: "Timeline" });
const notes = (page: Page) => page.getByRole("list", { name: "Notes" });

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

/** A page signed in as this account, in a browser context of its own, so that each person has their own session. */
async function signedInPage(browser: Browser, email: string): Promise<Page> {
  const context = await browser.newContext();
  const page = await context.newPage();
  await signIn(page, email);
  return page;
}

/**
 * The owner confirms the request as it stands, checks the device in after reviewing the intake, and opens the work order.
 * Returns the work order's path.
 */
async function checkInAndOpen(owner: Page, reference: string): Promise<string> {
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
async function addNote(page: Page, kind: string, body: string): Promise<void> {
  await page.getByLabel("Kind").selectOption(kind);
  await page.getByLabel("Note", { exact: true }).fill(body);
  await page.getByRole("button", { name: "Add note" }).click();
  await expect(notes(page).getByText(body)).toBeVisible();
}

test("a counter request, confirmed and checked in by staff, becomes a work order with its intake", async ({
  page,
  browser,
}) => {
  const shop = createDisposableShop();
  openForBusiness(shop);

  // The counter records the intake and asks for an appointment.
  const reference = await requestAtCounter(page, shop.counterEmail);

  const owner = await signedInPage(browser, shop.ownerEmail);
  const orderPath = await checkInAndOpen(owner, reference);

  // The work order carries the customer, the device and the symptoms.
  const card = owner.getByRole("region", { name: reference });
  await expect(
    card.getByRole("heading", { level: 2, name: reference }),
  ).toBeVisible();
  await expect(card.getByText(device, { exact: true })).toBeVisible();
  await expect(card.getByText(symptoms, { exact: true })).toBeVisible();

  // And it is listed, linking to the same work order.
  await open(owner, "Work orders");
  await expect(heading(owner, "Work orders")).toBeVisible();
  const link = owner
    .getByRole("list", { name: "Work orders" })
    .getByRole("link", { name: reference });
  await expect(link).toBeVisible();
  await expect(link).toHaveAttribute("href", orderPath);
});

test("a repair runs from intake to closure: the technician works, a colleague cannot act, and the owner closes", async ({
  page,
  browser,
}) => {
  test.setTimeout(240_000);
  const shop = createDisposableShop();
  const colleague = addStaffMember(shop);
  openForBusiness(shop);
  const reference = await requestAtCounter(page, shop.counterEmail);

  // The owner checks the device in, and gives it to the technician.
  const owner = await signedInPage(browser, shop.ownerEmail);
  const orderPath = await checkInAndOpen(owner, reference);
  await expect(
    owner.getByRole("option", { name: shop.staffEmail }),
  ).toBeAttached();
  await owner.getByLabel("Assigned to").selectOption({ label: shop.staffEmail });
  await owner.getByRole("button", { name: "Save technician" }).click();
  await expect(owner.getByText("Technician saved.")).toBeVisible();
  await expect(
    timeline(owner).getByText(`Assigned to ${shop.staffEmail}.`),
  ).toBeVisible();

  // The technician starts the diagnosis, and records it.
  const technician = await signedInPage(browser, shop.staffEmail);
  await technician.goto(orderPath);
  await expect(heading(technician, "Work order")).toBeVisible();
  await technician.getByRole("button", { name: "Start diagnosis" }).click();
  await expect(technician.getByText("Status is now Diagnosing.")).toBeVisible();
  await addNote(technician, "Diagnosis", "Cracked panel, board undamaged.");

  // A colleague who is not the assignee sees the work order, but no technician step is offered, and the server refuses
  // a diagnosis from them (ADR 0025).
  const other = await signedInPage(browser, colleague);
  await other.goto(orderPath);
  await expect(other.getByText("No step can be taken from here.")).toBeVisible();
  await expect(
    notes(other).getByText("Cracked panel, board undamaged."),
  ).toBeVisible();
  const id = orderPath.split("/").pop() ?? "";
  const current = (await (
    await other.request.get(`/api/work-orders/${id}`)
  ).json()) as { version: number };
  const token = (await (
    await other.request.get("/api/auth/antiforgery")
  ).json()) as { token: string; headerName: string };
  const refused = await other.request.post(`/api/work-orders/${id}/notes`, {
    headers: { [token.headerName]: token.token },
    data: {
      kind: "Diagnosis",
      body: "Not mine to write.",
      expectedVersion: current.version,
    },
  });
  expect(refused.status()).toBe(403);
  expect(((await refused.json()) as { type: string }).type).toBe(
    "urn:snapfix:problem:not-the-technician",
  );

  // The colleague may not make themselves the technician either: only an owner assigns (ADR 0025, decision 5). The refusal
  // writes nothing, so the version stays where it was, and the page offers no assignment control.
  const technicians = (await (
    await other.request.get("/api/technicians")
  ).json()) as { items: { id: string; email: string }[] };
  const self = technicians.items.find((person) => person.email === colleague)?.id;
  expect(self).toBeDefined();
  const assignment = await other.request.post(`/api/work-orders/${id}/assignment`, {
    headers: { [token.headerName]: token.token },
    data: { technicianUserId: self, expectedVersion: current.version },
  });
  expect(assignment.status()).toBe(403);
  expect(((await assignment.json()) as { type: string }).type).toBe(
    "urn:snapfix:problem:assignment-requires-owner",
  );
  const unchanged = (await (
    await other.request.get(`/api/work-orders/${id}`)
  ).json()) as { version: number };
  expect(unchanged.version).toBe(current.version);
  await expect(other.locator("#assigned-technician")).toHaveCount(0);

  // The technician starts the repair, records it, and marks the device ready as repaired.
  await technician.getByRole("button", { name: "Start repair" }).click();
  await expect(technician.getByText("Status is now In repair.")).toBeVisible();
  await addNote(technician, "Repair", "Panel replaced and tested.");
  await technician
    .getByRole("button", { name: "Mark ready for collection" })
    .click();
  const ready = technician.getByRole("form", {
    name: "Mark ready for collection",
  });
  await ready.getByRole("radio", { name: "Repaired", exact: true }).check();
  await ready.getByRole("button", { name: "Confirm" }).click();
  await expect(
    technician.getByText("Status is now Ready for collection."),
  ).toBeVisible();

  // The owner records the collection by the person who collected the device, and closes the work order.
  await owner.goto(orderPath);
  await owner.getByRole("button", { name: "Record collection" }).click();
  const collection = owner.getByRole("form", { name: "Record collection" });
  await collection.getByLabel("Collected by").fill(customer.name);
  await collection.getByRole("button", { name: "Confirm" }).click();
  await expect(owner.getByText("Status is now Collected.")).toBeVisible();
  await owner.getByRole("button", { name: "Close work order" }).click();
  await owner
    .getByRole("form", { name: "Close work order" })
    .getByRole("button", { name: "Confirm" })
    .click();
  await expect(owner.getByText("Status is now Closed.")).toBeVisible();

  // The timeline tells the story in order. It holds no note text: the words of a note are only among the notes.
  for (const line of [
    "Checked in.",
    `Assigned to ${shop.staffEmail}.`,
    "Status changed from Intake to Diagnosing.",
    "Status changed from Diagnosing to In repair.",
    "Status changed from In repair to Ready for collection. Outcome: Repaired.",
    "Status changed from Ready for collection to Collected.",
    "Status changed from Collected to Closed.",
  ]) {
    await expect(timeline(owner).getByText(line)).toBeVisible();
  }
  await expect(timeline(owner).getByText("Cracked panel")).toHaveCount(0);
  await expect(
    notes(owner).getByText("Cracked panel, board undamaged."),
  ).toBeVisible();
  await expect(
    notes(owner).getByText("Panel replaced and tested."),
  ).toBeVisible();
});
