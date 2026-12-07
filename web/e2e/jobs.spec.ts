import { expect, test } from "@playwright/test";
import { addDeadJob, createDisposableShop, jobState, stackLogs } from "./disposableShop";
import { open, signIn } from "./pages";

// The owner's background tasks (ADR 0020). Every test writes, so each has its own disposable shop.

test("the owner retries a failed clean-up once and marks a failed delivery handled", async ({ page }) => {
  const shop = createDisposableShop();
  const cleanup = addDeadJob(shop, "delete-unreferenced-photo");
  const delivery = addDeadJob(shop, "deliver-reply");

  await signIn(page, shop.ownerEmail);
  await page.getByRole("link", { name: "Review background tasks" }).click();
  const list = page.getByRole("list", { name: "Failed tasks" });
  await expect(list.getByRole("listitem")).toHaveCount(2);
  await expect(list.getByRole("button", { name: /resend/i })).toHaveCount(0);

  await list.getByRole("button", { name: "Retry photo clean-up" }).click();
  await expect(page.getByText("Photo clean-up will run again.")).toBeVisible();
  // The stack's own runner claims it like any job, and runs it once.
  await expect.poll(() => jobState(cleanup), { timeout: 30_000 }).toBe("Succeeded|1|Retried");

  await list.getByRole("button", { name: "Mark reply delivery handled" }).click();
  await expect(page.getByText("Reply delivery marked handled.")).toBeVisible();
  await expect(page.getByText("Nothing needs your attention.")).toBeVisible();
  expect(jobState(delivery)).toBe("Dead|5|Handled");

  const logs = stackLogs();
  expect(logs).toContain(`job-retried-by-owner: job ${cleanup}`);
  expect(logs).toContain(`job-marked-handled-by-owner: job ${delivery}`);
});

test("staff see no background tasks", async ({ page }) => {
  const shop = createDisposableShop();
  addDeadJob(shop, "deliver-reply");

  await signIn(page, shop.staffEmail);
  await expect(page.getByRole("link", { name: "Review background tasks" })).toBeHidden();
  await expect(
    page.getByRole("navigation", { name: "Main" }).getByRole("link", { name: "Background tasks" }),
  ).toBeHidden();
  await page.goto("/settings/jobs");
  await expect(page.getByText("Only the shop owner can see background tasks.")).toBeVisible();
});

test("the owner reaches the tasks from the menu", async ({ page }) => {
  const shop = createDisposableShop();
  await signIn(page, shop.ownerEmail);
  await open(page, "Background tasks");
  await expect(page.getByText("Nothing needs your attention.")).toBeVisible();
});
