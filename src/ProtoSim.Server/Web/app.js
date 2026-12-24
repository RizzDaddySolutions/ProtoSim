// Entry point of the browser client: sign-in, the main window (laid out like the desktop's MainWindow.axaml) and the
// live poll. Keep the web UI and the desktop UI the same: a change to one is made the same way in the other.

import { api, enc } from './api.js';
import { h, clear, icon, btn, toast, showError, alertBox, confirmBox, pickFile, saveFileAs, menuBar, dropButton, floatWindow, raiseFloat, n0, closeMenus } from './ui.js';
import { app, on, emit, flush, reload, findDevice, findClient, setLive } from './state.js';
import {
  buildNav, select, addDeviceItems, addClientItems, selectedDevice, duplicateSelected, removeSelected, groupMenuItems,
  startAllDevices, stopAllDevices, startAllClients, stopAllClients,
} from './nav.js';
import { devicePage, deviceLogArrived } from './device.js';
import { clientPage } from './client.js';
import { logicPage } from './logic.js';
import { dashboardPage } from './dashboard.js';
import { lookupsPage } from './lookups.js';
import { buildTabs, projectSaved, removeLogicTab } from './tabs.js';

const $ = id => document.getElementById(id);

app.deviceLog = [];

// ---- Theme (View > Theme: System / Light / Dark) ----

const themeKey = 'protosim.theme';
const media = window.matchMedia?.('(prefers-color-scheme: dark)');
const theme = () => { const t = localStorage.getItem(themeKey); return t === 'light' || t === 'dark' ? t : 'system'; };
function applyTheme() {
  const t = theme();
  document.documentElement.dataset.theme = t === 'system' ? (media?.matches ? 'dark' : 'light') : t;
}
function setTheme(t) { if (t === 'system') localStorage.removeItem(themeKey); else localStorage.setItem(themeKey, t); applyTheme(); }
media?.addEventListener?.('change', applyTheme);
applyTheme();

// ---- Sign-in ----

function showLogin(message) {
  stopPolling();
  $('app').hidden = true;
  $('login').hidden = false;
  $('loginError').textContent = message || '';
  $('loginInsecure').hidden = location.protocol !== 'http:';
  setTimeout(() => $('loginToken').focus(), 0);
}

$('loginForm').addEventListener('submit', async e => {
  e.preventDefault();
  const token = $('loginToken').value.trim();
  if (!token) return;
  api.setToken(token, $('loginRemember').checked);
  $('loginError').textContent = '';
  const button = e.target.querySelector('button[type=submit]');
  button.disabled = true;
  try { await start(); } catch (err) { if (err?.status !== 401) $('loginError').textContent = err?.message || String(err); } finally { button.disabled = false; }
});

let signedIn = false;
let online = true;
api.onUnauthorized = () => {
  if (!signedIn && !api.token) return;
  signedIn = false;
  api.forget();
  showLogin('Missing or wrong access token.');
};
api.onOnline = value => { if (online !== value) { online = value; statusBar(); } };

// ---- Start-up ----

let shellBuilt = false;

async function start() {
  const [schema, blocks] = await Promise.all([api.get('/schema'), api.get('/logic/blocks')]);
  app.schema = schema;
  app.plugins = new Map(schema.plugins.map(p => [p.id, p]));
  app.blocks = blocks;
  app.blockMap = new Map(blocks.map(b => [b.type, b]));
  signedIn = true;
  if (!shellBuilt) buildShell();
  $('login').hidden = true;
  $('app').hidden = false;
  await loading('Loading project…', reload);
  startPolling();
}

async function loading(text, fn) {
  $('loadingText').textContent = text;
  const timer = setTimeout(() => { $('loadingLayer').hidden = false; }, 150);
  try { return await fn(); } finally { clearTimeout(timer); $('loadingLayer').hidden = true; }
}

// ---- Main window ----

