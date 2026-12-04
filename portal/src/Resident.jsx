import { useState } from 'react';
import { api, manilaDate, manilaInput, useResource } from './api';
import { ActionForm, Badge, Field, Link, Page, State } from './ui';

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

export function Resident({ route, session }) {
  const { token, profile } = session;
  const id = route.startsWith('/resident/receipt/') ? route.split('/')[3] : null;
  const report = useResource(id && 'resident/incident-reports/' + encodeURIComponent(id), token);
  const [receipt, setReceipt] = useState(null);
  if (id) return <Page label="Resident services" title="Submission status" back="/resident">
    <div className="panel"><State resource={report} empty="This submission is unavailable.">{item => <>
      <Badge>{item.status}</Badge><h2 className="mt-3">{item.location}</h2>
      <p className="muted">{manilaDate(item.incidentDateUtc)} Manila time</p>
      <p className="preserve mt-4">{item.narrative}</p>
      <p className="receipt-id mt-4">{item.reportId}</p>
    </>}</State></div>
  </Page>;
  if (route === '/resident/report' && profile.verificationStatus === 'Approved') {
    return <Page label="Resident services" title="Report an incident" back="/resident">
      <div className="panel form-panel">
        {receipt ? <div role="status">
          <Badge>{receipt.status}</Badge><h2 className="mt-3">Submission received</h2>
          <p>Keep this receipt ID to check your submission.</p><p className="receipt-id my-4">{receipt.reportId}</p>
          <Link to={'/resident/receipt/' + receipt.reportId} primary>View submission</Link>
        </div> : <>
          <p className="muted mb-5">Staff review your submission before it can become a formal blotter.</p>
          <ActionForm label="Submit for review" action={async fields => setReceipt(await api('resident/incident-reports', {
            method: 'POST', token, body: { ...fields, incidentDate: manilaInput(fields.incidentDate) },
          }))}>
            <Field name="incidentDate" label="Incident date and time (Manila)" type="datetime-local" />
            <Field name="location" label="Incident location" maxLength={255} />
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
          <p className="muted">Your profile must be approved before you can submit an incident. Contact the barangay desk about verification.</p>}
      </section>
      <section className="panel"><h2>Look up a submission</h2>
        <ActionForm label="Check status" action={fields => { location.hash = '/resident/receipt/' + fields.receipt; }}>
          <Field name="receipt" label="Receipt ID" pattern={reportIdPattern} />
        </ActionForm>
      </section>
    </div>
  </Page>;
}
