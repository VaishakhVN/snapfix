import { expect, test, type Page, type Response } from "@playwright/test";
import { createDisposableShop, openForBusiness, password } from "./disposableShop";
import { open, signIn } from "./pages";

// Two customers, a staff decision and up to two polls of 15 seconds.
test.setTimeout(150_000);

const POLL_MS = 15_000;
const IDLE_MS = 180_000;

interface PolledSession {
  sessionId: string;
  reference: string;
  idleExpiresAt: string;
  outcome: { status: string; booked: { timeText: string; time: { startsAt: string } } | null } | null;
}

async function signInTablet(page: Page, email: string) {
  await page.goto("/login");
  await page.getByLabel("Email").fill(email);
  await page.getByLabel("Password").fill(password);
  await page.getByRole("button", { name: "Sign in" }).click();
  await expect(page.getByRole("heading", { name: "Book a repair" })).toBeVisible();
  await expect(page.getByRole("navigation", { name: "Main" })).toHaveCount(0);
}

const heading = (page: Page, name: string) => page.getByRole("heading", { name, level: 1 });

/** Says that nothing of an earlier customer's is on the screen. */
async function expectNothingOf(page: Page, earlier: readonly string[]) {
  for (const text of earlier) {
    await expect(page.locator("body")).not.toContainText(text);
  }
}

/** Through the device and safety questions to the times. Returns the time chosen. */
async function chooseTime(page: Page, device: string, problem: string, avoid: readonly string[] = []) {
  await page.getByRole("button", { name: "Start" }).click();
  await expect(heading(page, "Your device")).toBeVisible();
  await expect(page.getByLabel("Device", { exact: true })).toHaveValue("");
  await expect(page.getByLabel("What is wrong?", { exact: true })).toHaveValue("");
  await page.getByLabel("Device", { exact: true }).fill(device);
  await page.getByLabel("What is wrong?", { exact: true }).fill(problem);
  await page.getByRole("button", { name: "Next" }).click();

  await expect(heading(page, "A few safety questions")).toBeVisible();
  for (const group of await page.getByRole("group").all()) {
    await expect(group.getByRole("radio", { name: "No" })).not.toBeChecked();
    await group.getByRole("radio", { name: "No" }).check();
  }
  await page.getByRole("button", { name: "Continue" }).click();

  await expect(heading(page, "Choose a service")).toBeVisible();
  await page.getByRole("button", { name: /Screen repair/ }).click();
  await expect(heading(page, "Choose a time")).toBeVisible();
  const times = page.getByRole("list", { name: "Times" }).getByRole("button");
  await expect(times.first()).toBeVisible();
  for (const time of await times.all()) {
    const text = (await time.textContent())?.trim() ?? "";
    if (avoid.includes(text)) continue;
    await time.click();
    await expect(heading(page, "Your details")).toBeVisible();
    return text;
  }
  throw new Error("Every time offered was one to avoid.");
}

async function sendDetails(page: Page, name: string, phone: string) {
  await expect(page.getByLabel("Name", { exact: true })).toHaveValue("");
  await expect(page.getByLabel("Phone", { exact: true })).toHaveValue("");
  await page.getByLabel("Name", { exact: true }).fill(name);
  await page.getByLabel("Phone", { exact: true }).fill(phone);
  await page.getByRole("button", { name: "Send request" }).click();
  await expect(heading(page, "Request sent")).toBeVisible();
  return (await page.locator(".reference").textContent())?.trim() ?? "";
}

const isPoll = (response: Response) =>
  response.request().method() === "GET" && /\/api\/counter\/sessions\/[0-9a-f-]{36}$/.test(response.url());

