import { expect, test } from "@playwright/test";
import { createDisposableShop, password } from "./disposableShop";

test("a simulated customer's text and photo reach the inbox", async ({ page }) => {
  const shop = createDisposableShop();
  await page.goto("/login");
  await page.getByLabel("Email").fill(shop.staffEmail);
  await page.getByLabel("Password").fill(password);
  await page.getByRole("button", { name: "Sign in" }).click();
  await page.getByRole("link", { name: "Simulator" }).click();

  // A real picture, drawn by the browser, because the server decodes it.
  const base64 = await page.evaluate(() => {
    const canvas = document.createElement("canvas");
    canvas.width = 40;
    canvas.height = 30;
    canvas.getContext("2d")?.fillRect(5, 5, 20, 10);
    return canvas.toDataURL("image/png").split(",")[1] ?? "";
  });
  await page.getByLabel("Phone number").fill("+15550123");
  await page.getByLabel("Message").fill("My screen is cracked");
  await page
    .getByLabel("Add photos")
    .setInputFiles({ name: "private name.png", mimeType: "image/png", buffer: Buffer.from(base64, "base64") });
  await page.getByRole("button", { name: "Send as customer" }).click();
  await expect(page.getByText("Message sent.")).toBeVisible();
  await expect(page.getByRole("heading", { name: "Replies to +15550123" })).toBeVisible();
  await expect(page.getByText("No replies yet.")).toBeVisible();

  await page.getByRole("link", { name: "Inbox" }).click();
  await page.getByRole("link", { name: "+15550123" }).click();
  const message = page.getByRole("region", { name: "Messages" }).getByRole("listitem");
  await expect(message).toHaveCount(1);
  await expect(message).toContainText("My screen is cracked");
  await page.getByRole("button", { name: "Show photo 1" }).click();
  const photo = page.getByRole("img", { name: "Photo 1 from the customer" });
  await expect.poll(() => photo.evaluate((image: HTMLImageElement) => image.naturalWidth)).toBe(40);
});
