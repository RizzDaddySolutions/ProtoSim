// Navigation lists (LOCAL ENDPOINTS = devices, REMOTE ENDPOINTS = clients) and the editor for the selected one.

import { api, enc } from './api.js';
import {
  h, clear, toast, showError, confirmBox, promptBox, chooseBox, editing, uniqueName, newId, clone, pickFile,
} from './ui.js';
import {
  app, on, emit, changed, flush, reload, pluginOf, findDevice, findClient, liveDevice, liveClient, rewriteRefs, resolveRef,
} from './state.js';

// ---- Selection ----

export function select(selection) {
  app.selection = selection;
  emit('select', selection);
}

const isSelected = (kind, key) => app.selection?.kind === kind && app.selection.key === key;

// ---- Settings forms (the browser's property grid) ----

/** Builds labelled editors for the given property descriptions, bound to obj. onEdit runs after every valid change. */
export function settingsForm(props, obj, onEdit, { disabled = false } = {}) {
  const grid = h('div', { class: 'settings' });
  let group = null;
  for (const p of props) {
    if (p.group !== group) { group = p.group; grid.append(h('h4', null, group)); }
    const key = Object.keys(obj).find(k => k.toLowerCase() === p.name.toLowerCase()) ?? p.name;
    const value = obj[key];
    let input;
    const set = v => { obj[key] = v; onEdit(key, v); };
    switch (p.kind) {
      case 'bool':
        input = h('input', { type: 'checkbox', checked: !!value, onchange: e => set(e.target.checked) });
        break;
      case 'enum':
        input = h('select', { onchange: e => set(e.target.value || null) },
          p.nullable ? h('option', { value: '' }, '(none)') : null,
          (p.choices || []).map(c => h('option', { value: c }, c)));
        input.value = value ?? '';
        break;
      case 'multiline':
        input = h('textarea', { rows: 8, spellcheck: 'false', oninput: e => set(e.target.value) });
        input.value = value ?? '';
        break;
      case 'integer':
      case 'number':
        input = h('input', {
          type: 'number', step: p.kind === 'integer' ? '1' : 'any', min: p.min ?? undefined, max: p.max ?? undefined,
          value: value ?? '',
          oninput: e => {
            const text = e.target.value.trim();
            if (text === '' && p.nullable) { e.target.classList.remove('invalid'); set(null); return; }
            const n = Number(text);
            const ok = text !== '' && Number.isFinite(n) && (p.kind !== 'integer' || Number.isInteger(n))
              && (p.min == null || n >= p.min) && (p.max == null || n <= p.max);
            e.target.classList.toggle('invalid', !ok);
            if (ok) set(n);
          },
        });
        break;
      default:
        input = h('input', { type: 'text', spellcheck: 'false', value: value ?? '', oninput: e => set(e.target.value) });
    }
    if (disabled) input.disabled = true;
    input.id = 'f-' + Math.random().toString(36).slice(2);
    const label = h('label', { for: input.id, title: p.description || '' }, p.displayName);
    if (p.kind === 'multiline') grid.append(label, input);
    else grid.append(label, input, h('span', { class: 'help' }, p.description || ''));
  }
  if (!props.length) grid.append(h('p', { class: 'caption' }, 'Nothing to set.'));
  return grid;
}

// ---- Navigation panels ----

const collapsedKey = 'protosim.collapsed';
const collapsed = new Set(JSON.parse(localStorage.getItem(collapsedKey) || '[]'));
const saveCollapsed = () => localStorage.setItem(collapsedKey, JSON.stringify([...collapsed]));

