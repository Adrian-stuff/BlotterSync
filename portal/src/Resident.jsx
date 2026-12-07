import { useState } from 'react';
import { api, manilaDate, manilaInput, useResource } from './api';
import { ActionForm, Badge, Field, Link, Page, Row, State } from './ui';

const reportIdPattern = '[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}';

export function Login({ kind, onLogin }) {
  const resident = kind === 'resident';
  return <Page label={resident ? 'Resident services' : 'Staff workspace'} title={resident ? 'Resident sign in' : 'Staff sign in'} back="/">
    <div className="panel form-panel">
      <ActionForm label="Sign in" action={async fields => {
        const result = await api(resident ? 'resident/login' : 'Auth/Login', { method: 'POST', body: fields });
        await onLogin(result.token, kind);
      }}>
        <Field name="username" label="Username" autoComplete="username" />
        <Field name="password" label="Password" type="password" autoComplete="current-password" />
      </ActionForm>
      {resident && <p className="mt-5"><a className="back" href="#/resident/register">Create a resident account</a></p>}
    </div>
  </Page>;
}

export function Register() {
  const [registered, setRegistered] = useState(false);
  return <Page label="Resident services" title="Create a resident account" back="/resident">
    <div className="panel form-panel">
      {registered ? <>
        <p className="notice success" role="status">Your account was created. Verification is pending.</p>
        <Link to="/resident" primary>Sign in</Link>
      </> : <ActionForm label="Create account" action={async fields => {
        await api('resident/register', { method: 'POST', body: fields });
        setRegistered(true);
      }}>
        <div className="form-grid">
          <Field name="firstName" label="First name" autoComplete="given-name" maxLength={100} />
          <Field name="lastName" label="Last name" autoComplete="family-name" maxLength={100} />
        </div>
        <Field name="address" label="Address" autoComplete="street-address" maxLength={255} />
        <Field name="contactNumber" label="Contact number" type="tel" autoComplete="tel" maxLength={20} optional />
        <p className="muted text-sm">Use 3–50 letters, numbers, periods, underscores or hyphens for your username.</p>
        <Field name="username" label="Username" autoComplete="username" pattern="[A-Za-z0-9._\-]{3,50}" />
        <Field name="password" label="Password (at least 8 characters)" type="password" autoComplete="new-password" minLength={8} maxLength={100} />
      </ActionForm>}
    </div>
  </Page>;
}

function CopyReceipt({ id }) {
  const [copied, setCopied] = useState(false);
  if (!navigator.clipboard) return null;
  return <button type="button" className="button secondary" onClick={async () => {
    try { await navigator.clipboard.writeText(id); setCopied(true); setTimeout(() => setCopied(false), 2000); } catch { /* clipboard blocked */ }
  }}>{copied ? 'Copied' : 'Copy receipt ID'}</button>;
}

const statusNote = {
  Submitted: 'Waiting for barangay staff to review your submission.',
  Approved: 'Approved. Staff will file it as a formal blotter.',
  Rejected: 'Staff could not accept this submission. Visit the barangay desk for help.',
  Converted: 'Filed as a formal blotter. Use the tracking number when you follow up at the barangay desk.',
};

// Latest time a resident can pick: now, in Manila time, as a datetime-local value.
const manilaNow = () => new Date(Date.now() + 8 * 3600000).toISOString().slice(0, 16);

