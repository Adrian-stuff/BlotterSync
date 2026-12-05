import { lazy, Suspense } from 'react';
import { Activity, ArrowUpRight, Bell, FilePenLine, Phone } from 'lucide-react';
import { useResource, manilaDate } from './api';
import { Badge, Link, Page, State } from './ui';

const PublicCharts = lazy(() => import('./Charts').then(module => ({ default: module.PublicCharts })));
const HistoricalCrimeChart = lazy(() => import('./Charts').then(module => ({ default: module.HistoricalCrimeChart })));

// Valenzuela City Ecological Profile 2025, table 116. Its citywide totals match the index-crime row in table 113.
const malandayCrimeCounts = [
  { year: 2021, total: 12 },
  { year: 2022, total: 13 },
  { year: 2023, total: 15 },
  { year: 2024, total: 17 },
  { year: 2025, total: 9 },
];
const crimeCountsSource = 'https://drive.google.com/file/d/1Q3xbHLQvQ_2OQPHFfYeD4hFsRHZHO2n5/view';

export function Advisories({ compact = false }) {
  const notices = useResource('Announcements/Published');
  return <State resource={notices} empty="There are no active advisories.">{items =>
    <ul className="advisory-list">{(compact ? items.slice(0, 2) : items).map((item, index) =>
      <li key={item.datePosted + index} className="advisory">
        <div className="flex flex-wrap items-center gap-3"><Badge>{item.severity}</Badge>
          <span className="muted text-sm">{manilaDate(item.datePosted)}</span></div>
        <p className="preserve">{item.message}</p>
        {!compact && item.expiresAtUtc && <small className="muted">Expires {manilaDate(item.expiresAtUtc)} Manila time</small>}
      </li>)}</ul>
  }</State>;
}

export function Home() {
  return <>
    <section className="hero" data-enter>
      <div className="wrap hero-grid">
        <div className="hero-copy">
          <p className="eyebrow">Barangay Malanday</p>
          <h1>Public safety portal</h1>
          <p className="hero-lead">Find local emergency contacts or report an incident to the barangay desk.</p>
          <div className="actions">
            <Link to="/hotlines" primary><Phone size={18} aria-hidden="true" /> Find emergency contacts</Link>
            <Link to="/resident"><FilePenLine size={18} aria-hidden="true" /> Report an incident</Link>
          </div>
        </div>
        <div className="app-frame panel" data-moment="safety-board">
          <div className="board-head">
            <span className="icon-box"><Bell size={18} aria-hidden="true" /></span>
            <h2>Latest advisories</h2>
          </div>
          <Advisories compact />
          <a href="#/advisories" className="board-link">See all advisories <ArrowUpRight size={18} aria-hidden="true" /></a>
        </div>
      </div>
    </section>
    <div className="wrap public-shortcuts">
      <a href="#/trends"><Activity size={23} aria-hidden="true" /><span><strong>Incident map and trends</strong><small>See published area and time summaries.</small></span><ArrowUpRight size={18} aria-hidden="true" /></a>
      <a href="#/resident"><FilePenLine size={23} aria-hidden="true" /><span><strong>Resident services</strong><small>Check verification or look up a submission.</small></span><ArrowUpRight size={18} aria-hidden="true" /></a>
    </div>
  </>;
}

export function PublicPage({ route }) {
  if (route === '/advisories') return <Page label="Public safety" title="Safety advisories" back="/">
    <div className="panel"><Advisories /></div>
  </Page>;
  if (route === '/trends') return <Trends />;
  return <Hotlines />;
}

function Hotlines() {
  const directory = useResource('emergency-hotlines');
  return <Page label="Public safety" title="Emergency contacts" back="/">
    <State resource={directory} empty="No emergency contacts are available.">{data => <>
      {data.demo && <p className="notice">Demo directory. These fictional numbers are for testing only.</p>}
      {!data.contacts.length ? <p className="notice" role="status">No approved emergency contacts are available yet.</p> :
        <div className="card-grid">{data.contacts.map(item =>
          <article className="panel contact" key={item.agency + item.phoneNumber}>
            <Badge>{item.category}</Badge><h2>{item.agency}</h2><p>{item.availability}</p>
            <a href={item.dialUrl} className="button secondary"><Phone size={16} aria-hidden="true" /> Call {item.phoneNumber}</a>
            {item.sourceUrl && <p><a href={item.sourceUrl} className="board-link">Official listing</a></p>}
          </article>)}</div>}
    </>}</State>
  </Page>;
}

function Trends() {
  const feed = useResource('public/incident-analytics');
  const release = feed.error?.status === 404 ? { data: [] } : feed;
  return <Page label="Public safety" title="Incident map and trends" back="/">
    <section className="panel stack" aria-labelledby="historical-crime-title">
      <h2 id="historical-crime-title">Historical reported crime in Barangay Malanday</h2>
      <p className="muted">Annual index-crime counts from the Philippine National Police, Valenzuela City. This historical series is separate from current barangay blotter releases.</p>
      <Suspense fallback={<p className="notice" role="status">Loading chart…</p>}>
        <HistoricalCrimeChart counts={malandayCrimeCounts} />
      </Suspense>
      <dl className="periods" aria-label="Annual police-recorded crime counts">
        {malandayCrimeCounts.map(({ year, total }) => <div key={year}><dt>{year}</dt><dd>{total}</dd></div>)}
      </dl>
      <p><a href={crimeCountsSource} className="board-link">Valenzuela City Ecological Profile 2025, table 116 (page 130)</a></p>
    </section>
    <State resource={release} empty="There are no published barangay blotter releases yet.">{data => <>
      {data.demo && <p className="notice">Demo data. These counts are synthetic.</p>}
      <div className="panel">
        <h2>Published incident counts</h2>
        <p className="muted mb-4">Counts below {data.minimumCount} are withheld.</p>
        <Suspense fallback={<p className="notice" role="status">Loading charts…</p>}><PublicCharts data={data} /></Suspense>
      </div>
    </>}</State>
  </Page>;
}