function navPanel({ kind, title, addLabel, onAdd, items, groupOf, setGroup, render }) {
  const list = h('div', { class: 'nav-list' });
  const el = h('div', null,
    h('div', { class: 'nav-toolbar' },
      h('button', { type: 'button', class: 'add', title: `Add ${addLabel}`, onclick: () => onAdd().catch(showError) }, 'Add'),
      h('span', { class: 'spacer' }),
      h('button', { type: 'button', class: 'icon', title: 'New group', onclick: () => newGroup() }, '▤')),
    list);

  let dragged = null;
  async function newGroup(item) {
    const name = (await promptBox('New group', 'Group name', uniqueName('Group', groupNames())))?.trim();
    if (!name) return;
    if (item) setGroup(item, name);
    else extraGroups.add(name);
    changed({ structure: true });
    build();
  }
  const extraGroups = new Set();
  const groupNames = () => new Set([...items().map(groupOf).filter(Boolean), ...extraGroups]);

  function dropTarget(target, groupName) {
    target.addEventListener('dragover', e => {
      if (!dragged) return;
      e.preventDefault();
      target.classList.add('drop');
    });
    target.addEventListener('dragleave', () => target.classList.remove('drop'));
    target.addEventListener('drop', e => {
      target.classList.remove('drop');
      if (!dragged) return;
      e.preventDefault();
      e.stopPropagation();
      setGroup(dragged, groupName);
      dragged = null;
      changed({ structure: true });
    });
  }
  dropTarget(list, '');

  function itemRow(item) {
    const info = render(item);
    const row = h('div', {
      class: 'nav-item' + (isSelected(kind, info.key) ? ' selected' : ''), draggable: 'true', title: info.tooltip || '',
      dataset: { key: info.key },
      onclick: () => select({ kind, key: info.key }),
      ondragstart: e => { dragged = item; e.dataTransfer.effectAllowed = 'move'; e.dataTransfer.setData('text/plain', info.name); },
      ondragend: () => { dragged = null; },
      oncontextmenu: async e => {
        e.preventDefault();
        const groups = [...groupNames()].sort();
        const choice = await chooseBox(`Move ${info.name} to a group`, [
          ...groups.map(g => ({ label: g, value: { g } })),
          { label: 'New group…', value: { create: true } },
          { label: 'No group', value: { g: '' } },
        ]);
        if (!choice) return;
        if (choice.create) return newGroup(item);
        setGroup(item, choice.g);
        changed({ structure: true });
      },
    }, h('span', { class: 'dot ' + (info.state || '') }), h('span', { class: 'name' }, info.name), h('span', { class: 'sub' }, info.sub || ''));
    return row;
  }

  function build() {
    clear(list);
    const all = items();
    if (!all.length) { list.append(h('div', { class: 'empty' }, `No ${title.toLowerCase()} yet. Use + Add.`)); return; }
    const groups = [...groupNames()].sort((a, b) => a.localeCompare(b));
    for (const g of groups) {
      const id = `${kind}:${g}`;
      const members = all.filter(i => (groupOf(i) || '') === g);
      const header = h('div', { class: 'nav-group-header', title: 'Click to collapse or expand. Drop endpoints here to move them.' },
        h('span', { class: 'chev' }, '▾'), h('span', { class: 'spacer' }, g), h('span', null, String(members.length)));
      const group = h('div', { class: 'nav-group' + (collapsed.has(id) ? ' collapsed' : '') }, header, members.map(itemRow));
      header.addEventListener('click', () => {
        if (collapsed.has(id)) collapsed.delete(id); else collapsed.add(id);
        saveCollapsed();
        group.classList.toggle('collapsed');
      });
      header.addEventListener('contextmenu', async e => {
        e.preventDefault();
        const choice = await chooseBox(`Group ${g}`, [
          { label: 'Rename group…', value: 'rename' },
          { label: 'Ungroup', value: 'ungroup', description: 'Keeps the members, outside any group.' },
        ]);
        if (choice === 'rename') {
          const name = (await promptBox('Rename group', 'Group name', g))?.trim();
          if (!name || name === g) return;
          for (const m of members) setGroup(m, name);
          extraGroups.delete(g);
          changed({ structure: true });
        } else if (choice === 'ungroup') {
          for (const m of members) setGroup(m, '');
          extraGroups.delete(g);
          changed({ structure: true });
        }
      });
      dropTarget(header, g);
      list.append(group);
    }
    for (const i of all.filter(i => !groupOf(i))) list.append(itemRow(i));
  }

  function refreshLive() {
    for (const row of list.querySelectorAll('.nav-item')) {
      const item = items().find(i => render(i).key === row.dataset.key);
      if (!item) continue;
      const info = render(item);
      row.querySelector('.dot').className = 'dot ' + (info.state || '');
      row.querySelector('.sub').textContent = info.sub || '';
      row.classList.toggle('selected', isSelected(kind, info.key));
    }
  }

  on('project', build);
  on('structure', build);
  on('select', refreshLive);
  on('live', refreshLive);
  on('devices-info', refreshLive);
  return el;
}

export function devicesPanel() {
  return navPanel({
    kind: 'device', title: 'Local endpoints', addLabel: 'a local endpoint (simulated server)',
    items: () => app.doc?.devices || [],
    groupOf: d => d.group || '',
    setGroup: (d, g) => { d.group = g || null; },
    onAdd: addDevice,
    render: d => {
      const live = liveDevice(d.name);
      const info = app.devicesInfo.get(d.name.toLowerCase());
      const state = live?.state === 'Running' ? 'running' : live?.state === 'Faulted' ? 'faulted' : '';
      return { key: d.name.toLowerCase(), name: d.name, sub: info?.endpoint || pluginOf(d.pluginId).displayName, state, tooltip: live?.lastError || `${pluginOf(d.pluginId).displayName} · ${live?.state || 'Stopped'}` };
    },
  });
}

export function clientsPanel() {
  return navPanel({
    kind: 'client', title: 'Remote endpoints', addLabel: 'a remote endpoint (protocol client)',
    items: () => app.doc?.clients || [],
    groupOf: c => c.group || '',
    setGroup: (c, g) => { c.group = g || ''; },
    onAdd: addClient,
    render: c => {
      const live = liveClient(c.id);
      const state = live?.error ? 'faulted' : live?.running ? 'running' : '';
      return { key: c.id, name: c.name, sub: pluginOf(c.pluginId).displayName, state, tooltip: live?.error || (live?.running ? 'Polling' : 'Stopped') };
    },
  });
}

async function addDevice() {
  const plugins = [...app.plugins.values()];
  const pluginId = await chooseBox('Add a local endpoint', plugins.map(p => ({ label: p.displayName, description: p.description, value: p.id })));
  if (!pluginId) return;
  await flush();
  const detail = await api.post('/devices', { pluginId, sampleTags: true });
  await reload();
  select({ kind: 'device', key: detail.device.name.toLowerCase() });
}

