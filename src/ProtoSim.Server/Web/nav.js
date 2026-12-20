// The left panel: LOCAL ENDPOINTS (simulated devices) and REMOTE ENDPOINTS (protocol clients), like MainWindow.axaml's
// navigation lists, with groups, context menus, drag and drop into groups, and Start all / Stop all / Remove below.

import { api, enc } from './api.js';
import { h, clear, icon, btn, openMenu, dropButton, promptBox, showError, uniqueName, newId, clone } from './ui.js';
import { app, on, emit, changed, flush, reload, pluginOf, liveDevice, liveClient, findDevice, findClient } from './state.js';

export function select(selection) {
  if (app.selection?.kind === selection?.kind && app.selection?.key === selection?.key) return;
  app.selection = selection;
  emit('select', selection);
}

const collapsedKey = 'protosim.collapsedGroups';
const collapsed = new Set(JSON.parse(localStorage.getItem(collapsedKey) || '[]'));
const saveCollapsed = () => localStorage.setItem(collapsedKey, JSON.stringify([...collapsed]));

// ---- Shared actions (menus, context menus, buttons) ----

export function addDeviceItems() {
  return [...app.plugins.values()].map(p => ({ label: p.displayName, title: p.description, action: () => addDevice(p.id) }));
}

export function addClientItems() {
  return [...app.plugins.values()].filter(p => p.supportsClient).map(p => ({ label: p.displayName, title: p.description, action: () => addClient(p.id) }));
}

async function addDevice(pluginId) {
  await flush();
  const detail = await api.post('/devices', { pluginId, sampleTags: true });
  await reload();
  select({ kind: 'device', key: detail.device.name.toLowerCase() });
}

function addClient(pluginId) {
  const plugin = pluginOf(pluginId);
  const client = {
    id: newId(32), pluginId, name: uniqueName(`${plugin.displayName} client`, app.doc.clients.map(c => c.name)), group: '',
    settings: plugin.defaultClientSettings ? clone(plugin.defaultClientSettings) : {}, request: null,
    pollIntervalMs: 1000, autoPoll: false, mappings: [], tags: [],
  };
  app.doc.clients.push(client);
  changed({ structure: true });
  select({ kind: 'client', key: client.id });
}

export const selectedDevice = () => (app.selection?.kind === 'device' ? findDevice(app.selection.key) : null);
export const selectedClient = () => (app.selection?.kind === 'client' ? findClient(app.selection.key) : null);

export async function duplicateSelected() {
  const d = selectedDevice();
  if (!d) return;
  await flush();
  const detail = await api.post(`/devices/${enc(d.name)}/duplicate`);
  await reload();
  select({ kind: 'device', key: detail.device.name.toLowerCase() });
}

export async function removeSelected() {
  const { confirmBox } = await import('./ui.js');
  const d = selectedDevice();
  const c = selectedClient();
  if (d) {
    if (!await confirmBox('Remove', `Remove '${d.name}' and its ${d.tags.length} tags?`, 'Remove')) return;
    await flush();
    await api.del(`/devices/${enc(d.name)}`);
    app.selection = null;
    await reload();
    emit('select', null);
  } else if (c) {
    if (!await confirmBox('Remove', `Remove remote endpoint '${c.name}'? Local tags that use it as their source will show an error until you choose another source.`, 'Remove')) return;
    app.doc.clients.splice(app.doc.clients.indexOf(c), 1);
    app.selection = null;
    changed({ structure: true });
    emit('select', null);
  }
}

export async function startStopDevice(d, start) {
  await flush();
  await api.post(`/devices/${enc(d.name)}/${start ? 'start' : 'stop'}`);
}

export async function startStopClient(c, start) {
  await flush();
  await api.post(`/clients/${enc(c.id)}/${start ? 'start' : 'stop'}`);
}

export async function startAllDevices() { await flush(); await api.post('/devices/start-all'); }
export async function stopAllDevices() { await api.post('/devices/stop-all'); }
export async function startAllClients() { await flush(); for (const c of app.doc.clients) if (!liveClient(c.id)?.running) await api.post(`/clients/${enc(c.id)}/start`).catch(showError); }
export async function stopAllClients() { for (const c of app.doc.clients) if (liveClient(c.id)?.running) await api.post(`/clients/${enc(c.id)}/stop`).catch(showError); }

