import React, { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { Icon } from "./icons";
import { usesAi, when } from "./api";
import { Button, Timeline } from "./workspace-views";

const time = { hour: "2-digit", minute: "2-digit" };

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

const workingText = {
  plan: "Planning…", read: "Reading the incident…", retrieve: "Searching your records…",
  generate: "Writing the answer…", validate: "Checking citations…",
};

// The bubble only says what the assistant is doing; step results belong in the process panel.
function workingLabel(steps) {
  const last = steps.at(-1);
  if (!last) return "Starting…";
  if (last.phase === "retrieve" && last.tool === "lookup_register") return "Writing the answer…";
  return workingText[last.phase] || "Working…";
}

function Message({ message, records, openRecord }) {
  const officer = message.role === "user";
  return <li className={"chat-message " + (officer ? "from-officer" : "from-assistant")}>
    <span className="chat-author">{officer ? "You" : "Assistant"} · {when(message.at, time)}</span>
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

export function ChatPage({ call, streamChat, exportRun, records, context, clearContext, openRecord, agent, setBusy }) {
  const [chats, setChats] = useState([]);
  const [chat, setChat] = useState(null);
  const [text, setText] = useState("");
  const [pending, setPending] = useState(null);
  const [liveSteps, setLiveSteps] = useState([]);
  const [error, setError] = useState("");
  const [allTurns, setAllTurns] = useState(false);
  const request = useRef(null);
  const thread = useRef(null);
  const input = useRef(null);
  const sending = pending !== null;

  const contextId = chat ? chat.recordId : context?.recordId;
  const contextRecord = contextId == null ? null : records.find(r => r.recordId === contextId);

  const loadChats = useCallback(signal => call("/api/agent/chats", { signal }).then(setChats), [call]);
  useEffect(() => {
    const controller = new AbortController();
    loadChats(controller.signal).catch(() => {});
    return () => { controller.abort(); request.current?.abort(); };
  }, [loadChats]);
  useEffect(() => { setBusy(sending); }, [sending, setBusy]);
  useEffect(() => { if (input.current) grow(input.current); }, [text]);
  useEffect(() => {
    const node = thread.current;
    if (node) node.scrollTop = node.scrollHeight;
  }, [chat?.messages.length, pending, liveSteps.length]);

  async function open(id) {
    if (sending) return;
    setError("");
    setAllTurns(false);
    if (!id) { setChat(null); setText(""); input.current?.focus(); return; }
    try {
      setChat(await call("/api/agent/chats/" + encodeURIComponent(id)));
      clearContext();
    } catch (failure) {
      setError(failure.message);
    }
  }

  async function send(message = text) {
    const content = message.trim();
    if (!content || sending) return;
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
        data: { conversationId: chat?.id ?? null, recordId: chat ? null : context?.recordId ?? null, message: content },
        onEvent: event => {
          if (event.type === "step") setLiveSteps(previous => [...previous, event.step]);
          if (event.type === "chat") result = event.chat;
        },
      });
      if (!result) throw new Error("The assistant stopped before answering. Try again.");
      setChat(result);
      if (result.error) setText(content);
      clearContext();
      loadChats().catch(() => {});
    } catch (failure) {
      if (failure.name === "AbortError") setError("Stopped. Your message was kept in the conversation without an answer.");
      else { setError(failure.message); setText(content); }
      if (chat) call("/api/agent/chats/" + encodeURIComponent(chat.id)).then(setChat).catch(() => {});
      loadChats().catch(() => {});
    } finally {
      request.current = null;
      setPending(null);
      input.current?.focus();
    }
  }

  const turns = useMemo(() => Math.max(0, ...(chat?.steps || []).map(step => step.turn || 0)), [chat]);
  const steps = sending ? liveSteps : (chat?.steps || []).filter(step => allTurns || (step.turn || 0) === turns);
  const messages = chat?.messages || [];

  return <div className="workspace-grid chat-layout">
    <section className="panel chat-panel min-w-0" aria-label="Conversation">
      <div className="chat-toolbar">
        <label className="sr-only" htmlFor="chat-select">Conversation</label>
        <select id="chat-select" value={chat?.id || ""} onChange={e => open(e.target.value)} disabled={sending}>
          <option value="">New conversation</option>
          {chats.map(item => <option key={item.id} value={item.id}>{item.title} · {when(item.updatedAt || item.createdAt, time)}</option>)}
        </select>
        <Button kind="quiet" icon="plus" onClick={() => open(null)} disabled={sending || !chat}>New chat</Button>
      </div>
      {contextRecord && <div className="chat-context"><Icon name="file" />
        <span>About <strong>{contextRecord.trackingNumber}</strong> · {contextRecord.location}</span>
        {!chat && <button type="button" className="icon-button ml-auto" aria-label="Remove incident context" onClick={clearContext}><Icon name="close" /></button>}
      </div>}
      <div className="chat-thread" ref={thread}>
        {messages.length === 0 && !sending ? <div className="chat-empty">
          <span className="assistant-symbol"><Icon name="chat" /></span>
          <h2>{contextRecord ? "Ask about this incident" : "Ask about your records"}</h2>
          <p>{usesAi(agent.mode)
            ? "The assistant searches and reads records within your access, then answers with the records it relied on."
            : "Local mode searches your records and lists matches. Configure Codex or an OpenAI key for written answers."}</p>
          <div className="chat-suggestions">{suggestions(contextRecord).map(item =>
            <button key={item} type="button" className="workflow-option" onClick={() => send(item)}><Icon name="spark" /><span>{item}</span></button>)}</div>
        </div> : <ol className="chat-messages">
          {messages.map((message, i) => <Message key={i} message={message} records={records} openRecord={openRecord} />)}
          {sending && <>
            <Message message={{ role: "user", content: pending, at: new Date().toISOString() }} records={records} openRecord={openRecord} />
            <li className="chat-message from-assistant" role="status"><span className="chat-author">Assistant</span>
              <div className="chat-bubble typing">{workingLabel(liveSteps)}</div></li>
          </>}
        </ol>}
        {(error || (!sending && chat?.error)) && <p className="error chat-error" role="alert">{error || chat.error}</p>}
      </div>
      <form className="chat-composer" onSubmit={e => { e.preventDefault(); send(); }}>
        <label className="sr-only" htmlFor="chat-input">Message</label>
        <div className="composer-box">
        <textarea id="chat-input" ref={input} rows={1} maxLength={2000} value={text} disabled={sending}
          placeholder={contextRecord ? "Ask about " + contextRecord.trackingNumber + "…" : "Ask about your incident records…"}
          onChange={e => setText(e.target.value)}
          onKeyDown={e => { if (e.key === "Enter" && !e.shiftKey && !e.nativeEvent.isComposing) { e.preventDefault(); send(); } }} />
        {sending ? <Button onClick={() => request.current?.abort()}>Stop</Button>
          : <Button type="submit" kind="primary" icon="send" disabled={!text.trim()}>Send</Button>}
        </div>
        <p className="chat-footnote">Answers can be wrong, so check the cited records. The assistant cannot change records. <span className="hidden sm:inline"><kbd>Enter</kbd> sends, <kbd>Shift</kbd> <kbd>Enter</kbd> adds a line.</span></p>
      </form>
    </section>
    <aside className="panel assistant-panel" aria-label="Agent process">
      <div className="assistant-top"><span className="assistant-symbol"><Icon name="spark" /></span>
        <div><h2>Agent process</h2><small>{sending ? "Live" : turns ? (allTurns ? "All turns" : "Turn " + turns) : "Waiting for a question"}
          {" · "}{agent.mode === "codex" ? "Local Codex" : usesAi(agent.mode) ? "AI connected" : "Local search"}</small></div></div>
      {sending || steps.length ? <Timeline steps={steps} live={sending} />
        : <p className="assistant-note">Each answer shows its plan, retrieved records, tool calls and citation checks here.</p>}
      {!sending && chat && <div className="button-row trace-export">
        {turns > 1 && <Button kind="quiet" onClick={() => setAllTurns(value => !value)}>{allTurns ? "Latest turn only" : "Show all " + turns + " turns"}</Button>}
        <Button kind="quiet" icon="download" onClick={() => exportRun(chat.id)}>Download log</Button>
      </div>}
    </aside>
  </div>;
}
