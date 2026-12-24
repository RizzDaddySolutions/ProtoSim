// The tab strip above the content area: one tab per page visited (a local endpoint, a remote endpoint, the logic
// designer, equipment and dashboards, lookup tables), with a dot on a tab whose page has unsaved changes. Mirrors the desktop's
// MainViewModel.Tabs.cs and the pageTab styles in AppStyles.axaml: change both together.

import { api, enc } from './api.js';
import { h, clear, icon, dialog, showError } from './ui.js';
import { app, on, changed, flush, reload, findDevice, findClient } from './state.js';
import { select } from './nav.js';

/** Open tabs in the order their pages were first shown: { kind, page (the device or client object, else null), el }. */
let tabs = [];
let strip = null;
let onShowNothing = () => {};

/** Each page's configuration as last saved, by page key (see pageKey), and the server copy it was taken from. */
let saved = new Map();
let savedSource = null;
let scrolledTo = null;
/** Renamed devices since the last save: current name -> name in the saved project (lower case). */
let savedNames = new Map();

export function buildTabs(element, { showNothing }) {
  strip = element;
  onShowNothing = showNothing;
  on('select', sel => pageShown(sel));
  on('project', () => {
    // Loaded again: pages are new objects. The project as loaded is what's saved if the server has written it (or this
    // is the first load and nothing better is known); otherwise what was saved before still is.
    if (!savedSource || !app.live?.unsaved) markSaved(app.syncedDoc);
    restore();
  });
  on('device-renamed', ({ from, to }) => {
    const original = savedNames.get(from.toLowerCase()) ?? from.toLowerCase();
    savedNames.delete(from.toLowerCase());
    savedNames.set(to.toLowerCase(), original);
  });
  on('live', state => {
    // The server has written what we sent to its project file: that is now the saved state.
    if (!state.unsaved && state.revision === app.revision && app.syncedDoc && app.syncedDoc !== savedSource) markSaved(app.syncedDoc);
  });
  setInterval(update, 1000);
}

/** After File > Save: what the server has is saved. */
export function projectSaved() { if (app.syncedDoc) markSaved(app.syncedDoc); }

/** The designer has no tab while it's in a window of its own. */
export function removeLogicTab() {
  const tab = tabs.find(t => t.kind === 'logic');
  if (tab) { tabs = tabs.filter(t => t !== tab); render(); }
}

function pageOf(sel) {
  if (!sel) return null;
  if (sel.kind === 'device') { const d = findDevice(sel.key); return d ? { kind: 'device', page: d } : null; }
  if (sel.kind === 'client') { const c = findClient(sel.key); return c ? { kind: 'client', page: c } : null; }
  if (sel.kind === 'logic' || sel.kind === 'equipment' || sel.kind === 'lookups') return { kind: sel.kind, page: null };
  return null;
}

const same = (tab, p) => tab.kind === p.kind && tab.page === p.page;
const isShown = tab => { const p = pageOf(app.selection); return !!p && same(tab, p); };

function pageShown(sel) {
  const p = pageOf(sel);
  if (p && !tabs.some(t => same(t, p))) tabs.push(p);
  dropRemoved();
  render();
}

function title(tab) {
  if (tab.kind === 'device' || tab.kind === 'client') return tab.page.name;
  if (tab.kind === 'logic') return 'Logic Designer';
  if (tab.kind === 'lookups') return 'Lookup Tables';
  return 'Equipment and Dashboards';
}

function show(tab) {
  if (tab.kind === 'device') select({ kind: 'device', key: tab.page.name.toLowerCase() });
  else if (tab.kind === 'client') select({ kind: 'client', key: tab.page.id });
  else select({ kind: tab.kind, key: '' });
}

/**
 * Closes a tab. A page with unsaved changes asks first: Save saves the project, Discard puts the page back as it was
 * saved (an endpoint that was never saved is removed), Cancel keeps the tab open. Without changes the page itself stays
 * in the project. Closing the shown page shows the tab next to it. The desktop (MainViewModel.Tabs.cs) asks the same way.
 */
