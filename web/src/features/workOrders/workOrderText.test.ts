import { describe, expect, it } from "vitest";
import type { WorkOrderEvent } from "../../api/client";
import { describeEvent } from "./workOrderText";

const OCCURRED = "2026-12-10T16:00:00.1234567Z";

/** A timeline event as the server returns it, with an estimate's number, version and price limit set. */
function event(kind: string, overrides: Partial<WorkOrderEvent> = {}): WorkOrderEvent {
  return {
    version: 2,
    kind,
    fromStatus: null,
    toStatus: null,
    outcome: null,
    technicianBefore: null,
    technicianAfter: null,
    closedReason: null,
    noteId: null,
    actorEmail: "owner@northside.test",
    occurredAt: OCCURRED,
    estimateNumber: 1,
    estimateVersion: 3,
    estimateCurrency: "USD",
    estimatePayableMax: 80,
    estimateSupersededNumber: null,
    part: null,
    ...overrides,
  };
}

describe("the timeline's estimate events", () => {
  it("names each of the nine estimate and approval events in words", () => {
    expect(describeEvent(event("EstimateDrafted", { estimateVersion: 1, estimateCurrency: null, estimatePayableMax: null }))).toBe(
      "Estimate 1 was drafted.",
    );
    expect(describeEvent(event("EstimateChanged"))).toBe("Estimate 1 was changed (version 3).");
    expect(describeEvent(event("EstimateDiscarded"))).toBe("Estimate 1 was discarded.");
    expect(describeEvent(event("EstimateConfirmed"))).toBe("Estimate 1 was confirmed, up to $80.00.");
    expect(describeEvent(event("EstimateDeclined"))).toBe("Estimate 1 was declined at the counter.");
    expect(describeEvent(event("EstimateWithdrawn"))).toBe("Estimate 1 was withdrawn.");
    expect(describeEvent(event("ApprovalSent"))).toBe("An approval was started for Estimate 1 on a counter device.");
    expect(describeEvent(event("ApprovalClosed"))).toBe("The approval for Estimate 1 was closed without a decision.");
  });

  it("names who closed an approval without a decision: the counter device, or staff who cancelled it", () => {
    expect(describeEvent(event("ApprovalClosed", { closedReason: "Closed" }))).toBe(
      "The approval for Estimate 1 was closed by the counter device.",
    );
    expect(describeEvent(event("ApprovalClosed", { closedReason: "Cancelled" }))).toBe(
      "The approval for Estimate 1 was cancelled by staff.",
    );
  });

  it("names the estimate an approval replaces, and the price the customer approved up to", () => {
    expect(
      describeEvent(event("EstimateApproved", { estimateNumber: 2, estimateSupersededNumber: 1 })),
    ).toBe("Estimate 2 was approved at the counter, up to $80.00. It replaces estimate 1.");
  });

  it("does not print the raw kind of any of the nine events", () => {
    const kinds = [
      "EstimateDrafted",
      "EstimateChanged",
      "EstimateDiscarded",
      "EstimateConfirmed",
      "EstimateWithdrawn",
      "EstimateApproved",
      "EstimateDeclined",
      "ApprovalSent",
      "ApprovalClosed",
    ];
    for (const kind of kinds) {
      expect(describeEvent(event(kind))).not.toBe(kind);
    }
  });
});
