import React, { useMemo, useState } from "react";
import { Icon } from "./icons";
import { usesAi, when } from "./api";

export function Button({ icon, kind = "secondary", className = "", type = "button", children, ...props }) {
  return <button {...props} type={type} className={"button " + kind + " " + className}>
    {icon && <Icon name={icon} />}{children}
  </button>;
}

export function Badge({ status }) {
  const value = status || "Unknown";
  return <span className={"badge " + value.toLowerCase()}>
    {value === "needs_review" ? "Needs review" : value[0].toUpperCase() + value.slice(1)}
  </span>;
}

export function SyncLabel({ sync }) {
  return <span className={"connection" + (sync?.enabled && !sync.cloudOnline ? " offline" : "")}>
    {!sync ? "Checking connection" : !sync.enabled ? "Local database" : sync.cloudOnline ? "Cloud connected" : "Working locally"}
  </span>;
}

export function Metrics({ records }) {
  const counts = [
    ["folder", "Total incidents", records.length, "Within your record access"],
    ["clock", "Awaiting attention", records.filter(r => r.status === "Pending").length, "Pending incidents"],
    ["sync", "In progress", records.filter(r => r.status === "Ongoing").length, "Ongoing incidents"],
    ["check", "Resolved", records.filter(r => r.status === "Resolved").length, "Recorded resolutions"],
  ];
  return <section className="metrics" aria-label="Incident totals">
    {counts.map(([icon, label, count, detail]) => <div className="metric" key={label}>
      <span className="metric-label"><Icon name={icon} />{label}</span>
      <div className="metric-value tabular-nums">{count.toLocaleString("en-PH")}</div><small>{detail}</small>
    </div>)}
  </section>;
}

export function Register({ records, overview, category, onSelect, onAll }) {
  const [search, setSearch] = useState("");
  const [status, setStatus] = useState("all");
  const [page, setPage] = useState(0);
  const filtered = useMemo(() => {
    const query = search.trim().toLowerCase();
    return records.filter(r => (status === "all" || r.status === status)
      && [r.trackingNumber, r.location, r.narrative, category(r)].join(" ").toLowerCase().includes(query));
  }, [records, category, search, status]);
  const pageSize = overview ? 6 : 50;
  const lastPage = Math.max(0, Math.ceil(filtered.length / pageSize) - 1);
  const current = Math.min(page, lastPage);
  const start = current * pageSize;
  const rows = filtered.slice(start, start + pageSize);
  return <section className="panel">
    <div className="panel-heading"><div><h2>{overview ? "Recent incidents" : "All incidents"}</h2>
      <p>{overview ? "The latest records at your desk." : "Records available to your officer account."}</p></div>
      {overview && <Button kind="quiet" onClick={onAll}>View all</Button>}
    </div>
    <div className="filters">
      <label className="search"><Icon name="search" /><input id="record-search" type="search" aria-label="Search incidents"
        placeholder="Search records…" value={search} onChange={e => { setSearch(e.target.value); setPage(0); }} /></label>
      <select aria-label="Filter by status" value={status} onChange={e => { setStatus(e.target.value); setPage(0); }}>
        <option value="all">All statuses</option>
        {["Pending", "Ongoing", "Resolved", "Dismissed"].map(value => <option key={value}>{value}</option>)}
      </select>
    </div>
    {rows.length > 0 ? <>
      <div className="table-wrap"><table><thead><tr><th scope="col">Incident</th><th scope="col" className="location-cell">Location</th><th scope="col">Status</th></tr></thead>
        <tbody>{rows.map(r => <tr key={r.recordId}>
          <td><button className="incident-link" onClick={() => onSelect(r)}>{category(r)}</button><span className="tracking">{r.trackingNumber} · {when(r.incidentDate)}</span></td>
          <td className="location-cell">{r.location}</td><td><Badge status={r.status} /></td>
        </tr>)}</tbody></table></div>
      <div className="table-foot flex-wrap gap-2">
        <span>Showing {start + 1}–{start + rows.length} of {filtered.length} incidents</span>
        {!overview && lastPage > 0 ? <div className="flex flex-wrap gap-2">
          <Button kind="quiet" disabled={current === 0} onClick={() => setPage(current - 1)}>Previous page</Button>
          <Button kind="quiet" disabled={current === lastPage} onClick={() => setPage(current + 1)}>Next page</Button>
        </div> : <span>Latest first</span>}
      </div>
    </> : <div className="empty"><h3>{records.length ? "No matching incidents" : "Your register is ready"}</h3>
      {records.length ? "Try another search or choose all statuses." : "Use New incident to record the first account."}</div>}
  </section>;
}

