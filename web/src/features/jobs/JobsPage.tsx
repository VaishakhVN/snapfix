import { useState } from "react";
import { Link } from "react-router";
import { ApiError, type DeadJob, type JobStatus } from "../../api/client";
import { PageLayout } from "../../app/PageLayout";
import { useIsOwner } from "../auth/session";
import { useJobStatus, useResolveJob } from "./jobs";

function when(value: string) {
  return new Date(value).toLocaleString();
}

/**
 * The shop's background tasks that need the owner (ADR 0020): tasks that failed for good, a shop that is behind, and a stuck
 * runner. Only metadata is shown. A failed photo clean-up or stock fill can be retried; any other failed task, such as a reply that could
 * not be delivered, is only marked handled: it is never sent again from here.
 */
export function JobsPage() {
  const isOwner = useIsOwner();
  const status = useJobStatus(isOwner);

  return (
    <PageLayout>
      <section className="card" aria-labelledby="jobs-title">
        <h1 id="jobs-title">Background tasks</h1>
        {!isOwner ? (
          <p className="hint">Only the shop owner can see background tasks.</p>
        ) : (
          <>
            {status.isPending && <p role="status">Loading background tasks…</p>}
            {status.isError && !status.data && <p role="alert">Could not load the background tasks.</p>}
            {status.data && <JobStatusView status={status.data} />}
          </>
        )}
      </section>
    </PageLayout>
  );
}

function JobStatusView({ status }: { status: JobStatus }) {
  const stuck = status.lanes.filter((lane) => lane.isStuck);
  const [message, setMessage] = useState<string | null>(null);
  return (
    <>
      {!status.needsAttention && <p role="status">Nothing needs your attention.</p>}
      {status.isBehind && status.oldestDueSince && (
        <p role="alert">
          Tasks are running late: one has been waiting since {when(status.oldestDueSince)}. If this lasts, restart
          SnapFix on the shop's computer.
        </p>
      )}
      {stuck.map((lane) => (
        <p role="alert" key={lane.lane}>
          The {lane.lane === "Assistant" ? "assistant" : "delivery"} runner has been on one task since{" "}
          {lane.busySince ? when(lane.busySince) : "a while"}. SnapFix keeps running; restart it on the shop's computer
          if this lasts.
        </p>
      ))}
      {status.deadJobs.length > 0 && (
        <DeadJobList jobs={status.deadJobs} hasMore={status.hasMoreDeadJobs} onMessage={setMessage} />
      )}
      {message && <p role="status">{message}</p>}
    </>
  );
}

function DeadJobList({
  jobs,
  hasMore,
  onMessage: setMessage,
}: {
  jobs: readonly DeadJob[];
  hasMore: boolean;
  onMessage: (message: string | null) => void;
}) {
  const resolve = useResolveJob();

  function act(job: DeadJob) {
    const action = job.action === "Retry" ? "retry" : "handled";
    setMessage(null);
    resolve.mutate(
      { id: job.id, action },
      {
        onSuccess: () =>
          setMessage(action === "retry" ? `${job.label} will run again.` : `${job.label} marked handled.`),
        onError: (error) => setMessage(error instanceof ApiError ? error.title : "That did not work."),
      },
    );
  }

  return (
    <>
      <h2>Failed tasks</h2>
      <p className="hint">
        These failed after every attempt. A photo clean-up or a stock fill can be tried again. Anything else, such as a
        reply that could not be delivered, is never sent again from here: deal with it yourself, for example by replying in the{" "}
        <Link to="/inbox">inbox</Link>, then mark it handled.
      </p>
      <ul aria-label="Failed tasks" className="list">
        {jobs.map((job) => (
          <li key={job.id}>
            <strong>{job.label}</strong> failed {when(job.failedAt)} after {job.attempts} attempts
            {job.wasRetried && " (again, after a retry)"}.{" "}
            <button type="button" onClick={() => act(job)} disabled={resolve.isPending}>
              {job.action === "Retry" ? `Retry ${job.label.toLowerCase()}` : `Mark ${job.label.toLowerCase()} handled`}
            </button>
          </li>
        ))}
      </ul>
      {hasMore && <p className="hint">More failed tasks are waiting: deal with these first.</p>}
    </>
  );
}

/** On the home page: a link to the tasks when something needs the owner. Nothing for anyone else. */
export function JobsAlert() {
  const isOwner = useIsOwner();
  const status = useJobStatus(isOwner);
  if (!status.data?.needsAttention) return null;
  return (
    <p role="alert">
      Some background tasks need your attention. <Link to="/settings/jobs">Review background tasks</Link>
    </p>
  );
}