test("a counter customer's request is booked as staff changed it, and the next customer sees none of it", async ({
  page,
  browser,
}) => {
  const shop = createDisposableShop();
  openForBusiness(shop);
  // The tablet's timers are under the test's control, but run in real time until it moves them on.
  await page.clock.install();
  await signInTablet(page, shop.counterEmail);

  // The first customer asks for a time.
  const first = { name: "Ada Lovelace", phone: "+1 555 0100" };
  const requested = await chooseTime(page, "Pixel 7", "Cracked screen");
  const reference = await sendDetails(page, first.name, first.phone);
  expect(reference).toMatch(/^K-[0-9A-Z]{8}$/);
  const appointment = page.getByRole("region", { name: "Your appointment" });
  await expect(appointment).toContainText("Waiting for staff");
  await expect(appointment).toContainText(requested);

  // Staff book it at another time.
  const context = await browser.newContext();
  const staff = await context.newPage();
  await signIn(staff, shop.staffEmail);
  await open(staff, "Requests");
  const request = staff.getByRole("article", { name: `Request of ${reference}` });
  await request.getByRole("button", { name: "Choose another service or time" }).click();
  await request.getByRole("button", { name: "Later dates" }).click();
  await request.locator(".slots button").first().click();
  await request.getByRole("checkbox", { name: "I accept exactly these terms and this time" }).check();
  await request.getByRole("button", { name: "Confirm appointment" }).click();
  await expect(staff.getByText(/^Booked for/)).toBeVisible();
  const appointments = (await (await staff.request.get("/api/appointments")).json()) as {
    items: { contactAddress: string; time: { startsAt: string } }[];
  };
  const booking = appointments.items.find((item) => item.contactAddress === reference);
  expect(booking).toBeDefined();
  await context.close();

  // The tablet shows the time that was booked, not the one asked for.
  const confirmed = page.waitForResponse(
    async (response) => isPoll(response) && ((await response.json()) as PolledSession).outcome?.status === "Confirmed",
    { timeout: POLL_MS * 2 + 10_000 },
  );
  await expect(appointment).toContainText("Booked", { timeout: POLL_MS * 2 + 10_000 });
  const outcome = ((await (await confirmed).json()) as PolledSession).outcome;
  expect(Date.parse(outcome?.booked?.time.startsAt ?? "")).toBe(Date.parse(booking?.time.startsAt ?? "none"));
  const booked = outcome?.booked?.timeText ?? "";
  expect(booked).not.toBe("");
  expect(booked).not.toBe(requested);
  await expect(appointment).toContainText(booked);
  await expect(appointment).not.toContainText(requested);
  await expect(appointment).toContainText("Staff changed this from what you asked for.");

  // Finish: the second customer, on the same tablet, sees nothing of the first.
  await page.getByRole("button", { name: "Finish" }).click();
  await expect(heading(page, "Book a repair")).toBeVisible();
  const earlier = [first.name, first.phone, reference, "Pixel 7", "Cracked screen", booked, requested];
  await expectNothingOf(page, earlier);

  const second = { name: "Grace Hopper", phone: "+1 555 0199" };
  const chosen = await chooseTime(page, "Galaxy S22", "The charging port is loose", [booked, requested]);
  await expectNothingOf(page, earlier);
  const polls: PolledSession[] = [];
  page.on("response", (response) => {
    if (isPoll(response)) void response.json().then((body: PolledSession) => polls.push(body));
  });
  const secondReference = await sendDetails(page, second.name, second.phone);
  expect(secondReference).not.toBe(reference);
  await expect(page.getByRole("region", { name: "Your appointment" })).toContainText(chosen);
  await expectNothingOf(page, earlier);

  // Nobody touches the tablet now. Its polls keep neither the session nor the screen.
  await page.clock.fastForward(POLL_MS);
  await page.clock.fastForward(POLL_MS);
  await expect.poll(() => polls.length).toBeGreaterThanOrEqual(2);
  const sessionId = polls[0]?.sessionId ?? "";
  expect(sessionId).not.toBe("");
  expect(new Set(polls.map((poll) => poll.idleExpiresAt)).size).toBe(1); // reading did not extend it

  const closed = page.waitForRequest((sent) => sent.method() === "POST" && sent.url().endsWith(`/${sessionId}/close`));
  await page.clock.fastForward(IDLE_MS - 2 * POLL_MS);
  await closed;
  await expect(heading(page, "Book a repair")).toBeVisible();
  await expectNothingOf(page, [second.name, second.phone, secondReference, chosen, "Galaxy S22"]);
  expect((await page.request.get(`/api/counter/sessions/${sessionId}`)).status()).toBe(404);

  // Nothing polls the closed session any more.
  const before = polls.length;
  await page.clock.fastForward(POLL_MS * 2);
  await expect(heading(page, "Book a repair")).toBeVisible();
  expect(polls.length).toBe(before);
});