async function addClient() {
  const plugins = [...app.plugins.values()].filter(p => p.supportsClient);
  const pluginId = await chooseBox('Add a remote endpoint', plugins.map(p => ({ label: p.displayName, description: p.description, value: p.id })));
  if (!pluginId) return;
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

// ---- Editor panel ----

export function editorPanel() {
  const el = h('div');
  let current = null;
  let title = 'Editor';
  const setTitle = t => { if (t !== title) { title = t; emit('editor-title', t); } };

  function build() {
    current?.dispose?.();
    current = null;
    clear(el);
    const s = app.selection;
    if (s?.kind === 'device') {
      const d = findDevice(s.key);
      if (d) { current = deviceEditor(d); setTitle(d.name); }
    } else if (s?.kind === 'client') {
      const c = findClient(s.key);
      if (c) { current = clientEditor(c); setTitle(c.name); }
    }
    if (!current) {
      setTitle('Editor');
      el.append(h('div', { class: 'empty' }, app.doc && (app.doc.devices.length || app.doc.clients.length)
        ? 'Select a local or remote endpoint to edit it.'
        : 'This project is empty. Add a local endpoint (a simulated server) or a remote endpoint (a client of another device).'));
      return;
    }
    el.append(current.element);
  }

  on('select', build);
  on('project', () => {
    const s = app.selection;
    if (s && !(s.kind === 'device' ? findDevice(s.key) : findClient(s.key))) app.selection = null;
    build();
  });
  on('live', () => current?.live?.());
  on('devices-info', () => current?.info?.());
  return { element: el, get title() { return title; } };
}

function tabs(names, initial, onSwitch) {
  const bar = h('div', { class: 'tabs', role: 'tablist' });
  const buttons = new Map();
  let active = initial;
  for (const n of names) {
    const b = h('button', { type: 'button', role: 'tab', class: n === active ? 'active' : '', onclick: () => activate(n) }, n);
    buttons.set(n, b);
    bar.append(b);
  }
  function activate(n) {
    active = n;
    for (const [k, b] of buttons) b.classList.toggle('active', k === n);
    onSwitch(n);
  }
  return { bar, activate, get active() { return active; } };
}

const lastTab = new Map();

function editorShell({ kind, key, name, onRename, actions, tabNames, renderTab, defaultTab }) {
  const pill = h('span', { class: 'state-pill' });
  const sub = h('span', { class: 'caption' });
  const body = h('div', { class: 'tab-body' });
  let tabState = null;
  const tabKey = `${kind}`;
  const initial = tabNames.includes(lastTab.get(tabKey)) ? lastTab.get(tabKey) : defaultTab || tabNames[0];
  const t = tabs(tabNames, initial, n => {
    lastTab.set(tabKey, n);
    tabState?.dispose?.();
    clear(body);
    body.className = 'tab-body';
    tabState = renderTab(n, body) || null;
  });
  const element = h('div', { class: 'editor' },
    h('div', { class: 'editor-header' },
      h('div', { class: 'title-row' },
        h('h2', { title: name }, name),
        h('button', { type: 'button', class: 'icon', title: 'Rename', onclick: () => onRename().catch(showError) }, '✎'),
        pill, h('span', { class: 'spacer' }), actions),
      sub),
    t.bar, body);
  t.activate(initial);
  return {
    element, pill, sub,
    get tab() { return tabState; },
    dispose() { tabState?.dispose?.(); },
  };
}

// ---- Device editor ----

function deviceEditor(device) {
  const plugin = pluginOf(device.pluginId);
  const startBtn = h('button', { type: 'button', class: 'primary' }, 'Start');
  const autoStart = h('label', { class: 'check', title: 'Start this endpoint when the project opens' },
    h('input', { type: 'checkbox', checked: device.autoStart, onchange: e => { device.autoStart = e.target.checked; changed(); } }), 'Auto start');

  startBtn.addEventListener('click', async () => {
    try {
      await flush();
      const running = liveDevice(device.name)?.state === 'Running';
      await api.post(`/devices/${enc(device.name)}/${running ? 'stop' : 'start'}`);
    } catch (e) { showError(e); }
  });

  const actions = h('span', { class: 'row' }, startBtn, autoStart,
    h('button', { type: 'button', title: 'Make a copy of this endpoint', onclick: () => duplicate().catch(showError) }, 'Duplicate'),
    h('button', { type: 'button', class: 'danger', onclick: () => remove().catch(showError) }, 'Delete'));

  async function rename() {
    const name = (await promptBox('Rename local endpoint', 'Name', device.name))?.trim();
    if (!name || name === device.name) return;
    if (app.doc.devices.some(d => d !== device && d.name.toLowerCase() === name.toLowerCase())) throw new Error(`A device named '${name}' already exists.`);
    await flush();
    await api.request('PATCH', `/devices/${enc(device.name)}`, { name });
    const old = device.name;
    device.name = name;
    const prefix = old.toLowerCase() + '/';
    rewriteRefs(v => (v.toLowerCase().startsWith(prefix) ? name + v.slice(old.length) : null));
    app.selection = { kind: 'device', key: name.toLowerCase() };
    changed({ structure: true });
    await flush();
    await reload();
  }

  async function duplicate() {
    await flush();
    const detail = await api.post(`/devices/${enc(device.name)}/duplicate`);
    await reload();
    select({ kind: 'device', key: detail.device.name.toLowerCase() });
  }

  async function remove() {
    if (!await confirmBox('Delete local endpoint', `Delete ${device.name} and its tags?`, 'Delete')) return;
    await flush();
    await api.del(`/devices/${enc(device.name)}`);
    app.selection = null;
    await reload();
  }

  const tabNames = ['Tags', 'Settings', 'Faults', 'Scenario', 'Traffic', 'Data'];
  const shell = editorShell({
    kind: 'device', key: device.name, name: device.name, onRename: rename, actions, tabNames,
    renderTab: (n, body) => {
      if (n === 'Tags') return deviceTags(device, body);
      if (n === 'Settings') { body.append(settingsForm(plugin.serverSettings, device.settings, () => changed())); return null; }
      if (n === 'Faults') {
        body.append(h('p', { class: 'caption' }, 'Make this endpoint misbehave on purpose, to test how clients cope.'),
          settingsForm(app.schema.faults, device.faults, () => changed()));
        return null;
      }
      if (n === 'Scenario') return deviceScenario(device, body);
      if (n === 'Traffic') return deviceTraffic(device, body);
      if (n === 'Data') return deviceData(device, body);
      return null;
    },
  });

  function live() {
    const l = liveDevice(device.name);
    const state = l?.state || 'Stopped';
    shell.pill.className = 'state-pill ' + state;
    shell.pill.textContent = state;
    shell.pill.title = l?.lastError || '';
    startBtn.textContent = state === 'Running' ? 'Stop' : 'Start';
    startBtn.className = state === 'Running' ? '' : 'primary';
    shell.tab?.live?.();
  }
  function info() {
    const i = app.devicesInfo.get(device.name.toLowerCase());
    shell.sub.textContent = [plugin.displayName, i?.endpoint, i?.lastError].filter(Boolean).join(' · ');
  }
  live();
  info();
  return { element: shell.element, live, info, dispose: () => shell.dispose() };
}

function sourceOptions(tag) {
  const opts = [h('option', { value: '' }, 'Internal simulator')];
  let found = !tag.clientId;
  for (const c of app.doc.clients) {
    for (const t of c.tags) {
      const value = `${c.id}|${t.id}`;
      if (tag.clientId === c.id && tag.clientTagId === t.id) found = true;
      opts.push(h('option', { value }, `${c.name}/${t.name}`));
    }
  }
  if (!found) opts.push(h('option', { value: `${tag.clientId}|${tag.clientTagId}` }, '(missing source)'));
  return opts;
}

function deviceTags(device, body) {
  const plugin = pluginOf(device.pluginId);
  const filter = h('input', { type: 'text', placeholder: 'Filter tags', spellcheck: 'false', oninput: () => build() });
  const tbody = h('tbody');
  const rows = new Map();
  let selected = null;
  const kinds = app.schema.simulationKinds;

  body.classList.add('fill');
  body.append(
    h('div', { class: 'row' },
      h('button', { type: 'button', class: 'primary', onclick: () => addTag().catch(showError) }, '+ Add tag'),
      h('button', { type: 'button', onclick: () => removeTag().catch(showError) }, 'Remove selected'),
      filter,
      h('span', { class: 'caption' }, plugin.addressHelp ? `Addresses: ${plugin.addressHelp}` : '')),
    h('div', { class: 'grid-wrap' },
      h('table', { class: 'grid' },
        h('thead', null, h('tr', null,
          ['Name', 'Address', 'Data type', 'Description', 'Source', 'Simulation', 'Min', 'Max', 'Period (s)', 'Value', 'Writeable', 'Error']
            .map(c => h('th', null, c)))),
        tbody)));

  async function addTag() {
    await flush();
    const name = uniqueName('Tag', device.tags.map(t => t.name));
    await api.post(`/devices/${enc(device.name)}/tags`, {
      name, address: '', dataType: 'UInt16', wordOrder: 'ABCD', description: '', writable: false,
      simulation: { enabled: false, kind: 'None', min: 0, max: 100, periodSeconds: 10, step: 1, intervalMs: 500 },
    });
    await reload();
  }

  async function removeTag() {
    if (!selected) { toast('Select a tag first.'); return; }
    if (!await confirmBox('Remove tag', `Remove ${selected.name} from ${device.name}?`, 'Remove')) return;
    device.tags.splice(device.tags.indexOf(selected), 1);
    selected = null;
    changed({ structure: true });
    build();
  }

  function cell(content, cls) { return h('td', { class: cls || '' }, content); }

  function row(tag) {
    const sim = tag.simulation;
    const edit = (structure = false) => changed({ structure });
    const numInput = (key) => h('input', {
      type: 'number', step: 'any', value: sim[key],
      oninput: e => { const n = Number(e.target.value); if (e.target.value !== '' && Number.isFinite(n)) { sim[key] = n; edit(); } },
    });
    const valueInput = h('input', { type: 'text', spellcheck: 'false', title: 'Type a value and press Enter to write it' });
    const write = async () => {
      const r = resolveRef(`${device.name}/${tag.name}`);
      if (!r) return;
      try { await r.write(valueInput.value); valueInput.classList.remove('invalid'); } catch (e) { valueInput.classList.add('invalid'); showError(e); }
    };
    valueInput.addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); write(); valueInput.blur(); } });
    valueInput.addEventListener('change', write);
    const kind = h('select', {
      onchange: e => { sim.kind = e.target.value; sim.enabled = sim.kind !== 'None'; edit(); },
    }, kinds.map(k => h('option', { value: k }, k)));
    kind.value = sim.enabled ? sim.kind : 'None';
    const source = h('select', {
      onchange: e => {
        const [cid, tid] = e.target.value.split('|');
        tag.clientId = cid || null;
        tag.clientTagId = tid || null;
        edit();
      },
    }, sourceOptions(tag));
    source.value = tag.clientId ? `${tag.clientId}|${tag.clientTagId}` : '';
    const dataType = h('select', { onchange: e => { tag.dataType = e.target.value; edit(true); } }, app.schema.dataTypes.map(t => h('option', { value: t }, t)));
    dataType.value = tag.dataType;
    const writable = h('input', {
      type: 'checkbox', checked: tag.writable, title: 'Whether external clients may write this tag',
      onchange: e => {
        tag.writable = e.target.checked;
        if (tag.writable) { sim.kind = 'None'; sim.enabled = false; kind.value = 'None'; }
        edit();
      },
    });
    const errorCell = cell('', 'error-cell');
    const name = h('input', {
      type: 'text', spellcheck: 'false', value: tag.name,
      onchange: e => {
        const v = e.target.value.trim();
        if (!v || device.tags.some(t => t !== tag && t.name.toLowerCase() === v.toLowerCase())) { e.target.value = tag.name; toast(`'${v}' is empty or already used.`, true); return; }
        const oldRef = `${device.name}/${tag.name}`.toLowerCase();
        tag.name = v;
        rewriteRefs(r => (r.toLowerCase() === oldRef ? `${device.name}/${v}` : null));
        edit(true);
      },
    });
    const tr = h('tr', { onclick: () => { selected = tag; for (const r of tbody.children) r.classList.toggle('selected', r === tr); } },
      cell(name),
      cell(h('input', { type: 'text', spellcheck: 'false', class: 'mono', value: tag.address, oninput: e => { tag.address = e.target.value.trim(); edit(); } }), 'mono'),
      cell(dataType),
      cell(h('input', { type: 'text', value: tag.description, oninput: e => { tag.description = e.target.value; edit(); } })),
      cell(source),
      cell(kind),
      cell(numInput('min'), 'narrow'), cell(numInput('max'), 'narrow'), cell(numInput('periodSeconds'), 'narrow'),
      cell(valueInput, 'value mono'),
      cell(writable, 'check'),
      errorCell);
    if (tag === selected) tr.classList.add('selected');
    rows.set(tag, { tr, valueInput, errorCell });
    return tr;
  }

  function build() {
    clear(tbody);
    rows.clear();
    const f = filter.value.trim().toLowerCase();
    for (const t of device.tags) {
      if (f && !`${t.name} ${t.address} ${t.description}`.toLowerCase().includes(f)) continue;
      tbody.append(row(t));
    }
    if (!device.tags.length) tbody.append(h('tr', null, h('td', { colspan: 12, class: 'readonly' }, 'No tags yet. Use + Add tag.')));
    live();
  }

  function live() {
    for (const [tag, r] of rows) {
      const v = resolveRef(`${device.name}/${tag.name}`);
      if (!v) continue;
      if (document.activeElement !== r.valueInput) r.valueInput.value = v.value ?? '';
      r.valueInput.readOnly = !v.writable;
      r.errorCell.textContent = v.error || '';
      r.tr.classList.toggle('row-error', !!v.error);
    }
  }

  build();
  return { live };
}

