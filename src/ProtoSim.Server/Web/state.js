// The project as the browser edits it. Like the desktop app while connected to a server, the browser holds the whole
// project, edits it locally and sends it back (PUT /api/project/apply), which only restarts what changed.

import { api, enc } from './api.js';
import { debounce, showError } from './ui.js';
import { lookupHint } from './lookupmatch.js';

export const app = {
  doc: null,
  schema: null,
  plugins: new Map(),
  blocks: [],
  blockMap: new Map(),
  info: null,
  live: null,
  liveDevices: new Map(),
  liveClients: new Map(),
  devicesInfo: new Map(),
  revision: -1,
  pending: false,
  applying: null,
  /** The project text the server has, as of the last load or apply (tabs.js compares pages with what's saved). */
  syncedDoc: null,
  selection: null,
  listeners: new Map(),
};

export function on(event, fn) {
  if (!app.listeners.has(event)) app.listeners.set(event, new Set());
  app.listeners.get(event).add(fn);
}

export function off(event, fn) { app.listeners.get(event)?.delete(fn); }

export function emit(event, arg) {
  for (const fn of app.listeners.get(event) || []) {
    try { fn(arg); } catch (e) { console.error(e); }
  }
}

const applySoon = debounce(() => flush().catch(() => {}), 450);

/** Call after editing app.doc. structure: lists or names changed, so navigation and pickers are rebuilt. */
export function changed({ structure = false } = {}) {
  app.pending = true;
  emit('dirty', true);
  applySoon();
  if (structure) emit('structure');
}

/** Sends pending edits now; resolves once the server has them. */
export async function flush() {
  applySoon.cancel();
  if (!app.pending) { if (app.applying) await app.applying; return; }
  app.pending = false;
  const body = JSON.stringify(app.doc);
  const previous = app.applying || Promise.resolve();
  const run = previous.catch(() => {}).then(async () => {
    const result = await api.put('/project/apply', body, { contentType: 'application/json' });
    if (result && typeof result.revision === 'number') app.revision = result.revision;
    app.syncedDoc = body;
  });
  app.applying = run;
  try {
    await run;
    emit('dirty', false);
    await refreshDeviceInfo();
  } catch (e) {
    showError(e);
    await reload();
    throw e;
  } finally {
    if (app.applying === run) app.applying = null;
  }
}

export function normalize(doc) {
  doc.devices ||= [];
  doc.clients ||= [];
  doc.logic ||= [];
  doc.logicInstances ||= [];
  for (const d of doc.devices) {
    d.tags ||= [];
    d.faults ||= {};
    d.settings ||= {};
    for (const t of d.tags) t.simulation ||= { enabled: false, kind: 'None', min: 0, max: 100, periodSeconds: 10, step: 1, intervalMs: 500 };
  }
  for (const c of doc.clients) { c.tags ||= []; c.settings ||= {}; c.group ||= ''; }
  for (const p of doc.logic) { p.blocks ||= []; p.wires ||= []; p.parameters ||= []; for (const b of p.blocks) b.params ||= {}; }
  for (const i of doc.logicInstances) i.arguments ||= {};
  doc.equipment ||= [];
  doc.dashboards ||= [];
  doc.lookupTables ||= [];
  for (const t of doc.lookupTables) { t.patterns ||= []; t.values ||= []; }
  const nodes = list => { for (const n of list) { n.children ||= []; n.tags ||= []; n.logic ||= []; n.description ??= ''; for (const t of n.tags) { t.direction ||= 'Input'; t.label ??= ''; } nodes(n.children); } };
  nodes(doc.equipment);
  for (const d of doc.dashboards) { d.panels ||= []; d.includeReadOnly ??= !!d.includeOutputs; delete d.includeOutputs; for (const p of d.panels) { p.order ||= []; p.hidden ||= []; } }
  return doc;
}

/** Loads the server's project, replacing local state (pending edits are sent first). */
export async function reload() {
  const state = await api.get('/state');
  const doc = await api.get('/project', { text: true });
  app.doc = normalize(JSON.parse(doc));
  app.syncedDoc = JSON.stringify(app.doc);
  app.revision = state.revision;
  setLive(state);
  app.info = await api.get('/info');
  await refreshDeviceInfo();
  emit('project');
  emit('live', state);
}

export async function refreshDeviceInfo() {
  try {
    const list = await api.get('/devices');
    app.devicesInfo = new Map(list.map(d => [d.name.toLowerCase(), d]));
    emit('devices-info');
  } catch { /* the next poll retries */ }
}

export const pluginOf = id => app.plugins.get(id) || { id, displayName: id, serverSettings: [], clientSettings: [], addressHelp: '' };
export const findDevice = name => app.doc?.devices.find(d => d.name.toLowerCase() === String(name).toLowerCase());
export const findClient = id => app.doc?.clients.find(c => c.id === id);
/** Stores a /state response with lookup maps, so live values are found without scanning lists. */
export function setLive(state) {
  app.live = state;
  app.liveDevices = new Map((state.devices || []).map(d => {
    d.tagMap = new Map((d.tags || []).map(t => [t.name.toLowerCase(), t]));
    return [d.name.toLowerCase(), d];
  }));
  app.liveClients = new Map((state.clients || []).map(c => {
    c.tagMap = new Map((c.tags || []).map(t => [t.id, t]));
    return [c.id, c];
  }));
}
export const liveDevice = name => app.liveDevices?.get(String(name).toLowerCase());
export const liveClient = id => app.liveClients?.get(id);