const deviceGroupNames = () => [...new Set(app.doc.devices.map(d => d.group).filter(Boolean))].sort((a, b) => a.localeCompare(b));
const clientGroupNames = () => [...new Set(app.doc.clients.map(c => c.group).filter(Boolean))].sort((a, b) => a.localeCompare(b));

const isDeviceItem = item => 'faults' in item;

function moveTo(item, group) {
  item.group = group || (isDeviceItem(item) ? null : '');
  changed({ structure: true });
}

/** The existing groups (current one checked), "New group…" and "No group". */
export function groupMenuItems(item, isDevice) {
  const names = isDevice ? deviceGroupNames() : clientGroupNames();
  const items = names.map(n => ({ label: n, checked: (item.group || '').toLowerCase() === n.toLowerCase(), action: () => moveTo(item, n) }));
  items.push({
    label: 'New group…',
    action: async () => {
      const name = await promptBox('New group', `Group name for ${item.name}. ${isDevice ? 'Devices' : 'Endpoints'} in a group are listed together and the group can be collapsed.`);
      if (name) moveTo(item, name);
    },
  });
  if (item.group) items.push('-', { label: 'No group', action: () => moveTo(item, null) });
  return items;
}

// ---- Panels ----

function panel({ cls, title, tip, addTip, addItems, onDock }) {
  const list = h('div', { class: 'navlist', role: 'listbox' });
  const addButton = dropButton(h('button', { type: 'button', class: 'menu-add', title: addTip }, icon('add'), h('span', null, 'Add')), addItems);
  const dockButton = btn('', { icon: 'undock', cls: 'dock', title: `Undock ${title.toLowerCase()}`, onclick: () => onDock() });
  const header = h('div', { class: 'navhead', title: tip },
    h('span', { class: 'grip' }, icon('grip')), h('span', { class: 'title sectionHeader' }, title), dockButton, addButton);
  header.addEventListener('dblclick', e => { if (!e.target.closest('button')) onDock(); });
  const el = h('div', { class: 'navpanel ' + cls }, header, list);
  return { el, list, header, dockButton };
}