function deviceScenario(device, body) {
  const text = h('textarea', { rows: 16, spellcheck: 'false', class: 'mono', style: { flex: '1', minHeight: '220px' } });
  text.value = device.scenario ?? '';
  text.addEventListener('input', () => { device.scenario = text.value; changed(); });
  const speed = h('input', { type: 'number', min: '0.1', max: '100', step: '0.1', value: '1', style: { width: '80px' } });
  const status = h('span', { class: 'caption' });
  const run = h('button', { type: 'button', class: 'primary' }, 'Run');
  run.addEventListener('click', async () => {
    try {
      await flush();
      const running = liveDevice(device.name)?.scenarioRunning;
      if (running) await api.post(`/devices/${enc(device.name)}/scenario/stop`);
      else await api.post(`/devices/${enc(device.name)}/scenario/run?speed=${enc(speed.value || '1')}`);
    } catch (e) { showError(e); }
  });
  const replay = h('button', {
    type: 'button', title: 'Play back a recorded CSV of tag values',
    onclick: async () => {
      try {
        const l = liveDevice(device.name);
        if (l?.replayRunning) { await api.post(`/devices/${enc(device.name)}/replay/stop`); return; }
        const file = await pickFile('.csv,text/csv');
        if (!file) return;
        const result = await api.post(`/devices/${enc(device.name)}/replay`, { name: file.name, csv: await file.text(), speed: Number(speed.value) || 1, loop: true });
        if (result?.missingTags?.length) toast(`Not in this endpoint: ${result.missingTags.join(', ')}`, true);
      } catch (e) { showError(e); }
    },
  }, 'Replay CSV…');
  body.append(
    h('p', { class: 'caption' }, 'A scenario script changes tag values over time (see Help in the desktop app for the syntax).'),
    h('div', { class: 'row' }, run, h('label', { class: 'check' }, 'Speed', speed), replay, status),
    text);
  function live() {
    const l = liveDevice(device.name);
    run.textContent = l?.scenarioRunning ? 'Stop' : 'Run';
    replay.textContent = l?.replayRunning ? 'Stop replay' : 'Replay CSV…';
    const parts = [];
    if (l?.scenarioRunning) parts.push(`Running ${l.scenarioElapsedSeconds.toFixed(1)} / ${l.scenarioDurationSeconds.toFixed(1)} s · ${l.scenarioStep}${l.scenarioErrors ? ` · ${l.scenarioErrors} errors` : ''}`);
    if (l?.replayRunning) parts.push(`Replaying ${l.replayName}: ${l.replayPositionSeconds.toFixed(1)} / ${l.replayDurationSeconds.toFixed(1)} s, loop ${l.replayLoops}`);
    status.textContent = parts.join(' · ');
  }
  live();
  return { live };
}

