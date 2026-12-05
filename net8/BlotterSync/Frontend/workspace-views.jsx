import React, { useEffect, useMemo, useRef, useState } from "react";
import { Icon } from "./icons";
import { usesAi, when } from "./api";

export const statuses = ["Pending", "Ongoing", "Resolved", "Dismissed"];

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
  const state = !sync ? " checking" : sync.enabled && !sync.cloudOnline ? " offline" : "";
  return <span className={"connection" + state} role="status">
    {!sync ? "Checking connection" : !sync.enabled ? "Local database" : sync.cloudOnline ? "Cloud connected" : "Working locally"}
  </span>;
}

// Totals. With onFilter each figure opens the register filtered to it.
export function Metrics({ records, onFilter }) {
  const counts = [
    ["folder", "Total incidents", records.length, "Within your record access", "all"],
    ["clock", "Awaiting attention", records.filter(r => r.status === "Pending").length, "Pending incidents", "Pending"],
    ["sync", "In progress", records.filter(r => r.status === "Ongoing").length, "Ongoing incidents", "Ongoing"],
    ["check", "Resolved", records.filter(r => r.status === "Resolved").length, "Recorded resolutions", "Resolved"],
  ];
  return <section className="metrics" aria-label="Incident totals">
    {counts.map(([icon, label, count, detail, status]) => {
      const body = <>
        <span className="metric-label"><Icon name={icon} />{label}</span>
        <span className="metric-value">{count.toLocaleString("en-PH")}</span>
        <small>{detail}</small>
      </>;
      return onFilter
        ? <button type="button" className="metric" key={label} onClick={() => onFilter(status)}
          aria-label={label + ": " + count + ". Open in the register"}>{body}</button>
        : <div className="metric" key={label}>{body}</div>;
    })}
  </section>;
}

export function Register({ records, overview, category, onSelect, onAll, selectedId, initialStatus = "all", onNew }) {
  const [search, setSearch] = useState("");
  const [status, setStatus] = useState(initialStatus);
  const [page, setPage] = useState(0);
  useEffect(() => { setStatus(initialStatus); setPage(0); }, [initialStatus]);
  const tally = useMemo(() => Object.fromEntries(statuses.map(value => [value, records.filter(r => r.status === value).length])), [records]);
  const filtered = useMemo(() => {
    const query = search.trim().toLowerCase();
    return records.filter(r => (status === "all" || r.status === status)
      && [r.trackingNumber, r.location, r.narrative, category(r)].join(" ").toLowerCase().includes(query));
  }, [records, category, search, status]);
  const pageSize = overview ? 6 : 25;
  const lastPage = Math.max(0, Math.ceil(filtered.length / pageSize) - 1);
  const current = Math.min(page, lastPage);
  const start = current * pageSize;
  const rows = filtered.slice(start, start + pageSize);
  function choose(value) {
    setStatus(value);
    setPage(0);
  }
  return <section className="panel">
    <div className="panel-heading"><div><h2>{overview ? "Recent incidents" : "All incidents"}</h2>
      <p>{overview ? "The latest records at your desk." : "Select a record to see its details and draft a brief."}</p></div>
      {overview && <Button kind="quiet" onClick={onAll}>View all<Icon name="arrow" /></Button>}
    </div>
    <div className="filters">
      <label className="search"><Icon name="search" /><input id="record-search" type="search" aria-label="Search incidents"
        placeholder="Search tracking no., place or words…" value={search} onChange={e => { setSearch(e.target.value); setPage(0); }} /></label>
      {overview && <select aria-label="Filter by status" value={status} onChange={e => choose(e.target.value)}>
        <option value="all">All statuses</option>
        {statuses.map(value => <option key={value}>{value}</option>)}
      </select>}
    </div>
    {!overview && <div className="chips" role="group" aria-label="Filter by status">
      <button type="button" className="chip" aria-pressed={status === "all"} onClick={() => choose("all")}>All <span className="count">{records.length}</span></button>
      {statuses.map(value => <button key={value} type="button" className="chip" aria-pressed={status === value} onClick={() => choose(value)}>
        {value} <span className="count">{tally[value]}</span></button>)}
    </div>}
    {rows.length > 0 ? <>
      <div className="table-wrap"><table><thead><tr><th scope="col">Incident</th><th scope="col" className="location-cell">Location</th><th scope="col">Status</th></tr></thead>
        <tbody>{rows.map(r => <tr key={r.recordId} className={"selectable" + (r.recordId === selectedId ? " selected" : "")}
          onClick={event => { if (!event.target.closest("button")) onSelect(r); }}>
          <td><button type="button" className="incident-link" aria-pressed={r.recordId === selectedId} onClick={() => onSelect(r)}>{category(r)}</button>
            <span className="tracking">{r.trackingNumber} · {when(r.incidentDate)}</span></td>
          <td className="location-cell">{r.location}</td><td><Badge status={r.status} /></td>
        </tr>)}</tbody></table></div>
      <div className="table-foot">
        <span>Showing {start + 1}–{start + rows.length} of {filtered.length} incidents</span>
        {!overview && lastPage > 0 ? <div className="button-row">
          <Button kind="quiet" disabled={current === 0} onClick={() => setPage(current - 1)}>Previous page</Button>
          <Button kind="quiet" disabled={current === lastPage} onClick={() => setPage(current + 1)}>Next page</Button>
        </div> : <span>Latest first</span>}
      </div>
    </> : <div className="empty"><h3>{records.length ? "No matching incidents" : "Your register is ready"}</h3>
      {records.length ? <>Try other words or another status.<br />
        <Button onClick={() => { setSearch(""); choose("all"); }}>Clear search and filters</Button></>
        : <>File the first account to start the register.<br />{onNew && <Button kind="primary" icon="plus" onClick={onNew}>New incident</Button>}</>}</div>}
  </section>;
}

