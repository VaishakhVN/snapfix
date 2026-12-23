import { expect, test } from "@playwright/test";
import {
  addStaffMember,
  createDisposableShop,
  openForBusiness,
} from "./disposableShop";
import { open } from "./pages";
import {
  addNote,
  answerAtCounter,
  checkInAndOpen,
  confirmEstimate,
  customer,
  device,
  draftEstimate,
  heading,
  notes,
  recordPricingTerms,
  requestAtCounter,
  signedInPage,
  startApprovalAtCounter,
  symptoms,
  timeline,
} from "./workOrderJourney";

test.setTimeout(90_000);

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

  // The repair starts only with an approved estimate (ADR 0026, section 12): the technician drafts and staff confirm it, the
  // owner starts the approval on the counter device, and the counter tablet approves it.
  await recordPricingTerms(owner);
  await draftEstimate(technician, orderPath, {
    description: "Replacement panel",
    lowest: "60",
    highest: "80",
  });
  await confirmEstimate(technician, orderPath, 1);
  await startApprovalAtCounter(owner, orderPath, shop.counterEmail);
  await answerAtCounter(page, "Approve");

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
  // The technician's page is read again, so that the approval recorded at the counter allows the repair.
  await technician.goto(orderPath);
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

  // Closing completes the approved estimate (ADR 0026, section 12): the page shows it as completed with the work.
  await owner.goto(orderPath);
  await expect(
    owner.getByRole("heading", {
      name: "Estimate 1: Completed with the work",
      level: 4,
    }),
  ).toBeVisible();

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