/** Appends log entries to a log view, keeping at most max lines. */
export function logView() {
  const el = h('div', { class: 'log' });
  let follow = true;
  el.addEventListener('scroll', () => { follow = el.scrollTop + el.clientHeight >= el.scrollHeight - 4; });
  return {
    element: el,
    add(entries) {
      if (!entries?.length) return;
      const frag = document.createDocumentFragment();
      for (const e of entries) {
        const time = new Date(e.timestamp).toLocaleTimeString(undefined, { hour12: false }) + '.' + String(new Date(e.timestamp).getMilliseconds()).padStart(3, '0');
        frag.append(h('div', { class: e.direction }, `${time}  ${e.direction.padEnd(7)} ${e.remote ? e.remote.padEnd(22) : ''} ${e.summary}`));
      }
      el.append(frag);
      while (el.childElementCount > 2000) el.firstChild.remove();
      if (follow) el.scrollTop = el.scrollHeight;
    },
    clear() { clear(el); },
  };
}

function deviceTraffic(device, body) {
  const stats = h('div', { class: 'stats' });
  const conns = h('tbody');
  const log = logView();
  body.classList.add('fill');
  body.append(
    h('div', { class: 'row' },
      h('button', { type: 'button', onclick: () => api.post(`/devices/${enc(device.name)}/statistics/reset`).catch(showError) }, 'Reset statistics'),
      h('button', { type: 'button', onclick: () => log.clear() }, 'Clear log')),
    stats,
    h('div', { class: 'grid-wrap', style: { flex: '0 0 auto', maxHeight: '140px', minHeight: '0' } },
      h('table', { class: 'grid' }, h('thead', null, h('tr', null, ['Remote', 'Connected', 'Requests', 'Last activity', ''].map(c => h('th', null, c)))), conns)),
    log.element);
  log.add(app.deviceLog.filter(e => e.device === device.name.toLowerCase()).map(e => e.entry));
  const offLog = onDeviceLog(device.name, entries => log.add(entries));
  function live() {
    const l = liveDevice(device.name);
    if (!l) return;
    const s = l.statistics;
    clear(stats).append(...[
      ['Requests', s.requests], ['Responses', s.responses], ['Exceptions', s.exceptions], ['Dropped', s.dropped], ['Malformed', s.malformed],
      ['Bytes in', s.bytesIn], ['Bytes out', s.bytesOut], ['Connections', `${s.activeConnections} (${s.totalConnections} total)`],
      ['Requests/s', s.requestsPerSecond.toFixed(1)],
    ].map(([k, v]) => h('div', { class: 'stat' }, h('b', null, String(v)), k)));
    clear(conns);
    for (const c of l.connections || []) {
      conns.append(h('tr', null,
        h('td', { class: 'mono' }, c.remoteEndPoint), h('td', null, new Date(c.connectedAt).toLocaleTimeString()),
        h('td', null, String(c.requests)), h('td', null, new Date(c.lastActivity).toLocaleTimeString()),
        h('td', null, h('button', { type: 'button', onclick: () => api.post(`/devices/${enc(device.name)}/connections/${c.id}/drop`).catch(showError) }, 'Drop'))));
    }
    if (!l.connections?.length) conns.append(h('tr', null, h('td', { colspan: 5, class: 'readonly' }, 'No clients connected.')));
  }
  live();
  return { live, dispose: offLog };
}

