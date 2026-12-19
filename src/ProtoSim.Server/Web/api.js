// Talks to the server's /api with the access token. The token is kept for this tab only unless the user asks to remember it.

const KEY = 'protosim.token';

export class ApiError extends Error {
  constructor(status, message) { super(message); this.status = status; }
}

export const api = {
  token: sessionStorage.getItem(KEY) || localStorage.getItem(KEY) || '',
  onUnauthorized: null,
  onOnline: null,

  setToken(token, remember) {
    this.token = token;
    sessionStorage.setItem(KEY, token);
    if (remember) localStorage.setItem(KEY, token); else localStorage.removeItem(KEY);
  },

  forget() {
    this.token = '';
    sessionStorage.removeItem(KEY);
    localStorage.removeItem(KEY);
  },

  async request(method, path, body, { raw = false, text = false, contentType } = {}) {
    const headers = { Authorization: `Bearer ${this.token}` };
    let payload;
    if (body !== undefined) {
      if (typeof body === 'string' || body instanceof Blob) { payload = body; headers['Content-Type'] = contentType || 'text/plain'; }
      else { payload = JSON.stringify(body); headers['Content-Type'] = 'application/json'; }
    }
    let response;
    try {
      response = await fetch('/api' + path, { method, headers, body: payload, cache: 'no-store', credentials: 'omit' });
    } catch (e) {
      this.onOnline?.(false);
      throw new ApiError(0, 'The server is not reachable.');
    }
    this.onOnline?.(true);
    if (response.status === 401) {
      this.onUnauthorized?.();
      throw new ApiError(401, 'Missing or wrong access token.');
    }
    if (!response.ok) {
      let message = `${response.status} ${response.statusText}`;
      try { const problem = await response.json(); if (problem?.error) message = problem.error; } catch { /* not JSON */ }
      throw new ApiError(response.status, message);
    }
    if (raw) return response;
    if (response.status === 204) return null;
    if (text) return response.text();
    const type = response.headers.get('Content-Type') || '';
    return type.includes('json') ? response.json() : response.text();
  },

  get(path, options) { return this.request('GET', path, undefined, options); },
  put(path, body, options) { return this.request('PUT', path, body, options); },
  post(path, body, options) { return this.request('POST', path, body, options); },
  del(path) { return this.request('DELETE', path); },

  /** Saves a server file through fetch, so the token stays in a header instead of the URL. */
  async download(path, fallbackName) {
    const response = await this.request('GET', path, undefined, { raw: true });
    const disposition = response.headers.get('Content-Disposition') || '';
    const match = /filename\*?=(?:UTF-8'')?"?([^";]+)"?/i.exec(disposition);
    saveBlob(await response.blob(), match ? decodeURIComponent(match[1]) : fallbackName);
  },
};

export function saveBlob(blob, name) {
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = name;
  document.body.appendChild(a);
  a.click();
  a.remove();
  setTimeout(() => URL.revokeObjectURL(url), 5000);
}

export const enc = encodeURIComponent;
