import { expect, test } from "@playwright/test";
import { addPhoto, createDisposableShop, password, photoRoot, stackLogs } from "./disposableShop";

// 2 x 1 pixels, so the size shows that this image, and not a placeholder, was drawn.
const png = Buffer.from(
  "iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAYAAAD0In+KAAAADklEQVR4nGNQaGj4D8IAEIMEPz22SrYAAAAASUVORK5CYII=",
  "base64",
);

test("a photo comes from the API, shows in the app's own page, and its file stays out of the logs", async ({ page }) => {
  const shop = createDisposableShop();
  const path = addPhoto(shop, png);
  expect((await page.request.get(path)).status()).toBe(401);
  await page.goto("/login");
  await page.getByLabel("Email").fill(shop.staffEmail);
  await page.getByLabel("Password").fill(password);
  await page.getByRole("button", { name: "Sign in" }).click();
  await expect(page.getByRole("navigation", { name: "Main" })).toBeVisible();

  const response = await page.request.get(path);
  expect(response.status()).toBe(200);
  expect(response.headers()["content-type"]).toBe("image/png");
  expect(response.headers()["cache-control"]).toContain("no-store");
  expect(Buffer.from(await response.body()).equals(png)).toBe(true);

  // An image element, as the inbox uses, so the page's Content-Security-Policy decides.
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
  expect(await widthOf(path)).toBe(2);
  const blocked = page.waitForEvent("console", (m) => /Content.Security.Policy/i.test(m.text()));
  expect(await widthOf("http://127.0.0.1:10000/favicon.ico")).toBe(0); // any other origin
  await blocked;

  expect(stackLogs()).not.toContain(photoRoot);
});
