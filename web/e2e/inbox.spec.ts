import { expect, test, type Page } from "@playwright/test";
import { addPhoto, createDisposableShop, password } from "./disposableShop";

// 2 x 1 pixels, so the size shows that this image was drawn.
const png = Buffer.from(
  "iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAYAAAD0In+KAAAADklEQVR4nGNQaGj4D8IAEIMEPz22SrYAAAAASUVORK5CYII=",
  "base64",
);

async function signIn(page: Page, email: string) {
  await page.goto("/login");
  await page.getByLabel("Email").fill(email);
  await page.getByLabel("Password").fill(password);
  await page.getByRole("button", { name: "Sign in" }).click();
  await expect(page.getByRole("navigation", { name: "Main" })).toBeVisible();
}

test("staff see a customer's photo and reply, and another shop sees neither", async ({ page, browser }) => {
  const shop = createDisposableShop();
  const other = createDisposableShop();
  const conversationId = (await addPhoto(shop, png)).split("/")[3];

  await signIn(page, shop.staffEmail);
  await page.getByRole("link", { name: "Inbox" }).click();
  await page.getByRole("link", { name: "+15550100" }).click();
  await page.getByRole("button", { name: "Show photo 1" }).click();
  const photo = page.getByRole("img", { name: "Photo 1 from the customer" });
  await expect.poll(() => photo.evaluate((image: HTMLImageElement) => image.naturalWidth)).toBe(2);

  await page.getByLabel("Reply", { exact: true }).and(page.locator("textarea")).fill("Bring it in <b>today</b>");
  await page.getByRole("button", { name: "Send reply" }).click();
  const reply = page.getByRole("region", { name: "Messages" }).getByRole("listitem").nth(1);
  await expect(reply).toContainText("Bring it in <b>today</b>");
  await expect(reply.getByText("Sent", { exact: true })).toBeVisible({ timeout: 20_000 }); // found by polling
  await expect(photo).toBeVisible();

  const otherPage = await (await browser.newContext()).newPage();
  await signIn(otherPage, other.staffEmail);
  await otherPage.goto(`/inbox/${conversationId}`);
  await expect(otherPage.getByRole("heading", { name: "Conversation not found" })).toBeVisible();
  await otherPage.getByRole("link", { name: "Back to the inbox" }).click();
  await expect(otherPage.getByText("No messages yet.")).toBeVisible();
  await otherPage.context().close();
});
