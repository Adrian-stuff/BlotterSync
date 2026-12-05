import React, { useEffect, useRef, useState } from "react";
import { api, when } from "./api";
import { Brand } from "./workspace";
import { Icon } from "./icons";
import { loadIncidentAnalytics } from "../wwwroot/public-analytics.js";

function PublicTrends() {
  const panel = useRef(null);
  useEffect(() => {
    const request = new AbortController();
    let destroy;
    loadIncidentAnalytics(panel.current, request.signal).then(cleanup => {
      if (request.signal.aborted) cleanup?.();
      else destroy = cleanup;
    });
    return () => { request.abort(); destroy?.(); };
  }, []);
  return <section ref={panel} className="standalone-panel">
    <h2 className="mt-0 text-lg">Public incident trends</h2>
    <p id="analytics-status" role="status">Loading public incident aggregates…</p>
    <div id="analytics-content" hidden>
      <p id="analytics-demo" hidden className="rounded-lg bg-amber-50 p-3 text-amber-900">Demo analytics. Areas and counts are illustrative.</p>
      <div className="standalone-field max-w-xs">
        <label htmlFor="analytics-period">Reporting period</label><select id="analytics-period" />
      </div>
      <h3>Reporting area map</h3>
      <div id="analytics-map" className="h-[270px] rounded-lg border border-desk-line bg-slate-100" role="group" aria-label="Map of public reporting areas" />
      <p className="text-sm text-desk-muted">Zero and small counts are shown as withheld.</p>
      <div className="table-wrap"><table aria-label="Published counts for the selected period">
        <thead><tr><th scope="col">Reporting area</th><th scope="col">Published count</th></tr></thead>
        <tbody id="analytics-rows" />
      </table></div>
      <div className="mt-5 grid gap-5 md:grid-cols-2">
        <div className="min-w-0"><h3>Counts by area</h3><canvas id="analytics-areas" role="img" aria-label="Published counts by area for the selected period" /></div>
        <div className="min-w-0"><h3>Trends by reporting period</h3><canvas id="analytics-trend" role="img" aria-label="Published counts by area across reporting periods" /></div>
      </div>
    </div>
  </section>;
}

export function Kiosk() {
  const [directory, setDirectory] = useState(null);
  const [directoryError, setDirectoryError] = useState(false);
  const [advisory, setAdvisory] = useState({ status: "Loading safety advisories…" });
  useEffect(() => {
    const request = new AbortController();
    const options = { signal: request.signal };
    api("/api/emergency-hotlines", options).then(setDirectory)
      .catch(error => { if (error.name !== "AbortError") setDirectoryError(true); });
    async function refreshAdvisory() {
      try {
        const active = await api("/api/Announcements/Active", options);
        setAdvisory({ active });
      } catch (error) {
        if (error.name !== "AbortError") {
          setAdvisory({ status: error.status === 404 ? "No active safety advisories." : "Safety advisories are temporarily unavailable." });
        }
      }
    }
    refreshAdvisory();
    const timer = setInterval(refreshAdvisory, 5000);
    return () => { request.abort(); clearInterval(timer); };
  }, []);
  return <main id="main" className="standalone-page">
    <header className="mb-8 flex flex-wrap items-center justify-between gap-4">
      <div className="rounded-lg bg-slate-800 px-4 py-3"><Brand /></div>
      <a href="/index.html">Staff sign-in</a>
    </header>
    <h1 className="standalone-title">Barangay Malanday public safety kiosk</h1>
    <section aria-labelledby="safety-advisory" className="standalone-panel my-5 border-l-4 border-l-desk-blue">
      <h2 id="safety-advisory" className="m-0 flex items-center gap-2 text-lg font-semibold"><Icon name="shield" />Safety advisory</h2>
      {advisory.active ? <div role="status">
        <p>{advisory.active.severity || "Info"} · {advisory.active.message}</p>
        <small className="text-desk-muted">Posted {when(advisory.active.datePosted, { year: "numeric", hour: "2-digit", minute: "2-digit" })}</small>
      </div> : <p role="status">{advisory.status}</p>}
    </section>
    <div className="grid gap-5">
      <section className="standalone-panel" aria-labelledby="hotline-heading">
        <h2 id="hotline-heading" className="mt-0 text-lg">Emergency hotlines</h2>
        {directory?.demo && <p className="rounded-lg bg-amber-50 p-3 text-amber-900">Demo directory. These numbers are fictional.</p>}
        {directory?.contacts.length ? <ul className="m-0 list-none divide-y divide-desk-line p-0">
          {directory.contacts.map(contact => <li key={contact.category} className="grid justify-items-start gap-1 py-3 sm:flex sm:flex-wrap sm:items-center sm:justify-between sm:gap-2">
            <div><strong>{contact.agency}</strong><span className="block text-sm text-desk-muted">{contact.category} · {contact.availability}</span></div>
            {/^tel:\+?\d+$/.test(contact.dialUrl) && <a className="inline-flex min-h-11 items-center font-semibold" href={contact.dialUrl}
              aria-label={"Call " + contact.agency + " at " + contact.phoneNumber}>{contact.phoneNumber}</a>}
          </li>)}
        </ul> : <p role="status">{directoryError ? "The hotline directory is temporarily unavailable."
          : directory ? "No barangay-approved hotline numbers are listed yet." : "Loading emergency contacts…"}</p>}
      </section>
      <PublicTrends />
    </div>
  </main>;
}
