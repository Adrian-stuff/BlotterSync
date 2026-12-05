import React, { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { Icon } from "./icons";
import { chatMemory, usesAi, when } from "./api";
import { Button, ModelPicker, Timeline } from "./workspace-views";
import { IncidentActionCard, IncidentActionForm } from "./chat-actions";

const time = { hour: "2-digit", minute: "2-digit" };

function parse(value) {
  return value ? new Date(/[zZ]$|[+-]\d\d:\d\d$/.test(value) ? value : value + "Z") : null;
}

// "14:05" today, "Yesterday", then "Dec 3".
function stamp(value) {
  const date = parse(value);
  if (!date || Number.isNaN(date.getTime())) return "";
  const day = d => when(d.toISOString(), { year: "numeric" });
  const now = new Date();
  if (day(date) === day(now)) return when(value, { month: undefined, day: undefined, ...time });
  if (day(date) === day(new Date(now.getTime() - 864e5))) return "Yesterday";
  return when(value);
}

function group(value) {
  const date = parse(value);
  const age = date ? (Date.now() - date.getTime()) / 864e5 : Infinity;
  return age < 1 && stamp(value).includes(":") ? "Today" : age < 7 ? "This week" : "Earlier";
}

// The composer grows with its text up to its max height.
function grow(field) {
  field.style.height = "auto";
  field.style.height = Math.min(field.scrollHeight, 200) + "px";
}

function suggestions(record) {
  return record
    ? ["Summarize this incident in three lines.", "What details still need verification?", "Are there similar incidents in my register?"]
    : ["Which incidents are still pending?", "Find incidents similar to a missing bicycle.", "Which categories can I use for noise complaints?"];
}

// What the assistant is doing after the latest finished step. Every label names real work in progress.
function nextLabel(steps) {
  const last = steps.at(-1);
  if (!last) return "Starting";
  if (last.outcome === "retry") return "Fixing the answer";
  if (last.tool === "decide") return "Looking it up";
  if (last.tool === "compose_answer") return "Checking citations";
  if (last.tool === "codex_thinking") return "Thinking";
  // After the plan or any lookup, the model decides what to do next.
  if (["plan", "read", "retrieve"].includes(last.phase)) return "Deciding the next step";
  return last.phase === "generate" ? "Writing the answer" : "Working";
}

const seconds = ms => ms >= 1000 ? (ms / 1000).toFixed(1) + " s" : ms + " ms";

function StepList({ steps }) {
  // The model's own notes lead; what each lookup found sits under it, like a work log.
  return steps.filter(step => step.tool !== "plan").map((step, i) => <li key={i} className={"process-step"
    + (step.tool === "decide" ? " note" : step.phase === "read" || step.phase === "retrieve" ? " result" : "")
    + (step.outcome && step.outcome !== "ok" ? " " + step.outcome : "")}>
    <span className="process-mark" aria-hidden="true" />
    <span className="process-text">{step.detail}</span>
    {step.durationMs > 0 && <span className="process-time tabular-nums">{seconds(step.durationMs)}</span>}
  </li>);
}

// Live list of what the assistant has done, with the step in progress and its running time.
function LiveProcess({ steps }) {
  const since = useRef(Date.now());
  const [now, setNow] = useState(Date.now());
  useEffect(() => { since.current = Date.now(); setNow(Date.now()); }, [steps.length]);
  useEffect(() => {
    const timer = setInterval(() => setNow(Date.now()), 1000);
    return () => clearInterval(timer);
  }, []);
  const waited = Math.max(0, Math.floor((now - since.current) / 1000));
  return <ul className="process-list" aria-live="polite">
    <StepList steps={steps} />
    <li className="process-step current" role="status"><span className="process-mark" aria-hidden="true" />
      <span className="process-text">{nextLabel(steps)}…</span>
      <span className="process-time tabular-nums">{waited} s</span></li>
  </ul>;
}

// A finished answer keeps its steps one click away, like a work log.
function WorkLog({ steps }) {
  if (!steps?.length) return null;
  const total = steps.reduce((sum, step) => sum + (step.durationMs || 0), 0);
  return <details className="work-log">
    <summary>Worked for {seconds(total)} · {steps.length} steps</summary>
    <ul className="process-list"><StepList steps={steps} /></ul>
  </details>;
}

function Message({ message, records, openRecord, steps }) {
  const officer = message.role === "user";
  return <li className={"chat-message " + (officer ? "from-officer" : "from-assistant")}>
    <span className="chat-author">{officer ? "You" : "Assistant"} · {when(message.at, time)}</span>
    {!officer && <WorkLog steps={steps} />}
    <div className="chat-bubble">{message.content}</div>
    {message.citations?.length > 0 && <div className="chat-citations" aria-label="Cited records">
      {message.citations.map(cite => {
        const record = records.find(r => r.recordId === cite.recordId);
        return <button key={cite.recordId} type="button" className="citation" disabled={!record}
          onClick={() => openRecord(record)} title={record ? "Open " + cite.trackingNumber : "No longer in your register"}>
          <Icon name="file" />{cite.trackingNumber}</button>;
      })}
    </div>}
  </li>;
}

export function ChatPage({ call, streamChat, exportRun, records, categories, context, clearContext, openRecord, onFiled, agent, setBusy, model = "", setModel }) {
  // Start from where the officer left off, so coming back shows the same conversation at once.
  const remembered = chatMemory.read();
  const resume = !context && remembered.id !== "";
  const [chats, setChats] = useState(() => remembered.chats || []);
  const [listed, setListed] = useState(Boolean(remembered.chats));
  const [chat, setChat] = useState(() => resume && remembered.chat?.id === remembered.id ? remembered.chat : null);
  const [loading, setLoading] = useState(() => resume && !(remembered.chat && remembered.chat.id === remembered.id));
  const [text, setText] = useState(() => remembered.draft || "");
  const [pending, setPending] = useState(null);
  const [actionMode, setActionMode] = useState(null);
  const [actions, setActions] = useState([]);
  const [showAction, setShowAction] = useState(false);
  const [actionBusy, setActionBusy] = useState(false);
  const actionFormTarget = useRef(null);
  const actionLock = useRef(false);
  const [liveSteps, setLiveSteps] = useState([]);
  const [error, setError] = useState("");
  const [allTurns, setAllTurns] = useState(false);
  const [rail, setRail] = useState(false);
  const [process, setProcess] = useState(false);
  const request = useRef(null);
  const messageRetry = useRef(null);
  const thread = useRef(null);
  const input = useRef(null);
  const sending = pending !== null;

  const busy = sending || actionBusy;

  const contextId = chat ? chat.recordId : context?.recordId;
  const contextRecord = contextId == null ? null : records.find(r => r.recordId === contextId);

  const remember = useCallback(next => {
    setChat(next);
    chatMemory.write({ id: next ? next.id : "", chat: next });
  }, []);
  const loadChats = useCallback(signal => call("/api/agent/chats", { signal }).then(list => {
    setChats(list);
    setListed(true);
    chatMemory.write({ chats: list });
    return list;
  }), [call]);

  useEffect(() => {
    const controller = new AbortController();
    const { signal } = controller;
    // Arriving from an incident starts a new conversation about it.
    if (context) chatMemory.write({ id: "", chat: null });
    loadChats(signal).then(list => {
      if (!resume) return;
      // Refresh the remembered conversation, or open the latest one on a first visit.
      const id = remembered.id ?? list[0]?.id;
      if (!id) return;
      return call("/api/agent/chats/" + encodeURIComponent(id), { signal }).then(remember);
    }).catch(failure => {
      if (failure.name === "AbortError") return;
      if (failure.status === 404) remember(null); else setError(failure.message);
    }).finally(() => { if (!signal.aborted) setLoading(false); });
    return () => { controller.abort(); request.current?.abort(); };
    // Runs once per visit to the page.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);
  useEffect(() => {
    const controller = new AbortController();
    call("/api/agent/action-mode", { signal: controller.signal }).then(setting => setActionMode(setting.mode))
      .catch(failure => { if (failure.name !== "AbortError") setError(failure.message); });
    return () => controller.abort();
  }, [call]);
  useEffect(() => {
    if (!chat?.id) return;
    const controller = new AbortController();
    call("/api/agent/chats/" + encodeURIComponent(chat.id) + "/actions", { signal: controller.signal })
      .then(result => { if (!controller.signal.aborted) setActions(result); })
      .catch(failure => { if (failure.name !== "AbortError") setError(failure.message); });
    return () => controller.abort();
  }, [call, chat?.id]);
  useEffect(() => { setBusy(busy); }, [busy, setBusy]);
  useEffect(() => {
    if (showAction) actionFormTarget.current?.scrollIntoView({ block: "nearest" });
  }, [showAction]);
  useEffect(() => { if (input.current) grow(input.current); }, [text, showAction]);
  useEffect(() => { chatMemory.write({ draft: text }); }, [text]);
  useEffect(() => {
    const node = thread.current;
    if (node) node.scrollTop = node.scrollHeight;
  }, [chat?.id, chat?.messages.length, pending, liveSteps.length, actions.length]);
  useEffect(() => {
    if (!rail && !process) return;
    const close = e => { if (e.key === "Escape") { setRail(false); setProcess(false); } };
    addEventListener("keydown", close);
    return () => removeEventListener("keydown", close);
  }, [rail, process]);

  async function open(id) {
    if (busy || id === chat?.id) return;
    setError("");
    setShowAction(false);
    messageRetry.current = null;
    setAllTurns(false);
    setRail(false);
    if (!id) { remember(null); setText(""); input.current?.focus(); return; }
    setLoading(true);
    try {
      remember(await call("/api/agent/chats/" + encodeURIComponent(id)));
      clearContext();
    } catch (failure) {
      setError(failure.message);
    } finally {
      setLoading(false);
    }
  }

  async function send(message = text) {
    const content = message.trim();
    if (!content || busy || actionLock.current || showAction) return;
    const conversationId = chat?.id ?? null;
    const retry = messageRetry.current;
    const messageId = retry?.content === content && retry.conversationId === conversationId ? retry.messageId : crypto.randomUUID();
    messageRetry.current = { content, messageId, conversationId };
    const controller = new AbortController();
    request.current = controller;
    setPending(content);
    setText("");
    setError("");
    setLiveSteps([]);
    setAllTurns(false);
    try {
      let result = null;
      await streamChat({
        signal: controller.signal,
        data: { conversationId, messageId, recordId: chat ? null : context?.recordId ?? null, message: content, model: model || null },
        onEvent: event => {
          if (event.type === "step") setLiveSteps(previous => [...previous, event.step]);
          if (event.type === "chat") result = event.chat;
        },
      });
      if (!result) throw new Error("The assistant stopped before answering. Try again.");
      remember(result);
      if (result.actions) {
        setActions(result.actions);
        for (const action of result.actions)
          if (action.recordId && !records.some(record => record.recordId === action.recordId)) onFiled(action.recordId);
      }
      if (result.error) {
        messageRetry.current = { content, messageId, conversationId: result.id };
        setText(content);
      } else messageRetry.current = null;
      clearContext();
      loadChats().catch(() => {});
    } catch (failure) {
      if (failure.name === "AbortError") setError("Stopped. Your message was kept in the conversation without an answer.");
      else { setError(failure.message); setText(content); }
      if (chat) call("/api/agent/chats/" + encodeURIComponent(chat.id)).then(remember).catch(() => {});
      loadChats().catch(() => {});
    } finally {
      request.current = null;
      setPending(null);
      input.current?.focus();
    }
  }

  async function runAction(work) {
    if (actionLock.current) return;
    actionLock.current = true;
    setActionBusy(true);
    setError("");
    try { return await work(); }
    finally { actionLock.current = false; setActionBusy(false); }
  }

  async function changeActionMode(mode) {
    try {
      await runAction(async () => {
        const setting = await call("/api/agent/action-mode", { method: "PUT", data: { mode } });
        setActionMode(setting.mode);
      });
    } catch (failure) {
      setError(failure.message);
    }
  }

  function keepAction(action) {
    setActions(previous => [...previous.filter(item => item.id !== action.id), action]);
    if (action.recordId) onFiled(action.recordId);
  }

  async function propose(data) {
    await runAction(async () => {
      const action = await call("/api/agent/actions/incident-report", {
        method: "POST", data: { ...data, conversationId: chat?.id ?? null, model: model || null },
      });
      keepAction(action);
      if (!chat) {
        const next = await call("/api/agent/chats/" + encodeURIComponent(action.conversationId));
        remember(next);
        clearContext();
        loadChats().catch(() => {});
      }
      setShowAction(false);
      setText("");
    });
  }

  async function decide(action, decision) {
    try {
      await runAction(async () => {
        try {
          keepAction(await call("/api/agent/actions/" + encodeURIComponent(action.id) + "/decision", {
            method: "POST", data: { decision },
          }));
        } catch (failure) {
          const latest = await call("/api/agent/chats/" + encodeURIComponent(action.conversationId) + "/actions").catch(() => null);
          if (latest) setActions(latest);
          throw failure;
        }
      });
    } catch (failure) {
      setError(failure.message);
    }
  }

  const turns = useMemo(() => Math.max(0, ...(chat?.steps || []).map(step => step.turn || 0)), [chat]);
  const steps = sending ? liveSteps : (chat?.steps || []).filter(step => allTurns || (step.turn || 0) === turns);
  const messages = chat?.messages || [];
  const chatActions = actions.filter(action => action.conversationId === chat?.id);
  // Steps of each answered turn, so every reply can show how it was produced.
  const stepsByTurn = useMemo(() => {
    const map = new Map();
    for (const step of chat?.steps || []) map.set(step.turn || 1, [...(map.get(step.turn || 1) || []), step]);
    return map;
  }, [chat]);
  const sections = useMemo(() => {
    const out = [];
    for (const item of chats) {
      const label = group(item.updatedAt || item.createdAt);
      if (out.at(-1)?.label !== label) out.push({ label, items: [] });
      out.at(-1).items.push(item);
    }
    return out;
  }, [chats]);
  const title = chat?.title || (contextRecord ? "New conversation about " + contextRecord.trackingNumber : "New conversation");
  const record = id => records.find(r => r.recordId === id);

  return <div className={"chat-layout" + (rail ? " rail-open" : "") + (process ? " process-open" : "")}>
    <nav className="chat-rail" aria-label="Conversations">
      <div className="chat-rail-head">
        <h2>Conversations</h2>
        <Button kind="quiet" icon="plus" onClick={() => open(null)} disabled={busy || (!chat && !loading)}>New</Button>
      </div>
      <div className="chat-rail-list">
        {!listed ? <p className="chat-rail-note">Loading…</p>
          : chats.length === 0 ? <p className="chat-rail-note">Your conversations appear here. Each one keeps its answers and cited records.</p>
          : sections.map(section => <section key={section.label}>
            <h3>{section.label}</h3>
            <ul>{section.items.map(item => {
              const about = item.recordId == null ? null : record(item.recordId);
              const active = item.id === chat?.id;
              return <li key={item.id}><button type="button" className={"chat-rail-item" + (active ? " active" : "")}
                aria-current={active ? "true" : undefined} disabled={busy} onClick={() => open(item.id)}>
                <span className="chat-rail-title">{item.title}</span>
                <span className="chat-rail-meta">
                  {about && <span className="tracking">{about.trackingNumber}</span>}
                  <span>{item.messageCount ? Math.ceil(item.messageCount / 2) + (item.messageCount > 2 ? " questions" : " question") : "No answer yet"}</span>
                  <span className="ml-auto">{stamp(item.updatedAt || item.createdAt)}</span>
                </span>
              </button></li>;
            })}</ul>
          </section>)}
      </div>
    </nav>
    {(rail || process) && <button type="button" className="chat-scrim" aria-label="Close panel" tabIndex={-1}
      onClick={() => { setRail(false); setProcess(false); }} />}

    <section className="chat-panel min-w-0" aria-label="Conversation">
      <div className="chat-toolbar">
        <button type="button" className="icon-button rail-toggle" aria-label="Show conversations" aria-expanded={rail}
          onClick={() => setRail(value => !value)}><Icon name="history" /></button>
        <div className="chat-heading">
          <h2>{title}</h2>
          <small>{chat ? Math.ceil(messages.length / 2) + (messages.length > 2 ? " questions" : " question") + " · " + stamp(chat.updatedAt || chat.createdAt)
            : usesAi(agent.mode) ? "Answers cite the records they used" : "Local search mode"}</small>
        </div>
        {setModel && <ModelPicker agent={agent} value={model} onChange={setModel} disabled={busy || showAction} id="chat-model" compact />}
        <Button kind="quiet" icon="spark" className="process-toggle" aria-expanded={process}
          onClick={() => setProcess(value => !value)}>{sending ? "Live" : "Process"}</Button>
      </div>
      {contextRecord && <div className="chat-context"><Icon name="file" />
        <span>About <strong>{contextRecord.trackingNumber}</strong> · {contextRecord.location}</span>
        {!chat && <button type="button" className="icon-button ml-auto" aria-label="Remove incident context" onClick={clearContext}><Icon name="close" /></button>}
      </div>}
      <div className="chat-thread" ref={thread} aria-busy={loading}>
        {loading && !chat ? <div className="chat-loading" role="status">Opening your last conversation…</div>
          : messages.length === 0 && !sending && !showAction ? <div className="chat-empty">
          <span className="assistant-symbol"><Icon name="chat" /></span>
          <h2>{contextRecord ? "Ask about this incident" : "Ask about your records"}</h2>
          <p>{usesAi(agent.mode)
            ? "The assistant searches and reads records within your access, then answers with the records it relied on."
            : "Local mode searches your records and lists matches. Connect your ChatGPT account in Connections for written answers."}</p>
          <div className="chat-suggestions">{(usesAi(agent.mode) ? [...suggestions(contextRecord), "Create an incident report"]
            : suggestions(contextRecord)).map(item =>
            <button key={item} type="button" className="workflow-option" onClick={() => send(item)}><Icon name="spark" /><span>{item}</span></button>)}</div>
        </div> : <ol className="chat-messages">
          {messages.map((message, i) => <Message key={i} message={message} records={records} openRecord={openRecord}
            steps={message.role === "assistant" ? stepsByTurn.get(messages.slice(0, i + 1).filter(m => m.role === "assistant").length) : null} />)}
          {sending && <>
            <Message message={{ role: "user", content: pending, at: new Date().toISOString() }} records={records} openRecord={openRecord} />
            <li className="chat-message from-assistant" role="status"><span className="chat-author">Assistant</span>
              <LiveProcess steps={liveSteps} /></li>
          </>}
        </ol>}
        {chatActions.length > 0 && <div className="chat-actions">{chatActions.map(action => <IncidentActionCard key={action.id} action={action}
          busy={busy} onDecide={decision => decide(action, decision)} record={record(action.recordId)} openRecord={openRecord} />)}</div>}
        {showAction && <div ref={actionFormTarget}><IncidentActionForm mode={actionMode} categories={categories} busy={actionBusy}
          notes={text} onSubmit={propose} onClose={() => setShowAction(false)} /></div>}
        {(error || (!sending && chat?.error)) && <p className="error chat-error" role="alert">{error || chat.error}</p>}
      </div>
      <div className="chat-action-bar"><div className="button-row">
        <Button icon="plus" onClick={() => setShowAction(true)} disabled={busy || loading || !actionMode || showAction}>Create incident report</Button>
        <label className="chat-mode"><span>Action mode</span>
          <select value={actionMode || ""} onChange={event => changeActionMode(event.target.value)} disabled={busy || !actionMode || showAction}>
            {!actionMode && <option value="">Unavailable</option>}
            <option value="manual">Manual review</option><option value="full">Full access</option>
          </select>
        </label>
      </div></div>
      {!showAction && <form className="chat-composer" onSubmit={e => { e.preventDefault(); send(); }}>
        <label className="sr-only" htmlFor="chat-input">Message</label>
        <div className="composer-box">
        <textarea id="chat-input" ref={input} rows={1} maxLength={2000} value={text} disabled={busy}
          placeholder={contextRecord ? "Ask about " + contextRecord.trackingNumber + "…" : chat ? "Ask a follow-up…" : usesAi(agent.mode) ? "Ask about your records or request a new incident report…" : "Ask about your incident records…"}
          onChange={e => setText(e.target.value)}
          onKeyDown={e => { if (e.key === "Enter" && !e.shiftKey && !e.nativeEvent.isComposing) { e.preventDefault(); send(); } }} />
        {sending ? <Button onClick={() => request.current?.abort()}>Stop</Button>
          : <Button type="submit" kind="primary" icon="send" disabled={busy || !text.trim()}>Send</Button>}
        </div>
        <p className="chat-footnote">Check answers against the cited records. <span className="hidden sm:inline"><kbd>Enter</kbd> sends, <kbd>Shift</kbd> <kbd>Enter</kbd> adds a line.</span></p>
      </form>}
    </section>

    <aside className="assistant-panel chat-process" aria-label="Agent process">
      <div className="assistant-top"><span className="assistant-symbol"><Icon name="spark" /></span>
        <div><h2>Agent process</h2><small>{sending ? "Live" : turns ? (allTurns ? "All turns" : "Turn " + turns) : "Waiting for a question"}
          {" · "}{agent.mode === "codex" ? "Local Codex" : agent.mode === "chatgpt" ? "Your ChatGPT" : usesAi(agent.mode) ? "AI connected" : "Local search"}</small></div>
        <button type="button" className="icon-button ml-auto process-close" aria-label="Close agent process" onClick={() => setProcess(false)}><Icon name="close" /></button></div>
      {sending || steps.length ? <Timeline steps={steps} live={sending} />
        : <p className="assistant-note">Each answer shows its plan, retrieved records, tool calls and citation checks here.</p>}
      {!sending && chat && <div className="button-row trace-export">
        {turns > 1 && <Button kind="quiet" onClick={() => setAllTurns(value => !value)}>{allTurns ? "Latest turn only" : "Show all " + turns + " turns"}</Button>}
        <Button kind="quiet" icon="download" onClick={() => exportRun(chat.id)}>Download log</Button>
      </div>}
    </aside>
  </div>;
}
