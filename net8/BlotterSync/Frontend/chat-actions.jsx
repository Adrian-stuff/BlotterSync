import React from "react";
import { when } from "./api";
import { Button } from "./workspace-views";

const statusLabels = {
  pending: "Awaiting your review",
  rejected: "Rejected",
  ready: "Ready to file",
  approved: "Approved · filing can be retried",
  filed: "Filed",
  failed: "Filing failed",
};

export function IncidentActionCard({ action, busy, onDecide, record, openRecord }) {
  return <section className="chat-action-card" aria-label="Incident report">
    <h3>{action.status === "pending" ? "Proposed incident report" : "Incident report"}</h3>
    <p className="hint" role="status">{statusLabels[action.status]} · {action.mode === "full" ? "Full access" : "Manual review"}</p>
    <dl className="source-meta">
      <div><dt>Category</dt><dd>{action.category}</dd></div>
      <div><dt>Date and time</dt><dd>{when(action.incidentDate, { year: "numeric", hour: "numeric", minute: "2-digit" })}</dd></div>
      <div><dt>Location</dt><dd>{action.location}</dd></div>
    </dl>
    <p className="chat-action-narrative">{action.narrative}</p>
    {action.error && <p className="error" role="alert">{action.error}</p>}
    {action.status === "pending" && <div className="button-row">
      <Button kind="primary" icon="check" disabled={busy} onClick={() => onDecide("approve")}>Approve and file</Button>
      <Button disabled={busy} onClick={() => onDecide("reject")}>Reject report</Button>
    </div>}
    {["ready", "approved"].includes(action.status) && <Button disabled={busy} onClick={() => onDecide("retry")}>Retry filing</Button>}
    {action.trackingNumber && (record
      ? <button type="button" className="citation" onClick={() => openRecord(record)}>{action.trackingNumber}</button>
      : <p className="tracking">{action.trackingNumber}</p>)}
  </section>;
}