// The overview's to-do list: each line opens the view that clears it.
export function QueueSummary({ records, runs, sync, go }) {
  const pending = records.filter(r => r.status === "Pending").length;
  const drafts = runs.filter(r => r.status === "needs_review").length;
  return <section className="panel queue-summary">
    <h2 className="section-title">Before you close the desk</h2>
    <button type="button" className="queue-line" onClick={() => go("incidents", "Pending")}><span>Pending incidents</span>
      <strong>{pending} to review<Icon name="chevron" /></strong></button>
    <button type="button" className="queue-line" onClick={() => go("history")}><span>Assistant drafts</span>
      <strong>{drafts} awaiting your review<Icon name="chevron" /></strong></button>
    <button type="button" className="queue-line" onClick={() => go("settings")}><span>Cloud outbox</span>
      <strong>{sync.enabled ? sync.pendingChanges + " waiting to sync" : "Local storage active"}<Icon name="chevron" /></strong></button>
  </section>;
}

function manilaNow() {
  const parts = Object.fromEntries(new Intl.DateTimeFormat("en-CA", {
    timeZone: "Asia/Manila", year: "numeric", month: "2-digit", day: "2-digit", hour: "2-digit", minute: "2-digit", hourCycle: "h23",
  }).formatToParts(new Date()).map(part => [part.type, part.value]));
  return `${parts.year}-${parts.month}-${parts.day}T${parts.hour}:${parts.minute}`;
}

