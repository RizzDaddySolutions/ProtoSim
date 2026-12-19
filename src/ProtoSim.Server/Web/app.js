// Entry point of the browser client: sign-in, the window shell (menus, docking panels) and the live poll.

import { api, enc } from './api.js';
import { h, clear, toast, showError, alertBox, confirmBox, pickFile } from './ui.js';
import { app, on, emit, flush, reload, findDevice } from './state.js';
import { DockManager } from './dock.js';
import { devicesPanel, clientsPanel, editorPanel, deviceLogArrived } from './endpoints.js';
import { logicPanel, palettePanel, tagsPanel } from './logic.js';

const $ = id => document.getElementById(id);

app.deviceLog = [];

// ---- Theme ----

const themeKey = 'protosim.theme';
function applyTheme() {
  const saved = localStorage.getItem(themeKey);
  const dark = saved ? saved === 'dark' : window.matchMedia?.('(prefers-color-scheme: dark)').matches;
  document.documentElement.dataset.theme = dark ? 'dark' : 'light';
}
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
api.onUnauthorized = () => {
  if (!signedIn && !api.token) return;
  signedIn = false;
  api.forget();
  showLogin('Missing or wrong access token.');
};

api.onOnline = online => {
  const c = $('connection');
  c.className = 'connection ' + (online ? 'ok' : 'bad');
  c.textContent = online ? 'Connected' : 'Offline';
};

// ---- Start-up ----

let shellBuilt = false;
let dock = null;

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
  await reload();
  startPolling();
}

// ---- Shell ----

const panelDefs = [
  { id: 'devices', title: 'LOCAL ENDPOINTS', home: { with: 'clients', zone: 'top', side: 'left' } },
  { id: 'clients', title: 'REMOTE ENDPOINTS', home: { with: 'devices', zone: 'bottom', side: 'left' } },
  { id: 'editor', title: 'EDITOR', home: { with: 'logic', zone: 'center' } },
  { id: 'logic', title: 'LOGIC DESIGNER', home: { with: 'editor', zone: 'center' } },
  { id: 'palette', title: 'BLOCKS', home: { with: 'tags', zone: 'top', side: 'right' } },
  { id: 'tags', title: 'PROJECT TAGS', home: { with: 'palette', zone: 'bottom', side: 'right' } },
];

const defaultLayout = {
  root: {
    t: 'split', dir: 'row', sizes: [0.2, 0.62, 0.18], children: [
      { t: 'split', dir: 'col', sizes: [0.55, 0.45], children: [{ t: 'tabs', ids: ['devices'] }, { t: 'tabs', ids: ['clients'] }] },
      { t: 'tabs', ids: ['editor', 'logic'], active: 'editor' },
      { t: 'split', dir: 'col', sizes: [0.6, 0.4], children: [{ t: 'tabs', ids: ['palette'] }, { t: 'tabs', ids: ['tags'] }] },
    ],
  },
  floating: [],
};

function buildShell() {
  shellBuilt = true;
  dock = new DockManager({
    root: $('dockRoot'), floatLayer: $('floatLayer'), overlay: $('dockOverlay'), ghost: $('dockGhost'),
    storageKey: 'protosim.layout', defaultLayout, onChange: buildViewMenu,
  });
  const editor = editorPanel();
  const logic = logicPanel();
  const elements = {
    devices: devicesPanel(),
    clients: clientsPanel(),
    editor: editor.element,
    logic: logic.element,
    palette: palettePanel(type => { dock.show('logic'); logic.addAtCenter(type); }),
    tags: tagsPanel(),
  };
  for (const p of panelDefs) dock.register(p.id, p.title, elements[p.id], p.home);
  dock.load();
  on('editor-title', t => dock.setTitle('editor', t === 'Editor' ? 'EDITOR' : t.toUpperCase()));
  on('select', s => { if (s) dock.show('editor'); });

  buildMenus();
  buildViewMenu();

  $('simulationSwitch').addEventListener('change', async e => {
    try { await api.put('/simulation', { enabled: e.target.checked }); } catch (err) { showError(err); e.target.checked = !e.target.checked; }
  });

  on('project', () => {
    $('projectName').textContent = app.info?.projectName ? `— ${app.info.projectName}` : '';
    document.title = app.info?.projectName ? `${app.info.projectName} · ProtoSim` : 'ProtoSim';
    app.deviceLog = [];
    logSeq = 0;
  });
  on('live', state => {
    $('simulationSwitch').checked = !!state.simulationEnabled;
    const w = $('warnings');
    const warnings = state.warnings || [];
    w.hidden = !warnings.length;
    w.textContent = warnings.join('\n');
  });
  on('dirty', dirty => { $('connection').title = dirty ? 'Sending changes to the server…' : 'Connection to the server'; });

  window.addEventListener('beforeunload', e => { if (app.pending || app.applying) { flush().catch(() => {}); e.preventDefault(); } });
}

