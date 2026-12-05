import React, { useCallback, useEffect, useRef, useState } from "react";
import { api, clearSession, download, stream } from "./api";
import { Icon } from "./icons";
import { ChatPage } from "./chat";
import { Assistant, Button, Connections, History, Intake, Metrics, QueueSummary, Register, SyncLabel } from "./workspace-views";

const pages = {
  overview: ["grid", "Overview", "Incident overview", "Recent records, open cases, and drafts awaiting review."],
  incidents: ["folder", "Incident register", "Incident register", "Search and review the records available to your account."],
  intake: ["spark", "Intake assistant", "Prepare an intake", "Turn the initial account into a draft you can verify and file."],
  chat: ["chat", "Ask the assistant", "Ask the assistant", "Chat about your records. Answers show their process and cite the records they rely on."],
  history: ["history", "Agent history", "Agent history", "Review your drafts, sources, and previous decisions."],
  settings: ["sync", "Connections", "Workspace connections", "Check your database connection and draft provider."],
};
const emptyIntake = { notes: "", category: "", date: "", location: "", narrative: "", verified: false };
const dateFormat = new Intl.DateTimeFormat("en-PH", { timeZone: "Asia/Manila", dateStyle: "medium" });

export function Brand() {
  return <a className="brand" href="/workspace.html"><span className="brand-mark"><Icon name="folder" /></span>BlotterSync</a>;
}

function SignIn({ onSession, expired }) {
  const [message, setMessage] = useState("");
  const [busy, setBusy] = useState(false);
  const [demo, setDemo] = useState(false);
  useEffect(() => {
    const request = new AbortController();
    api("/api/emergency-hotlines", { signal: request.signal }).then(directory => setDemo(directory.demo)).catch(() => {});
    return () => request.abort();
  }, []);
  async function signIn(data) {
    if (busy) return;
    setBusy(true);
    setMessage("");
    try {
      const session = await api(data ? "/api/Auth/Login" : "/api/Auth/Demo", { method: "POST", data });
      localStorage.setItem("jwtToken", session.token);
      localStorage.setItem("userRole", session.role);
      onSession(session.token);
    } catch (error) {
      setMessage(error.status === 401 ? "Check your username and password and try again." : error.message);
    } finally {
      setBusy(false);
    }
  }
  return <div className="auth-page">
    <section className="auth-story">
      <Brand />
      <div>
        <h2 className="auth-story-title">Barangay incident workspace</h2>
        <p>Record incidents, review drafts, and keep the barangay register current.</p>
        <div className="auth-example"><Icon name="file" /><span>File verified incident accounts</span><Icon name="check" /></div>
        <div className="auth-example"><Icon name="spark" /><span>Review drafts against their sources</span><Icon name="check" /></div>
      </div>
      <p className="auth-foot">Barangay Malanday</p>
    </section>
    <main id="main" className="auth-form-wrap">
      <form className="auth-form" onSubmit={event => {
        event.preventDefault();
        signIn(Object.fromEntries(new FormData(event.currentTarget)));
      }}>
        <h1>Staff sign-in</h1><p>Sign in with your officer account.</p>
        <label htmlFor="username">Username</label><input id="username" name="username" autoComplete="username" required maxLength={50} />
        <label htmlFor="password">Password</label><input id="password" name="password" type="password" autoComplete="current-password" required />
        <Button type="submit" kind="primary" disabled={busy}>{busy ? "Signing in…" : "Sign in"}</Button>
        {(message || expired) && <p className="error" role="alert">{message || "Your session has ended. Sign in to continue."}</p>}
        {demo && <><div className="auth-divider">Development demo</div>
          <Button onClick={() => signIn()} disabled={busy}>Explore the demo workspace</Button>
          <small>The development demo uses synthetic records.</small></>}
        <p className="mt-5 text-sm">Contact your administrator for a staff account.</p>
        <a href="/kiosk.html">Open the community kiosk</a>
      </form>
    </main>
  </div>;
}

export function Workspace() {
  const [token, setToken] = useState(() => localStorage.getItem("jwtToken"));
  const [expired, setExpired] = useState(false);
  const endSession = useCallback((expired = false) => {
    clearSession();
    setExpired(expired);
    setToken(null);
  }, []);
  return token ? <Desk key={token} token={token} endSession={endSession} />
    : <SignIn onSession={setToken} expired={expired} />;
}

