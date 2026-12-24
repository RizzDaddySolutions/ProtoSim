// A local endpoint's page, like the desktop's Views/DeviceView.axaml: header (name, state, Start/Stop) and the tabs
// Server, Program, Data, Tags & simulation, Scenario, API clients, Database, Traffic, Connections and Fault injection.

import { api, enc } from './api.js';
import {
  h, clear, icon, btn, checkbox, combo, textbox, dropButton, toast, showError, confirmBox, dialog, alertBox, pickFile, saveText, copyText,
  uniqueName, n0, editing, openMenu,
} from './ui.js';
import { app, on, emit, changed, flush, reload, pluginOf, liveDevice, rewriteRefs } from './state.js';
import { dataGrid } from './grid.js';
import { propertyGrid, setGridEnabled } from './forms.js';
import { logView } from './logview.js';
import { select } from './nav.js';
import { lookupHint } from './lookupmatch.js';
import { addTagsToNode, buildEquipment } from './dashboard.js';

const lastTab = new Map(); // device name -> tab, like the desktop's SelectedTabIndex per device

/** The page header shared by local and remote endpoints: name with an inline rename box, like DeviceView/ClientView. */
export function nameHeader(name, onRename, tip) {
  const title = h('h1', { title: name }, name);
  const box = h('input', { type: 'text', class: 'tb name-box', spellcheck: 'false', title: 'Enter to save, Esc to cancel', hidden: true });
  const rename = btn('', { icon: 'edit', cls: 'rename', title: tip });
  let editingName = false;
  const end = async save => {
    if (!editingName) return;
    editingName = false;
    const value = box.value.trim();
    box.hidden = true;
    title.hidden = false;
    rename.hidden = false;
    if (save && value && value !== name) {
      try { await onRename(value); } catch (e) { showError(e); }
    }
  };
  rename.addEventListener('click', () => {
    editingName = true;
    box.value = name;
    title.hidden = true;
    rename.hidden = true;
    box.hidden = false;
    box.focus();
    box.select();
  });
  box.addEventListener('keydown', e => {
    if (e.key === 'Enter') { e.preventDefault(); end(true); }
    else if (e.key === 'Escape') { e.preventDefault(); end(false); }
  });
  box.addEventListener('blur', () => end(true));
  return h('div', { class: 'name-wrap' }, title, box, rename);
}

/** Device tabs, styled like TabControl.deviceTabs. */
export function tabStrip(names, initial, onSwitch) {
  const bar = h('div', { class: 'tabs', role: 'tablist' });
  const buttons = new Map();
  let active = null;
  for (const n of names) {
    const b = h('button', { type: 'button', role: 'tab', class: 'tab', onclick: () => activate(n) }, n);
    buttons.set(n, b);
    bar.append(b);
  }
  function activate(n) {
    if (n === active) return;
    active = n;
    for (const [k, b] of buttons) b.classList.toggle('active', k === n);
    onSwitch(n);
  }
  return { bar, activate, get active() { return active; } };
}

const statusText = (state, error) => (state === 'Faulted' ? `Faulted: ${error || ''}` : state);

export function devicePage(device) {
  const plugin = pluginOf(device.pluginId);
  const info = () => app.devicesInfo.get(device.name.toLowerCase());
  const state = () => liveDevice(device.name)?.state || info()?.state || 'Stopped';

  const dot = h('span', { class: 'dot' });
  const stateText = h('span');
  const pill = h('div', { class: 'state-pill' }, dot, stateText);
  const startBtn = btn('Start', { icon: 'play', accent: true, cls: 'startstop', onclick: () => run('start') });
  const stopBtn = btn('Stop', { icon: 'stop', cls: 'startstop', onclick: () => run('stop') });
  const caption = h('div', { class: 'caption' });
  async function run(what) { try { await flush(); await api.post(`/devices/${enc(device.name)}/${what}`); } catch (e) { showError(e); } }

  async function rename(name) {
    if (app.doc.devices.some(d => d !== device && d.name.toLowerCase() === name.toLowerCase())) throw new Error(`A device named '${name}' already exists.`);
    await flush();
    await api.request('PATCH', `/devices/${enc(device.name)}`, { name });
    const old = device.name;
    lastTab.set(name.toLowerCase(), lastTab.get(old.toLowerCase()));
    emit('device-renamed', { from: old, to: name });
    device.name = name;
    const prefix = old.toLowerCase() + '/';
    rewriteRefs(v => (v.toLowerCase().startsWith(prefix) ? name + v.slice(old.length) : null));
    app.selection = { kind: 'device', key: name.toLowerCase() };
    changed({ structure: true });
    await flush();
    await reload();
  }

  const head = h('div', { class: 'page-head' },
    h('div', { class: 'title-row' }, nameHeader(device.name, rename, 'Rename the device'), pill, startBtn, stopBtn),
    caption);

  const body = h('div', { class: 'tab-body' });
  const element = h('div', { class: 'page' }, head);
  let tab = null;
  let caps = null;

  function buildTabs() {
    const names = ['Server', ...(caps?.program ? ['Program'] : []), ...(caps?.areas?.length ? ['Data'] : []), 'Tags & Simulation', 'Scenario',
      ...(caps?.credentials ? ['API Clients'] : []), ...(caps?.database ? ['Database'] : []), 'Traffic', 'Connections', 'Fault Injection'];
    const key = device.name.toLowerCase();
    const initial = names.includes(lastTab.get(key)) ? lastTab.get(key) : 'Server';
    // Until the capabilities arrive, the device's extra tabs (Program, Data...) aren't listed yet: showing Server
    // meanwhile mustn't overwrite the remembered tab, or the page would leave e.g. Program after every reload.
    let restoring = !caps;
    const strip = tabStrip(names, null, n => {
      if (!restoring) lastTab.set(device.name.toLowerCase(), n);
      tab?.dispose?.();
      clear(body);
      body.className = 'tab-body';
      tab = renderTab(n) || null;
    });
    element.querySelector('.tabs')?.remove();
    element.insertBefore(strip.bar, body.parentNode === element ? body : null);
    if (body.parentNode !== element) element.append(body);
    strip.activate(initial);
    restoring = false;
  }

  function renderTab(n) {
    switch (n) {
      case 'Server': return serverTab(device, body, state);
      case 'Program': return programTab(device, body, caps);
      case 'Data': return dataTab(device, body, caps.areas);
      case 'Tags & Simulation': return tagsTab(device, body);
      case 'Scenario': return scenarioTab(device, body);
      case 'API Clients': return apiClientsTab(device, body, caps);
      case 'Database': return databaseTab(device, body, caps);
      case 'Traffic': return trafficTab(device, body);
      case 'Connections': return connectionsTab(device, body);
      case 'Fault Injection': {
        body.classList.add('pad', 'scroll');
        body.append(h('div', { class: 'pgrid narrow' },
          h('div', { class: 'caption', style: { marginBottom: '4px' } }, 'Make the device misbehave to test how clients handle slow responses, timeouts, error replies and dropped connections. Changes apply immediately, even while running.'),
          h('div', { style: { marginTop: '8px' } }, propertyGrid(app.schema.faults, device.faults, () => changed(), { cards: true }))));
        return null;
      }
    }
    return null;
  }

  function live() {
    const s = state();
    const l = liveDevice(device.name);
    dot.className = 'dot ' + s;
    stateText.textContent = statusText(s, l?.lastError || info()?.lastError);
    pill.title = stateText.textContent;
    startBtn.disabled = s === 'Running' || s === 'Starting';
    stopBtn.disabled = !(s === 'Running' || s === 'Starting');
    tab?.live?.();
  }
  function infoChanged() {
    caption.textContent = `${info()?.protocol || plugin.displayName} server · ${info()?.endpoint || ''}`;
    tab?.info?.();
    live();
  }

  // The device's extra tabs (Data, API clients, Database) depend on what it can do, which the server knows.
  buildTabs();
  infoChanged();
  flush().then(() => api.get(`/devices/${enc(device.name)}/capabilities`)).then(c => {
    caps = c;
    if (c.areas?.length || c.credentials || c.database || c.program) buildTabs();
  }).catch(() => {});

  return { element, live, info: infoChanged, dispose: () => tab?.dispose?.() };
}

// ---- Server ----

function serverTab(device, body, state) {
  const plugin = pluginOf(device.pluginId);
  body.classList.add('scroll');
  const locked = h('div', { class: 'card warn-card' }, icon('stop'), h('span', null, 'The device is running. Stop it to change these settings.'));
  const grid = propertyGrid(plugin.serverSettings, device.settings, () => changed(), { cards: true });
  body.append(h('div', { class: 'pgrid', style: { marginTop: '14px' } },
    locked,
    h('div', { class: 'card pg-card' },
      h('div', { class: 'card-heading' }, 'Startup'),
      h('label', { class: 'check' }, checkbox(device.autoStart, v => { device.autoStart = v; changed(); }), 'Start this device automatically when the project is opened')),
    grid));
  let wasEditable = null;
  function live() {
    const editable = state() === 'Stopped' || state() === 'Faulted';
    if (editable === wasEditable) return;
    wasEditable = editable;
    locked.hidden = editable;
    setGridEnabled(grid, editable);
  }
  live();
  return { live };
}