let page = null;          // the device or client page in the content area
let logic = null;         // the logic designer, built once and kept (switching back to it is instant)
let logicWindow = null;   // the designer's own window when undocked
const floats = {};        // undocked endpoint panels

function buildShell() {
  shellBuilt = true;
  const nav = buildNav($('navcol'), { onDockLocal: () => toggleFloat('local'), onDockRemote: () => toggleFloat('remote') });
  app.nav = nav;

  menuBar($('menubar'), [
    {
      label: 'File', items: () => [
        { label: 'New Project', gesture: 'Ctrl+N', action: newProject },
        { label: 'Open…', gesture: 'Ctrl+O', action: openProject },
        { label: 'Save', gesture: 'Ctrl+S', action: saveProject },
        { label: 'Save As…', gesture: 'Ctrl+Shift+S', title: 'Save a copy of the project under a file name and in a folder you choose', action: saveProjectAs },
        '-',
        { label: 'Disconnect from Server', action: disconnect },
      ],
    },
    {
      label: 'Simulation', items: () => [
        { label: 'Add Local Endpoint', items: addDeviceItems },
        { label: 'Duplicate Local Endpoint', disabled: !selectedDevice(), action: duplicateSelected },
        { label: 'Move Local Endpoint to Group', disabled: !selectedDevice(), items: () => (selectedDevice() ? groupMenuItems(selectedDevice(), true) : []) },
        { label: 'Remove Selected', disabled: !app.selection || app.selection.kind === 'logic' || app.selection.kind === 'equipment' || app.selection.kind === 'lookups', action: removeSelected },
        '-',
        { label: 'Start All Local Endpoints', gesture: 'F5', action: startAllDevices },
        { label: 'Stop All Local Endpoints', gesture: 'Shift+F5', action: stopAllDevices },
        '-',
        { label: 'Lookup Tables', title: 'Give String tags fixed values from a list, by a pattern in their names', action: showLookups },
      ],
    },
    {
      label: 'Logic', items: () => [
        { label: 'Logic Designer', gesture: 'Ctrl+L', title: 'Function block programs that combine tags from different devices', action: showLogic },
        { label: 'Undock Designer', gesture: 'Ctrl+Shift+L', checked: !!logicWindow, title: 'Open the designer in a window of its own instead of inside the main window', action: toggleLogicDock },
      ],
    },
    {
      label: 'Equipment', items: () => [
        { label: 'Equipment and Dashboards', gesture: 'Ctrl+E', title: 'Group tags into an equipment model and build simulation panels by dropping nodes on a dashboard', action: showEquipment },
      ],
    },
    {
      label: 'Remote Endpoints', items: () => [
        { label: 'Add Remote Endpoint', items: addClientItems },
        '-',
        { label: 'Start All Remote Endpoints', action: startAllClients },
        { label: 'Stop All Remote Endpoints', action: stopAllClients },
      ],
    },
    {
      label: 'View', items: () => [
        { label: 'Remote Endpoints Panel', checked: showRemote, title: 'Show the remote endpoints list in the left panel', action: () => setShowRemote(!showRemote) },
        '-',
        { label: 'Theme: System', checked: theme() === 'system', action: () => setTheme('system') },
        { label: 'Theme: Light', checked: theme() === 'light', action: () => setTheme('light') },
        { label: 'Theme: Dark', checked: theme() === 'dark', action: () => setTheme('dark') },
      ],
    },
    {
      label: 'Help', items: () => [
        { label: 'View Help', gesture: 'F1', action: showHelp },
        '-',
        { label: 'About ProtoSim', action: showAbout },
      ],
    },
  ]);

  // Enable / Disable Simulation, like the desktop's toggle bar.
  $('simulationButton').addEventListener('click', async () => {
    const enabled = !app.live?.simulationEnabled;
    try { await api.put('/simulation', { enabled }); if (app.live) app.live.simulationEnabled = enabled; simulationButton(); statusBar(); } catch (e) { showError(e); }
  });

  // The left panel: drag the divider to resize it, the tab on the divider (or Ctrl+B) hides it.
  const grid = $('contentGrid');
  const width = Number(localStorage.getItem('protosim.navWidth')) || 0;
  if (width) grid.style.setProperty('--nav-width', `${width}px`);
  $('navsplit').addEventListener('pointerdown', e => {
    if (e.target.closest('button') || grid.classList.contains('collapsed')) return;
    e.preventDefault();
    const sx = e.clientX, start = $('navcol').getBoundingClientRect().width;
    document.body.classList.add('dragging');
    const move = ev => grid.style.setProperty('--nav-width', `${Math.max(200, Math.min(innerWidth * 0.6, start + ev.clientX - sx))}px`);
    const up = () => {
      document.body.classList.remove('dragging');
      window.removeEventListener('pointermove', move);
      window.removeEventListener('pointerup', up);
      localStorage.setItem('protosim.navWidth', String(Math.round($('navcol').getBoundingClientRect().width)));
    };
    window.addEventListener('pointermove', move);
    window.addEventListener('pointerup', up);
  });
  $('collapseButton').addEventListener('click', toggleLeftPanel);
  setLeftPanel(localStorage.getItem('protosim.navCollapsed') === '1');
  setShowRemote(localStorage.getItem('protosim.showRemote') !== '0');

  on('select', () => showSelection());
  on('project', () => {
    document.title = app.info?.projectName ? `${app.info.projectName} - ProtoSim` : 'ProtoSim';
    app.deviceLog = [];
    logSeq = 0;
    // The project was replaced: pages hold the old objects, so rebuild the current one.
    if (app.selection?.kind === 'device' && !findDevice(app.selection.key)) app.selection = null;
    if (app.selection?.kind === 'client' && !findClient(app.selection.key)) app.selection = null;
    showSelection(true);
  });
  on('structure', () => {
    if ((app.selection?.kind === 'device' && !findDevice(app.selection.key)) || (app.selection?.kind === 'client' && !findClient(app.selection.key))) {
      app.selection = null;
      showSelection(true);
    }
  });
  on('live', state => {
    page?.live?.();
    if (logic && (app.selection?.kind === 'logic' || logicWindow)) logic.live();
    simulationButton();
    statusBar();
    const w = $('warnings');
    const warnings = state.warnings || [];
    w.hidden = !warnings.length;
    w.textContent = warnings.join('\n');
  });
  on('devices-info', () => { page?.info?.(); statusBar(); });
  // After the handlers above, so a reloaded project's selection is settled before the tabs are matched to it.
  buildTabs($('pageTabs'), { showNothing: () => select(null) });

  document.addEventListener('keydown', onKey);
  window.addEventListener('beforeunload', e => { if (app.pending || app.applying) { flush().catch(() => {}); e.preventDefault(); } });

  if (localStorage.getItem('protosim.logicUndocked') === '1') toggleLogicDock();
}

