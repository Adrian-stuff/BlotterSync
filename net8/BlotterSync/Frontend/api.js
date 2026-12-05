export class RequestError extends Error {
  constructor(message, status) {
    super(message);
    this.status = status;
  }
}

export async function request(path, { token, data, ...options } = {}) {
  const headers = new Headers(options.headers);
  if (token) headers.set("Authorization", "Bearer " + token);
  if (data !== undefined) headers.set("Content-Type", "application/json");
  const response = await fetch(path, {
    ...options, headers, body: data === undefined ? undefined : JSON.stringify(data),
  });
  if (!response.ok) {
    // Show only messages the API wrote for people. Server crash pages can hold stack traces,
    // request headers and cookies, so anything that is not JSON is replaced with a plain message.
    let detail = "";
    if (/json/i.test(response.headers.get("Content-Type") || "")) {
      try {
        const problem = await response.json();
        detail = typeof problem === "string"
          ? problem
          : problem.error || problem.title || Object.values(problem.errors || {}).flat().join(" ");
      } catch { detail = ""; }
    }
    if (response.status >= 500) detail = "";
    throw new RequestError(
      response.status === 429 ? "Too many requests. Try again in a minute."
        : detail || `Request failed (${response.status}). Please retry.`,
      response.status,
    );
  }
  return response;
}

export async function api(path, options) {
  const response = await request(path, options);
  return response.status === 204 ? null : response.json();
}

// Where the officer left the assistant: the open conversation and an unsent draft.
// The page reopens it after navigating away or reloading; signing out forgets it.
const chatKey = "blottersync.chat";
let chatCache = null;

export const chatMemory = {
  read() {
    if (chatCache) return chatCache;
    try { chatCache = JSON.parse(localStorage.getItem(chatKey)) || {}; } catch { chatCache = {}; }
    return chatCache;
  },
  write(patch) {
    chatCache = { ...chatMemory.read(), ...patch };
    // Whole conversations stay in memory only; storage keeps the id and the draft.
    const { id, draft = "" } = chatCache;
    try { localStorage.setItem(chatKey, JSON.stringify({ id, draft })); } catch { /* storage unavailable */ }
  },
  clear() {
    chatCache = null;
    try { localStorage.removeItem(chatKey); } catch { /* storage unavailable */ }
  },
};

export function clearSession() {
  localStorage.removeItem("jwtToken");
  localStorage.removeItem("userRole");
  chatMemory.clear();
}

export function usesAi(mode) {
  return mode === "codex" || mode === "openai" || mode === "chatgpt" || mode === "ollama";
}

export function when(value, options = {}) {
  if (!value) return "Not recorded";
  const date = new Date(/[zZ]$|[+-]\d\d:\d\d$/.test(value) ? value : value + "Z");
  if (Number.isNaN(date.getTime())) return "Not recorded";
  return new Intl.DateTimeFormat("en-PH", {
    timeZone: "Asia/Manila", month: "short", day: "numeric", ...options,
  }).format(date);
}

// Reads a newline-delimited JSON stream and passes each parsed event to onEvent.
export async function stream(path, { onEvent, ...options } = {}) {
  const response = await request(path, { ...options, method: "POST" });
  const emit = event => {
    if (event.type === "error") throw new RequestError(event.error, 400);
    onEvent(event);
  };
  const reader = response.body.getReader();
  const decoder = new TextDecoder();
  let buffer = "";
  for (;;) {
    const { value, done } = await reader.read();
    buffer += decoder.decode(value || new Uint8Array(), { stream: !done });
    let newline;
    while ((newline = buffer.indexOf("\n")) >= 0) {
      const line = buffer.slice(0, newline).trim();
      buffer = buffer.slice(newline + 1);
      if (line) emit(JSON.parse(line));
    }
    if (done) break;
  }
  if (buffer.trim()) emit(JSON.parse(buffer));
}

// Downloads an authenticated file without putting the token in a URL.
export async function download(path, options) {
  const response = await request(path, options);
  const name = /filename\*?=(?:UTF-8'')?"?([^";]+)"?/i.exec(response.headers.get("Content-Disposition") || "")?.[1] || "export.txt";
  const url = URL.createObjectURL(await response.blob());
  const link = Object.assign(document.createElement("a"), { href: url, download: decodeURIComponent(name) });
  document.body.append(link);
  link.click();
  link.remove();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}
