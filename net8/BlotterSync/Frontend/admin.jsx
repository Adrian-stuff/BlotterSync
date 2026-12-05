import React, { useCallback, useEffect, useRef, useState } from "react";
import { flushSync } from "react-dom";
import { api, clearSession, request, when } from "./api";
import { Brand } from "./workspace";
import { Badge, Button, Metrics, SyncLabel } from "./workspace-views";

const sections = { records: "Digital blotter", analytics: "Spatial analytics", reports: "Reports", notices: "Notifications" };
const initialAdvisory = { message: "", severity: "Info", expires: "" };

export function Administrator() {
  const token = localStorage.getItem("jwtToken");
  const [data, setData] = useState(null);
  const [sync, setSync] = useState(null);
  const [view, setView] = useState("records");
  const [editing, setEditing] = useState(false);
  const [message, setMessage] = useState("");
  const [error, setError] = useState("");
  const [exporting, setExporting] = useState(false);
  const [printing, setPrinting] = useState(false);
  const signOut = useCallback(() => {
    clearSession();
    location.replace("/index.html");
  }, []);
  const call = useCallback(async (path, options) => {
    try {
      return await api(path, { ...options, token });
    } catch (error) {
      if (error.status === 401) signOut();
      throw error;
    }
  }, [token, signOut]);
  useEffect(() => {
    if (!token) {
      location.replace("/index.html");
      return;
    }
    const controller = new AbortController();
    const options = { signal: controller.signal };
    Promise.all([call("/api/Auth/Me", options), call("/api/BlotterRecords", options), call("/api/Categories", options)])
      .then(([me, records, categories]) => setData({ me, records, categories }))
      .catch(error => { if (error.name !== "AbortError") setError(error.message); });
    const refreshSync = () => call("/api/Sync/Status", options).then(setSync).catch(() => {});
    refreshSync();
    const timer = setInterval(refreshSync, 10000);
    return () => { controller.abort(); clearInterval(timer); };
  }, [token, call]);
  async function download() {
    setExporting(true);
    setError("");
    try {
      const response = await request("/api/BlotterRecords/Export", { token });
      const blob = await response.blob();
      const match = /filename\*?=(?:UTF-8'')?"?([^";]+)"?/i.exec(response.headers.get("Content-Disposition") || "");
      const url = URL.createObjectURL(blob);
      const link = Object.assign(document.createElement("a"), { href: url, download: match?.[1] || "BlotterReport.csv" });
      document.body.append(link);
      link.click();
      link.remove();
      setTimeout(() => URL.revokeObjectURL(url), 1000);
    } catch (error) {
      if (error.status === 401) signOut();
      else setError(error.status === 403 ? "Only administrators can export reports." : error.message);
    } finally {
      setExporting(false);
    }
  }
  function printReport() {
    flushSync(() => setPrinting(true));
    window.print();
    setPrinting(false);
  }
  return <main id="main" className="standalone-page">
    <div className="admin-ui">
      <header className="mb-7 flex flex-wrap items-center justify-between gap-4">
        <div className="rounded-lg bg-slate-800 px-4 py-3"><Brand /></div>
        <div className="flex flex-wrap items-center gap-3"><SyncLabel sync={sync} />
          <a href="/workspace.html" className="inline-flex min-h-11 items-center">Officer workspace</a>
          <Button onClick={signOut}>Sign out</Button></div>
      </header>
      <h1 className="standalone-title">Administrator dashboard</h1>
      {data?.me && <p className="mb-5 text-sm text-desk-muted">Signed in as {data.me.name} · {data.me.role}</p>}
      <nav className="mb-6 flex flex-wrap gap-2" aria-label="Dashboard">
        {Object.entries(sections).map(([id, label]) => <Button key={id} kind={id === view ? "primary" : "secondary"}
          aria-current={id === view ? "page" : undefined} onClick={() => { setView(id); setError(""); setMessage(""); }}>{label}</Button>)}
      </nav>
      {error && <p className="error-banner" role="alert">{error}</p>}
      {message && <p className="rounded-lg bg-emerald-50 p-3 text-emerald-900" role="status">{message}</p>}
      {!data && !error && <p role="status">Loading dashboard…</p>}
      {data && view === "records" && <>
        <Metrics records={data.records} />
        <section className="standalone-panel">
          <div className="mb-4 flex flex-wrap items-center justify-between gap-3"><h2 className="m-0 text-xl">Incident management</h2>
            <Button kind="primary" icon="plus" onClick={() => setEditing(true)}>Encode new blotter</Button></div>
          <AdminRecords records={data.records} />
        </section>
      </>}
      {data && view === "analytics" && <section className="standalone-panel">
        <h2 className="mt-0">Spatial analytics</h2>
        <a href="/staff-analytics.html">Open incident density and peak hours</a>
      </section>}
      {data && view === "reports" && <section className="standalone-panel">
        <h2 className="mt-0">Export official documents</h2>
        <div className="flex flex-wrap gap-3"><Button onClick={printReport}>Print blotter report</Button>
          {data.me.role === "Admin" && <Button kind="primary" onClick={download} disabled={exporting}>Export analytics CSV</Button>}</div>
        {data.me.role === "Admin" && <p><a href="/staff-analytics.html#monthly-report">Open monthly statistics and draft PDF</a></p>}
      </section>}
      {data && view === "notices" && <>
        {data.me.role === "Admin" ? <Advisories call={call} /> : <section className="standalone-panel"><h2 className="mt-0">Safety advisories</h2>
          <a href="/kiosk.html">View public advisories</a></section>}
      </>}
      {editing && <EncodeDialog categories={data.categories} close={() => setEditing(false)} save={async payload => {
        const record = await call("/api/BlotterRecords", { method: "POST", data: payload });
        setData(previous => ({ ...previous, records: [record, ...previous.records] }));
        setEditing(false);
        setMessage("Blotter record filed.");
      }} />}
    </div>
    {data && printing && <section className="print-report"><h1>BlotterSync incident report</h1>
      <RecordsTable records={data.records} /></section>}
  </main>;
}

