import { expect, test, type Page } from "@playwright/test";
import { addPhoto, createDisposableShop, password } from "./disposableShop";

const customer = "+15550142";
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

const open = (page: Page, name: string) =>
  page.getByRole("navigation", { name: "Main" }).getByRole("link", { name, exact: true }).click();

/** Drawn by the browser, because the server decodes it. */
async function picture(page: Page, width: number): Promise<Buffer> {
  const base64 = await page.evaluate((size) => {
    const canvas = document.createElement("canvas");
    canvas.width = size;
    canvas.height = 10;
    canvas.getContext("2d")?.fillRect(1, 1, 5, 5);
    return canvas.toDataURL("image/png").split(",")[1] ?? "";
  }, width);
  return Buffer.from(base64, "base64");
}

async function sendAsCustomer(page: Page, text: string, photos: Buffer[] = []) {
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

async function openConversation(page: Page) {
  await open(page, "Inbox");
  await page.getByRole("link", { name: customer }).click();
  await expect(page.getByRole("heading", { name: customer })).toBeVisible();
}

async function reply(page: Page, text: string) {
  await page.locator("textarea").fill(text);
  await page.getByRole("button", { name: "Send reply" }).click();
  const sent = page.getByRole("listitem").filter({ hasText: text });
  await expect(sent.getByText("Sent", { exact: true })).toBeVisible({ timeout: 20_000 });
}

async function expectReplies(page: Page, replies: string[]) {
  await open(page, "Simulator");
  await page.getByLabel("Customer", { exact: true }).selectOption(customer);
  const list = page.getByRole("list", { name: "Replies" }).getByRole("listitem");
  await expect(list).toHaveCount(replies.length);
  for (const [index, text] of replies.entries()) await expect(list.nth(index)).toContainText(text);
}

test("a customer's text and photos reach the inbox, and the reply reaches the customer", async ({ page }) => {
  await signIn(page, createDisposableShop().staffEmail);
  await sendAsCustomer(page, "Cracked screen", [await picture(page, 40), await picture(page, 60)]);

  await openConversation(page);
  await expect(page.getByText("Cracked screen")).toBeVisible();
  for (const [number, width] of [[1, 40], [2, 60]] as const) {
    await page.getByRole("button", { name: `Show photo ${number}` }).click();
    const photo = page.getByRole("img", { name: `Photo ${number} from the customer` });
    await expect.poll(() => photo.evaluate((image: HTMLImageElement) => image.naturalWidth)).toBe(width);
  }
  await reply(page, "Bring it in today");

  await expectReplies(page, ["Bring it in today"]);
});

test("STOP prevents replies and START allows them again", async ({ page }) => {
  await signIn(page, createDisposableShop().ownerEmail);
  await sendAsCustomer(page, "Hello");
  await openConversation(page);
  await reply(page, "First reply");

  await sendAsCustomer(page, " stop ");
  await openConversation(page);
  await expect(page.getByText("The customer has opted out of messages.")).toBeVisible();
  await page.locator("textarea").fill("Not allowed");
  await expect(page.getByRole("button", { name: "Send reply" })).toBeDisabled();
  await open(page, "Inbox");
  await expect(page.getByText("Opted out", { exact: true })).toBeVisible();

  await sendAsCustomer(page, "START");
  await openConversation(page);
  await expect(page.getByRole("button", { name: "Send reply" })).toBeEnabled(); // the draft was kept
  await reply(page, "Second reply");
  await expectReplies(page, ["Second reply", "First reply"]);
});

test("owners and staff see their own shop's messages and nothing of another's", async ({ page, browser }) => {
  const shop = createDisposableShop();
  const other = createDisposableShop();
  const link = await addPhoto(shop, png);
  const messages = link.replace(/photos\/.*/, "messages");

  for (const email of [shop.ownerEmail, shop.staffEmail, other.ownerEmail, other.staffEmail]) {
    const isOwn = email === shop.ownerEmail || email === shop.staffEmail;
    const context = await browser.newContext();
    const tab = await context.newPage();
    await signIn(tab, email);
    await open(tab, "Inbox");
    if (isOwn) await expect(tab.getByRole("link", { name: "+15550100" })).toBeVisible();
    else await expect(tab.getByText("No messages yet.")).toBeVisible();
    await open(tab, "Simulator");
    await expect(tab.getByLabel("Customer", { exact: true }).locator("option", { hasText: "+15550100" })).toHaveCount(isOwn ? 1 : 0);
    for (const path of [link, messages]) expect((await tab.request.get(path)).status()).toBe(isOwn ? 200 : 404);
    await context.close();
  }

  for (const path of [link, messages]) expect((await page.request.get(path)).status()).toBe(401);
});
