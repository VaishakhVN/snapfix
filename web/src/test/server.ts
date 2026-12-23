import { http, HttpResponse } from "msw";
import { setupServer } from "msw/node";
import type { JobStatus, Session, Shop } from "../api/client";

export const TOKEN = { token: "test-token", headerName: "X-XSRF-TOKEN" };

export const session: Session = {
  userId: "0198a1b2-0000-7000-8000-000000000001",
  email: "owner@northside.test",
  tenantId: "0198a1b2-0000-7000-8000-0000000000aa",
  roles: ["Owner"],
  simulatorEnabled: false,
  mustChangePassword: false,
};

export const shop: Shop = {
  id: session.tenantId,
  name: "Northside Phone Repair",
  timeZone: "America/Chicago",
  currency: "USD",
  locale: "en-US",
  capacity: 1,
  version: 1,
};

export function problem(status: number, title: string, type?: string) {
  return HttpResponse.json({ status, title, ...(type ? { type } : {}) }, {
    status,
    headers: { "Content-Type": "application/problem+json" },
  });
}

/** Default: signed out, antiforgery endpoint available. Tests override per scenario. */
export const server = setupServer(
  http.get("*/api/auth/antiforgery", () => HttpResponse.json(TOKEN)),
  http.get("*/api/auth/me", () => problem(401, "Unauthorized")),
);

export const healthyJobs: JobStatus = {
  needsAttention: false,
  deadJobs: [],
  hasMoreDeadJobs: false,
  oldestUnfinishedSince: null,
  oldestDueSince: null,
  isBehind: false,
  lanes: [
    { lane: "Delivery", isStuck: false, busySince: null },
    { lane: "Assistant", isStuck: false, busySince: null },
  ],
};

export const signedIn = [
  http.get("*/api/auth/me", () => HttpResponse.json(session)),
  http.get("*/api/shop", () => HttpResponse.json(shop)),
  http.get("*/api/shop/assistant", () => HttpResponse.json({ enabled: false, isAvailable: true })),
  http.get("*/api/shop/services", () => HttpResponse.json([])),
  http.get("*/api/shop/pricing-terms", () =>
    HttpResponse.json({ configured: false, pricingVersion: 0, taxMode: null, taxRateBasisPoints: null, taxLabel: null, currency: "USD" }),
  ),
  http.get("*/api/proposals", () => HttpResponse.json({ items: [], hasMore: false })),
  http.get("*/api/appointments", () => HttpResponse.json({ items: [], hasMore: false })),
  http.get("*/api/conversations/:id/intake", () => HttpResponse.json({ fields: [] })),
  http.get("*/api/jobs/status", () => HttpResponse.json(healthyJobs)),
];
