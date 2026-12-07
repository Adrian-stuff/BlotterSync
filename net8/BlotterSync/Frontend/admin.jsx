import React, { useEffect, useRef, useState } from "react";
import { flushSync } from "react-dom";
import { request, when } from "./api";
import { Icon } from "./icons";
import { Badge, Button, Metrics } from "./workspace-views";
import { ResidentReports } from "./residents";

const initialAdvisory = { message: "", severity: "Info", expires: "" };

// The barangay administration pages, rendered inside the shared staff workspace.
export function AdminView({ view, me, records, categories, call, guarded, encoding, setEncoding, onFiled, notify }) {
  const [error, setError] = useState("");
  const [exporting, setExporting] = useState(false);
  const [printing, setPrinting] = useState(false);
  const admin = me.role === "Admin";
  async function download() {
    setExporting(true);
    setError("");
    try {
      const response = await guarded(request, "/api/BlotterRecords/Export");
      const blob = await response.blob();
      const match = /filename\*?=(?:UTF-8'')?"?([^";]+)"?/i.exec(response.headers.get("Content-Disposition") || "");
      const url = URL.createObjectURL(blob);
      const link = Object.assign(document.createElement("a"), { href: url, download: match?.[1] || "BlotterReport.csv" });
      document.body.append(link);
      link.click();
      link.remove();
      setTimeout(() => URL.revokeObjectURL(url), 1000);
    } catch (error) {
      setError(error.status === 403 ? "Only administrators can export reports." : error.message);
    } finally {
      setExporting(false);
    }
  }
  function printReport() {
    flushSync(() => setPrinting(true));
    document.documentElement.classList.add("printing-report");
    window.print();
    document.documentElement.classList.remove("printing-report");
    setPrinting(false);
  }
  return <>
    <div className="admin-ui">
      {error && <p className="error-banner" role="alert"><Icon name="alert" />{error}</p>}
      {view === "records" && <>
        <Metrics records={records} />
        <section className="panel">
          <div className="panel-heading"><div><h2>Incident management</h2><p>Every record in the barangay register, latest first.</p></div></div>
          <AdminRecords records={records} />
        </section>
      </>}
      {view === "residents" && (admin ? <ResidentReports call={call} categories={categories} onFiled={onFiled} notify={notify} />
        : <section className="panel padded"><h2 className="panel-title">Resident reports</h2>
          <p className="hint">Only administrators can verify residents and review their submissions. Ask an administrator for help with a receipt ID.</p></section>)}
      {view === "analytics" && <section className="panel padded">
        <h2 className="panel-title">Incident density and peak hours</h2>
        <p className="hint" style={{ margin: "6px 0 20px" }}>Open the map and hourly chart for any date range.</p>
        <div className="action-tiles"><a className="action-tile" href="/staff-analytics.html"><Icon name="pin" /><strong>Incident density and peak hours</strong>
          <small>A map of incident counts by area and a chart of the busiest hours for any date range.</small></a></div>
      </section>}
      {view === "reports" && <section className="panel padded">
        <h2 className="panel-title">Export official documents</h2>
        <p className="hint" style={{ margin: "6px 0 20px" }}>Printed and exported reports contain confidential incident details.</p>
        <div className="action-tiles">
          <button type="button" className="action-tile" onClick={printReport}><Icon name="print" /><strong>Print blotter report</strong>
            <small>Every record with its date, location, status and narrative.</small></button>
          {admin && <button type="button" className="action-tile" onClick={download} disabled={exporting}
            aria-label="Export analytics CSV"><Icon name="download" /><strong>{exporting ? "Preparing CSV…" : "Export analytics CSV"}</strong>
            <small>A spreadsheet of all records for analysis outside BlotterSync.</small></button>}
          {admin && <a className="action-tile" href="/staff-analytics.html#monthly-report"><Icon name="chart" /><strong>Monthly statistics</strong>
            <small>Choose a month and download its draft PDF report.</small></a>}
        </div>
      </section>}
      {view === "notices" && (admin ? <Advisories call={call} /> : <section className="panel padded"><h2 className="panel-title">Safety advisories</h2>
        <p className="hint">Only administrators can write advisories. <a href="/kiosk.html">View the public advisories</a></p></section>)}
      {encoding && <EncodeDialog categories={categories} close={() => setEncoding(false)} save={async payload => {
        const record = await call("/api/BlotterRecords", { method: "POST", data: payload });
        onFiled(record);
        setEncoding(false);
        notify("Blotter record " + (record.trackingNumber || "") + " filed.");
      }} />}
    </div>
    {printing && <section className="print-report"><h1>BlotterSync incident report</h1>
      <RecordsTable records={records} print /></section>}
  </>;
}