export function Intake({ fields, setFields, categories, model, generate, file, busy, message, filing, drafted }) {
  function field(name) {
    function update(e) {
      const value = e.target.value;
      setFields(previous => ({ ...previous, [name]: value }));
    }
    return name === "date"
      ? { value: fields[name], onInput: update, onChange: update }
      : { value: fields[name], onChange: update };
  }
  const ready = fields.category && fields.date && fields.location.trim() && fields.narrative.trim();
  return <section className="panel intake-form">
    <div className="intake-step">
      <div className="step-head"><span className={"step-number" + (drafted ? " done" : "")}>{drafted ? <Icon name="check" /> : 1}</span>
        <div><h2>Start with what was reported</h2><p>Use the original account. Keep uncertain details attributed to the person reporting them.</p></div></div>
      <div className="step-body">
        <div className="form-field"><label htmlFor="intake-notes">Initial account</label>
          <textarea id="intake-notes" rows={7} maxLength={6000} placeholder="What happened, where, when, and who reported it?" {...field("notes")} />
          <small>Include only what this record needs. <span className="char-count">{fields.notes.length.toLocaleString("en-PH")} / 6,000</span></small>
        </div>
        <div className="step-actions"><Button icon="spark" kind={drafted ? "secondary" : "primary"} onClick={generate} disabled={busy || filing}>
          {drafted ? "Prepare a new draft" : "Prepare intake draft"}</Button>
          <p className="hint">{usesAi(model) ? "AI-assisted. You review the draft before it fills the form." : "Local extraction, no model connected. You review the draft first."}</p>
        </div>
      </div>
    </div>
    <form className="intake-step manual-fields" onSubmit={file}>
      <div className="step-head"><span className="step-number">2</span>
        <div><h3>Review and file the incident</h3><p>Accept a draft to fill these fields, or type them yourself. Filing creates a Pending record.</p></div></div>
      <div className="step-body">
        <div className="form-grid">
          <div className="form-field"><label htmlFor="incident-category">Incident category</label><select id="incident-category" required {...field("category")}>
            <option value="">Choose a category</option>{categories.map(c => <option key={c.categoryId} value={c.categoryId}>{c.name}</option>)}</select></div>
          <div className="form-field"><label htmlFor="incident-date">Incident date and time</label>
            <div className="field-row"><input id="incident-date" type="datetime-local" required {...field("date")} aria-describedby="incident-date-hint" />
              <Button onClick={() => setFields(previous => ({ ...previous, date: manilaNow() }))}>Now</Button></div>
            <small id="incident-date-hint">Philippine time (UTC+8)</small></div>
        </div>
        <div className="form-field"><label htmlFor="incident-location">Exact location</label><input id="incident-location" required maxLength={255} placeholder="Street, purok or a verified landmark" {...field("location")} /></div>
        <div className="form-field"><label htmlFor="incident-narrative">Verified narrative</label><textarea id="incident-narrative" rows={6} required maxLength={12000} {...field("narrative")} /></div>
        <label className="confirmation"><input type="checkbox" required checked={fields.verified}
          onChange={e => setFields(previous => ({ ...previous, verified: e.target.checked }))} /> I have checked this account and the incident details.</label>
        {message && <p className="error" role="alert">{message}</p>}
        <div className="step-actions"><Button type="submit" kind="primary" icon="plus" disabled={filing || busy}>{filing ? "Filing incident…" : "File incident"}</Button>
          {!ready && <p className="hint">Category, date, location and narrative are required.</p>}</div>
      </div>
    </form>
  </section>;
}

