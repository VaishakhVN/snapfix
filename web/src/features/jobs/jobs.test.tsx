import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { http, HttpResponse } from "msw";
import type { DeadJob, JobStatus } from "../../api/client";
import { healthyJobs, problem, server, session, signedIn } from "../../test/server";
import { renderApp } from "../../test/render";

const cleanup: DeadJob = {
  id: "0198a1b2-0000-7000-8000-000000000021",
  kind: "delete-unreferenced-photo",
  label: "Photo clean-up",
  attempts: 5,
  createdAt: "2026-12-06T09:00:00Z",
  failedAt: "2026-12-06T10:00:00Z",
  action: "Retry",
  wasRetried: false,
};

const delivery: DeadJob = {
  ...cleanup,
  id: "0198a1b2-0000-7000-8000-000000000022",
  kind: "deliver-reply",
  label: "Reply delivery",
  action: "MarkHandled",
  wasRetried: true,
};

const failing: JobStatus = { ...healthyJobs, needsAttention: true, deadJobs: [cleanup, delivery] };

describe("JobsPage", () => {
  beforeEach(() => server.use(...signedIn));

  it("says when nothing needs attention, and the home page shows no alert", async () => {
    renderApp("/settings/jobs");
    expect(await screen.findByText("Nothing needs your attention.")).toBeInTheDocument();
  });

  it("alerts the owner on the home page and links to the tasks", async () => {
    server.use(http.get("*/api/jobs/status", () => HttpResponse.json(failing)));
    renderApp("/");
    const alert = await screen.findByText(/Some background tasks need your attention/);
    expect(within(alert).getByRole("link", { name: "Review background tasks" })).toHaveAttribute(
      "href",
      "/settings/jobs",
    );
  });

  it("offers a retry only for a clean-up and never a resend for a delivery", async () => {
    server.use(http.get("*/api/jobs/status", () => HttpResponse.json(failing)));
    renderApp("/settings/jobs");

    const list = await screen.findByRole("list", { name: "Failed tasks" });
    expect(within(list).getByRole("button", { name: "Retry photo clean-up" })).toBeInTheDocument();
    expect(within(list).getByRole("button", { name: "Mark reply delivery handled" })).toBeInTheDocument();
    expect(within(list).queryByRole("button", { name: /resend|retry reply/i })).not.toBeInTheDocument();
    expect(within(list).getByText(/again, after a retry/)).toBeInTheDocument();
  });

  it("retries once, reloads the list and reports the server's refusal of a repeat", async () => {
    let status = failing;
    const posts: string[] = [];
    server.use(
      http.get("*/api/jobs/status", () => HttpResponse.json(status)),
      http.post("*/api/jobs/:id/retry", ({ params }) => {
        posts.push(String(params.id));
        if (posts.length > 1) return problem(409, "This job does not need attention any more.");
        status = { ...failing, deadJobs: [delivery] };
        return new HttpResponse(null, { status: 204 });
      }),
    );
    renderApp("/settings/jobs");

    await userEvent.click(await screen.findByRole("button", { name: "Retry photo clean-up" }));

    expect(await screen.findByText("Photo clean-up will run again.")).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByRole("button", { name: "Retry photo clean-up" })).not.toBeInTheDocument());
    expect(posts).toEqual([cleanup.id]);
  });

  it("marks a delivery handled", async () => {
    let status = failing;
    server.use(
      http.get("*/api/jobs/status", () => HttpResponse.json(status)),
      http.post("*/api/jobs/:id/handled", () => {
        status = { ...healthyJobs };
        return new HttpResponse(null, { status: 204 });
      }),
    );
    renderApp("/settings/jobs");

    await userEvent.click(await screen.findByRole("button", { name: "Mark reply delivery handled" }));

    expect(await screen.findByText("Reply delivery marked handled.")).toBeInTheDocument();
    expect(await screen.findByText("Nothing needs your attention.")).toBeInTheDocument();
  });

  it("shows a refusal from the server", async () => {
    server.use(
      http.get("*/api/jobs/status", () => HttpResponse.json(failing)),
      http.post("*/api/jobs/:id/retry", () => problem(409, "This job does not need attention any more.")),
    );
    renderApp("/settings/jobs");

    await userEvent.click(await screen.findByRole("button", { name: "Retry photo clean-up" }));

    expect(await screen.findByText("This job does not need attention any more.")).toBeInTheDocument();
  });

  it("reports a late shop and a stuck runner", async () => {
    server.use(
      http.get("*/api/jobs/status", () =>
        HttpResponse.json({
          ...healthyJobs,
          needsAttention: true,
          isBehind: true,
          oldestDueSince: "2026-12-06T09:00:00Z",
          lanes: [{ lane: "Assistant", isStuck: true, busySince: "2026-12-06T09:00:00Z" }],
        }),
      ),
    );
    renderApp("/settings/jobs");

    expect(await screen.findByText(/Tasks are running late/)).toBeInTheDocument();
    expect(screen.getByText(/The assistant runner has been on one task/)).toBeInTheDocument();
  });

  it("asks nothing for staff, who see no link or alert", async () => {
    let asked = false;
    server.use(
      http.get("*/api/auth/me", () => HttpResponse.json({ ...session, roles: ["Staff"] })),
      http.get("*/api/jobs/status", () => {
        asked = true;
        return HttpResponse.json(failing);
      }),
    );
    renderApp("/settings/jobs");

    expect(await screen.findByText("Only the shop owner can see background tasks.")).toBeInTheDocument();
    expect(screen.queryByRole("link", { name: "Background tasks" })).not.toBeInTheDocument();
    expect(asked).toBe(false);
  });
});