async function close(tab) {
  const before = tabs.indexOf(tab);
  if (before < 0) return;
  const wasShown = isShown(tab);
  const key = pageKey(tab);
  if (isUnsaved(tab)) {
    // What's saved as the dialog opens: the server saves edits by itself within seconds, and Discard must still undo them.
    const doc = savedDoc();
    const names = new Map(savedNames);
    const text = title(tab);
    const isNew = !savedPage(tab, doc, names) && (tab.kind === 'device' || tab.kind === 'client');
    const message = isNew
      ? `'${text}' isn't in the saved project yet. Save the project before closing the tab? Discard removes it from the project.`
      : `'${text}' has unsaved changes. Save the project before closing the tab? Discard puts it back as it was last saved.`;
    const answer = await dialog('Unsaved Changes', h('p', null, message),
      [{ label: 'Save', value: 'save', primary: true }, { label: 'Discard', value: 'discard' }, { label: 'Cancel', value: null }]);
    if (!answer) return;
    try {
      if (answer === 'save') { await flush(); await api.post('/project/save'); projectSaved(); }
      else await revert(tab, doc, names);
    } catch (e) { showError(e); return; }
  }
  // A reverted page was loaded again, so look for its tab by key (a removed endpoint's tab has gone with it).
  let index = tabs.findIndex(t => pageKey(t) === key);
  if (index >= 0) tabs.splice(index, 1); else index = before;
  if (wasShown) {
    if (tabs.length) show(tabs[Math.min(index, tabs.length - 1)]);
    else onShowNothing();
  }
  render();
}

// ---- Discarding a page's changes ----

const savedDoc = () => (savedSource ? JSON.parse(savedSource) : { devices: [], clients: [], logic: [], logicInstances: [], equipment: [], dashboards: [], lookupTables: [] });

/** The saved copy of a page's part of the project, or null when it isn't in the saved project. */
function savedPage(tab, doc, names) {
  if (tab.kind === 'device') {
    const name = names.get(tab.page.name.toLowerCase()) ?? tab.page.name.toLowerCase();
    return (doc.devices || []).find(d => d.name.toLowerCase() === name) || null;
  }
  if (tab.kind === 'client') return (doc.clients || []).find(c => c.id === tab.page.id) || null;
  return doc;
}

/** Puts a page back as it was last saved and loads the project again. An endpoint that isn't in the saved project is removed. */
async function revert(tab, doc, names) {
  const saved = savedPage(tab, doc, names);
  if (tab.kind === 'device') {
    const i = app.doc.devices.indexOf(tab.page);
    if (saved) { if (tab.page.data) saved.data = tab.page.data; app.doc.devices[i] = saved; changed({ structure: true }); await flush(); }
    else { await flush(); await api.del(`/devices/${enc(tab.page.name)}`); }
    savedNames.delete(tab.page.name.toLowerCase());
  } else if (tab.kind === 'client') {
    const i = app.doc.clients.indexOf(tab.page);
    if (saved) app.doc.clients[i] = saved; else app.doc.clients.splice(i, 1);
    changed({ structure: true });
    await flush();
  } else if (tab.kind === 'logic') {
    Object.assign(app.doc, { logic: doc.logic || [], logicInstances: doc.logicInstances || [], logicScanMs: doc.logicScanMs, logicAutoRun: doc.logicAutoRun });
    changed({ structure: true });
    await flush();
  } else if (tab.kind === 'equipment') {
    Object.assign(app.doc, { equipment: doc.equipment || [], dashboards: doc.dashboards || [] });
    changed({ structure: true });
    await flush();
  } else if (tab.kind === 'lookups') {
    app.doc.lookupTables = doc.lookupTables || [];
    changed({ structure: true });
    await flush();
  }
  if (app.selection?.kind === 'device' && tab.kind === 'device' && app.selection.key === tab.page.name.toLowerCase()) app.selection = null;
  if (app.selection?.kind === 'client' && tab.kind === 'client' && app.selection.key === tab.page.id) app.selection = null;
  await reload();
}

/** A removed endpoint loses its tab. */
function dropRemoved() {
  tabs = tabs.filter(t => (t.kind === 'device' ? app.doc?.devices.includes(t.page) : t.kind === 'client' ? app.doc?.clients.includes(t.page) : true));
}

