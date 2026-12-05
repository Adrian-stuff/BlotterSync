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
    const text = await response.text();
    let detail = text;
    try {
      const problem = JSON.parse(text);
      detail = typeof problem === "string"
        ? problem
        : problem.error || problem.title || Object.values(problem.errors || {}).flat().join(" ");
    } catch {
      if (response.headers.get("Content-Type")?.includes("text/html")) detail = "";
    }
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

export function clearSession() {
  localStorage.removeItem("jwtToken");
  localStorage.removeItem("userRole");
}

export function usesAi(mode) {
  return mode === "codex" || mode === "openai";
}

export function when(value, options = {}) {
  if (!value) return "Not recorded";
  const date = new Date(/[zZ]$|[+-]\d\d:\d\d$/.test(value) ? value : value + "Z");
  if (Number.isNaN(date.getTime())) return "Not recorded";
  return new Intl.DateTimeFormat("en-PH", {
    timeZone: "Asia/Manila", month: "short", day: "numeric", ...options,
  }).format(date);
}
