import { randomUUID } from "node:crypto";
import { expect, test, type Browser, type Page } from "@playwright/test";
import { createDisposableShop, password } from "./disposableShop";
import { open, signIn } from "./pages";

// Owner-managed staff and device accounts (ADR 0019). Every test writes, so each has its own disposable shop.

const temporary = "Temporary-Passw0rd-1";
const ownChoice = "My-Own-Passw0rd-12345";

async function signInWith(page: Page, email: string, secret: string) {
  await page.goto("/login");
  await page.getByLabel("Email").fill(email);
  await page.getByLabel("Password").fill(secret);
  await page.getByRole("button", { name: "Sign in" }).click();
}

async function newPage(browser: Browser) {
  const context = await browser.newContext();
  return context.newPage();
}

/** The session has ended: the next page load goes to the sign-in page. */
async function expectSignedOut(page: Page) {
  await page.reload();
  await expect(page).toHaveURL(/\/login$/);
  await expect(page.getByRole("button", { name: "Sign in" })).toBeVisible();
}

async function expectRefused(page: Page, email: string, secret: string) {
  await signInWith(page, email, secret);
  await expect(page.getByRole("alert")).toHaveText("Invalid email or password.");
}

async function changeTemporaryPassword(page: Page, current: string) {
  await expect(page).toHaveURL(/\/account\/password$/);
  await expect(page.getByRole("note")).toContainText("The shop owner set a temporary password for you.");
  await expect(page.getByRole("navigation", { name: "Main" })).toBeHidden();
  await page.getByLabel("Current password").fill(current);
  await page.getByLabel("New password (at least 12 characters)").fill(ownChoice);
  await page.getByLabel("New password again").fill(ownChoice);
  await page.getByRole("button", { name: "Change password" }).click();
  await expect(page.getByRole("navigation", { name: "Main" })).toBeVisible();
}

async function openAccounts(page: Page) {
  await open(page, "Accounts");
  await expect(page.getByRole("heading", { name: "Accounts" })).toBeVisible();
}

test("an owner adds a staff member, who must choose their own password before anything else", async ({
  page,
  browser,
}) => {
  const shop = createDisposableShop();
  const email = `new-${randomUUID()}@e2e.test`;
  await signIn(page, shop.ownerEmail);
  await openAccounts(page);

  const list = page.getByRole("list", { name: "Accounts" });
  await expect(list.getByText(shop.staffEmail)).toBeVisible();
  await expect(list.getByText(shop.counterEmail)).toBeVisible();
  await expect(list.getByText(shop.ownerEmail)).toBeHidden(); // owners are managed only on the shop's computer

  await page.getByLabel("Email").fill(email);
  await page.getByLabel("Kind").selectOption("Staff");
  await page.getByLabel("First password (at least 12 characters)").fill(temporary);
  await page.getByLabel("First password again").fill(temporary);
  await page.getByRole("button", { name: "Create account" }).click();
  await expect(page.getByText(`${email} was created.`)).toBeVisible();
  await expect(list.getByText(email)).toBeVisible();

  const staff = await newPage(browser);
  await signInWith(staff, email, temporary);
  await changeTemporaryPassword(staff, temporary);
  await open(staff, "Inbox");
  await expect(staff).toHaveURL(/\/inbox$/);
  await expect(staff.getByRole("navigation", { name: "Main" }).getByRole("link", { name: "Accounts" })).toBeHidden();

  // Staff cannot reach account management, whatever the page shows.
  await staff.goto("/settings/accounts");
  await expect(staff.getByText("Only the shop owner can manage accounts.")).toBeVisible();
  const refused = await staff.request.get("/api/accounts");
  expect(refused.status()).toBe(403);
});

test("disabling signs a staff member out at once, and enabling revives no old session", async ({ page, browser }) => {
  const shop = createDisposableShop();
  const staff = await newPage(browser);
  await signIn(staff, shop.staffEmail);
  await signIn(page, shop.ownerEmail);
  await openAccounts(page);

  await page.getByRole("button", { name: `Disable ${shop.staffEmail}` }).click();
  await expect(page.getByRole("status")).toContainText(`${shop.staffEmail} is disabled and was signed out`);

  await expectSignedOut(staff);
  await expectRefused(staff, shop.staffEmail, password);

  const fresh = await newPage(browser);
  await page.getByRole("button", { name: `Enable ${shop.staffEmail}` }).click();
  await expect(page.getByRole("status")).toContainText(`${shop.staffEmail} can sign in again.`);
  await expectSignedOut(staff); // still ended
  await signIn(fresh, shop.staffEmail); // a new sign-in works again
});

test("a reset signs the staff member out and requires a new password; the owner stays signed in", async ({
  page,
  browser,
}) => {
  const shop = createDisposableShop();
  const staff = await newPage(browser);
  await signIn(staff, shop.staffEmail);
  await signIn(page, shop.ownerEmail);
  await openAccounts(page);

  await page.getByRole("button", { name: `Reset the password of ${shop.staffEmail}` }).click();
  const form = page.getByRole("form", { name: `New password for ${shop.staffEmail}` });
  await form.getByLabel("New password (at least 12 characters)").fill(temporary);
  await form.getByLabel("New password again").fill(temporary);
  await form.getByRole("button", { name: "Set password" }).click();
  await expect(page.getByRole("status")).toContainText("must choose a new password at the next sign-in");

  await expectSignedOut(staff);
  await expectRefused(staff, shop.staffEmail, password);
  await signInWith(staff, shop.staffEmail, temporary);
  await changeTemporaryPassword(staff, temporary);

  await page.reload();
  await expect(page.getByRole("heading", { name: "Accounts" })).toBeVisible();
});

test("a disabled counter device is signed out at once and cannot sign in", async ({ page, browser }) => {
  const shop = createDisposableShop();
  const device = await newPage(browser);
  await signInWith(device, shop.counterEmail, password);
  await expect(device).toHaveURL(/\/counter$/);
  await signIn(page, shop.ownerEmail);
  await openAccounts(page);

  await page.getByRole("button", { name: `Disable ${shop.counterEmail}` }).click();
  await expect(page.getByRole("status")).toContainText(`${shop.counterEmail} is disabled`);

  await device.reload();
  await expect(device).toHaveURL(/\/login$/);
  await expectRefused(device, shop.counterEmail, password);
});

test("changing one's own password ends every other sign-in and keeps this one", async ({ page, browser }) => {
  const shop = createDisposableShop();
  const other = await newPage(browser);
  await signIn(other, shop.staffEmail);
  await signIn(page, shop.staffEmail);
  await open(page, "Change password");

  await page.getByLabel("Current password").fill(password);
  await page.getByLabel("New password (at least 12 characters)").fill(ownChoice);
  await page.getByLabel("New password again").fill(ownChoice);
  await page.getByRole("button", { name: "Change password" }).click();
  await expect(page.getByRole("status")).toContainText("Your password was changed.");

  await expectSignedOut(other);
  await expectRefused(other, shop.staffEmail, password);
  await open(page, "Inbox");
  await expect(page).toHaveURL(/\/inbox$/);
});