// ---- Tag references (the same text the desktop logic designer stores) ----

const escapeData = s => encodeURIComponent(s).replace(/[!'()*]/g, c => '%' + c.charCodeAt(0).toString(16).toUpperCase());
const safeLabel = s => s.replaceAll('{', '%7B').replaceAll('}', '%7D');

export function clientTagRef(client, tag) {
  return `@client/${escapeData(client.id)}/${escapeData(tag.id)}/${safeLabel(client.name)}/${safeLabel(tag.name)}`;
}

export function parseClientRef(ref) {
  if (!ref || !ref.toLowerCase().startsWith('@client/')) return null;
  const parts = ref.slice(8).split('/');
  if (parts.length < 2) return null;
  try { return { clientId: decodeURIComponent(parts[0]), tagId: decodeURIComponent(parts[1]) }; } catch { return null; }
}

/** What the user sees for a reference: Device/Tag, Client/Tag (no @client/ prefix), or {Parameter}. */
export function displayRef(ref) {
  const c = parseClientRef(ref);
  if (!c) return ref || '';
  const client = findClient(c.clientId);
  const tag = client?.tags.find(t => t.id === c.tagId);
  if (client && tag) return `${client.name}/${tag.name}`;
  const parts = ref.slice(8).split('/');
  return parts.length >= 4 ? `${parts[2]}/${parts.slice(3).join('/')}`.replaceAll('%7B', '{').replaceAll('%7D', '}') : '(missing client tag)';
}

/** Every tag a logic block can use. */
export function projectTags() {
  const list = [];
  for (const d of app.doc?.devices || []) {
    for (const t of d.tags) list.push({ ref: `${d.name}/${t.name}`, display: `${d.name}/${t.name}`, dataType: t.dataType, remote: false, device: d, tag: t });
  }
  for (const c of app.doc?.clients || []) {
    for (const t of c.tags) list.push({ ref: clientTagRef(c, t), display: `${c.name}/${t.name}`, dataType: t.dataType, remote: true, client: c, tag: t });
  }
  return list;
}

/** Resolves a reference to its live value and whether it can be written from the browser. */
export function resolveRef(ref) {
  const c = parseClientRef(ref);
  if (c) {
    const client = findClient(c.clientId);
    const tag = client?.tags.find(t => t.id === c.tagId);
    if (!client || !tag) return null;
    const live = liveClient(client.id)?.tagMap.get(tag.id);
    return {
      display: `${client.name}/${tag.name}`, dataType: tag.dataType, value: live?.value ?? null, error: live?.error ?? null,
      writable: !!live?.writable && !live?.error,
      // The tag's Writeable setting, as the desktop's TagProbe.Writeable: for a remote tag, whether it accepts writes.
      writeable: !!live?.writable,
      write: value => api.put(`/clients/${enc(client.id)}/tags/${enc(tag.id)}/value`, { value }),
    };
  }
  const slash = (ref || '').indexOf('/');
  if (slash < 0) return null;
  const device = findDevice(ref.slice(0, slash));
  const name = ref.slice(slash + 1);
  const tag = device?.tags.find(t => t.name.toLowerCase() === name.toLowerCase());
  if (!device || !tag) return null;
  const live = liveDevice(device.name)?.tagMap.get(tag.name.toLowerCase());
  const bound = !!tag.clientId;
  const lookup = lookupHint(app.doc.lookupTables, tag, device);
  return {
    display: `${device.name}/${tag.name}`, dataType: tag.dataType, value: live?.value ?? null, error: live?.error || live?.sourceError || null,
    writable: !lookup && (!bound || !!live?.sourceWritable),
    // The tag's Writeable setting (external clients may write it), as the desktop's TagProbe.Writeable.
    writeable: !!tag.writable,
    write: value => api.put(`/devices/${enc(device.name)}/tags/${enc(tag.name)}/value`, { value }),
  };
}

/** Rewrites tag references in every logic program and instance and in the equipment model (after renaming a device, client or tag). */
export function rewriteRefs(map) {
  const fix = v => (typeof v === 'string' ? map(v) ?? v : v);
  for (const p of app.doc.logic) {
    for (const b of p.blocks) for (const k of Object.keys(b.params)) b.params[k] = fix(b.params[k]);
    for (const prm of p.parameters) prm.default = fix(prm.default);
  }
  for (const i of app.doc.logicInstances) for (const k of Object.keys(i.arguments)) i.arguments[k] = fix(i.arguments[k]);
  const nodes = list => { for (const n of list) { for (const t of n.tags) t.reference = fix(t.reference); nodes(n.children); } };
  nodes(app.doc.equipment || []);
  emit('refs-rewritten', map);
}