// The poller hands device log entries to whoever shows them.
const logListeners = new Set();
function onDeviceLog(name, fn) {
  const entry = { name: name.toLowerCase(), fn };
  logListeners.add(entry);
  return () => logListeners.delete(entry);
}
export function deviceLogArrived(name, entries) {
  for (const l of logListeners) if (l.name === name.toLowerCase()) l.fn(entries);
}

function deviceData(device, body) {
  const areaSelect = h('select');
  const start = h('input', { type: 'number', min: '0', value: '0', style: { width: '100px' } });
  const tbody = h('tbody');
  const note = h('span', { class: 'caption' });
  let areas = [];
  let timer = null;

  body.classList.add('fill');
  body.append(
    h('div', { class: 'row' }, h('label', { class: 'check' }, 'Area', areaSelect), h('label', { class: 'check' }, 'Start', start),
      h('button', { type: 'button', onclick: () => load() }, 'Refresh'), note),
    h('div', { class: 'grid-wrap' }, h('table', { class: 'grid' }, h('thead', null, h('tr', null, h('th', null, 'Address'), h('th', null, 'Value'), h('th', null, 'Hex'))), tbody)));
  areaSelect.addEventListener('change', () => load());
  start.addEventListener('change', () => load());

  async function init() {
    try {
      await flush();
      const caps = await api.get(`/devices/${enc(device.name)}/capabilities`);
      areas = caps.areas || [];
      if (!areas.length) { body.append(h('p', { class: 'empty' }, 'This endpoint has no register tables; its values are in the Tags tab.')); areaSelect.disabled = true; return; }
      for (const a of areas) areaSelect.append(h('option', { value: a.shortName }, `${a.name} (${a.count})`));
      await load();
      timer = setInterval(() => { if (!editing(tbody)) load(true); }, 1000);
    } catch (e) { showError(e); }
  }

  async function load(quiet) {
    const area = areas.find(a => a.shortName === areaSelect.value);
    if (!area) return;
    try {
      const r = await api.get(`/devices/${enc(device.name)}/areas/${enc(area.shortName)}?start=${Number(start.value) || 0}&count=100`);
      note.textContent = area.remoteWritable ? '' : 'Clients can only read this area.';
      if (quiet && tbody.childElementCount === r.values.length) {
        [...tbody.children].forEach((tr, i) => {
          const input = tr.querySelector('input');
          if (document.activeElement !== input) input.value = r.values[i];
          tr.lastChild.textContent = '0x' + r.values[i].toString(16).toUpperCase().padStart(area.kind === 'Bit' ? 1 : 4, '0');
        });
        return;
      }
      clear(tbody);
      r.values.forEach((v, i) => {
        const index = r.start + i;
        const input = h('input', {
          type: 'number', min: '0', max: area.kind === 'Bit' ? '1' : '65535', value: v,
          onchange: e => api.put(`/devices/${enc(device.name)}/areas/${enc(area.shortName)}`, { start: index, values: [Number(e.target.value) || 0] }).catch(showError),
        });
        tbody.append(h('tr', null, h('td', { class: 'mono' }, r.addresses?.[i] ?? String(index)), h('td', { class: 'narrow' }, input),
          h('td', { class: 'mono readonly' }, '0x' + v.toString(16).toUpperCase().padStart(area.kind === 'Bit' ? 1 : 4, '0'))));
      });
    } catch (e) { if (!quiet) showError(e); }
  }

  init();
  return { dispose: () => clearInterval(timer) };
}

