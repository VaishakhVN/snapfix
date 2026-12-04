import { expect, test, type Page } from "@playwright/test";
import { createDisposableShop, password } from "./disposableShop";

// The clock is real, so the checks use the second page: none of its dates is today, and each has one Monday.
// The browser is far from the shop, so a converted time would show.
test.use({ timezoneId: "Asia/Tokyo", locale: "en-US" });

async function signIn(page: Page, email: string) {
  await page.goto("/login");
  await page.getByLabel("Email").fill(email);
  await page.getByLabel("Password").fill(password);
  await page.getByRole("button", { name: "Sign in" }).click();
  await expect(page.getByRole("navigation", { name: "Main" })).toBeVisible();
}

const open = (page: Page, name: string) =>
  page.getByRole("navigation", { name: "Main" }).getByRole("link", { name, exact: true }).click();

async function setMondayHours(page: Page) {
  await open(page, "Weekly hours");
  const monday = page.getByRole("group", { name: "Monday" });
  await monday.getByRole("button", { name: "Add hours on Monday" }).click();
  await monday.getByLabel(/^Opens, /).fill("09:00");
  await monday.getByLabel(/^Closes, /).fill("12:00");
  await page.getByRole("button", { name: "Save week" }).click();
  await expect(page.getByRole("button", { name: "Save week" })).toBeDisabled();
  await expect(page.getByRole("status").filter({ hasText: /saved/i })).toBeVisible();
}

async function addService(page: Page, name: string, minutes: string) {
  await open(page, "Services");
  await page.getByRole("button", { name: "Add service" }).click();
  const form = page.getByRole("form", { name: "Add a service" });
  await form.getByLabel("Service name").fill(name);
  await form.getByLabel("Duration in minutes").fill(minutes);
  await form.getByLabel("Price on request").check();
  await form.getByRole("button", { name: "Add service" }).click();
  await expect(page.getByText("Service added.")).toBeVisible();
}

/** Chooses the service and turns to the second page. */
async function openAvailability(page: Page, option: string) {
  await open(page, "Availability");
  await page.getByRole("combobox", { name: "Service", exact: true }).selectOption({ label: option });
  const range = page.getByRole("heading", { level: 2 });
  const first = await range.textContent();
  await page.getByRole("button", { name: "Next" }).click();
  await expect(range).not.toHaveText(first ?? "");
}

const monday = (page: Page) => page.getByRole("region", { name: /^Mon, / });

test("an owner configures hours and a service, sees the times, and a closure removes some", async ({ page }) => {
  const shop = createDisposableShop();
  await signIn(page, shop.ownerEmail);
  await open(page, "Availability");
  await expect(page.getByText("No services have been added yet.")).toBeVisible();

  await setMondayHours(page);
  await addService(page, "Screen replacement", "90");
  await openAvailability(page, "Screen replacement, 1 h 30 min");

  await expect(monday(page).getByRole("listitem")).toHaveText([
    "9:00 AM – 10:30 AM",
    "9:15 AM – 10:45 AM",
    "9:30 AM – 11:00 AM",
    "9:45 AM – 11:15 AM",
    "10:00 AM – 11:30 AM",
    "10:15 AM – 11:45 AM",
    "10:30 AM – 12:00 PM",
  ]);
  await expect(page.getByRole("heading", { level: 3 })).toHaveCount(7);
  await expect(page.getByText("No times available")).toHaveCount(6);
  await expect(page.getByText(/America\/Chicago/)).toBeVisible();
  await expect(page.getByText(/services and confirmed appointments/)).toBeVisible();

  // Close that Monday from 09:00 to 10:00.
  const date = isoDate((await monday(page).getByRole("heading").textContent()) ?? "");
  await open(page, "Closures");
  await page.getByRole("button", { name: "Add closure" }).click();
  await page.getByLabel("Part of one day").check();
  await page.getByLabel("Date", { exact: true }).fill(date);
  await page.getByLabel("Starts").fill("09:00");
  await page.getByLabel("Ends", { exact: true }).fill("10:00");
  await page.getByLabel("Internal reason (optional)").fill("Internal marker");
  await page.getByRole("button", { name: "Add closure" }).click();
  await expect(page.getByText("Closure added.")).toBeVisible();

  await openAvailability(page, "Screen replacement, 1 h 30 min");
  await expect(monday(page).getByRole("listitem")).toHaveText([
    "10:00 AM – 11:30 AM",
    "10:15 AM – 11:45 AM",
    "10:30 AM – 12:00 PM",
  ]);
  await expect(page.getByText("Internal marker")).toHaveCount(0);
});