export function History({ runs, onRun, refresh, refreshing, agent, exportRuns, activeId, onStart }) {
  return <section className="panel">
    <div className="panel-heading"><div><h2>Recent runs</h2><p>Your last 50 drafts and review decisions. Select one to reopen it.</p></div>
      <Button kind="quiet" icon="sync" onClick={refresh} disabled={refreshing}>{refreshing ? "Refreshing…" : "Refresh"}</Button></div>
    <div className="export-bar">
      <span><strong>Export run log</strong><small>Steps, retrieved records, drafts and {agent.promptLog ? "prompt log" : "results (prompt logging is off)"}. Contains confidential details.</small></span>
      <div className="button-row">
        <Button icon="download" onClick={() => exportRuns({ format: "markdown" })} disabled={!runs.length}>Markdown</Button>
        <Button icon="download" onClick={() => exportRuns({ format: "jsonl" })} disabled={!runs.length}>JSON Lines</Button>
        {agent.canExportAll && <Button icon="shield" onClick={() => exportRuns({ format: "markdown", scope: "all" })}>All officers</Button>}
      </div>
    </div>
    {runs.length > 0 ? <div className="table-wrap"><table className="history-table">
      <thead><tr><th scope="col">Draft</th><th scope="col">Status</th><th scope="col">Created</th></tr></thead>
      <tbody>{runs.map(run => <tr key={run.id} className={"selectable" + (run.id === activeId ? " selected" : "")}
        onClick={event => { if (!event.target.closest("button")) onRun(run); }}>
        <td><button type="button" className="incident-link" onClick={() => onRun(run)}>{run.result?.title || (run.workflow === "intake_draft" ? "Intake draft" : "Incident brief")}</button>
          <span className="tracking">{usesAi(run.mode) ? "AI generated" : "Local extraction"} · {run.steps.length} steps{run.attempts > 1 ? " · repaired" : ""}</span></td>
        <td><Badge status={run.status} /></td><td className="tracking">{when(run.createdAt, { hour: "2-digit", minute: "2-digit" })}</td>
      </tr>)}</tbody></table></div> : <div className="empty"><h3>Your first draft starts at the desk</h3>
        Summarize a record or prepare an intake. Its sources and your review decision will appear here.<br />
        {onStart && <Button kind="primary" icon="spark" onClick={onStart}>Prepare an intake</Button>}</div>}
  </section>;
}

// One model choice for drafts and chat. An empty value is the server's default model.
export function ModelPicker({ agent, value, onChange, disabled, id = "model-select", compact = false }) {
  const options = agent.models || [];
  if (options.length < 2) return null;
  return <span className={"model-picker" + (compact ? " compact" : "")}>
    <label htmlFor={id} className={compact ? "sr-only" : undefined}>Model</label>
    <select id={id} value={value} disabled={disabled} onChange={e => onChange(e.target.value)}
      title={options.find(o => (o.id || "") === value)?.description || "Model used for drafts and chat"}>
      {options.map(o => <option key={o.id || "default"} value={o.id || ""}>{o.label}</option>)}
    </select>
  </span>;
}

