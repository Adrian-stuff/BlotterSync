import React, { useCallback, useEffect, useState } from "react";
import { when } from "./api";
import { Icon } from "./icons";
import { Badge, Button } from "./workspace-views";

const fullDate = { year: "numeric", hour: "2-digit", minute: "2-digit" };
const receiptPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const pageSize = 25;

// Resident submissions from the public portal: verify accounts, find a report by its receipt ID,
// record the review decision and turn approved reports into formal blotters.
export function ResidentReports({ call, categories, onFiled, notify }) {
  const [openId, setOpenId] = useState(null);
  const [lookup, setLookup] = useState("");
  const [lookupError, setLookupError] = useState("");
  const [changes, setChanges] = useState(0);
  function find(event) {
    event.preventDefault();
    const receipt = lookup.trim();
    if (!receiptPattern.test(receipt)) {
      setLookupError("Enter the full receipt ID, for example 3f2a9c1e-5b7d-4e8f-9a0b-1c2d3e4f5a6b.");
      return;
    }
    setLookupError("");
    setOpenId(receipt.toLowerCase());
  }
  return <div className="admin-ui">
    <section className="panel padded">
      <h2 className="panel-title">Find a submission by receipt ID</h2>
      <p className="hint" style={{ margin: "6px 0 16px" }}>Residents receive a receipt ID when they submit. Ask for it at the desk to open their report.</p>
      <form className="receipt-lookup" onSubmit={find}>
        <div className="form-field" style={{ marginBottom: 0 }}><label htmlFor="receipt-lookup">Receipt ID</label>
          <input id="receipt-lookup" className="mono" value={lookup} onChange={event => setLookup(event.target.value)}
            placeholder="xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx" autoComplete="off" spellCheck={false}
            aria-invalid={Boolean(lookupError)} aria-describedby={lookupError ? "receipt-lookup-error" : undefined} /></div>
        <Button kind="primary" icon="search" type="submit">Open submission</Button>
      </form>
      {lookupError && <p className="error" id="receipt-lookup-error" role="alert">{lookupError}</p>}
    </section>
    {openId && <Submission key={openId} id={openId} call={call} categories={categories} onFiled={onFiled} notify={notify}
      onChanged={() => setChanges(value => value + 1)} close={() => setOpenId(null)} />}
    <Queue call={call} open={id => { setOpenId(id); requestAnimationFrame(() => document.getElementById("submission-heading")?.scrollIntoView({ block: "start" })); }} changes={changes} />
    <Residents call={call} notify={notify} />
  </div>;
}