function RecordsTable({ records }) {
  return <div className="table-wrap"><table>
    <thead><tr><th scope="col">Tracking no.</th><th scope="col">Date</th><th scope="col">Location</th><th scope="col">Status</th><th scope="col">Narrative</th></tr></thead>
    <tbody>{records.map(record => <tr key={record.recordId}><td>{record.trackingNumber}</td>
      <td>{when(record.incidentDate, { year: "numeric", hour: "2-digit", minute: "2-digit" })}</td><td>{record.location}</td>
      <td><Badge status={record.status} /></td><td className="min-w-52 whitespace-pre-line">{record.narrative}</td></tr>)}</tbody>
  </table></div>;
}

function RecordCards({ records }) {
  return <ul aria-label="Incident records" className="m-0 list-none divide-y divide-desk-line border-y border-desk-line p-0 md:hidden">
    {records.map(record => <li key={record.recordId} className="min-w-0 py-4">
      <div className="flex flex-wrap items-center justify-between gap-x-3 gap-y-2">
        <strong className="break-all text-sm">{record.trackingNumber}</strong>
        <Badge status={record.status} />
      </div>
      <p className="mt-2 mb-0 wrap-break-word">{record.location}</p>
      <p className="mt-1 mb-1 text-sm text-desk-muted">
        {when(record.incidentDate, { year: "numeric", hour: "2-digit", minute: "2-digit" })}
      </p>
      <details>
        <summary className="min-h-11 cursor-pointer py-3 text-sm font-semibold text-desk-blue">Incident narrative</summary>
        <p className="mt-0 whitespace-pre-line wrap-break-word text-sm">{record.narrative}</p>
      </details>
    </li>)}
  </ul>;
}

function AdminRecords({ records }) {
  const [page, setPage] = useState(0);
  const pageSize = 50;
  const last = Math.max(0, Math.ceil(records.length / pageSize) - 1);
  const index = Math.min(page, last);
  const shown = records.slice(index * pageSize, (index + 1) * pageSize);
  return records.length ? <>
    <div className="hidden md:block"><RecordsTable records={shown} /></div>
    <RecordCards records={shown} />
    {last > 0 && <div className="mt-4 flex flex-wrap items-center gap-3"><span className="text-sm text-desk-muted">Page {index + 1} of {last + 1}</span>
      <Button kind="quiet" disabled={index === 0} onClick={() => setPage(index - 1)}>Previous page</Button>
      <Button kind="quiet" disabled={index === last} onClick={() => setPage(index + 1)}>Next page</Button></div>}
  </> : <p className="text-desk-muted">No incidents in the register.</p>;
}

