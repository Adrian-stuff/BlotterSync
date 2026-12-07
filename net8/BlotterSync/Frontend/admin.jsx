import React, { useEffect, useMemo, useRef, useState } from "react";
import { flushSync } from "react-dom";
import { download, when } from "./api";
import { Icon } from "./icons";
import { Badge, Button, Metrics, statuses } from "./workspace-views";
import { ResidentReports } from "./residents";

const initialAdvisory = { message: "", severity: "Info", expires: "" };
const pageSize = 50;

// The barangay administration pages, rendered inside the shared staff workspace.
export function AdminView({ view, me, records, categories, call, guarded, encoding, setEncoding, onFiled, notify }) {
  const [error, setError] = useState("");
  const [exporting, setExporting] = useState(false);
  const [search, setSearch] = useState("");
  const [selectedId, setSelectedId] = useState("");
  const [printIds, setPrintIds] = useState([]);
  const [printRecords, setPrintRecords] = useState(null);
  const downloadRequest = useRef(null);
  const printCleanup = useRef(null);
  const printChoices = useMemo(() => {
    if (view !== "reports") return [];
    const query = search.trim().toLowerCase();
    if (!query) return records.slice(0, 20);
    const exact = records.find(record => record.trackingNumber?.toLowerCase() === query);
    if (exact) return [exact];
    const matches = [];
    for (const record of records) {
      if (record.trackingNumber?.toLowerCase().includes(query) || record.location?.toLowerCase().includes(query)) {
        matches.push(record);
        if (matches.length === 20) break;
      }
    }
    return matches;
  }, [records, search, view]);
  const selected = printChoices.find(record => String(record.recordId) === selectedId);
  const chosenRecords = useMemo(() => {
    const ids = new Set(printIds);
    return ids.size ? records.filter(record => ids.has(record.recordId)) : [];
  }, [printIds, records]);
  const classificationNames = useMemo(() => new Map(categories.map(category => [category.categoryId, category.name])), [categories]);
  const admin = me.role === "Admin";
  useEffect(() => () => {
    downloadRequest.current?.abort();
    printCleanup.current?.();
  }, []);

  async function exportCsv(event) {
    event.preventDefault();
    if (downloadRequest.current) return;
    const filters = new URLSearchParams();
    for (const [name, value] of new FormData(event.currentTarget)) {
      if (value.trim()) filters.set(name, value.trim());
    }
    if (filters.has("fromDate") && filters.has("throughDate") && filters.get("fromDate") > filters.get("throughDate")) {
      setError("The end date must be on or after the start date.");
      return;
    }
    const controller = new AbortController();
    downloadRequest.current = controller;
    setExporting(true);
    setError("");
    try {
      await guarded(download, "/api/BlotterRecords/Export?" + filters, { signal: controller.signal });
    } catch (error) {
      if (!controller.signal.aborted)
        setError(error.status === 403 ? "Only administrators can export reports." : error.message);
    } finally {
      downloadRequest.current = null;
      if (!controller.signal.aborted) setExporting(false);
    }
  }
  function addBlotter() {
    if (!selected) return;
    setPrintIds(ids => ids.includes(selected.recordId) || ids.length >= pageSize ? ids : [...ids, selected.recordId]);
    setSelectedId("");
  }

  function printReport() {
    if (!chosenRecords.length || printCleanup.current) return;
    const finish = () => {
      window.removeEventListener("afterprint", finish);
      document.documentElement.classList.remove("printing-report");
      printCleanup.current = null;
      setPrintRecords(null);
    };
    printCleanup.current = finish;
    window.addEventListener("afterprint", finish, { once: true });
    flushSync(() => setPrintRecords(chosenRecords));
    document.documentElement.classList.add("printing-report");
    try {
      window.print();
    } catch {
      finish();
      setError("The browser could not open the print dialog.");
    }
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
        <div className="grid gap-3 mb-5">
          <div className="standalone-field">
            <label htmlFor="blotter-print-search">Find a blotter</label>
            <input id="blotter-print-search" type="search" placeholder="Tracking number or location"
              value={search} disabled={!records.length || !!printRecords}
              onChange={event => { setSearch(event.target.value); setSelectedId(""); }} />
          </div>
          <div className="standalone-field min-w-0">
            <label htmlFor="blotter-print-record">Blotter to print</label>
            <select className="w-full min-w-0" id="blotter-print-record" value={selected ? selectedId : ""}
              disabled={!printChoices.length || !!printRecords} onChange={event => setSelectedId(event.target.value)}>
              <option value="">{printChoices.length ? "Choose a blotter" : "No matching blotters"}</option>
              {printChoices.map(record => <option key={record.recordId} value={record.recordId}>
                {record.trackingNumber} · {when(record.incidentDate, fullDate)} · {record.location}
              </option>)}
            </select>
          </div>
          {printChoices.length === 20 && <small>Showing the first 20 matches. Search by tracking number to narrow the results.</small>}
          <div><Button icon="plus" onClick={addBlotter}
            disabled={!selected || printIds.includes(selected.recordId) || printIds.length >= pageSize || !!printRecords}>Add blotter</Button></div>
          <p className="hint m-0" role="status">{chosenRecords.length} selected. Add up to {pageSize} per print job.</p>
          {chosenRecords.length > 0 && <ul className="grid gap-2 list-none p-0 m-0" aria-label="Selected blotters">
            {chosenRecords.map(record => <li key={record.recordId} className="flex flex-wrap items-center justify-between gap-x-3">
              <span className="wrap-break-word">{record.trackingNumber} · {record.location}</span>
              <Button kind="quiet" disabled={!!printRecords} onClick={() => setPrintIds(ids => ids.filter(id => id !== record.recordId))}
                aria-label={"Remove " + record.trackingNumber}>Remove</Button>
            </li>)}
          </ul>}
          <div><Button icon="print" onClick={printReport} disabled={!chosenRecords.length || !!printRecords}>Print blotter report</Button></div>
        </div>
        {admin && <form className="grid gap-3 mb-5" aria-labelledby="csv-heading" onSubmit={exportCsv}>
          <h3 id="csv-heading" className="m-0">CSV export filters</h3>
          <div className="grid gap-3 sm:grid-cols-2">
            <label className="standalone-field min-w-0">Classification
              <select name="categoryId"><option value="">All classifications</option>
                {categories.map(category => <option key={category.categoryId} value={category.categoryId}>{category.name}</option>)}
              </select>
            </label>
            <label className="standalone-field">Status
              <select name="status"><option value="">All statuses</option>
                {[...statuses, "Archived"].map(status => <option key={status}>{status}</option>)}
              </select>
            </label>
            <label className="standalone-field">Incident date from<input name="fromDate" type="date" /></label>
            <label className="standalone-field">Incident date through<input name="throughDate" type="date" /></label>
            <label className="standalone-field">Location<input name="location" type="search" /></label>
            <label className="standalone-field">Tracking number<input name="trackingNumber" type="search" /></label>
          </div>
          <small>Dates are inclusive and use Philippine time.</small>
          <label className="flex items-center gap-2"><input name="includeArchived" type="checkbox" value="true" /> Include archived records</label>
          <div><Button icon="download" type="submit" disabled={exporting}
            aria-label="Export analytics CSV">{exporting ? "Preparing CSV…" : "Export analytics CSV"}</Button></div>
        </form>}
        <div className="action-tiles">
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
    {printRecords && <section className="print-report">
      {printRecords.map(record => <article key={record.recordId}>
        <h1>BlotterSync incident report</h1>
        <dl>
          <dt>Tracking number</dt><dd>{record.trackingNumber}</dd>
          <dt>Classification</dt><dd>{classificationNames.get(record.categoryId) || "Unclassified"}</dd>
          <dt>Incident date (PHT)</dt><dd>{when(record.incidentDate, fullDate)}</dd>
          <dt>Location</dt><dd>{record.location}</dd>
          <dt>Status</dt><dd>{record.status}</dd>
        </dl>
        <h2>Narrative</h2><p className="whitespace-pre-wrap wrap-break-word">{record.narrative}</p>
      </article>)}
    </section>}
  </>;
}

const fullDate = { year: "numeric", hour: "2-digit", minute: "2-digit" };

function RecordsTable({ records }) {
  return <div className="table-wrap"><table>
    <thead><tr><th scope="col">Tracking no.</th><th scope="col">Date</th><th scope="col">Location</th><th scope="col">Status</th><th scope="col">Narrative</th></tr></thead>
    <tbody>{records.map(record => <tr key={record.recordId}><td className="mono whitespace-nowrap">{record.trackingNumber}</td>
      <td className="whitespace-nowrap text-sm">{when(record.incidentDate, fullDate)}</td><td className="location-cell">{record.location}</td>
      <td><Badge status={record.status} /></td>
      <td className="min-w-64 text-sm"><span className="clamp whitespace-pre-line" title={record.narrative}>{record.narrative}</span></td></tr>)}</tbody>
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
