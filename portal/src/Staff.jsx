import { lazy, Suspense, useState } from 'react';
import { api, downloadFile, manilaDate, manilaInput, useResource } from './api';
import { ActionForm, Badge, Field, Link, Page, Row, State, Category, Coordinates, readCoordinates, selects } from './ui';
import { Administration } from './Administration';

const cases = 'BlotterRecords';
const staff = '/staff';
const caseLink = id => staff + '/cases/' + id;
const StaffCharts = lazy(() => import('./Charts').then(module => ({ default: module.StaffCharts })));

export function Staff({ route, session }) {
  const { token, profile } = session;
  const admin = profile.role === 'Admin';
  const [area, id] = route.split('/').slice(2);
  if (area === 'analytics' && ['Officer', 'Admin'].includes(profile.role)) return <Analytics token={token} admin={admin} />;
  if (admin && ['intake', 'advisories'].includes(area)) return <Administration area={area} id={id} token={token} />;
  if (!['Officer', 'Admin'].includes(profile.role) || (area && area !== 'cases')) return <Page label="Staff workspace" title="Access restricted" back="/staff"><p className="notice">Your staff role cannot open this page.</p></Page>;
  if (id === 'new') return <Encode token={token} />;
  if (id) return <CaseDetail token={token} id={id} admin={admin} />;
  return <CaseList token={token} admin={admin} profile={profile} />;
}

function CaseList({ token, admin, profile }) {
  const [query, setQuery] = useState('');
  const records = useResource(cases + '?' + query, token);
  async function search(fields) {
    const params = new URLSearchParams();
    if (fields.trackingNumber.trim()) params.set('trackingNumber', fields.trackingNumber.trim());
    if (fields.incidentFrom) params.set('incidentFrom', fields.incidentFrom + 'T00:00:00+08:00');
    if (fields.incidentBefore) params.set('incidentBefore', fields.incidentBefore + 'T00:00:00+08:00');
    if (fields.includeArchived) params.set('includeArchived', 'true');
    const next = params.toString();
    if (next === query) records.retry();
    else setQuery(next);
  }
  return <Page label={'Staff workspace · ' + profile.role} title="Blotter records">
    <p className="muted">{admin ? 'Showing all assignments.' : 'Showing records assigned to you.'}</p>
    <div className="actions mt-4">
      <Link to={staff + '/cases/new'} primary>Encode a blotter</Link><Link to={staff + '/analytics'}>Incident analytics</Link>
      {admin && <><Link to={staff + '/intake'}>Review intake</Link><Link to={staff + '/advisories'}>Manage advisories</Link></>}
    </div>
    <section className="panel mt-5">
      <h2>Search case history</h2>
      <ActionForm label="Search records" action={search}>
        <div className="form-grid">
          <Field name="trackingNumber" label="Exact tracking number" optional />
          <Field name="incidentFrom" label="Incident date from (Manila)" type="date" optional />
          <Field name="incidentBefore" label="Incident date before (Manila)" type="date" optional />
          <label className="check"><input type="checkbox" name="includeArchived" /> Include archived records</label>
        </div>
      </ActionForm>
    </section>
    <section className="panel mt-5"><h2>Results</h2>
      <State resource={records} empty="No blotters match your search.">{items =>
        <div className="list">{items.map(record => <Row key={record.recordId} to={caseLink(record.recordId)}
          title={record.trackingNumber} subtitle={record.location + ' · ' + manilaDate(record.incidentDate)} status={record.status} />)}</div>
      }</State>
    </section>
  </Page>;
}

function Encode({ token }) {
  const categories = useResource('Categories');
  return <Page label="Staff workspace" title="Encode a blotter" back={staff}>
    <div className="panel form-panel">
      <ActionForm label="Create blotter" action={async fields => {
        const record = await api(cases, { token, method: 'POST', body: {
          categoryId: Number(fields.categoryId), location: fields.location, narrative: fields.narrative,
          incidentDate: new Date(manilaInput(fields.incidentDate)).toISOString(),
          complainantId: fields.complainantId ? Number(fields.complainantId) : null,
          respondentId: fields.respondentId ? Number(fields.respondentId) : null,
          coordinates: readCoordinates(fields),
        } });
        location.hash = caseLink(record.recordId);
      }}>
        <Category categories={categories} />
        <Field name="incidentDate" label="Incident date and time (Manila)" type="datetime-local" />
        <Field name="location" label="Incident location" maxLength={255} />
        <Field name="narrative" label="Narrative" type="textarea" maxLength={12000} />
        <div className="form-grid">
          <Field name="complainantId" label="Complainant resident ID" type="number" min="1" optional />
          <Field name="respondentId" label="Respondent resident ID" type="number" min="1" optional />
        </div>
        <Coordinates />
      </ActionForm>
    </div>
  </Page>;
}

