import { useState } from 'react';
import { api, manilaDate, manilaInput, useResource } from './api';
import { ActionForm, Badge, Field, Link, Page, Row, State, Category, Coordinates, readCoordinates, selects } from './ui';

const intake = 'staff/incident-intake';
const staffIntake = '/staff/intake';

export function Administration({ area, ...props }) {
  if (area === 'mediation') return <Mediation {...props} />;
  if (area === 'advisories') return <AdvisoryDesk {...props} />;
  return props.id ? <IntakeDetail {...props} /> : <IntakeQueue {...props} />;
}

function IntakeQueue({ token }) {
  const [offset, setOffset] = useState(0);
  const [reviewed, setReviewed] = useState(false);
  const queue = useResource(intake + '?' + new URLSearchParams({ offset, includeReviewed: reviewed }), token);
  return <Page label="Administrator" title="Incident intake" back="/staff">
    <div className="panel">
      <label className="check"><input type="checkbox" checked={reviewed}
        onChange={event => { setReviewed(event.target.checked); setOffset(0); }} /> Include reviewed submissions</label>
      <State resource={queue} empty="No submissions on this page.">{items =>
        <div className="list">{items.map(item => <Row key={item.reportId} to={staffIntake + '/' + item.reportId}
          title={item.location} subtitle={manilaDate(item.submittedAtUtc) + ' · ' + item.reportId} status={item.status} />)}</div>
      }</State>
      <div className="actions mt-4">
        {offset > 0 && <button className="button secondary" onClick={() => setOffset(offset - 25)}>Previous page</button>}
        {queue.data?.length === 25 && <button className="button secondary" onClick={() => setOffset(offset + 25)}>Next page</button>}
      </div>
    </div>
  </Page>;
}

function IntakeDetail({ id, token }) {
  const path = intake + '/' + encodeURIComponent(id);
  const item = useResource(path, token);
  const categories = useResource('Categories');
  const [decision, setDecision] = useState('Approved');
  const [feedback, setFeedback] = useState('');
  return <Page label="Administrator" title="Review a submission" back={staffIntake}>
    {feedback && <p className="notice success" role="status">{feedback}</p>}
    <State resource={item} empty="This submission is unavailable.">{report =>
      <div className="stack">
        <section className="panel"><Badge>{report.status}</Badge>
          <h2 className="mt-3">{report.location}</h2><p className="muted">{manilaDate(report.incidentDateUtc)} Manila time</p>
          <p className="preserve mt-3">{report.narrative}</p>
        </section>
        {report.status === 'Submitted' && <section className="panel">
          <h2>Record a decision</h2><p className="muted">The review decision is final.</p>
          <ActionForm label="Save review decision" action={async fields => {
            await api(path + '/review', { token, method: 'POST', body: {
              decision, categoryId: decision === 'Approved' ? Number(fields.categoryId) : null,
            } });
            setFeedback('Review decision saved.');
            item.retry();
          }}>
            <Field name="decision" label="Decision" value={decision} options={selects(['Approved', 'Rejected'])}
              onChange={event => setDecision(event.target.value)} />
            {decision === 'Approved' && <Category categories={categories} />}
          </ActionForm>
        </section>}
        {report.status === 'Approved' && <section className="panel">
          <h2>Convert to a formal blotter</h2>
          <ActionForm label="Convert submission" action={async fields => {
            await api(path + '/convert', { token, method: 'POST', body: readCoordinates(fields) });
            setFeedback('Formal blotter created.');
            item.retry();
          }}><Coordinates /></ActionForm>
        </section>}
        {report.formalRecordId && <Link primary to={'/staff/cases/' + report.formalRecordId}>Open formal blotter</Link>}
      </div>
    }</State>
  </Page>;
}