const fullDate = { year: "numeric", hour: "2-digit", minute: "2-digit" };

function RecordsTable({ records, print = false }) {
  return <div className="table-wrap"><table>
    <thead><tr><th scope="col">Tracking no.</th><th scope="col">Date</th><th scope="col">Location</th><th scope="col">Status</th><th scope="col">Narrative</th></tr></thead>
    <tbody>{records.map(record => <tr key={record.recordId}><td className="mono whitespace-nowrap">{record.trackingNumber}</td>
      <td className="whitespace-nowrap text-sm">{when(record.incidentDate, fullDate)}</td><td className="location-cell">{record.location}</td>
      <td><Badge status={record.status} /></td>
      <td className="min-w-64 text-sm"><span className={print ? "whitespace-pre-line" : "clamp whitespace-pre-line"} title={print ? undefined : record.narrative}>{record.narrative}</span></td></tr>)}</tbody>
  </table></div>;
}

function RecordCards({ records }) {
  return <ul aria-label="Incident records" className="record-cards md:hidden">
    {records.map(record => <li key={record.recordId} className="min-w-0">
      <div className="flex flex-wrap items-center justify-between gap-x-3 gap-y-2">
        <span className="tracking" style={{ marginTop: 0 }}>{record.trackingNumber}</span>
        <Badge status={record.status} />
      </div>
      <p className="mt-2 mb-0 font-medium wrap-break-word">{record.location}</p>
      <p className="mt-1 mb-0 text-sm text-desk-muted">{when(record.incidentDate, fullDate)}</p>
      <details>
        <summary>Incident narrative</summary>
        <p className="narrative mt-0 mb-0">{record.narrative}</p>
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
    <div className="table-foot"><span>{last > 0 ? "Page " + (index + 1) + " of " + (last + 1) : records.length + " records"}</span>
      {last > 0 && <div className="button-row">
        <Button kind="quiet" disabled={index === 0} onClick={() => setPage(index - 1)}>Previous page</Button>
        <Button kind="quiet" disabled={index === last} onClick={() => setPage(index + 1)}>Next page</Button></div>}</div>
  </> : <div className="empty"><h3>No incidents in the register</h3>Encode the first blotter record to start.</div>;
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
  return <dialog ref={dialog} aria-labelledby="encode-heading" className="dialog"
    onCancel={event => { event.preventDefault(); if (!busy) close(); }}>
    <div className="dialog-head"><h2 id="encode-heading">Encode digital blotter</h2>
      <Button kind="quiet" onClick={close} disabled={busy}>Close</Button></div>
    <form onSubmit={submit} className="contents">
      <div className="dialog-body">
        <div className="form-grid">
          <div className="form-field"><label htmlFor="encode-category">Incident category</label><select id="encode-category" name="category" required>
            <option value="">Choose a category</option>{categories.map(c => <option value={c.categoryId} key={c.categoryId}>{c.name}</option>)}</select></div>
          <div className="form-field"><label htmlFor="encode-complainant">Complainant ID</label>
            <input id="encode-complainant" type="number" inputMode="numeric" name="complainant" min={1} defaultValue={1} required /></div>
        </div>
        <div className="form-grid">
          <div className="form-field"><label htmlFor="encode-date">Incident date and time</label>
            <input id="encode-date" type="datetime-local" name="date" required aria-describedby="encode-date-hint" /><small id="encode-date-hint">Philippine time (UTC+8)</small></div>
          <div className="form-field"><label htmlFor="encode-location">Location</label><input id="encode-location" name="location" maxLength={255} required placeholder="Street, purok or landmark" /></div>
        </div>
        <div className="form-field"><label htmlFor="encode-what">What happened?</label><textarea id="encode-what" name="what" rows={2} required /></div>
        <div className="form-field"><label htmlFor="encode-why">Why did it happen?</label><textarea id="encode-why" name="why" rows={2} required /></div>
        <div className="form-field" style={{ marginBottom: 0 }}><label htmlFor="encode-how">How did it happen?</label><textarea id="encode-how" name="how" rows={2} required /></div>
        {error && <p className="error" role="alert">{error}</p>}
      </div>
      <div className="dialog-foot"><Button onClick={close} disabled={busy}>Cancel</Button>
        <Button type="submit" kind="primary" disabled={busy}>{busy ? "Submitting…" : "Submit official record"}</Button></div>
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
  return <section className="panel padded">
    <h2 className="panel-title">Safety advisories</h2>
    <p className="hint" style={{ margin: "6px 0 20px" }}>Write a draft, mark it reviewed, then publish it to the community kiosk.</p>
    <form className="max-w-2xl" onSubmit={event => {
      event.preventDefault();
      change(draftId === null ? "" : "/" + draftId, {
        method: draftId === null ? "POST" : "PUT",
        data: { message: draft.message, severity: draft.severity, expiresAtUtc: new Date(draft.expires).toISOString() },
      }, "Advisory draft saved.", true);
    }}>
      <div className="form-field"><label htmlFor="advisory-message">Message</label>
        <textarea id="advisory-message" ref={editor} rows={3} maxLength={500} required {...field("message")} />
        <small>{draft.message.length} / 500 characters</small></div>
      <div className="form-grid">
        <div className="form-field"><label htmlFor="advisory-severity">Severity</label>
          <select id="advisory-severity" {...field("severity")}><option>Info</option><option>Warning</option><option>Critical</option></select></div>
        <div className="form-field"><label htmlFor="advisory-expires">Expires at (local time)</label>
          <input id="advisory-expires" type="datetime-local" required {...field("expires")} /></div>
      </div>
      <div className="button-row"><Button kind="primary" type="submit" disabled={busy}>{draftId === null ? "Save draft" : "Save changes"}</Button>
        {draftId !== null && <Button onClick={reset} disabled={busy}>Cancel edit</Button>}</div>
    </form>
    {message && <p className="success-banner" role="status" style={{ marginTop: 16 }}><Icon name="check" />{message}</p>}
    {error && <p className="error" role="alert">{error}</p>}
    <ul className="advisory-list">
      {items.length === 0 && <li className="hint">No advisories yet. Drafts you save appear here.</li>}
      {items.map(item => <li key={item.announcementId}>
        <div className="stage"><span className={"severity " + String(item.severity).toLowerCase()}>{item.severity}</span>
          <span>{item.stage === "Published" && !item.isActive ? "Inactive" : item.stage}</span>
          {item.expiresAtUtc && <span>· Expires {when(item.expiresAtUtc, { year: "numeric", hour: "2-digit", minute: "2-digit" })}</span>}</div>
        <p>{item.message}</p>
        {item.stage === "Draft" && <div className="button-row">
          <Button onClick={() => edit(item)} disabled={busy}>Edit draft</Button>
          <Button onClick={() => change("/" + item.announcementId + "/Review", { method: "POST" }, "Advisory reviewed.", draftId === item.announcementId)} disabled={busy}>Mark reviewed</Button>
        </div>}
        {item.stage === "Reviewed" && <Button kind="primary" icon="bell" className="justify-self-start" onClick={() => change("/" + item.announcementId + "/Publish", { method: "POST" }, "Advisory published.")} disabled={busy}>Publish advisory</Button>}
      </li>)}
    </ul>
  </section>;
}