export function QueueSummary({ records, runs, sync }) {
  return <section className="panel queue-summary">
    <h2 className="section-title">Before you close the desk</h2>
    <div className="queue-line"><span>Pending incidents</span><strong>{records.filter(r => r.status === "Pending").length} to review</strong></div>
    <div className="queue-line"><span>Assistant drafts</span><strong>{runs.filter(r => r.status === "needs_review").length} awaiting your review</strong></div>
    <div className="queue-line"><span>Cloud outbox</span><strong>{sync.enabled ? sync.pendingChanges + " waiting to sync" : "Local storage active"}</strong></div>
  </section>;
}

export function Intake({ fields, setFields, categories, model, generate, file, busy, message, filing }) {
  function field(name) {
    function update(e) {
      const value = e.target.value;
      setFields(previous => ({ ...previous, [name]: value }));
    }
    return name === "date"
      ? { value: fields[name], onInput: update, onChange: update }
      : { value: fields[name], onChange: update };
  }
  return <section className="panel intake-form">
    <h2>Start with what was reported</h2><p>Use the original account. Keep uncertain details attributed to the person reporting them.</p>
    <div className="form-field"><label htmlFor="intake-notes">Initial account</label>
      <textarea id="intake-notes" rows={7} maxLength={6000} placeholder="What happened, where, when, and who reported it?" {...field("notes")} />
      <small>Up to 6,000 characters. Include only information needed for this record.</small>
    </div>
    <div className="button-row"><Button icon="spark" kind="primary" onClick={generate} disabled={busy || filing}>Prepare intake draft</Button>
      <span className="tracking">{usesAi(model) ? "AI-assisted · review required" : "Local extraction · no model connected"}</span>
    </div>
    <form className="manual-fields" onSubmit={file}>
      <h3>Review and file the incident</h3><p>You can enter these fields directly or use an accepted draft. Filing creates a Pending record.</p>
      <div className="form-grid">
        <div className="form-field"><label htmlFor="incident-category">Incident category</label><select id="incident-category" required {...field("category")}>
          <option value="">Choose a category</option>{categories.map(c => <option key={c.categoryId} value={c.categoryId}>{c.name}</option>)}</select></div>
        <div className="form-field"><label htmlFor="incident-date">Incident date and time</label><input id="incident-date" type="datetime-local" required {...field("date")} /><small>Philippine time (UTC+8)</small></div>
      </div>
      <div className="form-field"><label htmlFor="incident-location">Exact location</label><input id="incident-location" required maxLength={255} placeholder="Street, purok or a verified landmark" {...field("location")} /></div>
      <div className="form-field"><label htmlFor="incident-narrative">Verified narrative</label><textarea id="incident-narrative" rows={6} required maxLength={12000} {...field("narrative")} /></div>
      <label className="confirmation"><input type="checkbox" required checked={fields.verified}
        onChange={e => setFields(previous => ({ ...previous, verified: e.target.checked }))} /> I have checked this account and the incident details.</label>
      {message && <p className="error" role="alert">{message}</p>}
      <Button type="submit" kind="primary" icon="plus" disabled={filing || busy}>{filing ? "Filing incident…" : "File incident"}</Button>
    </form>
  </section>;
}

