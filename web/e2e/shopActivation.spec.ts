import { expect, test } from "@playwright/test";
import { addInboundMessages, admin, createDisposableShop, password } from "./disposableShop";
import { openConversation, sendAsCustomer, signIn } from "./pages";

// Shop activation and unlimited paging (ADR 0021). Every test writes, so each has its own disposable shop.

test("a deactivated shop's sign-ins end for good, and reactivation revives none", async ({ page, browser }) => {
  const shop = createDisposableShop();
  await signIn(page, shop.ownerEmail);

  expect(admin("deactivate-shop", "--shop", shop.id)).toContain("Every sign-in of its accounts has ended");
  await page.reload();
  await expect(page).toHaveURL(/\/login$/);

  const fresh = await (await browser.newContext()).newPage();
  await fresh.goto("/login");
  await fresh.getByLabel("Email").fill(shop.ownerEmail);
  await fresh.getByLabel("Password").fill(password);
  await fresh.getByRole("button", { name: "Sign in" }).click();
  await expect(fresh.getByRole("alert")).toHaveText("Invalid email or password.");

  expect(admin("activate-shop", "--shop", shop.id)).toContain("no earlier sign-in or withdrawn reply returns");
  await page.goto("/");
  await expect(page).toHaveURL(/\/login$/);
  await signIn(fresh, shop.ownerEmail);
});

test("staff reach every message of a long conversation", async ({ page }) => {
  const shop = createDisposableShop();
  await signIn(page, shop.staffEmail);
  await sendAsCustomer(page, "First message");
  addInboundMessages(shop, 300);

  await openConversation(page);
  const older = page.getByRole("button", { name: "Load older messages" });
  const shown = page.getByText(/^(Bulk \d+|First message)$/);
  let pages = 0;
  while (await older.isVisible()) {
    const before = await shown.count();
    await older.click();
    await expect.poll(() => shown.count()).toBeGreaterThan(before);
    pages++;
  }
  // The old limit was five pages in all.
  expect(pages).toBeGreaterThanOrEqual(6);
  await expect(shown).toHaveCount(301);
  await expect(page.getByText("Bulk 1", { exact: true })).toBeVisible();
  await expect(page.getByText("First message")).toHaveCount(1);
});
