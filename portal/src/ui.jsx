import { useId, useState } from 'react';
import { AlertCircle, ArrowLeft, ArrowUpRight, Check, ChevronRight, Inbox, LoaderCircle } from 'lucide-react';

export function Link({ to, children, primary = false, external = false }) {
  return <a className={primary ? 'button primary' : 'button secondary'} href={external ? to : '#' + to}>
    {children}{external && <ArrowUpRight size={16} aria-hidden="true" />}
  </a>;
}

export function Page({ label, title, children, back }) {
  return <div className="page wrap">
    {back && <a className="back" href={'#' + back}><ArrowLeft size={16} aria-hidden="true" /> Back</a>}
    <p className="eyebrow">{label}</p>
    <h1>{title}</h1>
    {children}
  </div>;
}

export function State({ resource, empty, children }) {
  if (resource.loading) return <p className="notice" role="status"><LoaderCircle className="spin" size={18} aria-hidden="true" /> Loading…</p>;
  if (resource.error) return <div className="notice error" role="alert"><AlertCircle size={18} aria-hidden="true" />
    <div>{resource.error.message} <button type="button" className="text-button" onClick={resource.retry}>Try again</button></div>
  </div>;
  if (resource.data == null || (Array.isArray(resource.data) && !resource.data.length)) {
    return <p className="notice" role="status"><Inbox size={18} aria-hidden="true" /> {empty}</p>;
  }
  return children(resource.data);
}

export function Field({ label, name, type = 'text', options, optional, ...props }) {
  const id = useId();
  const attributes = { id, name, required: !optional, ...props };
  return <div className="field">
    <label htmlFor={id}>{label}{optional && <small> Optional</small>}</label>
    {options ? <select {...attributes}>{options.map(([value, title]) => <option key={value} value={value}>{title}</option>)}</select> :
      type === 'textarea' ? <textarea {...attributes} rows={5} /> : <input {...attributes} type={type} />}
  </div>;
}

export function ActionForm({ children, action, label, success }) {
  const [result, setResult] = useState({});
  async function submit(event) {
    event.preventDefault();
    setResult({ loading: true });
    try {
      await action(Object.fromEntries(new FormData(event.currentTarget)));
      setResult({ success });
    } catch (error) {
      setResult({ error: error.message });
    }
  }
  return <form className="form-stack" onSubmit={submit}>
    <fieldset disabled={result.loading}>{children}</fieldset>
    <button className="button primary" disabled={result.loading}>{result.loading ? 'Working…' : label}</button>
    {result.error && <p className="notice error" role="alert"><AlertCircle size={18} aria-hidden="true" /> {result.error}</p>}
    {result.success && <p className="notice success" role="status"><Check size={18} aria-hidden="true" /> {result.success}</p>}
  </form>;
}

export function Badge({ children }) {
  return <span className={'badge ' + (['Critical', 'Rejected'].includes(children) ? 'critical' :
    ['Warning', 'Pending', 'Submitted', 'Draft'].includes(children) ? 'priority' :
    ['Approved', 'Published', 'Verified', 'Resolved', 'Converted'].includes(children) ? 'positive' : '')}>{children}</span>;
}

export function Row({ to, title, subtitle, status }) {
  return <a className="list-row" href={'#' + to}>
    <span className="min-w-0"><strong>{title}</strong><small>{subtitle}</small></span>
    {status && <Badge>{status}</Badge>}<ChevronRight size={18} aria-hidden="true" />
  </a>;
}

export const selects = values => values.map(value => [value, value]);

export function Category({ categories }) {
  return <State resource={categories} empty="No incident categories are available.">{items =>
    <Field name="categoryId" label="Incident category"
      options={[[ '', 'Choose a category' ], ...items.map(category => [category.categoryId, category.name])]} />
  }</State>;
}

export function Coordinates() {
  return <div className="form-grid">
    <Field name="latitude" label="Latitude" type="number" step="any" min="-90" max="90" optional />
    <Field name="longitude" label="Longitude" type="number" step="any" min="-180" max="180" optional />
  </div>;
}

export function readCoordinates({ latitude, longitude }) {
  if (!latitude && !longitude) return undefined;
  if (!latitude || !longitude) throw new Error('Enter both latitude and longitude.');
  return { latitude: Number(latitude), longitude: Number(longitude) };
}