function AdvisoryDesk({ token }) {
  const records = useResource('Announcements/Manage', token);
  const [editing, setEditing] = useState(null);
  const [feedback, setFeedback] = useState('');
  const save = (path, method, message) => async body => {
    await api(path, { token, method, body });
    setEditing(null);
    setFeedback(message);
    records.retry();
  };
  return <Page label="Administrator" title="Manage advisories" back="/staff">
    {feedback && <p className="notice success" role="status">{feedback}</p>}
    <div className="stack">
      <section className="panel form-panel">
        <h2>{editing ? 'Edit draft' : 'New draft'}</h2>
        <ActionForm key={editing?.announcementId ?? feedback} label="Save draft" action={fields => save(
          'Announcements' + (editing ? '/' + editing.announcementId : ''), editing ? 'PUT' : 'POST', 'Draft saved.',
        )({ ...fields, expiresAtUtc: manilaInput(fields.expiresAtUtc) })}>
          <Field name="message" label="Advisory message" type="textarea" maxLength={500} defaultValue={editing?.message} />
          <Field name="severity" label="Severity" options={selects(['Info', 'Warning', 'Critical'])} defaultValue={editing?.severity} />
          <Field name="expiresAtUtc" label="Expiration date and time (Manila)" type="datetime-local"
            defaultValue={editing?.expiresAtUtc && new Date(new Date(editing.expiresAtUtc).getTime() + 28800000).toISOString().slice(0, 16)} />
        </ActionForm>
        {editing && <button className="button secondary mt-3" onClick={() => setEditing(null)}>Cancel editing</button>}
      </section>
      <section className="panel"><h2>Advisory history</h2>
        <State resource={records} empty="No advisories have been created.">{items =>
          <ul className="divide-y divide-slate-200">{items.map(item => <li className="advisory" key={item.announcementId}>
            <div className="flex gap-2"><Badge>{item.stage}</Badge><Badge>{item.severity}</Badge></div>
            <p className="preserve">{item.message}</p>
            {item.expiresAtUtc && <p className="muted">Expires {manilaDate(item.expiresAtUtc)} Manila time</p>}
            {item.stage === 'Draft' && <div className="actions">
              <button className="button secondary" onClick={() => { setEditing(item); document.querySelector('[name=message]')?.focus(); }}>Edit draft</button>
              <ActionForm label="Mark as reviewed" action={() => save('Announcements/' + item.announcementId + '/Review', 'POST', 'Advisory reviewed.')()} />
            </div>}
            {item.stage === 'Reviewed' && <ActionForm label="Publish advisory" action={() => save('Announcements/' + item.announcementId + '/Publish', 'POST', 'Advisory published.')()} />}
          </li>)}</ul>
        }</State>
      </section>
    </div>
  </Page>;
}

function Mediation({ id, token, record }) {
  const path = 'BlotterRecords/' + id + '/mediation';
  const history = useResource(path, token);
  const [feedback, setFeedback] = useState('');
  const archived = record.status === 'Archived';
  const send = (suffix, method, message, transform = fields => fields) => async fields => {
    await api(path + '/hearings' + suffix, { token, method, body: transform(fields) });
    setFeedback(message);
    history.retry();
  };
  const schedule = fields => ({ ...fields, startsAt: manilaInput(fields.startsAt) });
  const parties = [record.complainantId ? 'Complainant' : null, record.respondentId ? 'Respondent' : null].filter(Boolean);
  return <div className="stack mt-5">
    {feedback && <p className="notice success" role="status">{feedback}</p>}
    {!archived && <details><summary>Schedule a hearing</summary>
      <ActionForm label="Schedule hearing" action={send('', 'POST', 'Hearing scheduled.', schedule)}><ScheduleFields /></ActionForm>
    </details>}
    <State resource={history} empty="No hearing history is available.">{data => <>
      {!data.hearings.length && <p className="notice">No hearings have been scheduled.</p>}
      {data.hearings.map(hearing => <div key={hearing.id} className="advisory">
        <h3>{manilaDate(hearing.startsAtUtc)} Manila time</h3><p>{hearing.venue}</p>
        {hearing.outcome && <p className="preserve">{hearing.outcome}</p>}
        {!archived && !hearing.outcome && <>
          <details><summary>Reschedule hearing</summary>
            <ActionForm label="Save new schedule" action={send('/' + hearing.id + '/schedule', 'PUT', 'Hearing rescheduled.', schedule)}><ScheduleFields /></ActionForm>
          </details>
          {parties.length > 0 && <details><summary>Record a summons</summary>
            <ActionForm label="Record summons" action={send('/' + hearing.id + '/summons', 'POST', 'Summons recorded.')}>
              <Field name="party" label="Party" options={selects(parties)} />
            </ActionForm>
          </details>}
          <details><summary>Record the outcome</summary>
            <ActionForm label="Close hearing with outcome" action={send('/' + hearing.id + '/outcome', 'PUT', 'Outcome recorded.')}>
              <Field name="outcome" label="Outcome" type="textarea" maxLength={4000} />
            </ActionForm>
          </details>
        </>}
      </div>)}
      {data.summons.length > 0 && <div><h3>Summons records</h3><ul className="periods">
        {data.summons.map(item => <li key={item.id}>{item.party} · {manilaDate(item.hearingStartsAtUtc)} · {item.venue}</li>)}
      </ul></div>}
      {data.changes.length > 0 && <div><h3>Case history</h3><ul className="periods">
        {data.changes.map(change => <li key={change.id}>{change.action} · Officer {change.officerId} · {manilaDate(change.changedAtUtc)}</li>)}
      </ul></div>}
    </>}</State>
  </div>;
}

function ScheduleFields() {
  return <div className="form-grid">
    <Field name="startsAt" label="Hearing date and time (Manila)" type="datetime-local" />
    <Field name="venue" label="Venue" maxLength={200} />
  </div>;
}
