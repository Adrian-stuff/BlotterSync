import React, { useId, useRef, useState } from "react";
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

export function IncidentActionForm({ mode, categories, notes, busy, onSubmit, onClose }) {
  const id = useId();
  const attempt = useRef(null);
  const [error, setError] = useState("");
  const [uncertain, setUncertain] = useState(false);

  async function submit(event) {
    event.preventDefault();
    setError("");
    if (busy) return;

    const fields = new FormData(event.currentTarget);
    const data = uncertain ? attempt.current.data : {
      categoryId: Number(fields.get("category")),
      incidentDate: new Date(fields.get("date") + ":00+08:00").toISOString(),
      location: fields.get("location").trim(),
      notes: fields.get("notes").trim(),
      mode,
    };
    const payload = JSON.stringify(data);
    if (attempt.current?.payload !== payload)
      attempt.current = { payload, data, id: crypto.randomUUID() };
    try {
      await onSubmit({ ...data, requestId: attempt.current.id });
    } catch (failure) {
      setUncertain(!failure.status || failure.status >= 500);
      setError(failure.message);
    }
  }

  return <form className="chat-action-card" onSubmit={submit}>
    <h3>Create incident report</h3>
    <p className="hint">{mode === "full"
      ? "Full access files your account as entered, under your name."
      : "Manual review prepares a draft for you to approve or reject."}</p>
    <fieldset disabled={busy || uncertain} className="chat-action-fields">
      <div className="form-field"><label htmlFor={id + "-category"}>Incident category</label>
        <select id={id + "-category"} name="category" required defaultValue="">
          <option value="">Choose a category</option>
          {categories.map(category => <option key={category.categoryId} value={category.categoryId}>{category.name}</option>)}
        </select></div>
      <div className="form-field"><label htmlFor={id + "-date"}>Incident date and time</label>
        <input id={id + "-date"} name="date" type="datetime-local" required aria-describedby={id + "-time"} />
        <small id={id + "-time"}>Philippine time (UTC+8)</small></div>
      <div className="form-field"><label htmlFor={id + "-place"}>Exact location</label>
        <input id={id + "-place"} name="location" maxLength={255} required /></div>
      <div className="form-field"><label htmlFor={id + "-notes"}>Reported account</label>
        <textarea id={id + "-notes"} name="notes" rows={5} maxLength={6000} required defaultValue={notes} /></div>
    </fieldset>
    {error && <p className="error" role="alert">{uncertain ? "The result is unknown. Retry this request to check it. " : ""}{error}</p>}
    <div className="button-row">
      <Button type="submit" kind="primary" disabled={busy}>
        {busy ? "Preparing incident…" : uncertain ? "Retry request" : mode === "full" ? "Submit report" : "Prepare report"}
      </Button>
      <Button kind="quiet" onClick={onClose} disabled={busy}>{uncertain ? "Close" : "Cancel"}</Button>
    </div>
  </form>;
}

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
