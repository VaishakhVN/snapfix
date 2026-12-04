import { expect, test, type Page } from "@playwright/test";
import { createDisposableShop, openForBusiness, setPrice, type DisposableShop } from "./disposableShop";
import { customer, open, openConversation, sendAsCustomer, signIn } from "./pages";

// Six answers, each up to one poll away.
test.setTimeout(120_000);

/** Opens all week, with one service and the assistant on. Each shop's switch is off at first. */
async function startShop(page: Page): Promise<DisposableShop> {
  const shop = createDisposableShop();
  openForBusiness(shop);
  await signIn(page, shop.ownerEmail);
  await open(page, "Assistant");
  await expect(page.getByText("The assistant is off.")).toBeVisible();
  await page.getByRole("button", { name: "Turn the assistant on" }).click();
  await expect(page.getByText("The assistant is on.")).toBeVisible();
  return shop;
}

/** What the customer received, newest first. */
const received = (page: Page) => page.getByRole("list", { name: "Replies" }).getByRole("listitem");

async function say(page: Page, text: string, answer: string) {
  await sendAsCustomer(page, text);
  await expect(received(page).first()).toContainText(answer, { timeout: 30_000 });
}

async function requestTime(page: Page) {
  await say(page, "Hello", "Which device is it?");
  await say(page, "A Pixel 7 phone", "What is the problem");
  await say(page, "It is slow", "safe first steps");
  await say(page, "No, it did not", "Screen repair");
  await say(page, "Screen repair please", "nothing is reserved yet");
  await say(page, "2", "It is waiting for their decision and is not an appointment yet.");
}

const request = (page: Page) => page.getByRole("article", { name: `Request of ${customer}` });

test("a customer's request becomes an appointment, and the customer gets the confirmation", async ({ page, browser }) => {
  const shop = await startShop(page);
  await requestTime(page);

  // Staff, not the owner: both roles decide.
  const context = await browser.newContext();
  const staff = await context.newPage();
  await signIn(staff, shop.staffEmail);
  await openConversation(staff);
  const device = staff.getByRole("group", { name: "Device" });
  await expect(device).toContainText("A Pixel 7 phone");
  await expect(device).toContainText("Noted by the assistant, unverified");

  await expect(request(staff)).toContainText("Price range $50.00 – $90.00");
  await request(staff).getByRole("button", { name: "Confirm appointment" }).click();
  await expect(staff.getByText(/^Booked for/)).toBeVisible();
  await expect(staff.getByText("No request is waiting.")).toBeVisible();

  // Corrected after confirming, with the original beside it.
  await device.getByRole("button", { name: "Correct device" }).click();
  await device.getByLabel("Correct: Device").fill("Pixel 8");
  await device.getByRole("button", { name: "Save" }).click();
  await expect(device.getByText("Pixel 8", { exact: true })).toBeVisible();
  await expect(device.getByText("The assistant noted: A Pixel 7 phone")).toBeVisible();
  await device.getByText("History (2)").click();
  await expect(device.getByRole("list")).toContainText(shop.staffEmail);
  await expect(staff.getByText("Confirmation sent")).toBeVisible({ timeout: 30_000 });
  await context.close();

  await open(page, "Simulator");
  await page.getByLabel("Customer", { exact: true }).selectOption(customer);
  await expect(received(page).first()).toContainText("confirmed", { ignoreCase: true, timeout: 30_000 });
  await expect(received(page).first()).toContainText("Screen repair");
  await expect(received(page).first()).toContainText("USD 50.00 to 90.00");
});

test("a price that changes during the review needs fresh acceptance", async ({ page }) => {
  const shop = await startShop(page);
  await requestTime(page);
  setPrice(shop, 95);
  await open(page, "Requests");
  await expect(request(page)).toContainText("$50.00 – $95.00");
  const accept = request(page).getByRole("checkbox", { name: "I accept exactly these terms and this time" });
  await accept.check();
  const confirm = request(page).getByRole("button", { name: "Confirm appointment" });
  await expect(confirm).toBeEnabled();

  // Polls fail from here to the click, so only the server can notice the next price.
  await page.route("**/api/proposals", (route) => route.abort());
  setPrice(shop, 120);
  const refused = page.waitForResponse((response) => response.url().endsWith("/confirm"));
  await confirm.click();
  expect((await refused).status()).toBe(409);
  await page.unroute("**/api/proposals");

  await expect(request(page)).toContainText("$50.00 – $120.00");
  await expect(request(page)).toContainText("$50.00 – $90.00"); // what the customer saw
  await expect(accept).not.toBeChecked();
  await expect(confirm).toBeDisabled();
  await accept.check();
  await confirm.click();
  await expect(page.getByText(/^Booked for/)).toBeVisible();
  await expect(page.getByRole("list", { name: "Appointments" })).toContainText("$50.00 – $120.00");
});

test("after STOP an appointment is booked only with an acknowledgement, and nothing is sent", async ({ page }) => {
  await startShop(page);
  await requestTime(page);
  const before = await received(page).count();
  await sendAsCustomer(page, "STOP");

  await open(page, "Requests");
  await expect(request(page).getByText("Opted out", { exact: true })).toBeVisible();
  const confirm = request(page).getByRole("button", { name: "Confirm appointment" });
  await expect(confirm).toBeDisabled();
  await request(page).getByRole("checkbox", { name: /^Book without a message/ }).check();
  await confirm.click();
  await expect(page.getByText(/No message is sent: tell the customer yourself/)).toBeVisible();
  await expect(page.getByText("Booked without a message")).toBeVisible();

  // Opting in again does not send it later.
  await sendAsCustomer(page, "START");
  await openConversation(page);
  await expect(page.getByText("Booked without a message")).toBeVisible();
  await expect(page.getByText("Shop, confirmation", { exact: false })).toHaveCount(0);
  await open(page, "Simulator");
  await page.getByLabel("Customer", { exact: true }).selectOption(customer);
  await expect(received(page)).toHaveCount(before);
});
