import React, { useCallback, useEffect, useRef, useState } from "react";
import { api, clearSession, download, stream } from "./api";
import { Icon } from "./icons";
import { ChatPage } from "./chat";
import { AdminView } from "./admin";
import { IncidentTrends } from "./incident-trends";
import { Brand, Shell, allPages, barangayPages, workspaceHome } from "./shell";
import { Assistant, Button, Connections, History, Intake, Metrics, QueueSummary, Register } from "./workspace-views";

export { Brand };

const emptyIntake = { notes: "", category: "", date: "", location: "", narrative: "", verified: false };
const narrow = () => matchMedia("(max-width: 980px)").matches;

function pageFromHash() {
  const key = location.hash.slice(1);
  return Object.hasOwn(allPages, key) ? key : "overview";
}

const preview = [
  ["Disturbance of Peace / Noise", "M.H. del Pilar Street", "Pending"],
  ["Lost and Found", "Barangay hall entrance", "Resolved"],
  ["Boundary Dispute", "Purok 3", "Ongoing"],
];

function SignIn({ onSession, expired }) {
  const [message, setMessage] = useState("");
  const [busy, setBusy] = useState(false);
  const [demo, setDemo] = useState(false);
  const [reveal, setReveal] = useState(false);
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
      setMessage(error.status === 401 ? "That username and password don't match an officer account. Check both and try again." : error.message);
      setBusy(false);
    }
  }
  return <div className="auth-page">
    <section className="auth-story" aria-label="About BlotterSync">
      <Brand />
      <div>
        <p className="auth-kicker">Barangay Malanday · incident register</p>
        <h2 className="auth-story-title">The barangay blotter, kept current at the desk.</h2>
        <p>File incident accounts, check assistant drafts against their sources, and keep every record in one register.</p>
        <div className="auth-preview" aria-hidden="true">
          {preview.map(([title, place, status]) => <div className="auth-preview-row" key={title}>
            <strong>{title}</strong><span className={"badge " + status.toLowerCase()}>{status}</span>
            <span className="tracking">{place}</span>
          </div>)}
        </div>
      </div>
      <p className="auth-foot">Records stay on this server. Cloud sync runs only when the server is set up for it.</p>
    </section>
    <main id="main" className="auth-form-wrap">
      <form className="auth-form" onSubmit={event => {
        event.preventDefault();
        signIn(Object.fromEntries(new FormData(event.currentTarget)));
      }}>
        <h1>Staff sign-in</h1><p>Sign in with your officer or administrator account.</p>
        {(message || expired) && <p className="error-banner" role="alert"><Icon name="alert" />{message || "Your session has ended. Sign in to continue."}</p>}
        <div className="form-field"><label htmlFor="username">Username</label>
          <input id="username" name="username" autoComplete="username" autoCapitalize="none" spellCheck={false} required maxLength={50} autoFocus /></div>
        <div className="form-field"><label htmlFor="password">Password</label>
          <div className="password-wrap"><input id="password" name="password" type={reveal ? "text" : "password"} autoComplete="current-password" required />
            <button type="button" aria-pressed={reveal} aria-controls="password" onClick={() => setReveal(value => !value)}>{reveal ? "Hide" : "Show"}</button></div></div>
        <Button type="submit" kind="primary" disabled={busy}>{busy ? "Signing in…" : "Sign in"}</Button>
        {demo && <><div className="auth-divider">Development demo</div>
          <Button onClick={() => signIn()} disabled={busy}>Explore the demo workspace</Button>
          <small>Uses synthetic records only.</small></>}
        <div className="auth-links"><span>No account? Ask your administrator.</span><a href="/kiosk.html">Open the community kiosk</a></div>
      </form>
    </main>
  </div>;
}

// Staff and administrators share one workspace at /dashboard.html; the older addresses land there.
function canonicalAddress() {
  if (location.pathname === workspaceHome) return;
  const params = new URLSearchParams(location.search);
  params.delete("next");
  const query = params.toString();
  history.replaceState(null, "", workspaceHome + (query ? "?" + query : "") + location.hash);
}