// ---- Client editor ----

function clientEditor(client) {
  const plugin = pluginOf(client.pluginId);
  const startBtn = h('button', { type: 'button', class: 'primary' }, 'Start');
  startBtn.addEventListener('click', async () => {
    try {
      await flush();
      await api.post(`/clients/${enc(client.id)}/${liveClient(client.id)?.running ? 'stop' : 'start'}`);
    } catch (e) { showError(e); }
  });
  const readBtn = h('button', {
    type: 'button', title: 'Read every tag once and show errors',
    onclick: async () => { try { await flush(); await api.post(`/clients/${enc(client.id)}/read`); toast('Tags read.'); } catch (e) { showError(e); } },
  }, 'Read / validate tags');
  const actions = h('span', { class: 'row' }, startBtn, readBtn,
    h('button', { type: 'button', class: 'danger', onclick: () => remove().catch(showError) }, 'Delete'));

  async function rename() {
    const name = (await promptBox('Rename remote endpoint', 'Name', client.name))?.trim();
    if (!name || name === client.name) return;
    if (app.doc.clients.some(c => c !== client && c.name.toLowerCase() === name.toLowerCase())) throw new Error(`A client named '${name}' already exists.`);
    client.name = name;
    changed({ structure: true });
    emit('select', app.selection);
  }

  async function remove() {
    if (!await confirmBox('Delete remote endpoint', `Delete ${client.name}? Local tags that use it as their source will show an error until you choose another source.`, 'Delete')) return;
    app.doc.clients.splice(app.doc.clients.indexOf(client), 1);
    app.selection = null;
    changed({ structure: true });
    emit('select', null);
  }

  const tabNames = ['Connection', 'Tags', ...(plugin.supportsBrowsing ? ['Browse'] : []), 'Traffic'];
  const shell = editorShell({
    kind: 'client', key: client.id, name: client.name, onRename: rename, actions, tabNames,
    renderTab: (n, body) => {
      if (n === 'Connection') {
        const poll = { pollIntervalMs: client.pollIntervalMs, autoPoll: client.autoPoll };
        body.append(
          settingsForm(plugin.clientSettings || [], client.settings, () => changed()),
          settingsForm([
            { name: 'pollIntervalMs', displayName: 'Poll interval (ms)', description: 'How often tags are read while started.', group: 'Polling', kind: 'integer', min: 50, max: 3600000 },
            { name: 'autoPoll', displayName: 'Start when the project opens', description: '', group: 'Polling', kind: 'bool' },
          ], poll, (k, v) => { client[k] = v; changed(); }));
        return null;
      }
      if (n === 'Tags') return clientTags(client, body);
      if (n === 'Browse') return clientBrowse(client, body);
      if (n === 'Traffic') return clientTraffic(client, body);
      return null;
    },
  });
  function live() {
    const l = liveClient(client.id);
    const state = l?.error ? 'Faulted' : l?.running ? 'Running' : 'Stopped';
    shell.pill.className = 'state-pill ' + state;
    shell.pill.textContent = l?.running ? 'Polling' : 'Stopped';
    shell.pill.title = l?.error || '';
    startBtn.textContent = l?.running ? 'Stop' : 'Start';
    startBtn.className = l?.running ? '' : 'primary';
    shell.sub.textContent = [plugin.displayName, l?.error].filter(Boolean).join(' · ');
    shell.tab?.live?.();
  }
  live();
  return { element: shell.element, live, dispose: () => shell.dispose() };
}