export function Resident({ route, session }) {
  const { token } = session;
  const id = route.startsWith('/resident/receipt/') ? decodeURIComponent(route.split('/')[3] ?? '').trim().toLowerCase() : null;
  const report = useResource(id && 'resident/incident-reports/' + encodeURIComponent(id), token);
  // Re-read the profile so an approval made at the desk shows without signing in again.
  const fresh = useResource(id ? null : 'resident/profile', token);
  const profile = fresh.data ?? session.profile;
  const submissions = useResource(!id && route === '/resident' ? 'resident/incident-reports' : null, token);
  const [receipt, setReceipt] = useState(null);
  if (id) return <Page label="Resident services" title="Submission status" back="/resident">
    <div className="panel"><State resource={report} empty="This submission is unavailable.">{item => <>
      <Badge>{item.status}</Badge><h2 className="mt-3">{item.location}</h2>
      <p className="muted">{statusNote[item.status]}</p>
      {item.trackingNumber && <p className="mt-3">Blotter tracking number <strong className="receipt-id">{item.trackingNumber}</strong></p>}
      <p className="muted mt-3">Incident: {manilaDate(item.incidentDateUtc)} Manila time · Submitted: {manilaDate(item.submittedAtUtc)}</p>
      <p className="preserve mt-4">{item.narrative}</p>
      <p className="muted text-sm mt-4">Receipt ID</p><p className="receipt-id">{item.reportId}</p>
      <div className="actions mt-3"><CopyReceipt id={item.reportId} /></div>
    </>}</State></div>
  </Page>;
  if (route === '/resident/report' && profile.verificationStatus === 'Approved') {
    return <Page label="Resident services" title="Report an incident" back="/resident">
      <div className="panel form-panel">
        {receipt ? <div role="status">
          <Badge>{receipt.status}</Badge><h2 className="mt-3">Submission received</h2>
          <p>Your receipt ID is below. It is also listed under My submissions on your resident page.</p><p className="receipt-id my-4">{receipt.reportId}</p>
          <div className="actions"><Link to={'/resident/receipt/' + receipt.reportId} primary>View submission</Link>
            <CopyReceipt id={receipt.reportId} /><Link to="/resident">Back to my submissions</Link></div>
        </div> : <>
          <p className="muted mb-5">Staff review your submission before it can become a formal blotter. In an emergency, call a hotline instead.</p>
          <ActionForm label="Submit for review" action={async fields => {
            if (fields.incidentDate > manilaNow()) throw new Error('The incident date and time cannot be in the future.');
            setReceipt(await api('resident/incident-reports', {
              method: 'POST', token, body: { ...fields, location: fields.location.trim(), narrative: fields.narrative.trim(),
                incidentDate: manilaInput(fields.incidentDate.slice(0, 16)) },
            }));
          }}>
            <Field name="incidentDate" label="Incident date and time (Manila)" type="datetime-local" max={manilaNow()} />
            <Field name="location" label="Incident location" maxLength={255} placeholder="Street, purok or landmark" />
            <Field name="narrative" label="What happened?" type="textarea" maxLength={12000} />
          </ActionForm>
        </>}
      </div>
    </Page>;
  }
  return <Page label="Resident services" title={`Welcome, ${profile.firstName}`} back="/">
    <div className="card-grid">
      <section className="panel"><Badge>{profile.verificationStatus}</Badge><h2 className="mt-3">Incident reporting</h2>
        {profile.verificationStatus === 'Approved' ?
          <Link to="/resident/report" primary>Report an incident</Link> :
          <p className="muted">Your profile must be approved before you can submit an incident. Bring a valid ID and proof of address to the barangay desk for verification.</p>}
      </section>
      <section className="panel"><h2>Look up a submission</h2>
        <ActionForm label="Check status" action={fields => { location.hash = '/resident/receipt/' + fields.receipt.trim().toLowerCase(); }}>
          <Field name="receipt" label="Receipt ID" pattern={'\\s*' + reportIdPattern + '\\s*'} autoComplete="off" spellCheck={false} />
        </ActionForm>
      </section>
    </div>
    <section className="panel mt-5"><h2>My submissions</h2>
      <State resource={submissions} empty="You have not submitted any incidents yet.">{items =>
        <div className="list">{items.map(item => <Row key={item.reportId} to={'/resident/receipt/' + item.reportId}
          title={item.location} subtitle={'Submitted ' + manilaDate(item.submittedAtUtc) + ' · Receipt ' + item.reportId +
            (item.trackingNumber ? ' · Blotter ' + item.trackingNumber : '')} status={item.status} />)}</div>
      }</State>
    </section>
  </Page>;
}
