import { useState } from 'react';
import { Page } from './ui';

const caseCount = 8000;
const pageSize = 50;
const categories = ['Property damage', 'Noise complaint', 'Lost property', 'Boundary dispute'];

export function PagesCases() {
  const [page, setPage] = useState(0);
  const first = page * pageSize + 1;
  const last = Math.min(first + pageSize - 1, caseCount);
  return <Page label="Synthetic demonstration" title="Sample blotter records" back="/">
    <p className="muted">Browse 8,000 fictional cases generated for this preview.</p>
    <section className="panel mt-5">
      <p role="status">Showing {first.toLocaleString()}–{last.toLocaleString()} of {caseCount.toLocaleString()} cases</p>
      <ul className="list">
        {Array.from({ length: last - first + 1 }, (_, index) => {
          const id = first + index;
          return <li key={id} className="py-2">
            <strong>DEMO-{String(id).padStart(5, '0')}</strong>
            <span className="muted"> · {categories[(id - 1) % categories.length]} · {id % 10 === 0 ? 'Archived' : 'Open'}</span>
          </li>;
        })}
      </ul>
      <div className="actions mt-4">
        <button className="button secondary" disabled={page === 0} onClick={() => setPage(page - 1)}>Previous</button>
        <button className="button secondary" disabled={last === caseCount} onClick={() => setPage(page + 1)}>Next</button>
      </div>
    </section>
  </Page>;
}