// Connects the officer's own ChatGPT account with OpenAI's device-code sign-in. The server keeps the tokens.
function ChatGptConnect({ call, status, onChange }) {
  const [code, setCode] = useState(status?.pending || null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [copied, setCopied] = useState(false);
  useEffect(() => {
    if (!code) return;
    let stopped = false, timer;
    const poll = async () => {
      try {
        const next = await call("/api/agent/chatgpt/device/poll", { method: "POST" });
        if (stopped) return;
        if (next.connected) { setCode(null); onChange("ChatGPT connected."); return; }
        timer = setTimeout(poll, (next.pending?.interval || code.interval || 5) * 1000);
      } catch (failure) {
        if (!stopped) { setCode(null); setError(failure.message); }
      }
    };
    timer = setTimeout(poll, (code.interval || 5) * 1000);
    return () => { stopped = true; clearTimeout(timer); };
  }, [code, call, onChange]);

  async function start() {
    setBusy(true); setError("");
    try { setCode(await call("/api/agent/chatgpt/device", { method: "POST" })); }
    catch (failure) { setError(failure.message); }
    finally { setBusy(false); }
  }
  async function disconnect() {
    setBusy(true); setError("");
    try { await call("/api/agent/chatgpt", { method: "DELETE" }); onChange("ChatGPT disconnected."); }
    catch (failure) { setError(failure.message); }
    finally { setBusy(false); }
  }
  async function copy() {
    try { await navigator.clipboard.writeText(code.userCode); setCopied(true); setTimeout(() => setCopied(false), 2000); }
    catch { /* clipboard unavailable: the code stays visible to type */ }
  }

  return <div className="connection-row"><Icon name="chat" /><div>
    <h3>{status.connected ? "Your ChatGPT account is connected" : "Use your own ChatGPT account"}</h3>
    {status.connected ? <>
      <p>Drafts and chat use {status.email || "your ChatGPT account"}{status.plan ? " (" + status.plan[0].toUpperCase() + status.plan.slice(1) + " plan)" : ""} and count against that account's ChatGPT usage limits, not the server's.</p>
      <Button icon="close" onClick={disconnect} disabled={busy}>{busy ? "Disconnecting…" : "Disconnect ChatGPT"}</Button>
    </> : code ? <>
      <p>Open the OpenAI sign-in page, sign in to ChatGPT and enter this code. It expires in 15 minutes.</p>
      <div className="device-code" aria-label="One-time code"><span translate="no">{code.userCode}</span>
        <Button icon="file" onClick={copy}>{copied ? "Copied" : "Copy code"}</Button></div>
      <p><a href={code.verificationUrl} target="_blank" rel="noopener noreferrer">Open OpenAI sign-in <Icon name="external" /></a></p>
      <p className="hint" role="status">Waiting for you to approve the sign-in… If OpenAI asks, turn on device code sign-in for Codex in ChatGPT's security settings first.</p>
      <Button onClick={() => setCode(null)}>Cancel</Button>
    </> : <>
      <p>Sign in with ChatGPT so the assistant runs on your own ChatGPT plan, including the free plan's Codex allowance. BlotterSync stores the sign-in encrypted on this server and never shows it to anyone.</p>
      <Button kind="primary" icon="spark" onClick={start} disabled={busy}>{busy ? "Requesting a code…" : "Connect ChatGPT"}</Button>
    </>}
    {error && <p className="error" role="alert">{error}</p>}
  </div></div>;
}

function ChatActionSettings({ call }) {
  const [mode, setMode] = useState("");
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState("");
  useEffect(() => {
    const controller = new AbortController();
    call("/api/agent/action-mode", { signal: controller.signal }).then(setting => setMode(setting.mode))
      .catch(failure => { if (failure.name !== "AbortError") setError(failure.message); });
    return () => controller.abort();
  }, [call]);

  async function changeMode(event) {
    const next = event.target.value;
    setSaving(true);
    setError("");
    try {
      const setting = await call("/api/agent/action-mode", { method: "PUT", data: { mode: next } });
      setMode(setting.mode);
    } catch (failure) {
      setError(failure.message);
    } finally {
      setSaving(false);
    }
  }

  return <div className="connection-row"><Icon name="shield" /><div>
    <h3>Desk Chat actions</h3>
    <div className="form-field">
      <label htmlFor="desk-chat-action-mode">Action mode</label>
      <select id="desk-chat-action-mode" value={mode} disabled={saving || !mode} onChange={changeMode}>
        {!mode && <option value="">Loading…</option>}
        <option value="manual">Manual review</option>
        <option value="full">Full access</option>
      </select>
    </div>
    <p>Manual review asks you to approve each report before filing. Full access lets Desk Chat file when you ask it to.</p>
    {error && <p className="error" role="alert">{error}</p>}
  </div></div>;
}

export function Connections({ sync, agent, refresh, refreshing, model, setModel, call, onChatGpt }) {
  return <section className="panel settings-body">
    {call && agent.chatgpt?.available && <ChatGptConnect call={call} status={agent.chatgpt} onChange={onChatGpt} />}
    <div className="connection-row"><Icon name="spark" /><div>
      <h3>{agent.mode === "chatgpt" ? "Assistant runs on your ChatGPT account" : agent.mode === "codex" ? "Local Codex is configured" : agent.mode === "openai" ? "OpenAI is configured" : "Local assistance is active"}</h3>
      <p>{agent.mode === "chatgpt" ? "Pick any model your ChatGPT plan offers. Disconnect to go back to the server's assistant."
        : agent.mode === "codex" ? "Drafts use the ChatGPT sign-in of the laptop account running the server."
        : agent.mode === "openai" ? "Drafts are prepared with " + agent.model + "." : "Connect ChatGPT above, or set up local Codex or an OpenAI API key on the server, to generate drafts."}</p>
      {usesAi(agent.mode) && <p>OpenAI receives the selected incident details or intake notes and category names.</p>}
      {setModel && <ModelPicker agent={agent} value={model} onChange={setModel} id="settings-model" />}
      <p>Intake assistant drafts require officer review. Draft requests have a {agent.timeoutSeconds}-second timeout.</p>
    </div></div>
    {call && <ChatActionSettings call={call} />}
    <div className="connection-row"><Icon name="sync" /><div>
      <h3>{sync.enabled ? "Supabase synchronization" : "SQLite local database"}</h3>
      {sync.enabled ? <>
        <ul className="status-list" aria-label="Synchronization status">
          <li><strong>{sync.cloudOnline ? "Online" : "Offline"}</strong>Cloud connection</li>
          <li><strong>{sync.pendingChanges}</strong>Waiting to sync</li>
          <li><strong>{sync.failedChanges}</strong>Need an administrator</li>
        </ul>
        <p>Last successful sync: {when(sync.lastSuccessAt, { hour: "2-digit", minute: "2-digit" })}.</p>
      </> : <p>Records are stored on this server. Cloud synchronization is disabled.</p>}
      <Button icon="sync" onClick={refresh} disabled={refreshing}>{refreshing ? "Refreshing…" : "Refresh connections"}</Button>
    </div></div>
    <div className="connection-row"><Icon name="shield" /><div><h3>Personal run history</h3>
      <p>Your account can view its drafts, sources, tool activity and review decisions.</p><a href="#records">Open the digital blotter</a>
    </div></div>
  </section>;
}

function AssistantHeading({ icon, title, detail, close, closeLabel, headingRef }) {
  return <div className="assistant-top"><span className="assistant-symbol"><Icon name={icon} /></span>
    <div><h2 ref={headingRef} tabIndex={headingRef ? -1 : undefined}>{title}</h2><small>{detail}</small></div>
    {close && <button type="button" className="icon-button ml-auto" onClick={close} aria-label={closeLabel}><Icon name="close" /></button>}
  </div>;
}

const phases = { plan: "Plan", think: "Decide", read: "Read", retrieve: "Retrieve", generate: "Generate", validate: "Validate", action: "Action", step: "Step" };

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
            {hit.score > 0 && <span className="hit-score tabular-nums" title="BM25 relevance score">{hit.score.toFixed(2)}</span>}</span>
          <span className="hit-excerpt">{hit.excerpt}</span></li>)}</ul>}
      </li>;
    })}
    {live && <li className="timeline-step pending"><div className="timeline-head"><span className="timeline-phase">Working</span>
      <strong>{steps.length ? "Next step" : "Starting the run"}</strong></div><div className="loading-bar" /></li>}
  </ol>;
}