export function History({ runs, onRun, refresh, refreshing, agent, exportRuns }) {
  return <section className="panel">
    <div className="panel-heading"><div><h2>Recent runs</h2><p>Your last 50 drafts and review decisions.</p></div>
      <Button kind="quiet" onClick={refresh} disabled={refreshing}>Refresh</Button></div>
    <div className="export-bar">
      <span><strong>Export run log</strong><small>Each run's steps, retrieved records, draft and {agent.promptLog ? "prompt log" : "results (prompt logging is off)"}. Contains confidential details.</small></span>
      <div className="button-row">
        <Button kind="quiet" icon="file" onClick={() => exportRuns({ format: "markdown" })} disabled={!runs.length}>Markdown</Button>
        <Button kind="quiet" icon="file" onClick={() => exportRuns({ format: "jsonl" })} disabled={!runs.length}>JSON Lines</Button>
        {agent.canExportAll && <Button kind="quiet" icon="shield" onClick={() => exportRuns({ format: "markdown", scope: "all" })}>All officers</Button>}
      </div>
    </div>
    {runs.length > 0 ? <div className="table-wrap"><table className="history-table">
      <thead><tr><th scope="col">Draft</th><th scope="col">Status</th><th scope="col">Created</th></tr></thead>
      <tbody>{runs.map(run => <tr key={run.id}>
        <td><button className="incident-link" onClick={() => onRun(run)}>{run.result?.title || (run.workflow === "intake_draft" ? "Intake draft" : "Incident brief")}</button>
          <span className="tracking">{usesAi(run.mode) ? "AI generated" : "Local extraction"} · {run.steps.length} steps{run.attempts > 1 ? " · repaired" : ""}</span></td>
        <td><Badge status={run.status} /></td><td className="tracking">{when(run.createdAt, { hour: "2-digit", minute: "2-digit" })}</td>
      </tr>)}</tbody></table></div> : <div className="empty"><h3>Your first draft starts at the desk</h3>
        Summarize a record or prepare an intake. Its sources and your review decision will appear here.</div>}
  </section>;
}

export function Connections({ sync, agent, refresh, refreshing }) {
  return <section className="panel settings-body">
    <div className="connection-row"><Icon name="spark" /><div>
      <h3>{agent.mode === "codex" ? "Local Codex is configured" : agent.mode === "openai" ? "OpenAI is configured" : "Local assistance is active"}</h3>
      <p>{agent.mode === "codex" ? "Drafts use the ChatGPT sign-in of the laptop account running the server."
        : agent.mode === "openai" ? "Drafts are prepared with " + agent.model + "." : "Set up local Codex or an OpenAI API key on the server to generate drafts."}</p>
      {usesAi(agent.mode) && <p>OpenAI receives the selected incident details or intake notes and category names.</p>}
      <p>Every draft requires officer review. Draft requests have a {agent.timeoutSeconds}-second timeout.</p>
    </div></div>
    <div className="connection-row"><Icon name="sync" /><div>
      <h3>{sync.enabled ? "Supabase synchronization" : "SQLite local database"}</h3>
      {sync.enabled ? <>
        <p>Cloud connection: {sync.cloudOnline ? "online" : "offline"}. {sync.pendingChanges} changes are waiting to sync. {sync.failedChanges} changes need administrator attention.</p>
        <p>Last successful sync: {when(sync.lastSuccessAt, { hour: "2-digit", minute: "2-digit" })}.</p>
      </> : <p>Records are stored on this server. Cloud synchronization is disabled.</p>}
      <Button onClick={refresh} disabled={refreshing}>Refresh connections</Button>
    </div></div>
    <div className="connection-row"><Icon name="shield" /><div><h3>Personal run history</h3>
      <p>Your account can view its drafts, sources, tool activity and review decisions.</p><a href="/dashboard.html">Open the administrator dashboard</a>
    </div></div>
  </section>;
}

function AssistantHeading({ icon, title, detail, close, closeLabel }) {
  return <div className="assistant-top"><span className="assistant-symbol"><Icon name={icon} /></span>
    <div><h2>{title}</h2><small>{detail}</small></div>
    {close && <button type="button" className="icon-button ml-auto" onClick={close} aria-label={closeLabel}><Icon name="close" /></button>}
  </div>;
}