function EncodeDialog({ categories, close, save }) {
  const dialog = useRef(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  useEffect(() => { dialog.current.showModal(); }, []);
  async function submit(event) {
    event.preventDefault();
    const fields = Object.fromEntries(new FormData(event.currentTarget));
    setBusy(true);
    setError("");
    try {
      await save({
        categoryId: Number(fields.category), complainantId: Number(fields.complainant), respondentId: null,
        incidentDate: new Date(fields.date + ":00+08:00").toISOString(), location: fields.location,
        narrative: ["WHAT: " + fields.what, "WHY: " + fields.why, "HOW: " + fields.how].join("\n"),
      });
    } catch (error) {
      setError(error.message);
      setBusy(false);
    }
  }
  return <dialog ref={dialog} aria-labelledby="encode-heading" className="standalone-panel w-[min(90vw,40rem)] max-h-[90vh] overflow-y-auto backdrop:bg-slate-900/50"
    onCancel={event => { event.preventDefault(); if (!busy) close(); }}>
    <div className="mb-4 flex items-center justify-between gap-4"><h2 id="encode-heading" className="m-0 text-xl">Encode digital blotter</h2>
      <Button kind="quiet" onClick={close} disabled={busy}>Close</Button></div>
    <form onSubmit={submit} className="grid gap-4">
      <label className="standalone-field">Incident category<select name="category" required>
        <option value="">Choose a category</option>{categories.map(c => <option value={c.categoryId} key={c.categoryId}>{c.name}</option>)}</select></label>
      <label className="standalone-field">Complainant ID<input type="number" name="complainant" min={1} defaultValue={1} required /></label>
      <label className="standalone-field">Incident date and time (Philippine time)<input type="datetime-local" name="date" required /></label>
      <label className="standalone-field">Location<input name="location" maxLength={255} required /></label>
      <label className="standalone-field">What happened?<textarea name="what" rows={2} required /></label>
      <label className="standalone-field">Why did it happen?<textarea name="why" rows={2} required /></label>
      <label className="standalone-field">How did it happen?<textarea name="how" rows={2} required /></label>
      {error && <p className="error" role="alert">{error}</p>}
      <Button type="submit" kind="primary" disabled={busy}>Submit official record</Button>
    </form>
  </dialog>;
}

function Advisories({ call }) {
  const [draft, setDraft] = useState(initialAdvisory);
  const [draftId, setDraftId] = useState(null);
  const [items, setItems] = useState([]);
  const [message, setMessage] = useState("");
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const editor = useRef(null);
  useEffect(() => {
    const controller = new AbortController();
    call("/api/Announcements/Manage", { signal: controller.signal }).then(setItems)
      .catch(error => { if (error.name !== "AbortError") setError(error.message); });
    return () => controller.abort();
  }, [call]);
  function reset() {
    setDraft(initialAdvisory);
    setDraftId(null);
  }
  async function change(path, options, success, shouldReset = false) {
    if (busy) return;
    setBusy(true);
    setError("");
    setMessage("");
    try {
      await call("/api/Announcements" + path, options);
      if (shouldReset) reset();
      setMessage(success);
      setItems(await call("/api/Announcements/Manage"));
    } catch (error) {
      setError(error.message);
    } finally {
      setBusy(false);
    }
  }
  function field(name) {
    return { value: draft[name], onChange: event => {
      const value = event.target.value;
      setDraft(previous => ({ ...previous, [name]: value }));
    } };
  }
  function edit(advisory) {
    const expires = new Date(advisory.expiresAtUtc);
    setDraft({ message: advisory.message, severity: advisory.severity,
      expires: new Date(expires.getTime() - expires.getTimezoneOffset() * 60000).toISOString().slice(0, 16) });
    setDraftId(advisory.announcementId);
    editor.current?.focus();
  }
  return <section className="standalone-panel">
    <h2 className="mt-0">Safety advisories</h2>
    <form className="grid max-w-2xl gap-4" onSubmit={event => {
      event.preventDefault();
      change(draftId === null ? "" : "/" + draftId, {
        method: draftId === null ? "POST" : "PUT",
        data: { message: draft.message, severity: draft.severity, expiresAtUtc: new Date(draft.expires).toISOString() },
      }, "Advisory draft saved.", true);
    }}>
      <label className="standalone-field">Message<textarea ref={editor} rows={3} maxLength={500} required {...field("message")} /></label>
      <label className="standalone-field">Severity<select {...field("severity")}><option>Info</option><option>Warning</option><option>Critical</option></select></label>
      <label className="standalone-field">Expires at (local time)<input type="datetime-local" required {...field("expires")} /></label>
      <div className="flex flex-wrap gap-3"><Button kind="primary" type="submit" disabled={busy}>Save draft</Button>
        {draftId !== null && <Button onClick={reset} disabled={busy}>Cancel edit</Button>}</div>
    </form>
    {message && <p role="status">{message}</p>}
    {error && <p className="error" role="alert">{error}</p>}
    <ul className="mt-6 list-none divide-y divide-desk-line border-y border-desk-line p-0">
      {items.length === 0 && <li className="py-4 text-desk-muted">No advisories.</li>}
      {items.map(item => <li key={item.announcementId} className="py-4">
        <div className="text-sm font-semibold">{item.severity} · {item.stage === "Published" && !item.isActive ? "Inactive" : item.stage}</div>
        <p className="whitespace-pre-line">{item.message}</p>
        {item.expiresAtUtc && <p className="text-sm text-desk-muted">Expires {when(item.expiresAtUtc, { year: "numeric", hour: "2-digit", minute: "2-digit" })}</p>}
        {item.stage === "Draft" && <div className="flex flex-wrap gap-3">
          <Button onClick={() => edit(item)} disabled={busy}>Edit draft</Button>
          <Button onClick={() => change("/" + item.announcementId + "/Review", { method: "POST" }, "Advisory reviewed.", draftId === item.announcementId)} disabled={busy}>Mark reviewed</Button>
        </div>}
        {item.stage === "Reviewed" && <Button onClick={() => change("/" + item.announcementId + "/Publish", { method: "POST" }, "Advisory published.")} disabled={busy}>Publish advisory</Button>}
      </li>)}
    </ul>
  </section>;
}
