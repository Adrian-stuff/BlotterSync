import { useEffect, useId, useRef, useState } from 'react';
import L from 'leaflet';
import Chart from 'chart.js/auto';
import 'leaflet/dist/leaflet.css';

const colors = ['#1a4be0', '#1d6b45', '#b06f00', '#a3242f'];
const labelHour = hour => String(hour).padStart(2, '0') + ':00';
const count = (period, id) => period.cells.find(cell => cell.areaId === id)?.count ?? null;

function AreaMap({ areas, label }) {
  const container = useRef(null);
  useEffect(() => {
    const map = L.map(container.current, {
      scrollWheelZoom: false, keyboard: false, dragging: false, touchZoom: false,
      doubleClickZoom: false, boxZoom: false, zoomControl: false, attributionControl: false,
    });
    const group = L.featureGroup().addTo(map);
    const max = Math.max(1, ...areas.map(area => area.count ?? 0));
    for (const area of areas) {
      const tip = document.createElement('span');
      tip.textContent = area.label + ' · ' + (area.count ?? 'Withheld');
      L.rectangle([[area.south, area.west], [area.north, area.east]], {
        color: area.count == null ? '#8a909b' : colors[0],
        fillOpacity: area.count == null ? .12 : .22 + .58 * area.count / max,
        weight: 2,
      }).bindTooltip(tip).addTo(group);
    }
    map.fitBounds(group.getBounds(), { padding: [16, 16], maxZoom: 14, animate: false });
    const observer = new ResizeObserver(() => {
      map.invalidateSize();
      map.fitBounds(group.getBounds(), { padding: [16, 16], maxZoom: 14, animate: false });
    });
    observer.observe(container.current);
    return () => { observer.disconnect(); map.remove(); };
  }, [areas]);
  return <div className="analytics-map" ref={container} role="img" aria-label={label} />;
}

function CountChart({ type, data, label }) {
  const canvas = useRef(null);
  useEffect(() => {
    const chart = new Chart(canvas.current, { type, data, options: {
      responsive: true, maintainAspectRatio: false, animation: false,
      color: '#2e323a',
      plugins: { legend: { labels: { color: '#2e323a' } } },
      scales: {
        x: { ticks: { color: '#5c6370' }, grid: { color: '#e4e4e0' } },
        y: { beginAtZero: true, ticks: { precision: 0, color: '#5c6370' }, grid: { color: '#e4e4e0' } },
      },
    } });
    return () => chart.destroy();
  }, [type, data]);
  return <div className="analytics-chart"><canvas ref={canvas} role="img" aria-label={label} /></div>;
}

export function HistoricalCrimeChart({ counts }) {
  return <CountChart type="line" label="Annual police-recorded index crimes in Barangay Malanday. Counts are listed below." data={{
    labels: counts.map(({ year }) => year),
    datasets: [{ label: 'Police-recorded index crimes', data: counts.map(({ total }) => total), borderColor: colors[0] }],
  }} />;
}

export function PublicCharts({ data }) {
  const selectId = useId();
  const [periodId, setPeriod] = useState(data.periods.at(-1)?.id);
  const period = data.periods.find(item => item.id === periodId);
  if (!period || !data.areas.length) return <p className="notice">There are no published incident statistics yet.</p>;
  const areas = data.areas.map(area => ({ ...area, count: count(period, area.id) }));
  return <div className="stack">
    <div className="field max-w-sm"><label htmlFor={selectId}>Reporting period</label>
      <select id={selectId} value={periodId} onChange={event => setPeriod(event.target.value)}>
        {data.periods.map(item => <option key={item.id} value={item.id}>{item.label}</option>)}
      </select>
    </div>
    <div className="card-grid">
      <div><h3>Reporting areas</h3><AreaMap areas={areas} label="Reporting area map. Counts are listed below." /></div>
      <div><h3>Incident trends</h3><CountChart type="line" label="Published counts by period. The data table is below." data={{
        labels: data.periods.map(item => item.label),
        datasets: areas.map((area, index) => ({ label: area.label, borderColor: colors[index % colors.length],
          data: data.periods.map(item => count(item, area.id)), spanGaps: false })),
      }} /></div>
    </div>
    <dl className="periods" aria-label={'Area counts for ' + period.label}>
      {areas.map(area => <div key={area.id}><dt>{area.label}</dt><dd>{area.count ?? 'Withheld'}</dd></div>)}
    </dl>
    <details><summary>View trend data</summary>
      {data.periods.map(item => <div key={item.id}><h3>{item.label}</h3><dl className="periods">
        {areas.map(area => <div key={area.id}><dt>{area.label}</dt><dd>{count(item, area.id) ?? 'Withheld'}</dd></div>)}
      </dl></div>)}
    </details>
  </div>;
}

export function StaffCharts({ data }) {
  const cells = data.cells.map(({ latitude, longitude, count }) => ({
    south: latitude - .0025, north: latitude + .0025, west: longitude - .0025, east: longitude + .0025,
    count, label: latitude + ', ' + longitude,
  }));
  return <div className="card-grid mt-4">
    <div><h3>Incidents by hour</h3><CountChart type="bar" label="Verified incidents by hour. Expand Hourly breakdown for counts." data={{
      labels: data.hours.map(bucket => labelHour(bucket.hour)),
      datasets: [{ label: 'Verified incidents', data: data.hours.map(bucket => bucket.count), backgroundColor: colors[0] }],
    }} /></div>
    <div><h3>Incident density</h3>{cells.length ? <AreaMap areas={cells} label="Staff density map. Expand Density grid counts for the data." /> :
      <p className="notice">No density cells are available for the selected period.</p>}</div>
  </div>;
}