function usePaged(call, path, deps) {
  const [state, setState] = useState({ loading: true, items: [], error: "" });
  const [revision, setRevision] = useState(0);
  useEffect(() => {
    const controller = new AbortController();
    setState(previous => ({ ...previous, loading: true, error: "" }));
    call(path, { signal: controller.signal })
      .then(items => setState({ loading: false, items, error: "" }))
      .catch(error => { if (error.name !== "AbortError") setState({ loading: false, items: [], error: error.message }); });
    return () => controller.abort();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [call, path, revision, ...deps]);
  return { ...state, reload: useCallback(() => setRevision(value => value + 1), []) };
}

function Pager({ offset, setOffset, count }) {
  if (offset === 0 && count < pageSize) return null;
  return <div className="table-foot"><span>Showing {offset + 1}–{offset + count}</span><div className="button-row">
    <Button kind="quiet" disabled={offset === 0} onClick={() => setOffset(Math.max(0, offset - pageSize))}>Previous page</Button>
    <Button kind="quiet" disabled={count < pageSize} onClick={() => setOffset(offset + pageSize)}>Next page</Button></div></div>;
}

function Queue({ call, open, changes }) {
  const [reviewed, setReviewed] = useState(false);
  const [offset, setOffset] = useState(0);
  const queue = usePaged(call, "/api/staff/incident-intake?" + new URLSearchParams({ includeReviewed: reviewed, offset, limit: pageSize }), [changes]);
  return <section className="panel">
    <div className="panel-heading"><div><h2>Submitted incidents</h2><p>{reviewed ? "Every resident submission, newest first." : "Submissions waiting for a review decision."}</p></div>
      <label className="check-inline"><input type="checkbox" checked={reviewed} onChange={event => { setReviewed(event.target.checked); setOffset(0); }} /> Include reviewed</label></div>
    {queue.error ? <p className="error px-5" role="alert">{queue.error} <Button kind="quiet" onClick={queue.reload}>Try again</Button></p>
      : queue.loading && !queue.items.length ? <p className="hint px-5" role="status">Loading submissions…</p>
      : !queue.items.length ? <div className="empty"><h3>No submissions to review</h3>New resident reports appear here.</div>
      : <div className="table-wrap"><table>
        <thead><tr><th scope="col">Receipt ID</th><th scope="col">Submitted</th><th scope="col">Location</th><th scope="col">Status</th><th scope="col"><span className="sr-only">Open</span></th></tr></thead>
        <tbody>{queue.items.map(item => <tr key={item.reportId}>
          <td className="mono whitespace-nowrap">{item.reportId}{item.trackingNumber && <span className="tracking">{item.trackingNumber}</span>}</td>
          <td className="whitespace-nowrap text-sm">{when(item.submittedAtUtc, fullDate)}</td>
          <td className="location-cell">{item.location}</td>
          <td><Badge status={item.status} /></td>
          <td><Button kind="quiet" onClick={() => open(item.reportId)} aria-label={"Open submission " + item.reportId}>Open</Button></td>
        </tr>)}</tbody></table></div>}
    <Pager offset={offset} setOffset={setOffset} count={queue.items.length} />
  </section>;
}

function Submission({ id, call, categories, onFiled, notify, onChanged, close }) {
  const [report, setReport] = useState(null);
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const [decision, setDecision] = useState("Approved");
  const [category, setCategory] = useState("");
  const [coordinates, setCoordinates] = useState({ latitude: "", longitude: "" });
  const path = "/api/staff/incident-intake/" + encodeURIComponent(id);
  const load = useCallback(signal => call(path, { signal }).then(setReport).catch(failure => {
    if (failure.name === "AbortError") return;
    setError(failure.status === 404 ? "No submission has this receipt ID. Check the ID with the resident." : failure.message);
  }), [call, path]);
  useEffect(() => {
    const controller = new AbortController();
    load(controller.signal);
    return () => controller.abort();
  }, [load]);
  async function act(operation) {
    if (busy) return;
    setBusy(true);
    setError("");
    try {
      await operation();
      onChanged();
      await load();
    } catch (failure) {
      setError(failure.message);
    } finally {
      setBusy(false);
    }
  }
  const review = event => {
    event.preventDefault();
    act(async () => {
      await call(path + "/review", { method: "POST", data: { decision, categoryId: decision === "Approved" ? Number(category) : null } });
      notify(decision === "Approved" ? "Submission approved." : "Submission rejected.");
    });
  };
  const convert = event => {
    event.preventDefault();
    act(async () => {
      const { latitude, longitude } = coordinates;
      if (Boolean(latitude) !== Boolean(longitude)) throw new Error("Enter both latitude and longitude, or leave both empty.");
      const receipt = await call(path + "/convert", { method: "POST",
        data: latitude ? { latitude: Number(latitude), longitude: Number(longitude) } : undefined });
      try { onFiled(await call("/api/BlotterRecords/" + receipt.recordId)); } catch { /* the register refreshes on reload */ }
      notify("Blotter record " + receipt.trackingNumber + " filed.");
    });
  };
  const categoryName = report?.review?.categoryId && categories.find(c => c.categoryId === report.review.categoryId)?.name;
  return <section className="panel padded" aria-labelledby="submission-heading">
    <div className="panel-heading" style={{ padding: 0, border: 0 }}>
      <div><h2 id="submission-heading">Resident submission</h2><p className="mono">{id}</p></div>
      <Button kind="quiet" icon="close" onClick={close} disabled={busy}>Close</Button></div>
    {error && <p className="error" role="alert">{error}</p>}
    {!report && !error && <p className="hint" role="status">Loading submission…</p>}
    {report && <>
      <dl className="submission-facts">
        <div><dt>Status</dt><dd><Badge status={report.status} /></dd></div>
        <div><dt>Incident date</dt><dd>{when(report.incidentDateUtc, fullDate)}</dd></div>
        <div><dt>Submitted</dt><dd>{when(report.submittedAtUtc, fullDate)}</dd></div>
        <div><dt>Location</dt><dd>{report.location}</dd></div>
        {categoryName && <div><dt>Category</dt><dd>{categoryName}</dd></div>}
        {report.trackingNumber && <div><dt>Blotter tracking no.</dt><dd className="mono">{report.trackingNumber}</dd></div>}
      </dl>
      <h3 className="submission-label">Resident's account</h3>
      <p className="narrative whitespace-pre-line">{report.narrative}</p>
      {report.status === "Submitted" && <form onSubmit={review} className="submission-step">
        <h3>Record a decision</h3><p className="hint">The review decision is final. Approval needs a filing category.</p>
        <div className="form-grid">
          <div className="form-field"><label htmlFor="intake-decision">Decision</label>
            <select id="intake-decision" value={decision} onChange={event => setDecision(event.target.value)}>
              <option>Approved</option><option>Rejected</option></select></div>
          {decision === "Approved" && <div className="form-field"><label htmlFor="intake-category">Incident category</label>
            <select id="intake-category" required value={category} onChange={event => setCategory(event.target.value)}>
              <option value="">Choose a category</option>{categories.map(c => <option key={c.categoryId} value={c.categoryId}>{c.name}</option>)}</select></div>}
        </div>
        <Button kind="primary" type="submit" icon="check" disabled={busy}>{busy ? "Saving…" : "Save review decision"}</Button>
      </form>}
      {report.status === "Approved" && <form onSubmit={convert} className="submission-step">
        <h3>Convert to a formal blotter</h3><p className="hint">Creates a Pending blotter assigned to you. Coordinates are optional.</p>
        <div className="form-grid">
          {["latitude", "longitude"].map(name => <div className="form-field" key={name}><label htmlFor={"intake-" + name}>{name[0].toUpperCase() + name.slice(1)}</label>
            <input id={"intake-" + name} type="number" step="any" min={name === "latitude" ? -90 : -180} max={name === "latitude" ? 90 : 180}
              value={coordinates[name]} onChange={event => setCoordinates(previous => ({ ...previous, [name]: event.target.value }))} /></div>)}
        </div>
        <Button kind="primary" type="submit" icon="file" disabled={busy}>{busy ? "Filing…" : "File formal blotter"}</Button>
      </form>}
    </>}
  </section>;
}

function Residents({ call, notify }) {
  const [all, setAll] = useState(false);
  const [offset, setOffset] = useState(0);
  const [busy, setBusy] = useState(null);
  const [error, setError] = useState("");
  const residents = usePaged(call, "/api/staff/residents?" + new URLSearchParams({ includeVerified: all, offset, limit: pageSize }), []);
  async function verify(resident) {
    setBusy(resident.residentId);
    setError("");
    try {
      await call("/api/staff/residents/" + resident.residentId + "/verify", { method: "POST" });
      notify(resident.firstName + " " + resident.lastName + " can now report incidents.");
      residents.reload();
    } catch (failure) {
      setError(failure.message);
    } finally {
      setBusy(null);
    }
  }
  return <section className="panel">
    <div className="panel-heading"><div><h2>Resident accounts</h2><p>Check identity and address at the desk before approving. Only approved residents can report incidents.</p></div>
      <label className="check-inline"><input type="checkbox" checked={all} onChange={event => { setAll(event.target.checked); setOffset(0); }} /> Include approved</label></div>
    {error && <p className="error px-5" role="alert">{error}</p>}
    {residents.error ? <p className="error px-5" role="alert">{residents.error} <Button kind="quiet" onClick={residents.reload}>Try again</Button></p>
      : residents.loading && !residents.items.length ? <p className="hint px-5" role="status">Loading residents…</p>
      : !residents.items.length ? <div className="empty"><h3>No accounts waiting</h3>New resident registrations appear here.</div>
      : <div className="table-wrap"><table>
        <thead><tr><th scope="col">Name</th><th scope="col">Address</th><th scope="col">Contact</th><th scope="col">Status</th><th scope="col"><span className="sr-only">Action</span></th></tr></thead>
        <tbody>{residents.items.map(resident => <tr key={resident.residentId}>
          <td className="whitespace-nowrap">{resident.lastName}, {resident.firstName}</td>
          <td className="location-cell">{resident.address}</td>
          <td className="whitespace-nowrap text-sm">{resident.contactNumber || "—"}</td>
          <td><Badge status={resident.verificationStatus} /></td>
          <td>{resident.verificationStatus === "Pending" ? <Button kind="primary" icon="check" disabled={busy !== null}
            onClick={() => verify(resident)}>{busy === resident.residentId ? "Approving…" : "Approve"}</Button>
            : <span className="hint text-sm">{when(resident.verifiedAtUtc, { year: "numeric" })}</span>}</td>
        </tr>)}</tbody></table></div>}
    <Pager offset={offset} setOffset={setOffset} count={residents.items.length} />
  </section>;
}

