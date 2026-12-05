import { useEffect, useState } from 'react';

const apiOrigin = (import.meta.env.VITE_API_ORIGIN ?? '').replace(/\/+$/, '');

export async function api(path, { token, body, method = 'GET', signal, blob = false } = {}) {
  if (import.meta.env.VITE_PAGES_DEMO === 'true') {
    if (path === 'Announcements/Published') return [];
    if (path === 'emergency-hotlines') return { contacts: [] };
    if (path === 'public/incident-analytics') return [];
    throw new Error('This action requires the BlotterSync API.');
  }
  let response;
  try {
    response = await fetch(apiOrigin + '/api/' + path, {
      method, signal, cache: 'no-store',
      headers: {
        ...(token ? { Authorization: 'Bearer ' + token } : {}),
        ...(body !== undefined ? { 'Content-Type': 'application/json' } : {}),
      },
      ...(body !== undefined ? { body: JSON.stringify(body) } : {}),
    });
  } catch (error) {
    if (error.name === 'AbortError') throw error;
    throw new Error('BlotterSync could not be reached. Check your connection and try again.');
  }
  if (response.ok) {
    if (response.status === 204) return null;
    return blob ? response.blob() : response.json();
  }
  const type = response.headers.get('content-type') ?? '';
  let detail;
  if (type.includes('json')) {
    const result = await response.json().catch(() => null);
    detail = typeof result === 'string' ? result : Object.values(result?.errors ?? {}).flat().join(' ') || result?.title;
  } else if (type.includes('text/plain')) {
    detail = await response.text();
  }
  const fallback = {
    400: 'Check the information you entered.',
    401: 'Sign in again or check your username and password.',
    403: 'Your account does not have permission for this action.',
    404: 'This item is unavailable.',
    409: 'The record has changed or this action conflicts with its current status.',
    429: 'Too many requests. Please wait and try again.',
  };
  throw Object.assign(new Error((response.status < 500 && detail) || fallback[response.status] ||
    'The service is temporarily unavailable. Try again.'), { status: response.status });
}

export function useResource(path, token) {
  const [revision, setRevision] = useState(0);
  const [result, setResult] = useState({});
  const pending = { loading: !!path };
  const state = result.path === path && result.token === token && result.revision === revision ? result : pending;
  useEffect(() => {
    if (!path) return;
    const controller = new AbortController();
    const update = value => {
      if (!controller.signal.aborted) setResult({ path, token, revision, ...value });
    };
    api(path, { token, signal: controller.signal }).then(data => update({ data }), error => update({ error }));
    return () => controller.abort();
  }, [path, token, revision]);
  return { ...state, retry: () => setRevision(value => value + 1) };
}

export const manilaInput = value => value ? value + ':00+08:00' : null;
export const manilaDate = value => value ? new Intl.DateTimeFormat('en-PH', {
  timeZone: 'Asia/Manila', dateStyle: 'medium', timeStyle: 'short',
}).format(new Date(/[zZ]|[+-]\d\d:\d\d$/.test(value) ? value : value + 'Z')) : '—';

export function downloadFile(blob, filename) {
  const url = URL.createObjectURL(blob);
  const link = document.createElement('a');
  link.href = url;
  link.download = filename;
  link.click();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}