const phases = { plan: "Plan", read: "Read", retrieve: "Retrieve", generate: "Generate", validate: "Validate", step: "Step" };

function seconds(ms) {
  return ms == null ? "" : ms < 1000 ? ms + " ms" : (ms / 1000).toFixed(1) + " s";
}

export function Timeline({ steps, live = false }) {
  if (!steps.length && !live) return <p className="assistant-note">No steps were recorded for this run.</p>;
  return <ol className={"timeline" + (live ? " live" : "")} aria-live={live ? "polite" : undefined}>
    {steps.map((step, i) => {
      const label = phases[step.phase] || phases.step;
      return <li key={i} className={"timeline-step phase-" + (step.phase || "step") + (step.outcome && step.outcome !== "ok" ? " outcome-" + step.outcome : "")}>
        <div className="timeline-head"><span className="timeline-phase">{label}</span>
          <strong>{step.tool.replaceAll("_", " ")}</strong>
          {step.durationMs != null && <span className="timeline-time tabular-nums">{seconds(step.durationMs)}</span>}</div>
        <p>{step.detail}</p>
        {step.hits?.length > 0 && <ul className="timeline-hits">{step.hits.map(hit => <li key={hit.recordId}>
          <span className="hit-head"><strong>{hit.trackingNumber}</strong><span>{hit.category} · {hit.status}</span>
            <span className="hit-score tabular-nums" title="BM25 relevance score">{hit.score.toFixed(2)}</span></span>
          <span className="hit-excerpt">{hit.excerpt}</span></li>)}</ul>}
      </li>;
    })}
    {live && <li className="timeline-step pending"><div className="timeline-head"><span className="timeline-phase">Working</span>
      <strong>{steps.length ? "Next step" : "Starting the run"}</strong></div><div className="loading-bar" /></li>}
  </ol>;
}

export function Assistant({ model, selected, run, running, records, category, reviewing, actions, liveSteps = [] }) {
  if (running) return <>
    <AssistantHeading icon="spark" title="Preparing your draft" detail={usesAi(model) ? "AI assistance · live process" : "Local extraction · live process"} />
    <div className="loading-state" role="status"><Timeline steps={liveSteps} live />
      <Button onClick={actions.cancel}>Cancel request</Button></div>
  </>;
  if (run) return <Draft run={run} records={records} reviewing={reviewing} actions={actions} />;
  if (selected) return <>
    <AssistantHeading icon="file" title="Incident detail" detail={selected.trackingNumber} close={actions.close} closeLabel="Close incident detail" />
    <div className="detail-title"><h3>{category(selected)}</h3><Badge status={selected.status} /></div>
    <div className="detail-meta">{selected.location}<br />{when(selected.incidentDate, { year: "numeric", hour: "2-digit", minute: "2-digit" })} · Philippine time</div>
    <div className="narrative">{selected.narrative}</div>
    <div className="result-block"><Button kind="primary" className="full-width" icon="spark" onClick={actions.summarize}>Prepare incident brief</Button>
      <Button className="full-width" icon="chat" onClick={() => actions.chat(selected)}>Ask about this incident</Button>
      <div className="assistant-note">{usesAi(model) ? "The selected record will be shared with the AI provider. Review the draft before accepting."
        : "Local assistance extracts this narrative and provides a verification checklist."}</div></div>
  </>;
  return <>
    <AssistantHeading icon="spark" title="Desk assistant" detail={model === "codex" ? "Local Codex" : usesAi(model) ? "AI connected" : "Local assistance"} />
    <h3>Prepare a brief or intake</h3><p>Review the source, draft, and details to verify in one place.</p>
    <button className="workflow-option" onClick={actions.pick}><Icon name="file" /><span>Summarize an incident<small>Start with a record from your register</small></span><Icon name="chevron" /></button>
    <button className="workflow-option" onClick={actions.intake}><Icon name="spark" /><span>Prepare an intake<small>Shape initial notes into a clear account</small></span><Icon name="chevron" /></button>
    <button className="workflow-option" onClick={() => actions.chat(null)}><Icon name="chat" /><span>Ask the assistant<small>Chat about your records with cited answers</small></span><Icon name="chevron" /></button>
    <div className="assistant-note">{usesAi(model) ? "Verify each detail before accepting an AI draft." : "Local mode extracts supplied text."}</div>
  </>;
}

