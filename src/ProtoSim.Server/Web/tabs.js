// The tab strip above the content area: one tab per page visited (a local endpoint, a remote endpoint, the logic
// designer, equipment and dashboards), with a dot on a tab whose page has unsaved changes. Mirrors the desktop's
// MainViewModel.Tabs.cs and the pageTab styles in AppStyles.axaml: change both together.

import { h, clear, icon } from './ui.js';
import { app, on, findDevice, findClient } from './state.js';
import { select } from './nav.js';

/** Open tabs in the order their pages were first shown: { kind, page (the device or client object, else null), el }. */
let tabs = [];
let strip = null;
let onShowNothing = () => {};

/** Each page's configuration as last saved, by page key (see pageKey), and the server copy it was taken from. */
let saved = new Map();
let savedSource = null;
let scrolledTo = null;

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
  if (sel.kind === 'logic' || sel.kind === 'equipment') return { kind: sel.kind, page: null };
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
  if (tab.kind === 'logic') return 'Logic designer';
  return 'Equipment and dashboards';
}

function show(tab) {
  if (tab.kind === 'device') select({ kind: 'device', key: tab.page.name.toLowerCase() });
  else if (tab.kind === 'client') select({ kind: 'client', key: tab.page.id });
  else select({ kind: tab.kind, key: '' });
}

/** Closes a tab (the page itself stays in the project). Closing the shown page shows the tab next to it. */
function close(tab) {
  const index = tabs.indexOf(tab);
  if (index < 0) return;
  const wasShown = isShown(tab);
  tabs.splice(index, 1);
  if (wasShown) {
    if (tabs.length) show(tabs[Math.min(index, tabs.length - 1)]);
    else onShowNothing();
  }
  render();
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
    if (key === 'logic' || key === 'equipment') p = { kind: key, page: null };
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
      h('button', { type: 'button', class: 'page-tab-close', title: 'Close tab', onclick: () => close(tab) }, icon('close')));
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
 * Which part of the project a page edits: "device:{name}", "client:{id}", "logic" or "equipment" (the same keys as the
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
    : tab.kind === 'logic' ? logicSignature(app.doc) : equipmentSignature(app.doc);
  return saved.get(pageKey(tab)) !== now;
}

/** Remembers the project text (as sent to or loaded from the server) as what's saved. */
function markSaved(text) {
  savedSource = text;
  saved = new Map();
  if (!text) return;
  const doc = JSON.parse(text);
  saved.set('logic', logicSignature(doc));
  saved.set('equipment', equipmentSignature(doc));
  for (const d of doc.devices || []) saved.set('device:' + d.name.toLowerCase(), deviceSignature(d));
  for (const c of doc.clients || []) saved.set('client:' + c.id, stable(c));
  update();
}

/** JSON with object keys sorted: the server returns some objects with their fields in another order than the browser sent them. */
const stable = value => JSON.stringify(value, (_, v) => (v && typeof v === 'object' && !Array.isArray(v) ? Object.fromEntries(Object.keys(v).sort().map(k => [k, v[k]])) : v));

const logicSignature = doc => stable({ programs: doc.logic || [], instances: doc.logicInstances || [], scanMs: doc.logicScanMs, autoRun: doc.logicAutoRun });
const equipmentSignature = doc => stable({ equipment: doc.equipment || [], dashboards: doc.dashboards || [] });

/** A device's configuration without tag values and register memory, which change while it runs. */
function deviceSignature(d) {
  const { data, ...rest } = d;
  rest.tags = (d.tags || []).map(({ value, ...t }) => t);
  return stable(rest);
}
