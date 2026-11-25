import { expect, test, type Page } from "@playwright/test";

// Seeded by DevSeeder in the compose stack from SEED_OWNER_PASSWORD in .env (loaded by playwright.config.ts).
const password = requiredEnv("SEED_OWNER_PASSWORD");

function requiredEnv(name: string): string {
  const value = process.env[name];
  if (!value) {
    throw new Error(`${name} is not set. Create .env from .env.example (cp .env.example .env).`);
  }
  return value;
}
const northside = { email: "owner@northside.test", name: "Northside Phone Repair" };
const harbour = { email: "owner@harbour.test", name: "Harbour Device Clinic" };

async function signIn(page: Page, email: string) {
  await page.goto("/login");
  await page.getByLabel("Email").fill(email);
  await page.getByLabel("Password").fill(password);
  await page.getByRole("button", { name: "Sign in" }).click();
}

test("an owner signs in, sees their shop, and signs out", async ({ page }) => {
  await signIn(page, northside.email);

  await expect(page).toHaveURL("/");
  await expect(page.getByRole("heading", { name: northside.name })).toBeVisible();
  await expect(page.getByText("America/Chicago")).toBeVisible();
  await expect(page.getByText("USD")).toBeVisible();

  await page.getByRole("button", { name: "Sign out" }).click();
  await expect(page).toHaveURL("/login");

  // The session is really gone: the protected page redirects back to login.
  await page.goto("/");
  await expect(page).toHaveURL("/login");
  await expect(page.getByRole("heading", { name: "Sign in to SnapFix" })).toBeVisible();
});

test("an owner of another shop only ever sees their own shop", async ({ page }) => {
  await signIn(page, harbour.email);

  await expect(page.getByRole("heading", { name: harbour.name })).toBeVisible();
  await expect(page.getByText("Europe/London")).toBeVisible();
  await expect(page.getByText(northside.name)).toHaveCount(0);
});

test("anonymous visitors are sent to the login page", async ({ page }) => {
  await page.goto("/");

  await expect(page).toHaveURL("/login");
});

test("failed sign-in shows an error and does not sign in", async ({ page }) => {
  // An unknown account gets the same response as a wrong password, and avoids locking out a seeded owner.
  await page.goto("/login");
  await page.getByLabel("Email").fill("nobody@northside.test");
  await page.getByLabel("Password").fill("not-the-password");
  await page.getByRole("button", { name: "Sign in" }).click();

  await expect(page.getByRole("alert")).toHaveText("Invalid email or password.");
  await expect(page).toHaveURL("/login");
});

test("the auth cookie is HttpOnly, SameSite=Strict and Secure", async ({ page, context }) => {
  await signIn(page, harbour.email);
  await expect(page.getByRole("heading", { name: harbour.name })).toBeVisible();

  const auth = (await context.cookies()).find((c) => c.name === "snapfix.auth");
  expect(auth).toMatchObject({ httpOnly: true, sameSite: "Strict", secure: true });
  expect(await page.evaluate(() => document.cookie)).not.toContain("snapfix.auth");
});