export function buildNav(col, { onDockLocal, onDockRemote }) {
  const local = panel({
    cls: 'local', title: 'LOCAL ENDPOINTS', tip: 'Drag to undock, move or dock local endpoints', addTip: 'Add a simulated device',
    addItems: addDeviceItems, onDock: onDockLocal,
  });
  const remote = panel({
    cls: 'remote', title: 'REMOTE ENDPOINTS', tip: 'Drag to undock, move or dock remote endpoints', addTip: 'Add a remote endpoint',
    addItems: addClientItems, onDock: onDockRemote,
  });
  const splitter = h('div', { class: 'navpanel-splitter', title: 'Resize endpoint panels' });
  splitter.addEventListener('pointerdown', e => {
    e.preventDefault();
    const a = local.el.getBoundingClientRect(), b = remote.el.getBoundingClientRect();
    const total = a.height + b.height, startY = e.clientY;
    document.body.classList.add('dragging');
    const move = ev => {
      const top = Math.max(60, Math.min(total - 60, a.height + ev.clientY - startY));
      local.el.style.flex = `${top} 1 0`;
      remote.el.style.flex = `${total - top} 1 0`;
    };
    const up = () => {
      document.body.classList.remove('dragging');
      window.removeEventListener('pointermove', move);
      window.removeEventListener('pointerup', up);
      localStorage.setItem('protosim.navSplit', JSON.stringify([local.el.style.flex, remote.el.style.flex]));
    };
    window.addEventListener('pointermove', move);
    window.addEventListener('pointerup', up);
  });
  try { const [x, y] = JSON.parse(localStorage.getItem('protosim.navSplit') || 'null') || []; if (x && y) { local.el.style.flex = x; remote.el.style.flex = y; } } catch { /* default */ }

  const startAll = btn('Start all', { icon: 'play', toolbar: true, title: 'Start all devices (F5)', onclick: () => startAllDevices().catch(showError) });
  const stopAll = btn('Stop all', { icon: 'stop', toolbar: true, title: 'Stop all devices (Shift+F5)', onclick: () => stopAllDevices().catch(showError) });
  const remove = btn('', { icon: 'delete', toolbar: true, title: 'Remove the selected endpoint or client', onclick: () => removeSelected().catch(showError) });
  const foot = h('div', { class: 'navfoot' }, startAll, stopAll, remove);
  // Like the desktop's Remove button: only a selected endpoint or client can be removed.
  const removeState = () => { remove.disabled = !selectedDevice() && !selectedClient(); };
  removeState();
  on('select', removeState);
  on('structure', removeState);
  on('project', removeState);

  clear(col).append(local.el, splitter, remote.el, foot);

  // ---- Device list ----
  const deviceRows = new Map();
  const clientRows = new Map();
  let dragged = null;

  function dropTarget(el, getGroup, isDevice) {
    el.addEventListener('dragover', e => {
      if (!dragged || dragged.isDevice !== isDevice) return;
      e.preventDefault();
      e.stopPropagation();
      el.classList.add(el.classList.contains('navlist') ? 'drop-none' : 'drop');
    });
    el.addEventListener('dragleave', () => el.classList.remove('drop', 'drop-none'));
    el.addEventListener('drop', e => {
      el.classList.remove('drop', 'drop-none');
      if (!dragged || dragged.isDevice !== isDevice) return;
      e.preventDefault();
      e.stopPropagation();
      const item = dragged.item;
      dragged = null;
      const g = getGroup();
      if ((item.group || '') !== (g || '')) moveTo(item, g);
    });
  }
  dropTarget(local.list, () => null, true);
  dropTarget(remote.list, () => null, false);

  function itemRow(item, isDevice) {
    const key = isDevice ? item.name.toLowerCase() : item.id;
    const dot = h('span', { class: 'dot' });
    const caption = h('span', { class: 'caption' });
    const row = h('div', {
      class: 'nav-item', role: 'option', tabindex: '-1', draggable: 'true',
      onclick: () => select({ kind: isDevice ? 'device' : 'client', key }),
      ondragstart: e => { dragged = { item, isDevice }; e.dataTransfer.effectAllowed = 'move'; e.dataTransfer.setData('text/plain', item.name); },
      ondragend: () => { dragged = null; },
      oncontextmenu: e => {
        e.preventDefault();
        select({ kind: isDevice ? 'device' : 'client', key });
        const running = isDevice ? liveDevice(item.name)?.state === 'Running' : !!liveClient(item.id)?.running;
        openMenu({ x: e.clientX, y: e.clientY }, [
          { label: 'Start', disabled: running, action: () => (isDevice ? startStopDevice(item, true) : startStopClient(item, true)) },
          { label: 'Stop', disabled: !running, action: () => (isDevice ? startStopDevice(item, false) : startStopClient(item, false)) },
          '-',
          { label: 'Move to group', items: () => groupMenuItems(item, isDevice) },
          ...(isDevice ? [{ label: 'Duplicate', action: duplicateSelected }] : []),
          { label: 'Remove…', action: removeSelected },
        ]);
      },
    }, item.group ? h('span', { class: 'indent' }) : null, dot, h('div', { class: 'texts' }, h('div', { class: 'name' }, item.name), caption));
    (isDevice ? deviceRows : clientRows).set(key, { row, dot, caption, item });
    return row;
  }

  function groupRow(name, members, isDevice) {
    const id = `${isDevice ? 'device' : 'client'}:${name.toLowerCase()}`;
    const isCollapsed = collapsed.has(id);
    const summary = h('span', { class: 'caption' });
    const row = h('div', { class: 'nav-group', title: 'Click to collapse or expand. Right-click for more.' },
      h('span', { class: 'chev' }, icon(isCollapsed ? 'right' : 'down')), h('span', { class: 'name' }, name), summary);
    row._summary = () => {
      const running = members.filter(m => (isDevice ? liveDevice(m.name)?.state === 'Running' : liveClient(m.id)?.running)).length;
      summary.textContent = isDevice
        ? (running > 0 ? `${running}/${members.length} running` : `${members.length} device${members.length === 1 ? '' : 's'}`)
        : `${running}/${members.length} running`;
    };
    row.addEventListener('click', () => {
      if (collapsed.has(id)) collapsed.delete(id); else collapsed.add(id);
      saveCollapsed();
      build();
    });
    row.addEventListener('contextmenu', e => {
      e.preventDefault();
      const run = async start => {
        await flush();
        for (const m of members) await (isDevice ? startStopDevice(m, start) : startStopClient(m, start)).catch(showError);
      };
      openMenu({ x: e.clientX, y: e.clientY }, [
        { label: isDevice ? 'Start devices in group' : 'Start endpoints in group', action: () => run(true) },
        { label: isDevice ? 'Stop devices in group' : 'Stop endpoints in group', action: () => run(false) },
        '-',
        {
          label: 'Rename group…',
          action: async () => {
            const n = await promptBox('Rename group', '', name);
            if (!n || n === name) return;
            for (const m of members) m.group = n;
            changed({ structure: true });
          },
        },
        { label: 'Ungroup', title: `Move the ${isDevice ? 'devices' : 'endpoints'} out of the group (nothing is deleted)`, action: () => { for (const m of members) m.group = isDevice ? null : ''; changed({ structure: true }); } },
      ]);
    });
    dropTarget(row, () => name, isDevice);
    groupRows.push(row);
    return row;
  }

  let groupRows = [];

  function fill(list, items, isDevice) {
    clear(list);
    const groups = new Map();
    for (const it of items) if (it.group) {
      const k = it.group.toLowerCase();
      if (!groups.has(k)) groups.set(k, { name: it.group, members: [] });
      groups.get(k).members.push(it);
    }
    // Groups first (in name order), then ungrouped items in project order, like the desktop list.
    for (const g of [...groups.values()].sort((a, b) => a.name.localeCompare(b.name))) {
      list.append(groupRow(g.name, g.members, isDevice));
      if (!collapsed.has(`${isDevice ? 'device' : 'client'}:${g.name.toLowerCase()}`)) for (const m of g.members) list.append(itemRow(m, isDevice));
    }
    for (const it of items) if (!it.group) list.append(itemRow(it, isDevice));
  }

  function build() {
    deviceRows.clear();
    clientRows.clear();
    groupRows = [];
    fill(local.list, app.doc?.devices || [], true);
    fill(remote.list, app.doc?.clients || [], false);
    refresh();
  }

  function refresh() {
    for (const [key, r] of deviceRows) {
      const live = liveDevice(r.item.name);
      const info = app.devicesInfo.get(key);
      const state = live?.state || info?.state || 'Stopped';
      r.dot.className = 'dot ' + state;
      r.dot.title = state === 'Faulted' ? `Faulted: ${live?.lastError || info?.lastError || ''}` : state;
      r.caption.textContent = `${info?.protocol || pluginOf(r.item.pluginId).displayName} · ${info?.endpoint || ''}`;
      r.row.classList.toggle('selected', app.selection?.kind === 'device' && app.selection.key === key);
    }
    for (const [key, r] of clientRows) {
      const live = liveClient(key);
      r.dot.className = 'dot ' + (live?.error ? 'Faulted' : live?.running ? 'Running' : 'Stopped');
      r.dot.title = live?.error || '';
      r.caption.textContent = `${pluginOf(r.item.pluginId).displayName} · ${r.item.tags.length} tags - ${live?.running ? 'running' : 'stopped'}`;
      r.row.title = clientEndpoint(r.item);
      r.row.classList.toggle('selected', app.selection?.kind === 'client' && app.selection.key === key);
    }
    for (const g of groupRows) g._summary();
    const anyStopped = (app.doc?.devices || []).some(d => liveDevice(d.name)?.state !== 'Running');
    const anyRunning = (app.doc?.devices || []).some(d => liveDevice(d.name)?.state === 'Running');
    startAll.disabled = !anyStopped;
    stopAll.disabled = !anyRunning;
    remove.disabled = !(selectedDevice() || selectedClient());
  }

  on('project', build);
  on('structure', build);
  on('select', refresh);
  on('live', refresh);
  on('devices-info', refresh);

  return { local, remote, splitter, foot, build };
}

export function clientEndpoint(c) {
  const s = c.settings || {};
  const host = s.host ?? s.Host ?? s.endpointUrl ?? s.EndpointUrl ?? s.baseUrl ?? s.url ?? s.brokerHost ?? '';
  const port = s.port ?? s.Port;
  return host ? `${host}${port ? ':' + port : ''}` : '';
}