// ---- Data (register areas) ----

const FORMATS = ['Unsigned', 'Signed', 'Hex', 'Binary', 'Ascii'];

function formatValue(raw, area, format) {
  if (area.kind === 'Bit') return raw ? '1' : '0';
  switch (format) {
    case 'Signed': return String(raw > 32767 ? raw - 65536 : raw);
    case 'Hex': return '0x' + raw.toString(16).toUpperCase().padStart(4, '0');
    case 'Binary': return [12, 8, 4, 0].map(s => ((raw >> s) & 15).toString(2).padStart(4, '0')).join(' ');
    case 'Ascii': { const p = b => (b >= 32 && b < 127 ? String.fromCharCode(b) : '.'); return p(raw >> 8) + p(raw & 255); }
    default: return String(raw);
  }
}

function parseValue(text, area, format) {
  const s = String(text ?? '').trim();
  if (area.kind === 'Bit') {
    if (/^(1|true|on|yes)$/i.test(s)) return 1;
    if (/^(0|false|off|no)$/i.test(s)) return 0;
    throw new Error(`'${s}' is not a valid Bool value.`);
  }
  let v;
  if (format === 'Hex') v = parseInt(s.replace(/^0x/i, ''), 16);
  else if (format === 'Binary') v = parseInt(s.replace(/[ _]/g, ''), 2);
  else if (format === 'Ascii') {
    if (s.length < 1 || s.length > 2) throw new Error('Enter one or two ASCII characters.');
    v = (s.charCodeAt(0) << 8) | (s.length > 1 ? s.charCodeAt(1) : 0);
  } else v = /^0x/i.test(s) ? parseInt(s.slice(2), 16) : Number(s);
  if (!Number.isInteger(v) || v < -32768 || v > 65535 || (format !== 'Signed' && format !== 'Unsigned' && v < 0)) throw new Error(`'${s}' is not a valid ${format} value.`);
  return v < 0 ? v + 65536 : v;
}

function dataTab(device, body, areas) {
  body.classList.add('pad');
  let area = areas[0];
  let start = 0, count = 200, format = 'Unsigned';
  let values = [];
  const changedAt = new Map();
  let timer = null;

  const areaBox = combo(areas.map(a => ({ value: a.shortName, label: a.name })), area.shortName, v => { area = areas.find(a => a.shortName === v); start = 0; startBox.value = '0'; load(); }, { style: { width: '190px', margin: '0 12px 4px 0' } });
  const startBox = textbox('0', { style: { width: '80px', margin: '0 12px 4px 0' }, title: '0-based start offset' });
  const rowsBox = textbox('200', { style: { width: '70px', margin: '0 12px 4px 0' } });
  const commit = () => {
    const s = Math.max(0, Math.min(area.count - 1, parseInt(startBox.value, 10) || 0));
    const c = Math.max(1, Math.min(2000, parseInt(rowsBox.value, 10) || 200));
    startBox.value = s; rowsBox.value = c;
    if (s !== start || c !== count) { start = s; count = c; load(); }
  };
  for (const b of [startBox, rowsBox]) { b.addEventListener('change', commit); b.addEventListener('keydown', e => { if (e.key === 'Enter') commit(); }); }
  const prev = btn('', { icon: 'left', toolbar: true, title: 'Previous page', onclick: () => { start = Math.max(0, start - count); startBox.value = start; load(); } });
  prev.style.marginRight = '4px';
  const next = btn('', { icon: 'right', toolbar: true, title: 'Next page', onclick: () => { if (start + count < area.count) { start += count; startBox.value = start; load(); } } });
  next.style.marginRight = '12px';
  const formatWrap = h('span', { class: 'row', style: { margin: '0 12px 4px 0', gap: '0' } }, h('span', { style: { marginRight: '6px' } }, 'Format'),
    combo(FORMATS, format, v => { format = v; grid.update(); }, { style: { width: '120px' } }));
  const rangeText = h('span', { class: 'caption', style: { marginBottom: '4px' } });
  const fillBox = textbox('0', { style: { width: '90px', margin: '0 6px 4px 0' } });

  const writeValues = async (offset, list) => {
    try { await api.put(`/devices/${enc(device.name)}/areas/${enc(area.shortName)}`, { start: offset, values: list }); await load(true); } catch (e) { showError(e); }
  };
  const fillVisible = fn => writeValues(start, values.map((_, i) => fn(i)));

  const grid = dataGrid([
    { header: 'Address', width: 98, cls: 'mono', render: (r, c) => { c.textContent = r.address; } },
    { header: 'Offset', width: 85, cls: 'mono', render: (r, c) => { c.textContent = r.index; } },
    {
      header: 'Value (double-click to edit)', width: 216, cls: 'mono',
      update: (r, c) => {
        c.textContent = formatValue(values[r.i] ?? 0, area, format);
        c.classList.toggle('changed', Date.now() - (changedAt.get(r.index) || 0) < 1500);
      },
      edit: {
        enabled: () => area.remoteWritable !== false || true,
        get: r => formatValue(values[r.i] ?? 0, area, format),
        set: (r, text) => { try { writeValues(r.index, [parseValue(text, area, format)]); } catch (e) { showError(e); } },
      },
    },
  ], { rows: () => values.map((_, i) => rowsCache[i]), selection: 'extended' });
  let rowsCache = [];

  body.append(
    h('div', { class: 'toolbar-row' }, areaBox, h('span', { style: { margin: '0 6px 4px 0' } }, 'Start'), startBox, h('span', { style: { margin: '0 6px 4px 0' } }, 'Rows'), rowsBox, prev, next, formatWrap, rangeText),
    h('div', { class: 'toolbar-row' }, h('span', { class: 'caption', style: { margin: '0 8px 4px 0' } }, 'Visible Rows:'), fillBox,
      btn('Fill', { toolbar: true, onclick: () => { try { const v = parseValue(fillBox.value, area, format); fillVisible(() => v); } catch (e) { alertBox('Fill', e.message); } } }),
      btn('Clear', { toolbar: true, onclick: () => fillVisible(() => 0) }),
      btn('Randomize', { toolbar: true, onclick: () => fillVisible(() => (area.kind === 'Bit' ? Math.round(Math.random()) : Math.floor(Math.random() * 65536))) }),
      btn('Sequence 0,1,2…', { toolbar: true, onclick: () => fillVisible(i => (area.kind === 'Bit' ? i % 2 : i)) })),
    grid.element);

  async function load(quiet) {
    try {
      const r = await api.get(`/devices/${enc(device.name)}/areas/${enc(area.shortName)}?start=${start}&count=${count}`);
      const firstLoad = !quiet || r.values.length !== values.length || rowsCache[0]?.index !== r.start;
      if (!firstLoad) r.values.forEach((v, i) => { if (v !== values[i]) changedAt.set(r.start + i, Date.now()); });
      values = r.values;
      formatWrap.hidden = area.kind === 'Bit';
      const last = Math.min(r.start + values.length, area.count) - 1;
      rangeText.textContent = `${r.addresses?.[0] ?? r.start} – ${r.addresses?.[values.length - 1] ?? last} of ${n0(area.count)}`;
      if (firstLoad) {
        rowsCache = values.map((_, i) => ({ i, index: r.start + i, address: r.addresses?.[i] ?? String(r.start + i) }));
        grid.refresh();
      } else grid.update();
    } catch (e) { if (!quiet) showError(e); }
  }
  load();
  timer = setInterval(() => { if (!editing(grid.element)) load(true); }, 1000);
  return { dispose: () => clearInterval(timer) };
}

// ---- Tags & simulation ----

const usesRange = k => k !== 'None' && k !== 'Toggle';
const usesInterval = k => k !== 'None';
const usesPeriod = k => ['Ramp', 'Sine', 'Triangle', 'Square'].includes(k);
const usesStep = k => k === 'RandomWalk' || k === 'Counter';
// String tags can't be simulated (the desktop's SimulationSettings.Supports and TagViewModel.CanSimulate).
const supportsSimulation = t => t.dataType !== 'String';
const canSimulate = t => supportsSimulation(t) && !t.clientId;
const clearUnsupportedSimulation = t => { if (!supportsSimulation(t)) { t.simulation.enabled = false; t.simulation.kind = 'None'; } return t; };
const fmtNum = v => (v == null ? '' : String(v));

function sourceChoices(tag) {
  const opts = [{ value: '', label: 'Internal simulator' }];
  let found = !tag.clientId;
  for (const c of app.doc.clients) {
    if (!c.tags.length) opts.push({ value: `${c.id}|`, label: `${c.name} / (add client tags first)` });
    for (const t of c.tags) {
      if (tag.clientId === c.id && tag.clientTagId === t.id) found = true;
      opts.push({ value: `${c.id}|${t.id}`, label: `${c.name} / ${t.name} [${t.address}]` });
    }
  }
  if (!found) opts.push({ value: `${tag.clientId}|${tag.clientTagId || ''}`, label: '(missing client or tag)' });
  return opts;
}

