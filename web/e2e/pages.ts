import { expect, type Page } from "@playwright/test";
import { password } from "./disposableShop";

export const customer = "+15550142";

export async function signIn(page: Page, email: string) {
  await page.goto("/login");
  await page.getByLabel("Email").fill(email);
  await page.getByLabel("Password").fill(password);
  await page.getByRole("button", { name: "Sign in" }).click();
  await expect(page.getByRole("navigation", { name: "Main" })).toBeVisible();
}

export const open = (page: Page, name: string) =>
  page.getByRole("navigation", { name: "Main" }).getByRole("link", { name, exact: true }).click();

export async function sendAsCustomer(page: Page, text: string, photos: Buffer[] = []) {
  await open(page, "Simulator");
  const choice = page.getByLabel("Customer", { exact: true });
  await expect(choice).toBeVisible();
  if ((await choice.locator("option", { hasText: customer }).count()) > 0) await choice.selectOption(customer);
  else await page.getByLabel("Phone number").fill(customer);
  await page.getByLabel("Message", { exact: true }).fill(text);
  await page
    .getByLabel("Add photos")
    .setInputFiles(photos.map((buffer, index) => ({ name: `${index}.png`, mimeType: "image/png", buffer })));
  await page.getByRole("button", { name: "Send as customer" }).click();
  await expect(page.getByText("Message sent.")).toBeVisible();
}

export async function openConversation(page: Page) {
  await open(page, "Inbox");
  await page.getByRole("link", { name: customer }).click();
  await expect(page.getByRole("heading", { name: customer })).toBeVisible();
}