function onKey(e) {
  if (!signedIn || !$('modalLayer').hidden) return;
  const ctrl = e.ctrlKey || e.metaKey;
  const key = e.key.toLowerCase();
  const run = fn => { e.preventDefault(); closeMenus(); Promise.resolve().then(fn).catch(showError); };
  if (ctrl && !e.shiftKey && key === 'n') run(newProject);
  else if (ctrl && !e.shiftKey && key === 'o') run(openProject);
  else if (ctrl && e.shiftKey && key === 's') run(saveProjectAs);
  else if (ctrl && key === 's') run(saveProject);
  else if (e.key === 'F5' && e.shiftKey) run(stopAllDevices);
  else if (e.key === 'F5') run(startAllDevices);
  else if (e.key === 'F1') run(showHelp);
  else if (ctrl && e.shiftKey && key === 'l') run(toggleLogicDock);
  else if (ctrl && key === 'l') run(showLogic);
  else if (ctrl && !e.shiftKey && key === 'e') run(showEquipment);
  else if (ctrl && key === 'b') run(toggleLeftPanel);
}

// ---- Content: welcome card, device page, client page or logic designer ----

let shown = null;
function showSelection(force = false) {
  const sel = app.selection;
  const key = sel ? `${sel.kind}:${sel.key ?? ''}` : 'welcome';
  if (!force && key === shown) return;
  shown = key;
  page?.dispose?.();
  page = null;
  const main = $('page');
  main.classList.toggle('logic-host', sel?.kind === 'logic' && !logicWindow);
  if (sel?.kind === 'logic' && !logicWindow) {
    logic ||= logicPage({ onUndock: toggleLogicDock, isUndocked: () => !!logicWindow });
    if (logic.element.parentElement !== main) clear(main).append(logic.element);
    logic.live();
    return;
  }
  const d = sel?.kind === 'device' ? findDevice(sel.key) : null;
  const c = sel?.kind === 'client' ? findClient(sel.key) : null;
  if (d) page = devicePage(d);
  else if (c) page = clientPage(c);
  else if (sel?.kind === 'equipment') page = dashboardPage({ onOpenProgram: openInDesigner });
  else if (sel?.kind === 'lookups') page = lookupsPage();
  clear(main).append(page ? page.element : welcome());
}