function Desk({ token, endSession }) {
  const [data, setData] = useState(null);
  const [error, setError] = useState("");
  const [page, setPage] = useState("overview");
  const [menu, setMenu] = useState(false);
  const [toast, setToast] = useState("");
  const [selected, setSelected] = useState(null);
  const [run, setRun] = useState(null);
  const [running, setRunning] = useState(false);
  const [liveSteps, setLiveSteps] = useState([]);
  const [chatting, setChatting] = useState(false);
  const [chatContext, setChatContext] = useState(null);
  const [reviewing, setReviewing] = useState(false);
  const [refreshing, setRefreshing] = useState(false);
  const [intake, setIntake] = useState(emptyIntake);
  const [filing, setFiling] = useState(false);
  const [fileError, setFileError] = useState("");
  const pending = useRef(null);
  const assistant = useRef(null);
  const call = useCallback(async (path, options) => {
    try {
      return await api(path, { ...options, token });
    } catch (error) {
      if (error.status === 401 && localStorage.getItem("jwtToken") === token) endSession(true);
      throw error;
    }
  }, [token, endSession]);
  const guarded = useCallback(async (operation, path, options) => {
    try {
      return await operation(path, { ...options, token });
    } catch (error) {
      if (error.status === 401 && localStorage.getItem("jwtToken") === token) endSession(true);
      throw error;
    }
  }, [token, endSession]);
  const load = useCallback(async signal => {
    const [me, records, categories, runs, agent, sync] = await Promise.all([
      call("/api/Auth/Me", { signal }),
      call("/api/BlotterRecords", { signal }),
      call("/api/Categories", { signal }),
      call("/api/agent/runs", { signal }),
      call("/api/agent/status", { signal }),
      call("/api/Sync/Status", { signal }),
    ]);
    setData({ me, records, categories, runs, agent, sync });
  }, [call]);
  useEffect(() => {
    const request = new AbortController();
    load(request.signal).catch(error => { if (error.name !== "AbortError") setError(error.message); });
    return () => { request.abort(); pending.current?.abort(); };
  }, [load]);
  useEffect(() => {
    if (!toast) return;
    const timer = setTimeout(() => setToast(""), 4500);
    return () => clearTimeout(timer);
  }, [toast]);
  useEffect(() => {
    const dismiss = event => { if (event.key === "Escape") setMenu(false); };
    window.addEventListener("keydown", dismiss);
    return () => window.removeEventListener("keydown", dismiss);
  }, []);
  useEffect(() => {
    if (!data) return;
    const request = new AbortController();
    const timer = setInterval(() => {
      call("/api/Sync/Status", { signal: request.signal })
        .then(sync => setData(previous => ({ ...previous, sync })))
        .catch(() => {});
    }, 10000);
    return () => { clearInterval(timer); request.abort(); };
  }, [Boolean(data), call]);

  const categoryIndex = React.useMemo(() => new Map(data?.categories.map(entry => [entry.categoryId, entry.name])), [data?.categories]);
  const category = useCallback(record => categoryIndex.get(record.categoryId) || "Uncategorized incident", [categoryIndex]);
  const locked = running || reviewing || filing || chatting;
  const streamChat = useCallback(options => guarded(stream, "/api/agent/chat/stream", options), [guarded]);
  const clearChatContext = useCallback(() => setChatContext(null), []);
  function focusAfterRender(id) {
    requestAnimationFrame(() => document.getElementById(id)?.focus());
  }
  function scrollAssistant() {
    if (matchMedia("(max-width: 980px)").matches) {
      requestAnimationFrame(() => assistant.current?.scrollIntoView({ block: "start" }));
    }
  }
  function navigate(next) {
    if (locked) {
      setToast("Finish the current action before changing views.");
      return;
    }
    setPage(next);
    setSelected(null);
    setRun(null);
    setMenu(false);
    setError("");
  }
  function chooseRecord(record) {
    if (locked || !record) return;
    setSelected(record);
    setRun(null);
    scrollAssistant();
  }
  function rememberRun(result) {
    setRun(result);
    setData(previous => ({ ...previous, runs: [result, ...previous.runs.filter(r => r.id !== result.id)]
      .sort((left, right) => right.createdAt.localeCompare(left.createdAt)).slice(0, 50) }));
  }
  async function generate(workflow, record = selected) {
    if (locked || pending.current) return;
    if (workflow === "incident_summary" && !record) return setToast("Select an incident from the register first.");
    if (workflow === "intake_draft" && !intake.notes.trim()) {
      focusAfterRender("intake-notes");
      return setToast("Enter the initial account first.");
    }
    const controller = new AbortController();
    pending.current = controller;
    setError("");
    setRun(null);
    setLiveSteps([]);
    setRunning(true);
    scrollAssistant();
    try {
      let result = null;
      await guarded(stream, "/api/agent/runs/stream", {
        signal: controller.signal,
        data: { workflow, recordId: workflow === "incident_summary" ? record.recordId : null,
          notes: workflow === "intake_draft" ? intake.notes : "" },
        onEvent: event => {
          if (event.type === "step") setLiveSteps(previous => [...previous, event.step]);
          if (event.type === "run") result = event.run;
        },
      });
      if (!result) throw new Error("The assistant stopped before returning a draft. Check Agent history for the run.");
      rememberRun(result);
    } catch (error) {
      if (error.name === "AbortError") setToast("Request cancelled. Check Agent history for the run.");
      else setError(error.message);
    } finally {
      pending.current = null;
      setRunning(false);
    }
  }
  function restore(result, keepDate = page === "intake" && run?.id === result.id) {
    if (result.status !== "accepted" || result.workflow !== "intake_draft" || !result.result) return;
    const match = data.categories.find(category => category.name === result.result.suggestedCategory);
    setIntake(previous => ({
      notes: result.sourceNotes ?? "", narrative: result.result.summary, location: result.result.location,
      category: match?.categoryId ?? "", date: keepDate ? previous.date : "", verified: false,
    }));
    setPage("intake");
    setRun(result);
    setFileError("");
    focusAfterRender("incident-category");
  }
  async function review(decision) {
    if (locked || !run) return;
    setReviewing(true);
    setError("");
    try {
      const result = await call("/api/agent/runs/" + encodeURIComponent(run.id) + "/review", { method: "POST", data: { decision } });
      rememberRun(result);
      if (decision === "accepted" && result.workflow === "intake_draft") {
        restore(result);
        setToast("Draft accepted. Check the filing form before creating the incident.");
      } else setToast(decision === "accepted" ? "Brief accepted." : "Draft rejected.");
    } catch (error) {
      setError(error.message);
    } finally {
      setReviewing(false);
    }
  }
  async function fileIncident(event) {
    event.preventDefault();
    if (locked) return;
    setFiling(true);
    setFileError("");
    try {
      if (!intake.location.trim() || !intake.narrative.trim()) throw new Error("Enter a verified location and narrative.");
      const filed = await call("/api/BlotterRecords", { method: "POST", data: {
        categoryId: Number(intake.category), location: intake.location.trim(), narrative: intake.narrative.trim(),
        incidentDate: new Date(intake.date + ":00+08:00").toISOString(),
      } });
      setData(previous => ({ ...previous, records: [filed, ...previous.records] }));
      setIntake(emptyIntake);
      setPage("incidents");
      setRun(null);
      setSelected(filed);
      setToast("Incident " + filed.trackingNumber + " filed as Pending.");
      scrollAssistant();
    } catch (error) {
      setFileError(error.message);
    } finally {
      setFiling(false);
    }
  }
  async function exportRuns(options = {}) {
    const { id, format = "markdown", scope = "mine" } = options;
    const path = id ? "/api/agent/runs/" + encodeURIComponent(id) + "/export?format=" + format
      : "/api/agent/runs/export?format=" + format + "&scope=" + scope;
    try {
      await guarded(download, path);
      setToast("Export downloaded. It contains confidential incident details.");
    } catch (error) {
      setError(error.message);
    }
  }
  async function refresh() {
    if (refreshing) return;
    setRefreshing(true);
    setError("");
    try {
      await load();
      setToast("Workspace updated.");
    } catch (error) {
      setError(error.message);
    } finally {
      setRefreshing(false);
    }
  }
  if (!data) return <main id="main" className="standalone-page">
    <Brand /><p role={error ? "alert" : "status"}>{error || "Loading your incident workspace…"}</p>
    {error && <div className="button-row"><Button onClick={refresh} disabled={refreshing}>Try again</Button><Button onClick={() => endSession()}>Sign out</Button></div>}
  </main>;
  const { me, records, categories, runs, agent, sync } = data;
  const [, label, heading, description] = pages[page];
  const actions = {
    cancel: () => pending.current?.abort(), close: () => { if (!locked) { setSelected(null); setRun(null); } },
    summarize: () => generate("incident_summary"), intake: () => navigate("intake"), review, select: chooseRecord,
    pick: () => { if (page !== "overview" && page !== "incidents") navigate("incidents"); focusAfterRender("record-search"); },
    retry: () => run.workflow === "incident_summary" ? generate(run.workflow, records.find(r => r.recordId === run.recordId)) : navigate("intake"),
    exportRun: format => exportRuns({ id: run.id, format }),
    chat: record => { if (!locked) { navigate("chat"); setChatContext(record); } },
    restore: result => { restore(result); setToast("Draft restored. Verify the filing fields before creating an incident."); },
  };
  return <div className="app-shell">
    <aside id="sidebar" className={"sidebar" + (menu ? " open" : "")}>
      <Brand />
      <div className="barangay"><Icon name="pin" /><span>Barangay Malanday<small>Officer workspace</small></span></div>
      <nav aria-label="Workspace">
        {Object.entries(pages).map(([key, [icon, name]]) => <button key={key} type="button" onClick={() => navigate(key)}
          className={"nav-button" + (key === page ? " active" : "")} aria-current={key === page ? "page" : undefined}>
          <Icon name={icon} />{name}{key === "incidents" && <span className="nav-count">{records.length}</span>}
        </button>)}
      </nav>
      <div className="sidebar-bottom">
        <div className="desk-note"><Icon name="shield" /><p>Drafts require review<small>Check the source before accepting.</small></p></div>
        <a href="/dashboard.html">Administrator dashboard</a><a href="/kiosk.html">Community kiosk</a>
        <div className="profile"><span className="avatar">{me.name.split(/\s+/).slice(0, 2).map(part => part[0]).join("")}</span>
          <div><strong>{me.name}</strong><small>{me.role}</small></div>
          <button className="icon-button" type="button" aria-label="Sign out" onClick={() => endSession()}><Icon name="logout" /></button></div>
      </div>
    </aside>
    <div className="main-shell">
      <header className="topbar">
        <div className="breadcrumb"><button type="button" className="icon-button mobile-only" aria-label="Toggle navigation"
          aria-expanded={menu} aria-controls="sidebar" onClick={() => setMenu(open => !open)}><Icon name="menu" /></button>
          <span>Workspace</span><span className="slash">/</span><strong>{label}</strong></div>
        <div className="topbar-right"><SyncLabel sync={sync} /><span className="topbar-date">{dateFormat.format(new Date())}</span></div>
      </header>
      <main id="main">
        {me.demo && <div className="demo-banner">Demo workspace <span>All incident records are synthetic.</span></div>}
        {error && <div className="error-banner" role="alert">{error}</div>}
        <div className="page-heading"><div><h1>{heading}</h1><p>{description}</p></div>
          {page !== "intake" && <Button kind="primary" icon="plus" onClick={() => navigate("intake")}>New incident</Button>}</div>
        {page === "overview" && <Metrics records={records} />}
        {page === "chat" ? <ChatPage call={call} streamChat={streamChat} records={records} agent={agent}
          context={chatContext} clearContext={clearChatContext} setBusy={setChatting}
          exportRun={id => exportRuns({ id, format: "markdown" })}
          openRecord={record => { setPage("incidents"); setSelected(record); setRun(null); scrollAssistant(); }} />
        : page === "settings" ? <Connections sync={sync} agent={agent} refresh={refresh} refreshing={refreshing} /> : <div className="workspace-grid">
          <div className="min-w-0">
            {page === "intake" ? <Intake fields={intake} setFields={setIntake} categories={categories} model={agent.mode}
              generate={() => generate("intake_draft")} file={fileIncident} busy={running || reviewing} message={fileError} filing={filing} />
              : page === "history" ? <History runs={runs} refresh={refresh} refreshing={refreshing} agent={agent} exportRuns={exportRuns}
                onRun={result => { if (!locked) { setSelected(null); setRun(result); scrollAssistant(); } }} />
              : <Register key={page} records={records} overview={page === "overview"} category={category} onSelect={chooseRecord} onAll={() => navigate("incidents")} />}
            {page === "overview" && <QueueSummary records={records} runs={runs} sync={sync} />}
          </div>
          <aside ref={assistant} className="panel assistant-panel" aria-label="Desk assistant">
            <Assistant model={agent.mode} selected={selected} run={run} running={running} records={records} liveSteps={liveSteps}
              reviewing={reviewing} category={category} actions={actions} />
          </aside>
        </div>}
      </main>
      <footer className="workspace-footer"><span>BlotterSync · Barangay Malanday</span></footer>
    </div>
    <div className="toast" role="status" hidden={!toast}>{toast}</div>
  </div>;
}
