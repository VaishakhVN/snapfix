import { expect, test } from "@playwright/test";
import { createDisposableShop, openForBusiness } from "./disposableShop";
import {
  answerAtCounter,
  confirmEstimate,
  diagnosisAfterIntake,
  draftEstimate,
  recordPricingTerms,
  startApprovalAtCounter,
  timeline,
} from "./workOrderJourney";

// AC13 (ADR 0026): the estimate and approval stories, each in a disposable shop of its own.

test("a technician drafts after a diagnosis, staff confirm, the counter device approves, the owner sees it, and the technician starts the repair", async ({
  page,
  browser,
}) => {
  test.setTimeout(300_000);
  const shop = createDisposableShop();
  openForBusiness(shop);
  const { owner, technician, orderPath } = await diagnosisAfterIntake(
    browser,
    page,
    shop,
  );
  await recordPricingTerms(owner);

  // The technician drafts an estimate of the work, and staff confirm it.
  await draftEstimate(technician, orderPath, {
    description: "Replacement screen",
    lowest: "60",
    highest: "80",
  });
  await confirmEstimate(technician, orderPath, 1);

  // The owner starts the approval on the counter device, and the device answers it.
  await startApprovalAtCounter(owner, orderPath, shop.counterEmail);
  await answerAtCounter(page, "Approve");

  // The owner sees the approval on the estimate and on the timeline.
  await owner.goto(orderPath);
  await expect(
    owner.getByRole("heading", {
      name: "Estimate 1: Approved at the counter",
      level: 4,
    }),
  ).toBeVisible();
  await expect(
    timeline(owner).getByText(
      /Estimate 1 was approved at the counter, up to .*80\.00\./,
    ),
  ).toBeVisible();

  // The approval lets the technician start the repair.
  await technician.goto(orderPath);
  await technician.getByRole("button", { name: "Start repair" }).click();
  await expect(technician.getByText("Status is now In repair.")).toBeVisible();
});

test("a decline, then a revised estimate, which is approved", async ({
  page,
  browser,
}) => {
  test.setTimeout(300_000);
  const shop = createDisposableShop();
  openForBusiness(shop);
  const { owner, technician, orderPath } = await diagnosisAfterIntake(
    browser,
    page,
    shop,
  );
  await recordPricingTerms(owner);

  // The first estimate is declined at the counter.
  await draftEstimate(technician, orderPath, {
    description: "Replacement screen",
    lowest: "60",
    highest: "80",
  });
  await confirmEstimate(technician, orderPath, 1);
  await startApprovalAtCounter(owner, orderPath, shop.counterEmail);
  await answerAtCounter(page, "Decline");

  // A revised estimate is drafted, confirmed, and approved at the counter.
  await draftEstimate(technician, orderPath, {
    description: "Replacement screen, revised",
    lowest: "70",
    highest: "90",
  });
  await confirmEstimate(technician, orderPath, 2);
  await startApprovalAtCounter(owner, orderPath, shop.counterEmail);
  await answerAtCounter(page, "Approve");

  // DEVIATION from AC13 (b): the story says the approval supersedes the first estimate. A declined estimate is final and cannot
  // be superseded (ADR 0026 transitions table; Estimate.cs has no transition out of Declined), so the first estimate stays
  // Declined and that clause is not asserted. The rest of the story is asserted as written.
  await owner.goto(orderPath);
  await expect(
    owner.getByRole("heading", {
      name: "Estimate 1: Declined at the counter",
      level: 4,
    }),
  ).toBeVisible();
  await expect(
    owner.getByRole("heading", {
      name: "Estimate 2: Approved at the counter",
      level: 4,
    }),
  ).toBeVisible();
  await expect(
    timeline(owner).getByText("Estimate 1 was declined at the counter."),
  ).toBeVisible();
  await expect(
    timeline(owner).getByText(
      /Estimate 2 was approved at the counter, up to .*90\.00\./,
    ),
  ).toBeVisible();
});