const idle = {
  overview: ["Prepare a brief or intake", "Every draft shows its source and the details to verify before you accept it."],
  incidents: ["Select an incident", "Its details open here, with a brief you can prepare and check against the record."],
  intake: ["Your draft appears here", "Prepare a draft from the initial account. Check it against your notes, then accept it to fill the filing form."],
  history: ["Reopen a draft", "Select a run to see its draft, its sources and the steps the assistant took."],
};

export function Assistant({ model, selected, run, running, records, category, reviewing, actions, liveSteps = [], page }) {
  const heading = useRef(null);
  const focusKey = running ? "running" : run ? "run-" + run.id : selected ? "record-" + selected.recordId : "";
  // Move focus into the panel when it opens something new, so keyboard and screen reader users land on it.
  // On a wide screen a record opening beside the list leaves focus in the list, so browsing rows stays quick.
  useEffect(() => {
    const sheet = matchMedia("(max-width: 980px)").matches;
    if (focusKey && (sheet || !focusKey.startsWith("record-"))) heading.current?.focus({ preventScroll: !sheet });
  }, [focusKey]);
  if (running) return <>
    <AssistantHeading headingRef={heading} icon="spark" title="Preparing your draft" detail={usesAi(model) ? "AI assistance · live process" : "Local extraction · live process"} />
    <div className="loading-state" role="status"><Timeline steps={liveSteps} live />
      <Button onClick={actions.cancel}>Cancel request</Button></div>
  </>;
  if (run) return <Draft run={run} records={records} reviewing={reviewing} actions={actions} headingRef={heading} />;
  if (selected) return <>
    <AssistantHeading headingRef={heading} icon="file" title="Incident detail" detail={<span className="mono">{selected.trackingNumber}</span>} close={actions.close} closeLabel="Close incident detail" />
    <div className="detail-title"><h3>{category(selected)}</h3><Badge status={selected.status} /></div>
    <div className="detail-meta">
      <span><Icon name="pin" />{selected.location}</span>
      <span><Icon name="calendar" />{when(selected.incidentDate, { year: "numeric", hour: "2-digit", minute: "2-digit" })}</span>
    </div>
    <div className="narrative">{selected.narrative}</div>
    <div className="result-block"><Button kind="primary" className="full-width" icon="spark" onClick={actions.summarize}>Prepare incident brief</Button>
      <Button className="full-width" icon="chat" onClick={() => actions.chat(selected)}>Ask about this incident</Button>
      <div className="assistant-note">{usesAi(model) ? "The selected record will be shared with the AI provider. Review the draft before accepting."
        : "Local assistance extracts this narrative and provides a verification checklist."}</div></div>
  </>;
  return <>
    <AssistantHeading icon="spark" title="Desk assistant" detail={model === "codex" ? "Local Codex" : model === "chatgpt" ? "Your ChatGPT" : usesAi(model) ? "AI connected" : "Local assistance"} />
    <h3>{idle[page]?.[0] || idle.overview[0]}</h3>
    <p>{idle[page]?.[1] || idle.overview[1]}</p>
    {page !== "incidents" && page !== "intake" && <button type="button" className="workflow-option" onClick={actions.pick}><Icon name="file" /><span>Summarize an incident<small>Start with a record from your register</small></span><Icon name="chevron" /></button>}
    {page !== "intake" && <button type="button" className="workflow-option" onClick={actions.intake}><Icon name="spark" /><span>Prepare an intake<small>Shape initial notes into a clear account</small></span><Icon name="chevron" /></button>}
    <button type="button" className="workflow-option" onClick={() => actions.chat(null)}><Icon name="chat" /><span>Ask the assistant<small>Chat about your records with cited answers</small></span><Icon name="chevron" /></button>
  </>;
}

