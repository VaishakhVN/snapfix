import { expect, test } from "@playwright/test";
import { addPhoto, createDisposableShop, password, stackLogs } from "./disposableShop";

// 2 x 1 pixels, so the size shows that this image, and not a placeholder, was drawn.
const png = Buffer.from(
  "iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAYAAAD0In+KAAAADklEQVR4nGNQaGj4D8IAEIMEPz22SrYAAAAASUVORK5CYII=",
  "base64",
);

test("a photo link opens in the app's own page and stays out of the logs", async ({ page }) => {
  const shop = createDisposableShop();
  const path = await addPhoto(shop, png);
  await page.goto("/login");
  await page.getByLabel("Email").fill(shop.staffEmail);
  await page.getByLabel("Password").fill(password);
  await page.getByRole("button", { name: "Sign in" }).click();
  await expect(page.getByRole("navigation", { name: "Main" })).toBeVisible();

  const response = await page.request.get(path);
  expect(response.status()).toBe(200);
  const { url } = (await response.json()) as { url: string };

  // An image element, as the inbox will use, so the page's Content-Security-Policy decides.
  const widthOf = (src: string) =>
    page.evaluate(
      (source) =>
        new Promise<number>((resolve) => {
          const image = new Image();
          image.onload = () => resolve(image.naturalWidth);
          image.onerror = () => resolve(0);
          image.src = source;
        }),
      src,
    );
  expect(await widthOf(url)).toBe(2);
  const blocked = page.waitForEvent("console", (m) => /Content.Security.Policy/i.test(m.text()));
  expect(await widthOf("http://127.0.0.1:8080/favicon.ico")).toBe(0); // any other origin
  await blocked;

  const signature = new URL(url).search.split("sig=")[1] ?? "";
  expect(signature).not.toBe("");
  const logs = stackLogs();
  expect(logs).toContain("azurite");
  expect(logs).not.toContain(signature);
  expect(logs).not.toContain("sig=");
});