export function Workspace() {
  useState(canonicalAddress);
  const [token, setToken] = useState(() => localStorage.getItem("jwtToken"));
  const [expired, setExpired] = useState(() => new URLSearchParams(location.search).has("expired"));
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
  const [page, setPage] = useState(pageFromHash);
  const [registerStatus, setRegisterStatus] = useState("all");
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
  const [draftUsed, setDraftUsed] = useState(false);
  const [encoding, setEncoding] = useState(false);
  const [modelChoice, setModelChoice] = useState(() => localStorage.getItem("blottersync.agentModel") || "");
  const pending = useRef(null);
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
    const timer = setTimeout(() => setToast(""), 5000);
    return () => clearTimeout(timer);
  }, [toast]);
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
  const locked = running || reviewing || filing || chatting || encoding;
  // A remembered model the server no longer offers falls back to the default.
  const agentModel = data?.agent.models?.some(o => (o.id || "") === modelChoice) ? modelChoice : "";
  const chooseModel = useCallback(value => {
    setModelChoice(value);
    if (value) localStorage.setItem("blottersync.agentModel", value); else localStorage.removeItem("blottersync.agentModel");
  }, []);
  // Connecting or disconnecting ChatGPT changes the provider and its models, so reload the assistant status.
  const chatGptChanged = useCallback(message => {
    call("/api/agent/status").then(agent => setData(previous => ({ ...previous, agent }))).catch(failure => setError(failure.message));
    setToast(message);
  }, [call]);
  const streamChat = useCallback(options => guarded(stream, "/api/agent/chat/stream", options), [guarded]);
  const clearChatContext = useCallback(() => setChatContext(null), []);
  const adminPage = Object.hasOwn(barangayPages, page);
  const panelOpen = page !== "chat" && page !== "settings" && !adminPage && Boolean(selected || run || running);

  // The page lives in the address, so Back, Forward and reload keep your place.
  function show(next) {
    setPage(next);
    if (pageFromHash() !== next) history.pushState(null, "", next === "overview" ? location.pathname : "#" + next);
    window.scrollTo(0, 0);
  }
  const lockedRef = useRef(locked);
  lockedRef.current = locked;
  useEffect(() => {
    const sync = () => {
      if (lockedRef.current) {
        history.pushState(null, "", "#" + page);
        setToast("Finish the current action before changing views.");
        return;
      }
      setPage(pageFromHash());
      setSelected(null);
      setRun(null);
      setError("");
    };
    window.addEventListener("popstate", sync);
    return () => window.removeEventListener("popstate", sync);
  }, [page]);
  // On narrow screens the open panel is a sheet: lock the page behind it, and let Escape close it.
  useEffect(() => {
    document.documentElement.classList.toggle("sheet-open", panelOpen && narrow());
    if (!panelOpen) return;
    const close = event => { if (event.key === "Escape" && !lockedRef.current && !document.querySelector(".sidebar.open")) closePanel(); };
    window.addEventListener("keydown", close);
    return () => { window.removeEventListener("keydown", close); document.documentElement.classList.remove("sheet-open"); };
  }, [panelOpen]);

  function focusAfterRender(id) {
    requestAnimationFrame(() => document.getElementById(id)?.focus());
  }
  function closePanel() {
    if (lockedRef.current) return;
    setSelected(null);
    setRun(null);
  }
  function navigate(next, status) {
    if (locked) {
      setToast("Finish the current action before changing views.");
      return;
    }
    if (next === "incidents") setRegisterStatus(status || "all");
    show(next);
    setSelected(null);
    setRun(null);
    setError("");
  }
  function chooseRecord(record) {
    if (locked || !record) return;
    setSelected(record);
    setRun(null);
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
      return setToast("Write the initial account first.");
    }
    const controller = new AbortController();
    pending.current = controller;
    setError("");
    setRun(null);
    setLiveSteps([]);
    setRunning(true);
    try {
      let result = null;
      await guarded(stream, "/api/agent/runs/stream", {
        signal: controller.signal,
        data: { workflow, recordId: workflow === "incident_summary" ? record.recordId : null,
          notes: workflow === "intake_draft" ? intake.notes : "", model: agentModel || null },
        onEvent: event => {
          if (event.type === "step") setLiveSteps(previous => [...previous, event.step]);
          if (event.type === "run") result = event.run;
        },
      });
      if (!result) throw new Error("The assistant stopped before returning a draft. Check Agent history for the run.");
      rememberRun(result);
    } catch (error) {
      if (error.name === "AbortError") setToast("Request cancelled. The run is in Agent history.");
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
    show("intake");
    // Beside the form the draft stays open for comparison; on a narrow screen it would cover the form it just filled.
    setRun(narrow() ? null : result);
    setDraftUsed(true);
    setFileError("");
    focusAfterRender(match ? "incident-date" : "incident-category");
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
        setToast("Draft accepted. Check the filled form, then file the incident.");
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
      setDraftUsed(false);
      setRegisterStatus("all");
      show("incidents");
      setRun(null);
      setSelected(filed);
      setToast("Incident " + filed.trackingNumber + " filed as Pending.");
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
  if (!data) return <main id="main" className="auth-form-wrap" style={{ minHeight: "100vh" }}>
    <div className="auth-form" style={{ textAlign: "center" }}>
      <Brand />
      {error ? <>
        <p className="error-banner" role="alert"><Icon name="alert" />{error}</p>
        <div className="button-row" style={{ justifyContent: "center" }}><Button kind="primary" onClick={refresh} disabled={refreshing}>Try again</Button>
          <Button onClick={() => endSession()}>Sign out</Button></div>
      </> : <><p role="status" className="hint" style={{ marginTop: 24 }}>Loading your incident workspace…</p><div className="loading-bar" /></>}
    </div>
  </main>;
  const { me, records, categories, runs, agent, sync } = data;
  const [, label, heading, description] = allPages[page];
  const reviewCount = runs.filter(r => r.status === "needs_review").length;
  const actions = {
    cancel: () => pending.current?.abort(), close: closePanel,
    summarize: () => generate("incident_summary"), intake: () => navigate("intake"), review, select: chooseRecord,
    pick: () => { if (page !== "overview" && page !== "incidents") navigate("incidents"); focusAfterRender("record-search"); },
    retry: () => run.workflow === "incident_summary" ? generate(run.workflow, records.find(r => r.recordId === run.recordId)) : navigate("intake"),
    exportRun: format => exportRuns({ id: run.id, format }),
    chat: record => { if (!locked) { navigate("chat"); setChatContext(record); } },
    restore: result => { restore(result); setToast("Draft restored. Check the filing fields before creating an incident."); },
  };
  return <Shell me={me} sync={sync} current={page} label={label} onNavigate={key => navigate(key)} onSignOut={() => endSession()}
    counts={{ incidents: { value: records.length, label: records.length + " incidents" },
      history: { value: reviewCount, attention: true, label: reviewCount + " drafts awaiting review" } }}>
    <main id="main" className={page === "chat" ? "chat-main" : undefined}>
      {me.demo && <div className="demo-banner">Demo workspace <span>All incident records are synthetic.</span></div>}
      {error && <div className="error-banner" role="alert"><Icon name="alert" /><span>{error}</span></div>}
      {page !== "chat" && <div className="page-heading"><div><h1 id="workspace-page-heading">{heading}</h1><p>{description}</p></div>
        {page === "records" ? <Button kind="primary" icon="plus" onClick={() => setEncoding(true)}>Encode new blotter</Button>
          : page !== "intake" && !adminPage && <Button kind="primary" icon="plus" onClick={() => navigate("intake")}>New incident</Button>}</div>}
      {page === "overview" && <Metrics records={records} onFilter={status => navigate("incidents", status)} />}
      {page === "trends" ? (
        me.role === "Admin"
          ? <IncidentTrends call={call} categories={categories} demo={me.demo} headingId="workspace-page-heading" />
          : <p>Incident trends are available to administrators.</p>
      ) : adminPage ? <AdminView key={page} view={page} me={me} records={records} categories={categories} call={call} guarded={guarded}
        encoding={encoding} setEncoding={setEncoding} notify={setToast}
        onFiled={record => setData(previous => ({ ...previous, records: [record, ...previous.records] }))} />
      : page === "chat" ? <ChatPage call={call} streamChat={streamChat} records={records} agent={agent}
        onFiled={id => call("/api/BlotterRecords/" + id).then(record => setData(previous => ({
          ...previous, records: [record, ...previous.records.filter(item => item.recordId !== id)],
        }))).catch(() => {})}
        model={agentModel} setModel={chooseModel}
        context={chatContext} clearContext={clearChatContext} setBusy={setChatting}
        exportRun={id => exportRuns({ id, format: "markdown" })}
        openRecord={record => { setRegisterStatus("all"); show("incidents"); setSelected(record); setRun(null); }} />
      : page === "settings" ? <Connections sync={sync} agent={agent} refresh={refresh} refreshing={refreshing} model={agentModel} setModel={chooseModel}
        call={call} onChatGpt={chatGptChanged} /> : <div className="workspace-grid">
        <div className="min-w-0">
          {page === "intake" ? <Intake fields={intake} setFields={setIntake} categories={categories} model={agent.mode}
            generate={() => generate("intake_draft")} file={fileIncident} busy={running || reviewing} message={fileError} filing={filing}
            drafted={draftUsed} />
            : page === "history" ? <History runs={runs} refresh={refresh} refreshing={refreshing} agent={agent} exportRuns={exportRuns}
              activeId={run?.id} onStart={() => navigate("intake")}
              onRun={result => { if (!locked) { setSelected(null); setRun(result); } }} />
            : <Register key={page} records={records} overview={page === "overview"} category={category} onSelect={chooseRecord}
              selectedId={selected?.recordId} initialStatus={page === "incidents" ? registerStatus : "all"}
              onAll={() => navigate("incidents")} onNew={() => navigate("intake")} />}
          {page === "overview" && <QueueSummary records={records} runs={runs} sync={sync} go={navigate} />}
        </div>
        {panelOpen && <button type="button" className="sheet-backdrop open" aria-label="Close panel" tabIndex={-1} onClick={closePanel} />}
        <aside className={"panel assistant-panel " + (panelOpen ? "sheet" : "idle")} aria-label="Desk assistant">
          <Assistant model={agent.mode} selected={selected} run={run} running={running} records={records} liveSteps={liveSteps}
            reviewing={reviewing} category={category} actions={actions} page={page} />
        </aside>
      </div>}
    </main>
    <div className="toast" role="status" hidden={!toast}><Icon name="check" />{toast}</div>
  </Shell>;
}