function CaseDetail({ token, id, admin }) {
  const path = cases + '/' + encodeURIComponent(id);
  const record = useResource(path, token);
  const [mediation, setMediation] = useState(false);
  const [feedback, setFeedback] = useState('');
  const write = (suffix, method, body, message) => async () => {
    await api(path + suffix, { token, method, body });
    setFeedback(message);
    record.retry();
  };
  return <Page label="Staff workspace" title="Formal blotter" back={staff}>
    {feedback && <p role="status" className="notice success">{feedback}</p>}
    <State resource={record} empty="This record is unavailable.">{item =>
      <div className="stack">
        <section className="panel">
          <div className="flex flex-wrap gap-2"><Badge>{item.status}</Badge>{item.verifiedAtUtc && <Badge>Verified</Badge>}</div>
          <h2 className="mt-3">{item.trackingNumber}</h2><p>{item.location} · {manilaDate(item.incidentDate)} Manila time</p>
          {item.coordinates && <p className="muted">Linked point {item.coordinates.latitude}, {item.coordinates.longitude}</p>}
          <p className="preserve mt-3">{item.narrative}</p>
        </section>
        {item.status !== 'Archived' && <section className="panel">
          <h2>Update record</h2>
          <ActionForm label="Save changes" action={fields => write('', 'PUT', {
            narrative: fields.narrative, status: fields.status,
            resolutionDate: fields.resolutionDate ? new Date(manilaInput(fields.resolutionDate)).toISOString() : null,
          }, 'Record updated.')()}>
            <Field name="status" label="Status" defaultValue={item.status} options={selects(['Pending', 'Ongoing', 'Resolved', 'Dismissed'])} />
            <Field name="narrative" label="Narrative" defaultValue={item.narrative} type="textarea" maxLength={12000} />
            <Field name="resolutionDate" label="Resolution date and time (Manila)" type="datetime-local" optional />
            <p className="muted text-sm">Editing the narrative clears verification.</p>
          </ActionForm>
          <div className="actions mt-5">
            {!item.verifiedAtUtc && <ActionForm label="Verify record" action={write('/Verify', 'POST', undefined, 'Record verified.')} />}
            <details><summary>Archive options</summary>
              <p className="muted mt-2">Archiving keeps the record in case history and closes it to edits.</p>
              <ActionForm label="Archive record" action={write('/Archive', 'POST', undefined, 'Record archived.')} />
            </details>
          </div>
        </section>}
        {admin && <section className="panel">
          <h2>Lupon mediation</h2>
          <button className="button secondary" onClick={() => setMediation(!mediation)} aria-expanded={mediation}>{mediation ? 'Hide mediation history' : 'Open mediation history'}</button>
          {mediation && <Administration area="mediation" id={item.recordId} token={token} record={item} />}
        </section>}
      </div>
    }</State>
  </Page>;
}

function Analytics({ token, admin }) {
  const [query, setQuery] = useState('');
  const report = useResource(query && 'staff/incident-density?' + query, token);
  return <Page label="Staff workspace" title="Incident analytics" back={staff}>
    <div className="stack">
      <section className="panel">
        <h2>Density and peak hours</h2>
        <ActionForm label="Apply filters" action={fields => {
          const next = new URLSearchParams(fields).toString();
          if (next === query) report.retry();
          else setQuery(next);
        }}>
          <div className="form-grid"><Field name="from" label="From (Manila)" type="date" /><Field name="through" label="Through (Manila)" type="date" /></div>
        </ActionForm>
        {query && <div className="mt-5"><State resource={report} empty="No analytics were returned.">{data => <>
          <p>{data.filters.from} through {data.filters.through} · {data.filters.timeZone} · {data.filters.scope}</p>
          <p className="muted">{data.coverage.matchingIncidents} verified incidents · {data.coverage.mappedIncidents ?? 'Unavailable'} mapped</p>
          {data.peakHours.length ? <p>Peak hours {data.peakHours.map(hour => String(hour).padStart(2, '0') + ':00').join(', ')}</p> :
            <p className="notice">No incidents match this period.</p>}
          {data.coverage.matchingIncidents > 0 && <Suspense fallback={<p className="notice" role="status">Loading charts…</p>}>
            <StaffCharts data={data} />
          </Suspense>}
          {data.coverage.matchingIncidents > 0 && <details><summary>Hourly breakdown</summary><dl className="periods">
            {data.hours.map(({ hour, count }) => <div key={hour}><dt>{String(hour).padStart(2, '0')}:00</dt><dd>{count}</dd></div>)}
          </dl></details>}
          {data.cells.length > 0 && <details><summary>Density grid counts</summary><dl className="periods">
            {data.cells.map(cell => <div key={cell.latitude + ',' + cell.longitude}><dt>{cell.latitude}, {cell.longitude}</dt><dd>{cell.count}</dd></div>)}
          </dl></details>}
        </>}</State></div>}
      </section>
      {admin && <section className="panel">
        <h2>Administrative exports</h2>
        <ActionForm label="Download draft PDF" action={async ({ month }) => downloadFile(
          await api('staff/reports/monthly-incidents/' + month + '.pdf', { token, blob: true }),
          'Malanday_IncidentStatistics_' + month + '_Draft.pdf')}>
          <Field name="month" label="Reporting month (Manila)" type="month" />
        </ActionForm>
        <ActionForm label="Download records CSV" action={async () => downloadFile(await api(cases + '/Export', { token, blob: true }), 'Malanday_BlotterRecords.csv')} />
      </section>}
    </div>
  </Page>;
}