/** After the project is loaded again: the same tabs, on the new objects, where their pages still exist. */
function restore() {
  const keys = tabs.map(pageKey);
  tabs = [];
  for (const key of keys) {
    let p = null;
    if (key === 'logic' || key === 'equipment' || key === 'lookups') p = { kind: key, page: null };
    else if (key.startsWith('device:')) { const d = findDevice(key.slice(7)); if (d) p = { kind: 'device', page: d }; }
    else if (key.startsWith('client:')) { const c = findClient(key.slice(7)); if (c) p = { kind: 'client', page: c }; }
    if (p && !tabs.some(t => same(t, p))) tabs.push(p);
  }
  pageShown(app.selection);
}

function render() {
  if (!strip) return;
  strip.hidden = !tabs.length;
  clear(strip);
  for (const tab of tabs) {
    const dot = h('span', { class: 'unsaved-dot' });
    const name = h('span', { class: 'page-tab-name' });
    const el = h('div', { class: 'page-tab' },
      h('button', { type: 'button', class: 'page-tab-title', onclick: () => show(tab) }, name, dot),
      h('button', { type: 'button', class: 'page-tab-close', title: 'Close Tab', onclick: () => close(tab) }, icon('close')));
    tab.el = el;
    tab.name = name;
    tab.dot = dot;
    strip.append(el);
  }
  update();
}

/** Once a second (and after each change of tabs): titles follow renames and dots follow edits. */
function update() {
  for (const tab of tabs) {
    if (!tab.el) continue;
    const text = title(tab);
    const unsaved = isUnsaved(tab);
    if (tab.name.textContent !== text) tab.name.textContent = text;
    tab.dot.hidden = !unsaved;
    tab.el.title = unsaved ? `${text} (unsaved changes)` : text;
    const selected = isShown(tab);
    tab.el.classList.toggle('selected', selected);
    // Keep the selected tab in view when there are more tabs than fit (like the desktop's BringIntoView).
    if (selected && scrolledTo !== tab.el) { scrolledTo = tab.el; tab.el.scrollIntoView({ block: 'nearest', inline: 'nearest' }); }
  }
}

// ---- Unsaved changes, page by page ----

/**
 * Which part of the project a page edits: "device:{name}", "client:{id}", "logic", "equipment" or "lookups" (the same keys as the
 * desktop). A renamed endpoint has a new key, so it counts as changed until the project is saved.
 */
function pageKey(tab) {
  if (tab.kind === 'device') return 'device:' + tab.page.name.toLowerCase();
  if (tab.kind === 'client') return 'client:' + tab.page.id;
  return tab.kind;
}

function isUnsaved(tab) {
  if (!app.doc) return false;
  const now = tab.kind === 'device' ? deviceSignature(tab.page)
    : tab.kind === 'client' ? stable(tab.page)
    : tab.kind === 'logic' ? logicSignature(app.doc)
    : tab.kind === 'lookups' ? lookupSignature(app.doc) : equipmentSignature(app.doc);
  return saved.get(pageKey(tab)) !== now;
}

/** Remembers the project text (as sent to or loaded from the server) as what's saved. */
function markSaved(text) {
  savedSource = text;
  savedNames = new Map();
  saved = new Map();
  if (!text) return;
  const doc = JSON.parse(text);
  saved.set('logic', logicSignature(doc));
  saved.set('equipment', equipmentSignature(doc));
  saved.set('lookups', lookupSignature(doc));
  for (const d of doc.devices || []) saved.set('device:' + d.name.toLowerCase(), deviceSignature(d));
  for (const c of doc.clients || []) saved.set('client:' + c.id, stable(c));
  update();
}

/** JSON with object keys sorted: the server returns some objects with their fields in another order than the browser sent them. */
const stable = value => JSON.stringify(value, (_, v) => (v && typeof v === 'object' && !Array.isArray(v) ? Object.fromEntries(Object.keys(v).sort().map(k => [k, v[k]])) : v));

const logicSignature = doc => stable({ programs: doc.logic || [], instances: doc.logicInstances || [], scanMs: doc.logicScanMs, autoRun: doc.logicAutoRun });
const equipmentSignature = doc => stable({ equipment: doc.equipment || [], dashboards: doc.dashboards || [] });
const lookupSignature = doc => stable(doc.lookupTables || []);

/** A device's configuration without tag values and register memory, which change while it runs. */
function deviceSignature(d) {
  const { data, ...rest } = d;
  rest.tags = (d.tags || []).map(({ value, ...t }) => t);
  return stable(rest);
}