function tagsTab(device, body) {
  const plugin = pluginOf(device.pluginId);
  body.classList.add('pad');
  let filterText = '';
  let selectedTags = [];
  const liveTag = t => liveDevice(device.name)?.tagMap.get(t.name.toLowerCase());
  const edit = (structure = false) => changed({ structure });

  const filter = textbox('', { placeholder: 'Filter tags by name, address or description', oninput: e => { filterText = e.target.value.trim().toLowerCase(); grid.refresh(); headerChecks(); } });
  const visibleTags = () => device.tags.filter(t => !filterText || `${t.name} ${t.address} ${t.description}`.toLowerCase().includes(filterText));

  // Writeable / Simulate header check boxes act on the filtered tags, like the desktop's three-state headers.
  const writeAll = checkbox(false, null, { title: 'Writeable = external clients (Modbus masters, OPC UA clients, …) may write the tag. Off = clients get an error when they write it. Turning it on sets the simulation to None so a client\'s value is kept.' });
  const simAll = checkbox(false, null, { title: 'Toggle simulation for the filtered tags. String tags can\'t be simulated.' });
  writeAll.addEventListener('click', e => {
    e.preventDefault();
    const tags = visibleTags();
    const value = !tags.every(t => t.writable);
    for (const t of tags) { t.writable = value; if (value) t.simulation.kind = 'None'; }
    edit();
    grid.refresh();
    headerChecks();
  });
  simAll.addEventListener('click', e => {
    e.preventDefault();
    const tags = visibleTags().filter(supportsSimulation);
    const value = !tags.every(t => t.simulation.enabled);
    for (const t of tags) t.simulation.enabled = value;
    edit();
    grid.refresh();
    headerChecks();
  });
  function headerChecks() {
    const visible = visibleTags();
    for (const [box, tags, get] of [[writeAll, visible, t => t.writable], [simAll, visible.filter(supportsSimulation), t => t.simulation.enabled]]) {
      const n = tags.filter(get).length;
      box.disabled = tags.length === 0;
      box.checked = tags.length > 0 && n === tags.length;
      box.indeterminate = n > 0 && n < tags.length;
    }
  }

  const numCol = (header, key, uses, width) => ({
    header, width,
    render: (t, c) => { c.textContent = fmtNum(t.simulation[key]); },
    update: (t, c) => { c.classList.toggle('dim', !(uses(t.simulation.kind) && canSimulate(t))); },
    edit: {
      enabled: t => uses(t.simulation.kind) && canSimulate(t),
      get: t => fmtNum(t.simulation[key]),
      set: (t, text) => {
        const n = Number(text.trim());
        if (text.trim() === '' || !Number.isFinite(n) || (key === 'intervalMs' && !Number.isInteger(n))) { toast(`'${text}' is not a valid number.`, true); return; }
        t.simulation[key] = n;
        edit();
      },
    },
  });

  const grid = dataGrid([
    {
      header: 'Name', width: 130,
      render: (t, c) => { c.textContent = t.name; },
      edit: {
        get: t => t.name,
        set: (t, text) => {
          const v = text.trim();
          if (!v || device.tags.some(x => x !== t && x.name.toLowerCase() === v.toLowerCase())) { toast(`'${v}' is empty or already used.`, true); return; }
          const oldRef = `${device.name}/${t.name}`.toLowerCase();
          t.name = v;
          rewriteRefs(r => (r.toLowerCase() === oldRef ? `${device.name}/${v}` : null));
          edit(true);
        },
      },
    },
    { header: 'Address', width: 98, cls: 'mono', render: (t, c) => { c.textContent = t.address; }, edit: { get: t => t.address, set: (t, text) => { t.address = text.trim(); edit(); } } },
    {
      header: 'Type', width: 91, cls: 'combo',
      render: (t, c) => c.append(combo(app.schema.dataTypes, t.dataType, v => { t.dataType = v; clearUnsupportedSimulation(t); edit(true); grid.updateRow(t); headerChecks(); }, { class: 'cb grid' })),
    },
    {
      header: 'Source', width: 180, cls: 'combo',
      render: (t, c) => {
        const box = combo(sourceChoices(t), t.clientId ? `${t.clientId}|${t.clientTagId || ''}` : '', v => {
          const [cid, tid] = v.split('|');
          t.clientId = cid || null;
          t.clientTagId = tid || null;
          edit();
          grid.updateRow(t);
        }, { class: 'cb grid', style: { minWidth: '180px', maxWidth: '360px' } });
        c.append(box);
      },
    },
    {
      header: 'Value', width: 100, cls: 'value',
      render: (t, c) => {
        if (t.dataType === 'Bool') {
          c.classList.remove('value');
          c.classList.add('combo');
          const box = combo(['false', 'true'], 'false', v => write(t, v), { class: 'cb grid booleanValue', title: 'Choose the Boolean tag value', style: { minWidth: '90px' } });
          c.append(box);
        } else {
          const box = h('input', { type: 'text', class: 'tb', spellcheck: 'false' });
          let typed = false;
          box.addEventListener('input', () => { typed = true; });
          box.addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); box.blur(); } else if (e.key === 'Escape') { typed = false; box.blur(); } });
          box.addEventListener('blur', () => { if (typed) { typed = false; write(t, box.value); } });
          c.append(box);
        }
      },
      update: (t, c) => {
        const l = liveTag(t);
        const box = c.firstChild;
        if (!box || document.activeElement === box) return;
        const hint = lookupHint(app.doc.lookupTables, t, device);
        const can = !hint && (!t.clientId || (!!l?.sourceWritable && !l?.sourceError));
        if (box.tagName === 'SELECT') { box.value = /^(true|1)$/i.test(l?.value ?? '') ? 'true' : 'false'; box.disabled = !can; }
        else { box.value = l?.value ?? ''; box.readOnly = !can; box.title = hint || ''; }
      },
    },
    { header: h('label', { class: 'check' }, writeAll, 'Writeable'), width: 134, cls: 'check', render: (t, c) => c.append(checkbox(t.writable, v => { t.writable = v; if (v) t.simulation.kind = 'None'; edit(); grid.updateRow(t); headerChecks(); })) },
    { header: h('label', { class: 'check' }, simAll, 'Simulate'), width: 128, cls: 'check', render: (t, c) => c.append(checkbox(t.simulation.enabled, v => { t.simulation.enabled = v; edit(); headerChecks(); }, { disabled: !canSimulate(t) })) },
    {
      header: 'Simulation', width: 123, cls: 'combo',
      render: (t, c) => c.append(combo(app.schema.simulationKinds, t.simulation.kind, v => { t.simulation.kind = v; edit(); grid.updateRow(t); }, { class: 'cb grid', disabled: !canSimulate(t) || t.writable })),
    },
    numCol('Min', 'min', usesRange, 69), numCol('Max', 'max', usesRange, 78), numCol('Period (s)', 'periodSeconds', usesPeriod, 90),
    numCol('Step', 'step', usesStep, 64), numCol('Every (ms)', 'intervalMs', usesInterval, 96),
    { header: 'Description', width: 200, render: (t, c) => { c.textContent = t.description; }, edit: { get: t => t.description, set: (t, text) => { t.description = text; edit(); } } },
    {
      header: 'Status', width: 220, cls: 'errorCell',
      update: (t, c) => {
        const l = liveTag(t);
        const err = l?.error || l?.sourceError || '';
        if (c.textContent !== err) { c.textContent = err; c.title = err; }
      },
    },
  ], {
    rows: visibleTags,
    selection: 'extended',
    empty: () => (device.tags.length ? 'No tags match the filter.' : ''),
    onSelect: list => { selectedTags = list; buttons(); },
    onKeyDown: e => { if (e.key === 'Delete' && !e.ctrlKey && !e.altKey) { e.preventDefault(); removeTags(); } },
    onContextMenu: (row, e) => openMenu({ x: e.clientX, y: e.clientY }, [{ label: selectedTags.length > 1 ? `Delete ${selectedTags.length} Tags` : 'Delete Tag', disabled: !selectedTags.length, action: removeTags }]),
  });

  async function write(t, value) {
    try {
      await flush();
      await api.put(`/devices/${enc(device.name)}/tags/${enc(t.name)}/value`, { value });
    } catch (e) { showError(e); grid.update(); }
  }

  async function addTag() {
    await flush();
    const used = new Set(device.tags.map(t => t.name.toLowerCase()));
    let n = device.tags.length + 1;
    while (used.has(`tag ${n}`)) n++;
    const name = `Tag ${n}`;
    const dto = await api.post(`/devices/${enc(device.name)}/tags`, {
      name, address: '', dataType: 'UInt16', wordOrder: 'ABCD', description: '', writable: false,
      simulation: { enabled: false, kind: 'Sine', min: 0, max: 100, periodSeconds: 10, step: 1, intervalMs: 500 },
    });
    await reload();
    reselect(dto?.name || name);
  }

  function reselect(name) {
    const d = app.doc.devices.find(x => x.name.toLowerCase() === device.name.toLowerCase());
    emit('reselect-tag', { device: d, name });
  }

  function duplicateTag() {
    const src = selectedTags[0];
    if (!src) return;
    const copy = JSON.parse(JSON.stringify(src));
    copy.name = uniqueName(src.name + ' (copy)', device.tags.map(t => t.name));
    delete copy.value;
    device.tags.splice(device.tags.indexOf(src) + 1, 0, copy);
    edit(true);
    grid.refresh();
    grid.select([copy]);
    headerChecks();
  }

  async function removeTags() {
    const tags = grid.selected;
    if (!tags.length) return;
    if (tags.length > 1 && !await confirmBox('Remove Tags?', `Remove ${tags.length} tags from '${device.name}'? This cannot be undone.`, 'Yes')) return;
    device.tags = device.tags.filter(t => !tags.includes(t));
    edit(true);
    grid.refresh();
    headerChecks();
    buttons();
  }

  /** Add to node…: assigns the selected tags to an equipment node the user picks. */
  async function addToNode() {
    const tags = grid.selected;
    if (!tags.length) { await alertBox('Add to Node', 'Select the tags to add first. Shift+click selects a range, Ctrl+click adds or removes single tags.'); return; }
    await addTagsToNode(tags.map(t => `${device.name}/${t.name}`));
  }

  async function clearAll() {
    if (!device.tags.length) return;
    if (!await confirmBox('Clear All Tags?', `This will permanently remove all ${device.tags.length} tags from '${device.name}'. This cannot be undone. Continue?`, 'Yes')) return;
    device.tags = [];
    edit(true);
    grid.refresh();
    headerChecks();
  }

  async function importTags() {
    const file = await pickFile('.csv,.json,text/csv,application/json');
    if (!file) return;
    let tags;
    try { tags = parseTagFile(await file.text(), file.name); } catch (e) { await alertBox('Import Tags', e.message); return; }
    if (!tags.length) { await alertBox('Import Tags', 'The file contains no tags.'); return; }
    if (device.tags.length) {
      let mode = 'append';
      const pick = v => h('label', { class: 'check', style: { alignItems: 'flex-start' } },
        h('input', { type: 'radio', name: 'importMode', checked: v === 'append', onchange: () => { mode = v; } }),
        h('div', null, h('div', { style: { fontWeight: '600' } }, v === 'append' ? 'Append' : 'Overwrite'),
          h('div', { class: 'caption' }, v === 'append' ? `Keep the ${device.tags.length} existing tags and add the imported tags after them.` : `Remove all ${device.tags.length} existing tags and replace them with the imported tags.`)));
      const ok = await dialog('Import Tags from CSV', [h('div', { class: 'caption' }, `${file.name} · ${tags.length} tags found`),
        h('div', { class: 'sectionHeader' }, 'WHAT SHOULD HAPPEN TO THE EXISTING TAGS?'), pick('append'), pick('overwrite')],
        [{ label: 'Import', value: true, primary: true }, { label: 'Cancel', value: false }], { cancelValue: false });
      if (!ok) return;
      if (mode === 'overwrite') device.tags = [];
    }
    for (const t of tags) { t.name = uniqueName(t.name, device.tags.map(x => x.name)); device.tags.push(t); }
    edit(true);
    grid.refresh();
    headerChecks();
    await alertBox('Import Tags', `Imported ${tags.length} tags.`);
  }

  function exportTags(format) {
    const text = format === 'json' ? tagsToJson(device.tags) : tagsToCsv(device.tags);
    saveText(text, `${device.name}-tags.${format}`, format === 'json' ? 'application/json' : 'text/csv');
  }

  // ---- Record and replay ----
  const rec = recorderFor(device);
  const recordStatus = h('span', { class: 'status-strong' });
  const recordButton = btn('Record', { toolbar: true, chevron: true, title: 'Record tag values, and replay recordings' });
  recordButton.addEventListener('click', e => { e.stopPropagation(); openRecordFlyout(recordButton, device, rec); });

  const addBtn = btn('Add Tag', { icon: 'add', toolbar: true, onclick: () => addTag().catch(showError) });
  const dupBtn = btn('Duplicate', { toolbar: true, onclick: duplicateTag });
  const removeBtn = btn('Remove', { toolbar: true, title: 'Remove the selected tags (Delete). Shift+click selects a range, Ctrl+click adds or removes single tags.', onclick: () => removeTags() });
  const exportBtn = dropButton(btn('Export', { toolbar: true, chevron: true, title: 'Export the tags to a CSV or JSON file' }), [
    { label: 'As CSV…', action: () => exportTags('csv') }, { label: 'As JSON…', action: () => exportTags('json') }]);
  function buttons() { dupBtn.disabled = !selectedTags.length; }

  body.append(
    h('div', { class: 'toolbar-row' }, addBtn, dupBtn, removeBtn,
      btn('Clear All Tags…', { toolbar: true, title: 'Remove every tag from this simulator', onclick: () => clearAll().catch(showError) }),
      btn('Import…', { toolbar: true, title: 'Import tags from a CSV or JSON file', onclick: () => importTags().catch(showError) }),
      exportBtn,
      btn('Add to Node…', { toolbar: true, title: 'Assign the selected tags to an equipment node. Shift+click selects a range, Ctrl+click adds or removes single tags.', onclick: () => addToNode().catch(showError) }),
      btn('Build Equipment', { toolbar: true, title: 'Build the equipment model from the tag names: the parts separated by . or / become nodes, and the last part is the attribute', onclick: () => buildEquipment(device.tags.map(t => ({ ref: `${device.name}/${t.name}`, name: t.name }))).catch(showError) }),
      recordButton, recordStatus),
    h('div', { class: 'help-text' }, `Address formats: ${plugin.addressHelp || ''}`),
    h('div', { class: 'filter-row' }, filter),
    grid.element);

  const offReselect = onReselect(name => { const t = device.tags.find(x => x.name === name); if (t) grid.select([t]); });
  grid.refresh();
  headerChecks();
  buttons();
  function live() { grid.update(); recordStatus.textContent = rec.status(); }
  live();
  return { live, dispose: () => offReselect() };
}