test("a service deleted in another tab is reported, never as having no times", async ({ page, context }) => {
  const shop = createDisposableShop();
  await signIn(page, shop.ownerEmail);
  await setMondayHours(page);
  await addService(page, "Battery", "30");
  await openAvailability(page, "Battery, 30 min");
  await expect(monday(page).getByRole("listitem")).toHaveCount(11);

  const other = await context.newPage();
  await other.goto("/settings/services");
  await other.getByRole("button", { name: /^Delete Battery/ }).click();
  await other.getByRole("alertdialog").getByRole("button", { name: "Delete service" }).click();
  await expect(other.getByText(/^Deleted: Battery/)).toBeVisible();

  await page.getByRole("button", { name: "Refresh" }).click();
  await expect(page.getByRole("alert")).toHaveText("This service no longer exists.");
  await expect(page.getByText("No services have been added yet.")).toBeVisible();
  await expect(page.getByText("No times available")).toHaveCount(0);
  await expect(page.getByRole("listitem")).toHaveCount(0);
});

test("staff see the same times but cannot change the configuration", async ({ browser }) => {
  const shop = createDisposableShop();
  const owner = await browser.newPage();
  await signIn(owner, shop.ownerEmail);
  await setMondayHours(owner);
  await addService(owner, "Battery", "30");
  await openAvailability(owner, "Battery, 30 min");
  const times = await monday(owner).getByRole("listitem").allTextContents();

  const staff = await browser.newPage();
  await signIn(staff, shop.staffEmail);
  await openAvailability(staff, "Battery, 30 min");
  await expect(monday(staff).getByRole("listitem")).toHaveText(times);
  expect(times).toHaveLength(11);

  await open(staff, "Weekly hours");
  await expect(staff.getByText("Only the shop owner can change", { exact: false })).toBeVisible();
  await expect(staff.getByRole("button", { name: "Save week" })).toHaveCount(0);

  // The server refuses too, whatever the screen offers, and nothing changes.
  const result = await staff.evaluate(async () => {
    const token = (await (await fetch("/api/auth/antiforgery")).json()) as { token: string; headerName: string };
    const before = await (await fetch("/api/shop/hours")).text();
    const response = await fetch("/api/shop/hours", {
      method: "PUT",
      headers: { "Content-Type": "application/json", [token.headerName]: token.token },
      body: JSON.stringify({ ...JSON.parse(before), periods: [] }),
    });
    return { status: response.status, isUnchanged: (await (await fetch("/api/shop/hours")).text()) === before };
  });
  expect(result).toEqual({ status: 403, isUnchanged: true });
});

test("an owner never sees another shop's services or times", async ({ browser }) => {
  const [first, second] = [createDisposableShop(), createDisposableShop()];
  const owner = await browser.newPage();
  await signIn(owner, first.ownerEmail);
  await addService(owner, "Battery", "30");

  const other = await browser.newPage();
  await signIn(other, second.ownerEmail);
  await expect(other.getByRole("heading", { name: second.name })).toBeVisible();
  await open(other, "Availability");
  await expect(other.getByText("No services have been added yet.")).toBeVisible();
  await expect(other.getByText("Battery")).toHaveCount(0);
});

/** "Mon, Dec 14, 2026" as "2026-12-14". */
function isoDate(text: string): string {
  const match = /^Mon, (\w{3}) (\d{1,2}), (\d{4})$/.exec(text);
  const month = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"].indexOf(match?.[1] ?? "");
  if (!match || month < 0) throw new Error(`Not a Monday: "${text}"`);
  return `${match[3]}-${String(month + 1).padStart(2, "0")}-${match[2]?.padStart(2, "0")}`;
}
