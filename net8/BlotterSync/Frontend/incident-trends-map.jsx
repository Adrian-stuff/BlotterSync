import React, { useEffect, useRef, useState } from "react";
import { mountDensityMap } from "../wwwroot/incident-density-map.js";
import "../wwwroot/vendor/leaflet-1.9.4/leaflet.css";

const mapDays = 84;
const number = new Intl.NumberFormat("en-PH");

function startOfRecentPeriod(through) {
  const date = new Date(through + "T00:00:00Z");
  date.setUTCDate(date.getUTCDate() - (mapDays - 1));
  return date.toISOString().slice(0, 10);
}

export function IncidentTrendsMap({ call, current, allDates, category, demo }) {
  const from = allDates ? startOfRecentPeriod(current.end) : current.start;
  const through = current.end;
  const query = new URLSearchParams({ from, through });
  if (category) query.set("categoryId", category);
  const path = "/api/staff/incident-density?" + query;
  const [response, setResponse] = useState(null);
  const active = response?.path === path ? response : null;

  useEffect(() => {
    const controller = new AbortController();
    call(path, { signal: controller.signal })
      .then(data => {
        if (!controller.signal.aborted) setResponse({ path, data });
      })
      .catch(() => {
        if (!controller.signal.aborted) setResponse({ path });
      });
    return () => controller.abort();
  }, [call, path]);

  const coverage = active?.data?.coverage;
  const cells = active?.data?.cells;
  let status = "Loading incident density…";
  if (active) {
    if (!coverage || coverage.spatialStatus === "Unavailable") {
      status = "Location data is temporarily unavailable.";
    } else if (coverage.spatialStatus === "NotConfigured") {
      status = "PostGIS location data is not configured for this server.";
    } else {
      const mapped = number.format(coverage.mappedIncidents);
      const verified = number.format(coverage.matchingIncidents);
      status = mapped + " mapped of " + verified + " verified incidents.";
    }
  }

  return <section className="standalone-panel min-w-0" aria-labelledby="trends-density-title">
    <h3 id="trends-density-title" className="m-0 text-base">Incident density map</h3>
    <p className="mt-2 mb-0 text-sm text-desk-muted">
      {allDates ? "Map shows the last 12 weeks. " : ""}
      Each square groups linked locations into a 0.005° grid cell. Darker squares show more incidents.
    </p>
    {demo && <p className="mt-2 mb-0 text-sm font-medium text-desk-muted">Synthetic demo data</p>}
    <p className="mt-2 mb-0 text-sm font-medium" role="status">{status}</p>
    {cells?.length > 0 && <DensityMap key={path} cells={cells} />}
  </section>;
}

function DensityMap({ cells }) {
  const element = useRef(null);
  const [failed, setFailed] = useState(false);
  useEffect(() => {
    const controller = new AbortController();
    let unmount;
    mountDensityMap(element.current, cells, controller.signal)
      .then(cleanup => {
        if (controller.signal.aborted) cleanup?.();
        else unmount = cleanup;
      })
      .catch(() => {
        if (!controller.signal.aborted) setFailed(true);
      });
    return () => {
      controller.abort();
      unmount?.();
    };
  }, [cells]);

  return failed
    ? <p className="mt-3 mb-0 text-sm" role="status">The map could not load. Try refreshing the trends.</p>
    : <div ref={element} className="map-frame isolate mt-4" role="group" aria-label="Mapped incident counts by grid cell" />;
}