function Draft({ run, records, reviewing, actions, headingRef }) {
  const intake = run.workflow === "intake_draft";
  const result = run.result;
  const source = records.find(record => record.recordId === run.recordId);
  return <>
    <AssistantHeading headingRef={headingRef} icon="spark" title={intake ? "Intake draft" : "Incident brief"} detail={when(run.createdAt, { hour: "2-digit", minute: "2-digit" })}
      close={actions.close} closeLabel="Close draft" />
    <Badge status={run.status} />
    <div className="run-mode">{usesAi(run.mode) ? "AI-generated draft. Verify it against the source." : "Local extraction from supplied text."}</div>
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
        {run.status === "needs_review" ? <div className="decision">
          <div className="button-row"><Button kind="primary" icon="check" onClick={() => actions.review("accepted")} disabled={reviewing}>{intake ? "Accept and use draft" : "Accept brief"}</Button>
            <Button onClick={() => actions.review("rejected")} disabled={reviewing}>Reject draft</Button></div>
          <p className="assistant-note">{intake ? "Accepting fills the filing form for your final check. Nothing is filed yet." : "Accepting records your review decision."}</p>
        </div> : <>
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
        <Button kind="quiet" icon="download" onClick={() => actions.exportRun("markdown")}>Download log</Button>
        <Button kind="quiet" onClick={() => actions.exportRun("json")}>JSON</Button>
        {!run.hasPromptLog && <span className="tracking">No prompt log stored for this run.</span>}
      </div>
    </details>
  </>;
}