// A newly added tag is selected after the project reloads and the page is rebuilt.
let pendingReselect = null;
on('reselect-tag', x => { pendingReselect = x; });
function onReselect(fn) {
  if (pendingReselect) { const p = pendingReselect; pendingReselect = null; setTimeout(() => fn(p.name), 0); }
  return () => {};
}

// ---- Tag files (same columns as the desktop's Services/TagFiles.cs) ----

const CSV_COLUMNS = ['Name', 'Address', 'DataType', 'Simulate', 'Simulation', 'Min', 'Max', 'PeriodSeconds', 'Step', 'IntervalMs', 'Writeable', 'Description', 'ClientId', 'ClientTagId'];
const quote = s => (/[,"\n]/.test(s) ? `"${s.replaceAll('"', '""')}"` : s);
const cap = b => (b ? 'True' : 'False');

function tagsToCsv(tags) {
  const lines = [CSV_COLUMNS.join(',')];
  for (const t of tags) {
    const s = t.simulation;
    lines.push([quote(t.name), quote(t.address), t.dataType, cap(s.enabled), s.kind, s.min, s.max, s.periodSeconds, s.step, s.intervalMs, cap(t.writable),
      quote(t.description || ''), quote(t.clientId || ''), quote(t.clientTagId || '')].join(','));
  }
  return lines.join('\r\n') + '\r\n';
}

function tagsToJson(tags) {
  return JSON.stringify(tags.map(t => ({
    name: t.name, address: t.address, dataType: t.dataType, writeable: t.writable, description: t.description || '',
    clientId: t.clientId ?? null, clientTagId: t.clientTagId ?? null,
    simulation: { enabled: t.simulation.enabled, kind: t.simulation.kind, min: t.simulation.min, max: t.simulation.max, periodSeconds: t.simulation.periodSeconds, step: t.simulation.step, intervalMs: t.simulation.intervalMs },
  })), null, 2);
}

function splitCsv(line) {
  const out = [];
  let cur = '', q = false;
  for (let i = 0; i < line.length; i++) {
    const c = line[i];
    if (q) { if (c === '"' && line[i + 1] === '"') { cur += '"'; i++; } else if (c === '"') q = false; else cur += c; }
    else if (c === '"') q = true;
    else if (c === ',') { out.push(cur.trim()); cur = ''; }
    else cur += c;
  }
  out.push(cur.trim());
  return out;
}

function parseTagFile(text, fileName) {
  const types = app.schema.dataTypes, kinds = app.schema.simulationKinds;
  const en = (v, list, def) => list.find(x => x.toLowerCase() === String(v ?? '').toLowerCase()) ?? def;
  const num = (v, def) => (v === '' || v == null || !Number.isFinite(Number(v)) ? def : Number(v));
  const tag = o => clearUnsupportedSimulation({
    name: String(o.name).trim(), address: String(o.address).trim(), dataType: en(o.dataType, types, 'UInt16'), wordOrder: 'ABCD',
    description: o.description || '', writable: !!o.writable, clientId: o.clientId || null, clientTagId: o.clientTagId || null,
    simulation: {
      enabled: !!o.simulation?.enabled, kind: en(o.simulation?.kind, kinds, 'Sine'), min: num(o.simulation?.min, 0), max: num(o.simulation?.max, 100),
      periodSeconds: num(o.simulation?.periodSeconds, 10), step: num(o.simulation?.step, 1), intervalMs: Math.trunc(num(o.simulation?.intervalMs, 500)),
    },
  });
  const trimmed = text.replace(/^\uFEFF/, '').trimStart();
  if (/\.json$/i.test(fileName) || trimmed.startsWith('[') || trimmed.startsWith('{')) {
    let data;
    try { data = JSON.parse(trimmed); } catch (e) { throw new Error(`Not a valid tag JSON file: ${e.message}`); }
    const list = Array.isArray(data) ? data : (data?.tags ?? data?.Tags ?? []);
    const lower = o => Object.fromEntries(Object.entries(o || {}).map(([k, v]) => [k.toLowerCase(), v]));
    return list.map(raw => {
      const o = lower(raw);
      if (!o.name?.trim?.() || !o.address?.trim?.()) throw new Error('Every tag in the JSON file needs a name and an address.');
      const s = lower(o.simulation);
      return tag({ name: o.name, address: o.address, dataType: o.datatype, description: o.description, writable: o.writeable ?? o.writable, clientId: o.clientid, clientTagId: o.clienttagid,
        simulation: { enabled: s.enabled, kind: s.kind, min: s.min, max: s.max, periodSeconds: s.periodseconds, step: s.step, intervalMs: s.intervalms } });
    });
  }
  const lines = trimmed.split(/\r?\n/).filter(l => l.trim());
  if (!lines.length) return [];
  const header = splitCsv(lines[0]).map(x => x.toLowerCase());
  const col = n => header.indexOf(n.toLowerCase());
  if (col('Name') < 0 || col('Address') < 0) throw new Error('CSV must have at least Name and Address columns.');
  return lines.slice(1).map(l => {
    const f = splitCsv(l);
    const g = n => (col(n) >= 0 ? f[col(n)] ?? '' : '');
    return tag({ name: g('Name'), address: g('Address'), dataType: g('DataType'), description: g('Description'), writable: /^true$/i.test(g('Writeable')),
      clientId: g('ClientId'), clientTagId: g('ClientTagId'),
      simulation: { enabled: /^true$/i.test(g('Simulate')), kind: g('Simulation'), min: g('Min'), max: g('Max'), periodSeconds: g('PeriodSeconds'), step: g('Step'), intervalMs: g('IntervalMs') } });
  });
}

// ---- Recording (samples the values the browser sees; same CSV as the desktop's RecordingCsv) ----

const recorders = new Map();
const SPEEDS = [0.25, 0.5, 1, 2, 5, 10, 60];

function recorderFor(device) {
  const key = () => device.name.toLowerCase();
  if (recorders.has(key())) return recorders.get(key());
  const r = {
    intervalMs: 500, speed: 1, loop: true, recording: null, timer: null,
    get isRecording() { return !!this.recording; },
    start() {
      const startedAt = Date.now();
      const last = new Map();
      const samples = [];
      this.recording = { startedAt, samples };
      app.fastPollMs = Math.min(1000, this.intervalMs);
      this.timer = setInterval(() => {
        const l = liveDevice(device.name);
        if (!l) return;
        const offset = (Date.now() - startedAt) / 1000;
        for (const t of l.tags) {
          const v = t.value ?? '';
          if (last.get(t.name) !== v) { last.set(t.name, v); samples.push([offset, t.name, v]); }
        }
      }, this.intervalMs);
    },
    stop() {
      clearInterval(this.timer);
      app.fastPollMs = null;
      const rec = this.recording;
      this.recording = null;
      return rec;
    },
    status() {
      const l = liveDevice(device.name);
      if (this.recording) return `● Recording · ${((Date.now() - this.recording.startedAt) / 1000).toFixed(0)} s · ${this.recording.samples.length} values`;
      if (l?.replayRunning) return `▶ Replaying ${l.replayName} · ${l.replayPositionSeconds.toFixed(1)} / ${l.replayDurationSeconds.toFixed(1)} s${l.replayLoop ? ` · loop ${l.replayLoops + 1}` : ''}`;
      return '';
    },
  };
  recorders.set(key(), r);
  return r;
}

function openRecordFlyout(anchor, device, rec) {
  const l = () => liveDevice(device.name);
  const status = h('div', { style: { fontWeight: '600', whiteSpace: 'pre-wrap' } });
  const startRec = btn('Start Recording', { icon: 'record' });
  startRec.querySelector('svg').style.color = '#d83b3b';
  const stopRec = btn('Stop & Save…');
  const interval = textbox(String(rec.intervalMs), { style: { width: '70px', minHeight: '30px' }, title: 'Sampling interval in milliseconds' });
  const replay = btn('Replay…', { icon: 'play' });
  const stopReplay = btn('Stop Replay');
  const speed = combo(SPEEDS.map(s => ({ value: String(s), label: `${s}×` })), String(rec.speed), v => { rec.speed = Number(v); }, { style: { width: '90px', minHeight: '30px' } });
  const loop = h('label', { class: 'check', style: { marginLeft: '8px' } }, checkbox(rec.loop, v => { rec.loop = v; }), 'Loop');
  const sync = () => {
    startRec.disabled = rec.isRecording || !device.tags.length;
    stopRec.disabled = !rec.isRecording;
    interval.disabled = rec.isRecording;
    replay.disabled = !!l()?.replayRunning || !device.tags.length;
    stopReplay.disabled = !l()?.replayRunning;
    speed.disabled = loop.firstChild.disabled = !!l()?.replayRunning;
    status.textContent = rec.status();
  };
  interval.addEventListener('change', () => { const v = parseInt(interval.value, 10); rec.intervalMs = Number.isFinite(v) ? Math.max(50, v) : 500; interval.value = rec.intervalMs; });
  startRec.addEventListener('click', () => { rec.start(); sync(); });
  stopRec.addEventListener('click', async () => {
    const r = rec.stop();
    sync();
    if (!r?.samples.length) { await alertBox('Recording', 'Nothing was recorded.'); return; }
    const lines = [`# ProtoSim recording, started ${new Date(r.startedAt).toISOString()}`, 'offset_s,tag,value',
      ...r.samples.map(([o, t, v]) => `${Number(o.toFixed(3))},${quote(t)},${quote(String(v))}`)];
    const stamp = new Date(r.startedAt);
    const p = n => String(n).padStart(2, '0');
    saveText(lines.join('\n') + '\n', `${device.name}-recording-${stamp.getFullYear()}${p(stamp.getMonth() + 1)}${p(stamp.getDate())}-${p(stamp.getHours())}${p(stamp.getMinutes())}${p(stamp.getSeconds())}.csv`, 'text/csv');
  });
  replay.addEventListener('click', async () => {
    const file = await pickFile('.csv,text/csv');
    if (!file) return;
    try {
      await flush();
      const result = await api.post(`/devices/${enc(device.name)}/replay`, { name: file.name, csv: await file.text(), speed: rec.speed, loop: rec.loop });
      if (result?.missingTags?.length) toast(`These recorded tags aren't on this device and are skipped:\n${result.missingTags.slice(0, 20).join(', ')}`, true);
    } catch (e) { showError(e); }
    sync();
  });
  stopReplay.addEventListener('click', async () => { try { await api.post(`/devices/${enc(device.name)}/replay/stop`); } catch (e) { showError(e); } sync(); });

  const flyout = openMenu(anchor, [], { root: anchor });
  clear(flyout);
  flyout.style.padding = '12px 14px';
  flyout.append(h('div', { style: { width: '400px', display: 'flex', flexDirection: 'column', gap: '10px' } },
    h('div', { class: 'sectionHeader' }, 'RECORD'),
    h('div', { class: 'caption', style: { whiteSpace: 'normal' } }, 'Samples every tag and keeps each change (from simulation, clients or edits) until you stop, then saves it as a CSV.'),
    h('div', { class: 'row' }, startRec, stopRec),
    h('div', { class: 'row' }, 'Sample every', interval, 'ms'),
    h('hr', { style: { width: '100%', margin: '4px 0' } }),
    h('div', { class: 'sectionHeader' }, 'REPLAY'),
    h('div', { class: 'caption', style: { whiteSpace: 'normal' } }, 'Plays a recording (or any time,tag,value CSV) back into the tags; their simulation pauses meanwhile. While connected to a server, the server plays it back.'),
    h('div', { class: 'row' }, replay, stopReplay),
    h('div', { class: 'row' }, 'Speed', speed, loop),
    status));
  sync();
  const t = setInterval(() => { if (!flyout.isConnected) clearInterval(t); else sync(); }, 500);
}

// ---- Scenario ----

function scenarioTab(device, body) {
  body.classList.add('pad');
  const help = app.schema.scenarioHelp || '';
  const text = h('textarea', { class: 'tb', spellcheck: 'false', style: { flex: '1', minHeight: '120px' } });
  text.value = device.scenario ?? help;
  text.addEventListener('input', () => { device.scenario = text.value === help || !text.value.trim() ? null : text.value; changed(); });
  text.addEventListener('keydown', e => {
    if (e.key === 'Tab') { e.preventDefault(); const s = text.selectionStart; text.setRangeText('\t', s, text.selectionEnd, 'end'); text.dispatchEvent(new Event('input')); }
  });
  let speed = 1;
  const runBtn = btn('Run Scenario', { icon: 'play', toolbar: true, title: 'Run the steps below in real time against this device\'s tags, faults and server' });
  const stopBtn = btn('Stop', { toolbar: true });
  const speedBox = combo(SPEEDS.map(s => ({ value: String(s), label: `${s}×` })), '1', v => { speed = Number(v); }, { title: 'Speed', style: { width: '80px', minHeight: '30px', margin: '0 4px 4px 8px' } });
  const example = btn('Insert Example', { toolbar: true, title: 'Replace the script with an annotated example', onclick: () => { text.value = app.schema.scenarioExample || ''; text.dispatchEvent(new Event('input')); } });
  example.style.marginLeft = '12px';
  const status = h('span', { class: 'status-strong', style: { marginLeft: '8px' } });
  const errorCard = h('div', { class: 'card', style: { padding: '8px 12px', marginBottom: '8px', color: 'var(--error)', whiteSpace: 'pre-wrap' }, hidden: true });
  runBtn.addEventListener('click', async () => {
    errorCard.hidden = true;
    try { await flush(); await api.post(`/devices/${enc(device.name)}/scenario/run?speed=${enc(String(speed))}`); } catch (e) { errorCard.textContent = e.message; errorCard.hidden = false; }
  });
  stopBtn.addEventListener('click', () => api.post(`/devices/${enc(device.name)}/scenario/stop`).catch(showError));
  body.append(
    h('div', { class: 'toolbar-row' }, runBtn, stopBtn, speedBox, example, status),
    h('div', { class: 'help-text' }, 'Each line is \'<time> <action>\'. Tags the scenario sets or ramps pause their simulation until it ends; fault settings it changes are put back afterwards. The script is saved with the project. Steps are logged on the Traffic tab.'),
    errorCard, text);
  const t = v => { const s = Math.floor(v); return s >= 3600 ? `${Math.floor(s / 3600)}:${String(Math.floor(s / 60) % 60).padStart(2, '0')}:${String(s % 60).padStart(2, '0')}` : `${Math.floor(s / 60)}:${String(s % 60).padStart(2, '0')}`; };
  function live() {
    const l = liveDevice(device.name);
    const running = !!l?.scenarioRunning;
    runBtn.disabled = running;
    stopBtn.disabled = !running;
    speedBox.disabled = running;
    example.disabled = running;
    text.readOnly = running;
    status.textContent = running ? `▶ ${t(l.scenarioElapsedSeconds)} / ${t(l.scenarioDurationSeconds)} · on the server${l.scenarioStep ? ` · ${l.scenarioStep}` : ''}${l.scenarioErrors ? ` · ${l.scenarioErrors} problem(s), see Traffic` : ''}` : '';
  }
  live();
  return { live };
}

// ---- API clients (REST API) ----

function apiClientsTab(device, body, caps) {
  body.classList.add('pad');
  const clients = (device.settings.clients ||= []);
  const cred = caps.credentials;
  let selected = clients[0] || null;
  let token = '';
  const info = h('span', { class: 'caption', style: { margin: '0 0 4px 8px' } });
  const tokenBox = h('input', { type: 'text', class: 'tb mono', readonly: true, style: { flex: '1' }, title: 'Bearer token to put in the Authorization header' });
  const tokenInfo = h('div', { class: 'caption', style: { margin: '6px 0 10px' } });
  const examples = h('textarea', { class: 'tb', readonly: true, style: { maxHeight: '190px', height: '190px' } });
  const authCard = h('div', { class: 'card', style: { padding: '8px 12px', marginBottom: '8px' } }, 'Bearer tokens are not required right now, so any client can call the API. Turn on \'Require bearer token\' on the Server tab to enforce them.');
  const randomSecret = () => btoa(String.fromCharCode(...crypto.getRandomValues(new Uint8Array(24)))).replace(/=+$/, '').replaceAll('+', '-').replaceAll('/', '_');
  const randomId = () => 'client-' + [...crypto.getRandomValues(new Uint8Array(4))].map(b => b.toString(16).padStart(2, '0')).join('');

  const textCol = (header, key, width, mono, star) => ({ header, width, star, cls: mono ? 'mono' : '', render: (c, cell) => { cell.textContent = c[key] || ''; }, edit: { get: c => c[key] || '', set: (c, v) => { c[key] = key === 'clientId' ? v.trim() : v; changed(); refreshExamples(); } } });
  const grid = dataGrid([
    { header: 'Enabled', width: 80, cls: 'check', render: (c, cell) => cell.append(checkbox(c.enabled !== false, v => { c.enabled = v; changed(); })) },
    textCol('Name', 'name', 140), textCol('Client ID', 'clientId', 160, true), textCol('Client Secret', 'clientSecret', 280, true),
    textCol('Scopes (space-separated, empty = any)', 'scope', 260, false, 1),
  ], { rows: () => clients, selection: 'single', onSelect: list => { selected = list[0] || null; token = ''; tokenBox.value = ''; tokenInfo.textContent = ''; refreshExamples(); sync(); } });

  const removeBtn = btn('Remove', { toolbar: true });
  const secretBtn = btn('New Secret', { toolbar: true, title: 'Generate a new random secret for the selected client' });
  const revokeBtn = btn('Revoke All Tokens', { toolbar: true });
  const issueBtn = btn('Get Token for Selected Client', { accent: true });
  issueBtn.style.marginRight = '8px';
  const copyBtn = btn('Copy', { onclick: () => copyText(token) });
  copyBtn.style.marginLeft = '8px';

  function sync() {
    removeBtn.disabled = secretBtn.disabled = !selected;
    issueBtn.disabled = !(selected && selected.enabled !== false && selected.clientId);
    copyBtn.disabled = !token;
    revokeBtn.disabled = !(cred.activeTokenCount > 0);
    info.textContent = `${cred.activeTokenCount} active tokens · token endpoint ${cred.tokenUrl}`;
    authCard.hidden = !!cred.requiresAuthentication;
  }
  function refreshExamples() {
    const id = selected?.clientId || '<client_id>', secret = selected?.clientSecret || '<client_secret>', tk = token || '<access_token>';
    const auth = cred.requiresAuthentication ? ` -H "Authorization: Bearer ${tk}"` : '';
    const b = cred.baseUrl;
    const lines = [];
    if (cred.requiresAuthentication) lines.push('# 1. Get a token (client credentials grant)', `curl -X POST ${cred.tokenUrl} -d "grant_type=client_credentials&client_id=${id}&client_secret=${secret}"`, '', '# 2. Call the API with the access_token from the response');
    lines.push(`curl ${b}/sensors/temperature${auth}`, `curl "${b}/users?role=admin&_sort=name"${auth}`,
      `curl -X POST ${b}/users${auth} -H "Content-Type: application/json" -d "{\\"name\\":\\"New user\\"}"`,
      `curl -X PATCH ${b}/users/1${auth} -H "Content-Type: application/json" -d "{\\"active\\":false}"`,
      `curl -X DELETE ${b}/users/3${auth}`, '', '# In Windows PowerShell type curl.exe instead of curl.');
    examples.value = lines.join('\n');
  }
  async function refreshCaps() {
    try { const c = await api.get(`/devices/${enc(device.name)}/capabilities`); Object.assign(cred, c.credentials || {}); sync(); refreshExamples(); } catch { /* next time */ }
  }

  body.append(
    h('div', { class: 'toolbar-row' },
      btn('Add Client', {
        icon: 'add', toolbar: true,
        onclick: () => {
          const used = new Set(clients.map(c => c.name.toLowerCase()));
          let n = clients.length + 1;
          while (used.has(`client ${n}`)) n++;
          const c = { enabled: true, name: `Client ${n}`, clientId: randomId(), clientSecret: randomSecret(), scope: '' };
          clients.push(c);
          changed();
          grid.refresh();
          grid.select([c]);
        },
      }),
      removeBtn, secretBtn, revokeBtn, info),
    authCard, grid.element,
    h('div', { style: { marginTop: '10px', flex: 'none' } },
      h('div', { class: 'row', style: { gap: '0' } }, issueBtn, tokenBox, copyBtn), tokenInfo,
      h('div', { class: 'row', style: { marginBottom: '4px' } }, h('span', { class: 'sectionHeader', style: { flex: '1' } }, 'EXAMPLE REQUESTS'), btn('Copy', { toolbar: true, onclick: () => copyText(examples.value) })),
      examples));

  removeBtn.addEventListener('click', async () => {
    if (!selected || !await confirmBox('Remove Client', `Remove client '${selected.name}' (${selected.clientId})? Its tokens stop working immediately.`, 'Yes')) return;
    const i = clients.indexOf(selected);
    clients.splice(i, 1);
    changed();
    grid.refresh();
    if (clients.length) grid.select([clients[Math.min(i, clients.length - 1)]]); else { selected = null; sync(); }
  });
  secretBtn.addEventListener('click', async () => {
    if (!selected || !await confirmBox('New Client Secret', `Generate a new secret for '${selected.name}'? Apps using the old secret can no longer get tokens.`, 'Yes')) return;
    selected.clientSecret = randomSecret();
    changed();
    grid.updateRow(selected);
    refreshExamples();
  });
  revokeBtn.addEventListener('click', async () => {
    if (!await confirmBox('Revoke Tokens', `Revoke all ${cred.activeTokenCount} active tokens? Clients will have to request new ones.`, 'Yes')) return;
    try { await api.post(`/devices/${enc(device.name)}/credentials/revoke`); token = ''; tokenBox.value = ''; tokenInfo.textContent = ''; await refreshCaps(); } catch (e) { showError(e); }
  });
  issueBtn.addEventListener('click', async () => {
    try {
      await flush();
      const t = await api.post(`/devices/${enc(device.name)}/credentials/${enc(selected.clientId)}/token`);
      token = t.accessToken;
      tokenBox.value = token;
      tokenInfo.textContent = `Issued to ${t.clientId}, expires ${new Date(t.expiresUtc).toLocaleString()}${t.scope ? ` · scope: ${t.scope}` : ''}`;
      await refreshCaps();
    } catch (e) { showError(e); }
  });

  grid.refresh();
  if (selected) grid.select([selected], false);
  sync();
  refreshExamples();
  return null;
}

// ---- Database (REST API) ----

function databaseTab(device, body, caps) {
  body.classList.add('pad');
  let db = caps.database;
  let original = '';
  const error = h('div', { class: 'card', style: { padding: '8px 12px', marginBottom: '8px', color: 'var(--error)', whiteSpace: 'pre-wrap' }, hidden: true });
  const text = h('textarea', { class: 'tb', spellcheck: 'false', style: { flex: '1', minHeight: '120px' } });
  const grid = dataGrid([
    { header: 'Resource', width: 120, cls: 'mono', render: (c, cell) => { cell.textContent = c.name; } },
    { header: 'Kind', width: 90, render: (c, cell) => { cell.textContent = c.kind; } },
    { header: 'Items', width: 60, render: (c, cell) => { cell.textContent = c.count; } },
  ], { rows: () => db.collections || [], selection: 'single' });
  grid.element.style.flex = 'none';
  grid.element.style.minWidth = '220px';
  grid.element.style.marginRight = '10px';
  const applyBtn = btn('Apply Changes', { icon: 'save', toolbar: true, title: 'Validate the JSON and save it as the database' });
  const discardBtn = btn('Discard', { toolbar: true });
  const path = h('span', { class: 'mono' });

  async function load() {
    try {
      const response = await api.request('GET', `/devices/${enc(device.name)}/database`, undefined, { text: true });
      original = text.value = response;
      const c = await api.get(`/devices/${enc(device.name)}/capabilities`);
      db = c.database || db;
      path.textContent = db.path || '';
      grid.refresh();
      sync();
    } catch (e) { showError(e); }
  }
  function sync() { applyBtn.disabled = discardBtn.disabled = text.value === original; }
  text.addEventListener('input', sync);
  applyBtn.addEventListener('click', async () => {
    error.hidden = true;
    try { JSON.parse(text.value); } catch (e) { error.textContent = `Not valid JSON: ${e.message}`; error.hidden = false; return; }
    try { await api.put(`/devices/${enc(device.name)}/database`, text.value, { contentType: 'application/json' }); await load(); } catch (e) { error.textContent = e.message; error.hidden = false; }
  });
  discardBtn.addEventListener('click', () => { text.value = original; error.hidden = true; sync(); });
  const recreate = btn('Recreate…', { toolbar: true, title: 'Throw away all data and start again from the sample database' });
  recreate.style.marginLeft = '12px';
  recreate.addEventListener('click', async () => {
    if (!await confirmBox('Recreate Database', 'Throw away all data and start again from the sample database?', 'Yes')) return;
    try { await api.post(`/devices/${enc(device.name)}/database/recreate`); await load(); } catch (e) { showError(e); }
  });
  body.append(
    h('div', { class: 'toolbar-row' }, applyBtn, discardBtn, recreate,
      btn('Import…', { toolbar: true, title: 'Replace the database with an exported JSON file', onclick: async () => { const f = await pickFile('.json,application/json'); if (f) { text.value = await f.text(); sync(); } } }),
      btn('Export…', { toolbar: true, title: 'Save the database to a JSON file, e.g. to use it on another computer', onclick: () => api.download(`/devices/${enc(device.name)}/database`, `${device.name}-database.json`).catch(showError) })),
    h('div', { class: 'help-text' }, 'Each top-level property is a resource: an array is a collection (GET/POST {base}/name, GET/PUT/PATCH/DELETE {base}/name/{id}), an object is a single resource (GET/PUT/PATCH {base}/name). Changes made through the API are saved immediately to ', path),
    error,
    h('div', { style: { display: 'flex', flex: '1', minHeight: '0' } }, grid.element, text));
  load();
  return null;
}

// ---- Program (imported PLC program, e.g. Modicon M580) ----
// The desktop's twin is PlcProgramViewModel and the Program tab in DeviceView.axaml: keep wording, order and behaviour the same.

const NO_PROGRAM_TEXT = 'No program yet. Import a Control Expert export (.XEF or .ZEF): in Control Expert, choose File > Export project.';
const NO_SECTION_TEXT = 'Select a section to see its source.';
const PLC_STATE_TEXT = { NoProgram: 'No Program', Offline: 'Device stopped', Stopped: 'STOP', Running: 'RUN', Halted: 'HALT' };
const pad2 = n => String(n).padStart(2, '0');
const localStamp = iso => { const d = new Date(iso); return `${d.getFullYear()}-${pad2(d.getMonth() + 1)}-${pad2(d.getDate())} ${pad2(d.getHours())}:${pad2(d.getMinutes())}`; };

function programTab(device, body, caps) {
  body.classList.add('pad');
  const base = () => `/devices/${enc(device.name)}/program`;
  const stat = label => { const v = h('div', { class: 'statValue' }, '0'); return { el: h('div', { class: 'card stat' }, h('div', { class: 'caption' }, label), v), v }; };
  const s = {
    state: stat('State'), cycles: stat('Cycles'), last: stat('Last Scan (ms)'), max: stat('Max Scan (ms)'), period: stat('MAST Period (ms)'), variables: stat('Variables'),
  };
  const info = h('div', { class: 'help-text' }, NO_PROGRAM_TEXT);
  const error = h('div', { class: 'card', style: { padding: '8px 12px', marginBottom: '8px', color: 'var(--error)', whiteSpace: 'pre-wrap', flex: 'none' }, hidden: true });
  const warnHead = h('div', { class: 'sectionHeader', style: { marginBottom: '4px' } });
  const warnText = h('div', { style: { whiteSpace: 'pre-wrap', maxHeight: '96px', overflowY: 'auto', userSelect: 'text' } });
  const warnings = h('div', { class: 'card', style: { padding: '8px 12px', marginBottom: '8px', flex: 'none' }, hidden: true }, warnHead, warnText);
  const source = h('textarea', { class: 'tb', spellcheck: 'false', readonly: true, wrap: 'off', style: { flex: '1', minHeight: '120px' } });
  source.value = NO_SECTION_TEXT;

  let status = null;
  let sections = [];
  let sectionsVersion = -1;
  let selected = null;
  let sourceRequest = 0;
  const grid = dataGrid([
    { header: 'Task', width: 70, update: (r, cell) => { cell.textContent = r.task; } },
    { header: 'Section', width: 110, cls: 'mono', update: (r, cell) => { cell.textContent = r.name; } },
    { header: 'Language', width: 80, update: (r, cell) => { cell.textContent = r.language; } },
    { header: 'Status', width: 250, star: 1, update: (r, cell) => { cell.textContent = r.status; } },
  ], { rows: () => sections, selection: 'single', onSelect: list => showSource(list[0] || null) });
  grid.element.style.flex = 'none';
  grid.element.style.minWidth = '320px';
  grid.element.style.marginRight = '10px';

  async function showSource(row) {
    selected = row;
    const ticket = ++sourceRequest;
    if (!row) { source.value = NO_SECTION_TEXT; return; }
    try {
      const text = await api.request('GET', `${base()}/sections/${enc(row.name)}`, undefined, { text: true });
      if (ticket === sourceRequest) source.value = text;
    } catch (e) { if (ticket === sourceRequest) source.value = ''; showError(e); }
  }

  const importBtn = btn('Import Program…', { icon: 'import', toolbar: true, title: "Load a Control Expert export (.XEF or .ZEF). Replaces the program and this device's tags." });
  const runBtn = btn('Run', { icon: 'play', toolbar: true, title: 'Put the program in RUN' });
  runBtn.style.marginLeft = '12px';
  const stopBtn = btn('Stop', { icon: 'stop', toolbar: true, title: 'Put the program in STOP; clients can still read and write memory' });
  const coldBtn = btn('Cold Start…', { toolbar: true, title: 'Reset every variable to its initial value, as after a power cycle' });

  // Like MessageDialog.Show: keeps the line breaks of the message.
  const notice = message => dialog('Import Program', h('p', { style: { whiteSpace: 'pre-wrap' } }, message), [{ label: 'OK', value: true, primary: true }], { cancelValue: true });

  async function command(action) {
    try { await api.post(`${base()}/${action}`); await refresh(); } catch (e) { showError(e); }
  }
  runBtn.addEventListener('click', () => command('run'));
  stopBtn.addEventListener('click', () => command('stop'));
  coldBtn.addEventListener('click', async () => {
    if (!await confirmBox('Cold Start', 'Reset every variable to its initial value, as after a power cycle? A program in RUN restarts; one in STOP stays in STOP.', 'Yes', 'No')) return; // MessageDialog.Confirm: Yes / No
    command('coldstart');
  });
  importBtn.addEventListener('click', async () => {
    const types = caps.program?.fileTypes?.length ? caps.program.fileTypes : ['.xef', '.zef'];
    const file = await pickFile(types.join(','));
    if (!file) return;
    const tagCount = device.tags?.length || 0;
    if (tagCount > 0 && !await confirmBox('Import Program', `Replace the program and all ${tagCount} tags of this device with the contents of ${file.name}?`, 'Yes', 'No')) return;
    importBtn.disabled = true;
    try {
      await flush();
      const result = await api.post(`${base()}?file=${enc(file.name)}`, file, { contentType: 'application/octet-stream' });
      await reload(); // the server replaced the tags and the device settings (which carry the program)
      sectionsVersion = -1;
      await refresh();
      const n = result.warnings?.length || 0;
      await notice(n === 0 ? result.summary : `${result.summary}\n\n${n} warnings: see the list on the Program tab.`);
    } catch (e) {
      await notice(e.message);
    } finally { importBtn.disabled = false; }
  });

  function apply(st) {
    status = st;
    const state = st?.state || 'NoProgram';
    s.state.v.textContent = PLC_STATE_TEXT[state] || PLC_STATE_TEXT.NoProgram;
    s.cycles.v.textContent = n0(st?.cycles || 0);
    s.last.v.textContent = (st?.lastScanMs || 0).toFixed(2);
    s.max.v.textContent = (st?.maxScanMs || 0).toFixed(2);
    s.period.v.textContent = String(st?.periodMs || 0);
    s.variables.v.textContent = n0(st?.variableCount || 0);
    info.textContent = state === 'NoProgram' && !st?.projectName
      ? NO_PROGRAM_TEXT
      : `${st.projectName} from ${st.fileName}` + (st.importedUtc ? `, imported ${localStamp(st.importedUtc)}.` : '.');
    error.textContent = st?.error || '';
    error.hidden = !st?.error;
    const w = st?.warnings || [];
    warnings.hidden = w.length === 0;
    warnHead.textContent = `WARNINGS (${w.length})`;
    if (warnText.textContent !== w.join('\n')) warnText.textContent = w.join('\n');
    runBtn.disabled = !(state === 'Stopped' || state === 'Halted');
    stopBtn.disabled = state !== 'Running';
    coldBtn.disabled = !(state === 'Running' || state === 'Stopped' || state === 'Halted');

    const next = st?.sections || [];
    if ((st?.programVersion ?? -1) === sectionsVersion && next.length === sections.length) {
      next.forEach((x, i) => Object.assign(sections[i], x)); // statuses change; keep the selection
      grid.update();
      return;
    }
    sectionsVersion = st?.programVersion ?? -1;
    const keep = selected?.name;
    sections = next.map(x => ({ ...x }));
    grid.refresh();
    const pick = sections.find(x => x.name === keep) || sections[0] || null;
    if (pick) grid.select([pick]); else showSource(null);
  }

  async function refresh() {
    try { apply(await api.get(base())); } catch (e) { showError(e); }
  }

  body.append(
    h('div', { class: 'toolbar-row' }, importBtn, runBtn, stopBtn, coldBtn),
    info,
    error,
    h('div', { class: 'wrap', style: { marginBottom: '2px', flex: 'none' } }, Object.values(s).map(x => x.el)),
    warnings,
    h('div', { style: { display: 'flex', flex: '1', minHeight: '0' } }, grid.element, source));
  apply(liveDevice(device.name)?.program || null);
  refresh();
  return { live: () => { const p = liveDevice(device.name)?.program; if (p) apply(p); } };
}

// ---- Traffic ----

const deviceLogs = new Map(); // device name -> entries received while its page was closed are not kept (as the desktop clears per view)

function trafficTab(device, body) {
  body.classList.add('pad');
  const view = logView({ name: device.name });
  body.append(view.element);
  view.add(app.deviceLog.filter(e => e.device === device.name.toLowerCase()).map(e => e.entry));
  const off = onDeviceLog(device.name, entries => view.add(entries));
  return { dispose: off };
}

const logListeners = new Set();
function onDeviceLog(name, fn) {
  const entry = { name: name.toLowerCase(), fn };
  logListeners.add(entry);
  return () => logListeners.delete(entry);
}
export function deviceLogArrived(name, entries) {
  for (const l of logListeners) if (l.name === name.toLowerCase()) l.fn(entries);
}

// ---- Connections ----

function connectionsTab(device, body) {
  body.classList.add('pad');
  const stat = label => { const v = h('div', { class: 'statValue' }, '0'); return { el: h('div', { class: 'card stat' }, h('div', { class: 'caption' }, label), v), v }; };
  const s = {
    active: stat('Active Connections'), rate: stat('Requests / s'), requests: stat('Requests'), responses: stat('Responses'),
    exceptions: stat('Exceptions Sent'), dropped: stat('Not Answered'), malformed: stat('Malformed Frames'), bytes: stat('Bytes In / Out'), total: stat('Total Connections'),
  };
  let connections = [];
  const grid = dataGrid([
    { header: '#', width: 54, render: (c, cell) => { cell.textContent = c.id; } },
    { header: 'Remote Endpoint', width: 153, render: (c, cell) => { cell.textContent = c.remoteEndPoint; } },
    { header: 'Connected At', width: 131, render: (c, cell) => { cell.textContent = new Date(c.connectedAt).toLocaleString(); } },
    { header: 'Requests', width: 104, update: (c, cell) => { cell.textContent = c.requests; } },
    { header: 'Last Activity', width: 122, update: (c, cell) => { cell.textContent = new Date(c.lastActivity).toLocaleString(); } },
    { header: '', width: 120, star: 1, render: (c, cell) => cell.append(h('button', { type: 'button', class: 'btn', style: { minHeight: '24px', padding: '2px 10px' }, onclick: () => api.post(`/devices/${enc(device.name)}/connections/${c.id}/drop`).catch(showError) }, 'Disconnect')) },
  ], { rows: () => connections, selection: 'single' });
  body.append(
    h('div', { class: 'wrap', style: { marginBottom: '12px', flex: 'none' } }, Object.values(s).map(x => x.el)),
    h('div', { class: 'row', style: { marginBottom: '8px', flex: 'none' } }, h('span', { class: 'sectionHeader', style: { flex: '1' } }, 'CONNECTED CLIENTS'),
      btn('Reset Counters', { onclick: () => api.post(`/devices/${enc(device.name)}/statistics/reset`).catch(showError) })),
    grid.element);
  function live() {
    const l = liveDevice(device.name);
    if (!l) return;
    const st = l.statistics;
    s.active.v.textContent = st.activeConnections;
    s.rate.v.textContent = Number(st.requestsPerSecond.toFixed(1));
    s.requests.v.textContent = n0(st.requests);
    s.responses.v.textContent = n0(st.responses);
    s.exceptions.v.textContent = n0(st.exceptions);
    s.dropped.v.textContent = n0(st.dropped);
    s.malformed.v.textContent = n0(st.malformed);
    s.bytes.v.textContent = `${n0(st.bytesIn)} / ${n0(st.bytesOut)}`;
    s.total.v.textContent = n0(st.totalConnections);
    const next = l.connections || [];
    const same = next.length === connections.length && next.every((c, i) => c.id === connections[i].id);
    if (same) { next.forEach((c, i) => Object.assign(connections[i], c)); grid.update(); } else { connections = next.map(c => ({ ...c })); grid.refresh(); }
  }
  live();
  return { live };
}

export { deviceLogs };