function welcome() {
  return h('div', { class: 'welcome' }, h('div', { class: 'card' },
    icon('device', 'bigicon'),
    h('div', { class: 'pageTitle' }, 'ProtoSim'),
    h('p', null, 'Add endpoints that industrial systems can connect to. Add protocol clients to read remote tags, then choose a client tag or the internal simulator in each endpoint tag\'s Source column.'),
    h('div', { class: 'row', style: { gap: '8px' } },
      h('button', { type: 'button', class: 'btn big', onclick: () => openProject().catch(showError) }, 'Open Project…'),
      dropButton(h('button', { type: 'button', class: 'btn accent big', title: 'Add a simulated device' }, icon('add'), h('span', null, 'Add Device…')), addDeviceItems))));
}

function showEquipment() { select({ kind: 'equipment', key: '' }); }

function showLookups() { select({ kind: 'lookups', key: '' }); }

/** Shows a program in the logic designer (from logic attached to an equipment node). */
function openInDesigner(program, instance) {
  logic ||= logicPage({ onUndock: toggleLogicDock, isUndocked: () => !!logicWindow });
  logic.openProgram(program.id, instance?.id);
  showLogic();
}

function showLogic() {
  if (logicWindow) { raiseFloat(logicWindow.element); return; }
  select({ kind: 'logic', key: '' });
}

function toggleLogicDock() {
  logic ||= logicPage({ onUndock: toggleLogicDock, isUndocked: () => !!logicWindow });
  if (logicWindow) {
    const w = logicWindow;
    logicWindow = null;
    w.close();
    localStorage.setItem('protosim.logicUndocked', '0');
    app.selection = { kind: 'logic', key: '' };
    showSelection(true);
    emit('select', app.selection);
    return;
  }
  logicWindow = floatWindow('Logic Designer', logic.element, {
    key: 'logic', width: Math.min(1200, innerWidth - 80), height: Math.min(760, innerHeight - 80),
    onDock: () => { logicWindow = null; localStorage.setItem('protosim.logicUndocked', '0'); app.selection = { kind: 'logic', key: '' }; showSelection(true); },
  });
  logicWindow.element.classList.add('logic-window');
  removeLogicTab();
  localStorage.setItem('protosim.logicUndocked', '1');
  // Like the desktop: the first device is shown in its place (or the start page when there is none).
  if (app.selection?.kind === 'logic') { const first = app.doc?.devices[0]; select(first ? { kind: 'device', key: first.name.toLowerCase() } : null); }
  logic.live();
}

// ---- Left panel ----