function buildMenus() {
  const menus = [...document.querySelectorAll('.menu')];
  const closeAll = () => menus.forEach(m => m.classList.remove('open'));
  for (const m of menus) {
    m.querySelector('.menu-button').addEventListener('click', e => {
      e.stopPropagation();
      const open = m.classList.contains('open');
      closeAll();
      if (!open) m.classList.add('open');
    });
    m.querySelector('.menu-button').addEventListener('mouseenter', () => {
      if (menus.some(x => x.classList.contains('open')) && !m.classList.contains('open')) { closeAll(); m.classList.add('open'); }
    });
  }
  document.addEventListener('click', e => {
    const item = e.target.closest('.menu-items button');
    if (item || !e.target.closest('.menu')) closeAll();
    if (item?.dataset.action) runAction(item.dataset.action).catch(showError);
  });
  document.addEventListener('keydown', e => { if (e.key === 'Escape') closeAll(); });
}

function buildViewMenu() {
  const menu = $('viewMenu');
  clear(menu);
  for (const p of panelDefs) {
    menu.append(h('button', { type: 'button', class: dock.isVisible(p.id) ? 'checked' : 'unchecked', onclick: () => dock.toggle(p.id) },
      p.id === 'editor' ? 'Editor' : p.title.charAt(0) + p.title.slice(1).toLowerCase()));
  }
  menu.append(h('hr'),
    h('button', { type: 'button', onclick: () => dock.reset() }, 'Reset layout'),
    h('button', {
      type: 'button', class: document.documentElement.dataset.theme === 'dark' ? 'checked' : 'unchecked',
      onclick: () => { localStorage.setItem(themeKey, document.documentElement.dataset.theme === 'dark' ? 'light' : 'dark'); applyTheme(); buildViewMenu(); },
    }, 'Dark theme'));
}

async function runAction(action) {
  switch (action) {
    case 'project-new': {
      if (!await confirmBox('New project', 'Replace the server\'s project with an empty one? Endpoints, clients and logic are removed; unsaved changes are lost.', 'Replace')) return;
      await flush();
      await api.put('/project', { version: 1, devices: [], clients: [], logic: [], logicInstances: [] });
      app.selection = null;
      await reload();
      toast('New project started. Use Project > Save on server to keep it.');
      return;
    }
    case 'project-open': {
      const file = await pickFile('.psim,.json,application/json');
      if (!file) return;
      await flush();
      await api.put('/project', await file.text(), { contentType: 'application/json' });
      app.selection = null;
      await reload();
      toast(`Opened ${file.name}. Use Project > Save on server to keep it.`);
      return;
    }
    case 'project-save':
      await flush();
      await api.post('/project/save');
      toast('Project saved on the server.');
      return;
    case 'project-download':
      await flush();
      await api.download('/project', 'project.psim');
      return;
    case 'start-all':
      await flush();
      await api.post('/devices/start-all');
      return;
    case 'stop-all':
      await api.post('/devices/stop-all');
      return;
    case 'logout':
      await flush().catch(() => {});
      signedIn = false;
      api.forget();
      showLogin('');
      return;
    case 'about': {
      const i = await api.get('/info');
      await alertBox('About this server', [
        `ProtoSim server ${i.version} on ${i.name}`,
        `Project: ${i.projectPath || 'not saved yet'}`,
        `Local endpoints: ${i.devicesRunning} of ${i.devices} running · Remote endpoints: ${i.clientsRunning} of ${i.clients} polling`,
        `Logic: ${i.logicPrograms} programs, ${i.logicInstances} instances, ${i.logicRunning ? 'running' : 'stopped'} (scan ${i.logicScanMs} ms)`,
        `Started ${new Date(i.startedUtc).toLocaleString()}`,
      ].join('\n'));
      return;
    }
    case 'docking-help':
      await alertBox('Docking tips', 'Drag a panel\'s tab to move it: drop it on the side or middle of another panel, on the edge of the window, or anywhere else to float it. Double-click a tab to float it, and a floating window\'s title to dock it again. Close panels with ✕ and bring them back from View. View > Reset layout restores the default arrangement.');
      return;
  }
}

// ---- Live poll ----

let pollTimer = null;
let polling = false;
let logSeq = 0;
let logDevice = null;

function startPolling() {
  stopPolling();
  pollTimer = setInterval(poll, 1000);
}

function stopPolling() {
  clearInterval(pollTimer);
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
    app.live = state;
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