function clientTags(client, body) {
  const plugin = pluginOf(client.pluginId);
  const tbody = h('tbody');
  const rows = new Map();
  let selected = null;
  const columns = ['Name', 'Address', 'Data type', ...(plugin.supportsWordOrder ? ['Word order'] : []),
    ...(plugin.clientWriteAccessConfigurable ? ['Allow writes'] : []), 'Value', 'Error'];

  body.classList.add('fill');
  body.append(
    h('div', { class: 'row' },
      h('button', { type: 'button', class: 'primary', onclick: () => addTag() }, '+ Add tag'),
      h('button', { type: 'button', onclick: () => removeTag().catch(showError) }, 'Remove selected'),
      h('span', { class: 'caption' }, plugin.addressHelp ? `Addresses: ${plugin.addressHelp}` : '')),
    h('div', { class: 'grid-wrap' }, h('table', { class: 'grid' }, h('thead', null, h('tr', null, columns.map(c => h('th', null, c)))), tbody)));

  function addTag() {
    client.tags.push({ id: newId(32), name: uniqueName('Tag', client.tags.map(t => t.name)), address: '', dataType: 'Float32', wordOrder: 'ABCD', writable: false });
    changed({ structure: true });
    build();
  }

  async function removeTag() {
    if (!selected) { toast('Select a tag first.'); return; }
    if (!await confirmBox('Remove tag', `Remove ${selected.name}?`, 'Remove')) return;
    client.tags.splice(client.tags.indexOf(selected), 1);
    selected = null;
    changed({ structure: true });
    build();
  }

  function row(tag) {
    const valueInput = h('input', { type: 'text', spellcheck: 'false', title: 'Type a value and press Enter to write it to the remote device' });
    const write = async () => {
      try {
        await flush();
        await api.put(`/clients/${enc(client.id)}/tags/${enc(tag.id)}/value`, { value: valueInput.value });
        valueInput.classList.remove('invalid');
      } catch (e) { valueInput.classList.add('invalid'); showError(e); }
    };
    valueInput.addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); write(); valueInput.blur(); } });
    const dataType = h('select', { onchange: e => { tag.dataType = e.target.value; changed({ structure: true }); } }, app.schema.dataTypes.map(t => h('option', { value: t }, t)));
    dataType.value = tag.dataType;
    const wordOrder = h('select', { onchange: e => { tag.wordOrder = e.target.value; changed(); } }, app.schema.wordOrders.map(t => h('option', { value: t }, t)));
    wordOrder.value = tag.wordOrder;
    const errorCell = h('td', { class: 'error-cell' });
    const tr = h('tr', { onclick: () => { selected = tag; for (const r of tbody.children) r.classList.toggle('selected', r === tr); } },
      h('td', null, h('input', {
        type: 'text', spellcheck: 'false', value: tag.name,
        onchange: e => {
          const v = e.target.value.trim();
          if (!v || client.tags.some(t => t !== tag && t.name.toLowerCase() === v.toLowerCase())) { e.target.value = tag.name; toast(`'${v}' is empty or already used.`, true); return; }
          tag.name = v;
          changed({ structure: true });
        },
      })),
      h('td', { class: 'mono' }, h('input', { type: 'text', spellcheck: 'false', class: 'mono', value: tag.address, oninput: e => { tag.address = e.target.value.trim(); changed(); } })),
      h('td', null, dataType),
      plugin.supportsWordOrder ? h('td', null, wordOrder) : null,
      plugin.clientWriteAccessConfigurable ? h('td', { class: 'check' }, h('input', { type: 'checkbox', checked: tag.writable, onchange: e => { tag.writable = e.target.checked; changed(); } })) : null,
      h('td', { class: 'value mono' }, valueInput),
      errorCell);
    if (tag === selected) tr.classList.add('selected');
    rows.set(tag, { tr, valueInput, errorCell });
    return tr;
  }

  function build() {
    clear(tbody);
    rows.clear();
    for (const t of client.tags) tbody.append(row(t));
    if (!client.tags.length) tbody.append(h('tr', null, h('td', { colspan: columns.length, class: 'readonly' }, plugin.supportsBrowsing ? 'No tags yet. Use + Add tag or the Browse tab.' : 'No tags yet. Use + Add tag.')));
    live();
  }

  function live() {
    const l = liveClient(client.id);
    for (const [tag, r] of rows) {
      const t = l?.tags.find(x => x.id === tag.id);
      if (document.activeElement !== r.valueInput) r.valueInput.value = t?.value ?? '';
      r.valueInput.readOnly = !t?.writable || !!t?.error;
      r.errorCell.textContent = t?.error || '';
      r.tr.classList.toggle('row-error', !!t?.error);
    }
  }

  build();
  return { live };
}

function clientBrowse(client, body) {
  const tbody = h('tbody');
  const status = h('span', { class: 'caption' });
  let found = [];
  let selected = new Set();
  const browse = h('button', { type: 'button', class: 'primary' }, 'Browse remote device');
  const addBtn = h('button', { type: 'button', disabled: true }, 'Add selected tags');
  body.classList.add('fill');
  body.append(h('div', { class: 'row' }, browse, addBtn, status),
    h('div', { class: 'grid-wrap' }, h('table', { class: 'grid' },
      h('thead', null, h('tr', null, ['', 'Name', 'Address', 'Data type', 'Writable'].map(c => h('th', null, c)))), tbody)));

  browse.addEventListener('click', async () => {
    browse.disabled = true;
    status.textContent = 'Browsing…';
    try {
      await flush();
      found = await api.get(`/clients/${enc(client.id)}/browse`);
      selected = new Set();
      status.textContent = `${found.length} tags found.`;
      build();
    } catch (e) { status.textContent = ''; showError(e); } finally { browse.disabled = false; }
  });
  addBtn.addEventListener('click', () => {
    let added = 0;
    for (const t of found.filter((_, i) => selected.has(i))) {
      if (client.tags.some(x => x.address === t.address)) continue;
      client.tags.push({ id: newId(32), name: uniqueName(t.name || 'Tag', client.tags.map(x => x.name)), address: t.address, dataType: t.dataType, wordOrder: 'ABCD', writable: t.writable });
      added++;
    }
    changed({ structure: true });
    toast(added ? `Added ${added} tag${added === 1 ? '' : 's'}.` : 'Those tags are already in the client.');
  });

  function build() {
    clear(tbody);
    found.forEach((t, i) => {
      tbody.append(h('tr', null,
        h('td', { class: 'check' }, h('input', { type: 'checkbox', onchange: e => { if (e.target.checked) selected.add(i); else selected.delete(i); addBtn.disabled = !selected.size; } })),
        h('td', null, t.name), h('td', { class: 'mono' }, t.address), h('td', null, t.dataType), h('td', null, t.writable ? 'Yes' : 'No')));
    });
    addBtn.disabled = !selected.size;
  }
  return null;
}

function clientTraffic(client, body) {
  const log = logView();
  let after = 0;
  let stopped = false;
  body.classList.add('fill');
  body.append(h('div', { class: 'row' }, h('button', { type: 'button', onclick: () => log.clear() }, 'Clear log')), log.element);
  const timer = setInterval(async () => {
    if (stopped) return;
    try {
      const entries = await api.get(`/clients/${enc(client.id)}/log?after=${after}`);
      if (entries.length) { after = entries[entries.length - 1].seq; log.add(entries); }
    } catch { /* not on the server yet, or offline */ }
  }, 1000);
  return { dispose: () => { stopped = true; clearInterval(timer); } };
}
