import React, { useEffect, useRef, useState } from "react";
import { api, when } from "./api";
import { Brand } from "./shell";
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
  return <section ref={panel} aria-labelledby="trends-heading">
    <h2 id="trends-heading">Public incident trends</h2>
    <div className="panel padded">
      <p id="analytics-status" role="status" className="hint" style={{ margin: 0 }}>Loading public incident aggregates…</p>
      <div id="analytics-content" hidden>
        <p id="analytics-demo" hidden className="notice">Demo analytics. Areas and counts are illustrative.</p>
        <div className="form-field" style={{ maxWidth: 320 }}>
          <label htmlFor="analytics-period">Reporting period</label><select id="analytics-period" />
        </div>
        <div className="analytics-grid" style={{ marginTop: 0 }}>
          <div className="min-w-0">
            <h3>Reporting area map</h3>
            <div id="analytics-map" className="map-frame" role="group" aria-label="Map of public reporting areas" />
            <p className="hint">Zero and small counts are shown as withheld to protect residents.</p>
          </div>
          <div className="min-w-0">
            <h3>Published counts</h3>
            <div className="panel"><div className="table-wrap"><table aria-label="Published counts for the selected period">
              <thead><tr><th scope="col">Reporting area</th><th scope="col">Published count</th></tr></thead>
              <tbody id="analytics-rows" />
            </table></div></div>
          </div>
          <div className="min-w-0"><h3>Counts by area</h3><canvas id="analytics-areas" role="img" aria-label="Published counts by area for the selected period" /></div>
          <div className="min-w-0"><h3>Trends by reporting period</h3><canvas id="analytics-trend" role="img" aria-label="Published counts by area across reporting periods" /></div>
        </div>
      </div>
    </div>
  </section>;
}

function Advisory({ advisory }) {
  const active = advisory.active;
  const level = String(active?.severity || "Info").toLowerCase();
  return <section aria-labelledby="safety-advisory" className={"advisory" + (active ? " " + level : "")}>
    <Icon name={active ? (level === "info" ? "bell" : "alert") : "shield"} />
    <div role="status">
      <h2 id="safety-advisory">{active ? (active.severity || "Info") + " safety advisory" : "Safety advisory"}</h2>
      {active ? <>
        <p>{active.message}</p>
        <small>Posted {when(active.datePosted, { year: "numeric", hour: "2-digit", minute: "2-digit" })}</small>
      </> : <p>{advisory.status}</p>}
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
  return <div className="kiosk">
    <header className="kiosk-header">
      <div className="kiosk-wrap">
        <div className="kiosk-bar"><Brand href="/kiosk.html" /><a className="staff" href="/index.html">Staff sign-in</a></div>
        <div className="kiosk-hero">
          <h1>Barangay Malanday public safety kiosk</h1>
          <p>Official safety advisories and emergency hotlines for residents. In an emergency, call a hotline below.</p>
        </div>
      </div>
    </header>
    <main id="main">
      <Advisory advisory={advisory} />
      <section aria-labelledby="hotline-heading">
        <h2 id="hotline-heading">Emergency hotlines</h2>
        {directory?.demo && <p className="notice">Demo directory. These numbers are fictional.</p>}
        {directory?.contacts.length ? <ul className="hotlines">
          {directory.contacts.map(contact => <li key={contact.category}><div className="hotline">
            <div><strong>{contact.agency}</strong><span>{contact.category} · {contact.availability}</span></div>
            {/^tel:\+?\d+$/.test(contact.dialUrl) ? <a className="call-button" href={contact.dialUrl}
              aria-label={"Call " + contact.agency + " at " + contact.phoneNumber}><Icon name="phone" />{contact.phoneNumber}</a>
              : <span className="mono">{contact.phoneNumber}</span>}
          </div></li>)}
        </ul> : <div className="panel padded"><p role="status" className="hint" style={{ margin: 0 }}>{directoryError ? "The hotline directory is temporarily unavailable."
          : directory ? "No barangay-approved hotline numbers are listed yet." : "Loading emergency contacts…"}</p></div>}
      </section>
      <PublicTrends />
    </main>
    <footer className="kiosk-wrap"><div className="kiosk-footer">BlotterSync · Barangay Malanday. Published counts are aggregated and never identify residents.</div></footer>
  </div>;
}