let showRemote = true;
function setShowRemote(v) {
  showRemote = v;
  localStorage.setItem('protosim.showRemote', v ? '1' : '0');
  const n = app.nav;
  if (!n) return;
  // When undocked the panel lives in its own window, so it stays visible there.
  n.remote.el.hidden = !v && !floats.remote;
  n.splitter.hidden = !v || !!floats.remote || !!floats.local;
}

function toggleFloat(which) {
  const n = app.nav;
  const p = n[which];
  if (floats[which]) { floats[which].close(); delete floats[which]; restorePanel(which); return; }
  const placeholder = document.createComment(which);
  p.el.replaceWith(placeholder);
  p.placeholder = placeholder;
  floats[which] = floatWindow(which === 'local' ? 'Local Endpoints' : 'Remote Endpoints', p.el, {
    key: `nav-${which}`, width: 300, height: 460, onDock: () => { delete floats[which]; restorePanel(which); },
  });
  p.el.classList.add('floating');
  setShowRemote(showRemote);
}
function restorePanel(which) {
  const p = app.nav[which];
  p.el.classList.remove('floating');
  p.placeholder?.replaceWith(p.el);
  p.placeholder = null;
  setShowRemote(showRemote);
}

function setLeftPanel(collapsed) {
  $('contentGrid').classList.toggle('collapsed', collapsed);
  localStorage.setItem('protosim.navCollapsed', collapsed ? '1' : '0');
  const b = $('collapseButton');
  clear(b).append(icon(collapsed ? 'right' : 'left'));
  b.title = collapsed ? 'Show the left panel (Ctrl+B)' : 'Hide the left panel (Ctrl+B)';
}
function toggleLeftPanel() { setLeftPanel(!$('contentGrid').classList.contains('collapsed')); }

// ---- Simulation toggle and status bar ----

function simulationButton() {
  const on = !!app.live?.simulationEnabled;
  const b = $('simulationButton');
  const text = on ? 'Disable Simulation' : 'Enable Simulation';
  if (b.dataset.state === text) return;
  b.dataset.state = text;
  clear(b).append(icon(on ? 'stop' : 'play'), h('span', null, text));
  b.classList.toggle('checked', on);
}

function statusBar() {
  const devices = app.doc?.devices || [];
  const live = app.live?.devices || [];
  const running = live.filter(d => d.state === 'Running').length;
  const connections = live.reduce((n, d) => n + (d.statistics?.activeConnections || 0), 0);
  const rate = live.reduce((n, d) => n + (d.statistics?.requestsPerSecond || 0), 0);
  const clients = app.doc?.clients || [];
  const clientsRunning = (app.live?.clients || []).filter(c => c.running).length;
  const server = app.info?.name || location.host;
  const text = `${online ? `Connected to ${server}` : 'The server is not reachable'} · ${running}/${devices.length} endpoints running · ${n0(connections)} connections · ${rate.toFixed(1)} req/s · `
    + (clients.length ? `${clientsRunning}/${clients.length} clients running · ` : '')
    + `simulation ${app.live?.simulationEnabled ? 'enabled' : 'disabled'}`;
  const bar = $('statusbar');
  if (bar.textContent !== text) bar.textContent = text;
  bar.classList.toggle('offline', !online);
}

// ---- File menu ----

async function newProject() {
  if (!await confirmBox('New Project', 'Replace the server\'s project with an empty one? Endpoints, clients and logic are removed; unsaved changes are lost.', 'Yes')) return;
  await flush();
  await loading('Creating project…', async () => {
    await api.put('/project', { version: 1, devices: [], clients: [], logic: [], logicInstances: [], equipment: [], dashboards: [], lookupTables: [] });
    app.selection = null;
    await reload();
  });
}

async function openProject() {
  const file = await pickFile('.psim,.json,application/json');
  if (!file) return;
  await flush();
  await loading(`Opening ${file.name}…`, async () => {
    await api.put('/project', await file.text(), { contentType: 'application/json' });
    app.selection = null;
    await reload();
  });
  toast(`Opened ${file.name}. Use File > Save to keep it on the server.`);
}