function Draft({ run, records, reviewing, actions }) {
  const intake = run.workflow === "intake_draft";
  const result = run.result;
  const source = records.find(record => record.recordId === run.recordId);
  return <>
    <AssistantHeading icon="spark" title={intake ? "Intake draft" : "Incident brief"} detail={when(run.createdAt, { hour: "2-digit", minute: "2-digit" })}
      close={actions.close} closeLabel="Close draft" />
    <Badge status={run.status} />
    <div className="run-mode">{usesAi(run.mode) ? "AI-generated draft · verify against the source." : "Local extraction from supplied text."}</div>
    {run.error && <><p className="error" role="alert">{run.error}</p><Button onClick={actions.retry}>Retry draft</Button></>}
    {result && <>
      <h3>{result.title}</h3><p className="narrative">{result.summary}</p>
      {result.sourceRecordIds.map(id => <Button key={id} className="source-link" kind="quiet" icon="file" disabled={!source} onClick={() => actions.select(source)}>Source incident #{id}</Button>)}
      {intake && <details className="record-source"><summary>Compare with original intake notes</summary>
        <p className="narrative">{run.sourceNotes ?? "Original notes were not stored for this older run."}</p></details>}
      {run.recordId != null && <details className="record-source"><summary>Compare with original narrative</summary>
        <p className="narrative">{source?.narrative || "The source is no longer available in your register."}</p></details>}
      <div className="result-block">
        {result.suggestedCategory && <><h4>Suggested category</h4><p className="narrative">{result.suggestedCategory}</p></>}
        <h4>Details to verify</h4>
        {result.missingInformation.length ? <ul>{result.missingInformation.map((line, i) => <li key={i}>{line}</li>)}</ul>
          : <p className="narrative">Review the draft for completeness.</p>}
        <h4>Next steps</h4><ul>{result.nextSteps.map((line, i) => <li key={i}>{line}</li>)}</ul>
        {run.status === "needs_review" ? <>
          <div className="button-row"><Button kind="primary" icon="check" onClick={() => actions.review("accepted")} disabled={reviewing}>{intake ? "Accept and use draft" : "Accept brief"}</Button>
            <Button onClick={() => actions.review("rejected")} disabled={reviewing}>Reject draft</Button></div>
          <div className="assistant-note">{intake ? "Accepting places the draft into the filing form for your final check." : "Accepting records your review decision."}</div>
        </> : <>
          {run.status === "accepted" && intake && <Button icon="file" onClick={() => actions.restore(run)}>Use in filing form</Button>}
          {run.reviewedAt && <p className="assistant-note">Reviewed {when(run.reviewedAt, { hour: "2-digit", minute: "2-digit" })}.</p>}
        </>}
      </div>
    </>}
    <details key={run.id} className="trace" open={run.status === "failed" || undefined}>
      <summary>Agent process · {run.steps.length} steps{run.attempts > 1 ? " · repaired after validation" : ""}
        {run.completedAt && " · " + seconds(new Date(run.completedAt) - new Date(run.createdAt))}</summary>
      <Timeline steps={run.steps} />
      <div className="button-row trace-export">
        <Button kind="quiet" icon="file" onClick={() => actions.exportRun("markdown")}>Download log</Button>
        <Button kind="quiet" onClick={() => actions.exportRun("json")}>JSON</Button>
        {!run.hasPromptLog && <span className="tracking">No prompt log stored for this run.</span>}
      </div>
    </details>
  </>;
}