async function saveProject() {
  await flush();
  await api.post('/project/save');
  projectSaved();
  toast('Project saved on the server.');
}

/** Like the desktop's Save As while connected to a server: keeps a copy of the server's project in a file the user chooses. */
async function saveProjectAs() {
  await saveFileAs(async () => {
    await flush();
    return (await api.request('GET', '/project', undefined, { raw: true })).blob();
  }, `${app.info?.projectName || 'Simulation'}.psim`, { title: "Save a Copy of the Server's Project" });
}

async function disconnect() {
  await flush().catch(() => {});
  signedIn = false;
  api.forget();
  showLogin('');
}

// ---- Help menu ----

function showHelp() { window.open('/app/help.html', '_blank', 'noopener'); }

async function showAbout() {
  const i = await api.get('/info');
  const plugins = [...app.plugins.values()];
  const list = h('div', { class: 'card about-list' }, plugins.map(p => h('div', { class: 'item' },
    icon('device'), h('div', null, h('div', { style: { fontWeight: '600' } }, p.displayName), h('div', { class: 'caption' }, p.description || '')))));
  await (await import('./ui.js')).dialog('About ProtoSim', [
    h('div', { class: 'about-head' },
      h('span', { class: 'logo' }, icon('device')),
      h('div', null,
        h('div', { class: 'pageTitle' }, 'ProtoSim'),
        h('div', { class: 'caption' }, `Version ${i.version}`),
        h('div', { class: 'caption', style: { marginTop: '8px', whiteSpace: 'normal' } }, 'Industrial protocol simulator. Simulate devices that real SCADA, HMI and PLC clients can connect to.'))),
    h('div', { class: 'sectionHeader' }, `SIMULATION DEVICES (${plugins.length})`),
    list,
    h('div', { class: 'caption' }, `Server ${i.name} · project ${i.projectPath || 'not saved yet'} · started ${new Date(i.startedUtc).toLocaleString()}`),
  ], [{ label: 'Close', value: true, primary: true }], { cls: 'medium', cancelValue: true });
}

// ---- Live poll ----

let pollTimer = null;
let polling = false;
let logSeq = 0;
let logDevice = null;

function startPolling() {
  stopPolling();
  const tick = async () => {
    await poll();
    pollTimer = setTimeout(tick, app.fastPollMs || 1000);
  };
  pollTimer = setTimeout(tick, 1000);
}

function stopPolling() {
  clearTimeout(pollTimer);
  pollTimer = null;
}

async function poll() {
  if (polling || !signedIn) return;
  polling = true;
  try {
    const device = app.selection?.kind === 'device' ? findDevice(app.selection.key)?.name : null;
    if (device?.toLowerCase() !== logDevice) { logDevice = device?.toLowerCase() || null; logSeq = 0; app.deviceLog = []; }
    const query = device ? `?device=${enc(device)}&after=${logSeq}` : '';
    const state = await api.get('/state' + query);
    if (state.revision !== app.revision && !app.pending && !app.applying) {
      // Someone else (the desktop app, another browser) changed the project.
      await reload();
      return;
    }
    setLive(state);
    if (device) {
      const entries = state.devices.find(d => d.name.toLowerCase() === device.toLowerCase())?.log || [];
      if (entries.length) {
        logSeq = entries[entries.length - 1].seq;
        for (const entry of entries) app.deviceLog.push({ device: device.toLowerCase(), entry });
        if (app.deviceLog.length > 2000) app.deviceLog.splice(0, app.deviceLog.length - 2000);
        deviceLogArrived(device, entries);
      }
    }
    emit('live', state);
  } catch (e) {
    if (e?.status && e.status !== 401) console.warn(e);
  } finally {
    polling = false;
  }
}

// ---- Go ----

(async () => {
  if (!api.token) { showLogin(''); return; }
  try { await start(); } catch (e) { if (e?.status !== 401) showLogin(e?.message || String(e)); }
})();
