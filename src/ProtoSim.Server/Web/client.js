// A remote endpoint's page, like the desktop's Views/ClientView.axaml: name, protocol, Start/Stop/Read, Start with project,
// Poll (ms), and the tabs Connection, Tags, Browse and Traffic.

import { api, enc } from './api.js';
import { h, clear, btn, checkbox, combo, textbox, showError, uniqueName, newId } from './ui.js';
import { app, changed, flush, pluginOf, liveClient } from './state.js';
import { dataGrid } from './grid.js';
import { propertyGrid, setGridEnabled } from './forms.js';
import { logView } from './logview.js';
import { nameHeader, tabStrip } from './device.js';

const lastTab = new Map();

export function clientPage(client) {
  const plugin = pluginOf(client.pluginId);
  const run = async what => { try { await flush(); await api.post(`/clients/${enc(client.id)}/${what}`); } catch (e) { error.textContent = e.message; } };
  const startBtn = btn('Start', { toolbar: true, onclick: () => run('start') });
  const stopBtn = btn('Stop', { toolbar: true, onclick: () => run('stop') });
  const readBtn = btn('Read / validate tags', { toolbar: true, onclick: () => run('read') });
  const auto = h('label', { class: 'check', style: { margin: '0 8px 4px' } }, checkbox(!!client.autoPoll, v => { client.autoPoll = v; changed(); }), 'Start with project');
  const poll = textbox(String(client.pollIntervalMs), { style: { width: '110px', marginBottom: '4px' }, inputmode: 'numeric' });
  poll.addEventListener('change', () => {
    const v = Math.round(Number(poll.value));
    if (Number.isFinite(v)) { client.pollIntervalMs = Math.max(50, Math.min(3600000, v)); changed(); }
    poll.value = client.pollIntervalMs;
  });
  const error = h('div', { class: 'client-error' });

  async function rename(name) {
    if (app.doc.clients.some(c => c !== client && c.name.toLowerCase() === name.toLowerCase())) throw new Error(`A remote endpoint named '${name}' already exists.`);
    client.name = name;
    changed({ structure: true });
    title.replaceWith(title = nameHeader(client.name, rename, 'Rename the remote endpoint'));
  }
  let title = nameHeader(client.name, rename, 'Rename the remote endpoint');

  const head = h('div', { class: 'page-head client-head' },
    h('div', { class: 'title-row' }, title),
    h('div', { class: 'caption' }, plugin.displayName),
    h('div', { class: 'toolbar-row wrap', style: { margin: '8px 0 0' } }, startBtn, stopBtn, readBtn, auto, h('span', { style: { margin: '0 8px 4px' } }, 'Poll (ms)'), poll),
    error);

  const body = h('div', { class: 'tab-body' });
  let tab = null;
  const names = ['Connection', 'Tags', ...(plugin.supportsBrowsing ? ['Browse'] : []), 'Traffic'];
  const strip = tabStrip(names, null, n => {
    lastTab.set(client.id, n);
    tab?.dispose?.();
    clear(body);
    body.className = 'tab-body';
    tab = render(n) || null;
  });
  const element = h('div', { class: 'page' }, head, strip.bar, body);

  function render(n) {
    if (n === 'Connection') {
      body.classList.add('scroll');
      const grid = propertyGrid(plugin.clientSettings || [], client.settings, () => changed());
      grid.style.marginTop = '10px';
      body.append(grid);
      let was = null;
      return { live: () => { const e = !liveClient(client.id)?.running; if (e !== was) { was = e; setGridEnabled(grid, e); } } };
    }
    if (n === 'Tags') return tagsTab(client, body, plugin);
    if (n === 'Browse') return browseTab(client, body);
    if (n === 'Traffic') return trafficTab(client, body);
    return null;
  }

  function live() {
    const l = liveClient(client.id);
    startBtn.disabled = !!l?.running;
    stopBtn.disabled = !l?.running;
    if (l?.error !== undefined) error.textContent = l.error || '';
    tab?.live?.();
  }
  strip.activate(names.includes(lastTab.get(client.id)) ? lastTab.get(client.id) : 'Connection');
  live();
  return { element, live, dispose: () => tab?.dispose?.() };
}

function tagsTab(client, body, plugin) {
  body.classList.add('pad');
  let selected = null;
  const liveTag = t => liveClient(client.id)?.tagMap.get(t.id);
  const value = textbox('', { placeholder: 'Value for selected tag', style: { width: '220px' } });
  const writeBtn = btn('Write selected tag');
  const error = h('span', { class: 'error-text' });
  const removeBtn = btn('Remove tag', { toolbar: true });
  const allowWrites = plugin.clientWriteAccessConfigurable !== false;

  const grid = dataGrid([
    {
      header: 'Name', width: 140,
      render: (t, c) => { c.textContent = t.name; },
      edit: {
        get: t => t.name,
        set: (t, v) => {
          v = v.trim();
          if (!v || client.tags.some(x => x !== t && x.name.toLowerCase() === v.toLowerCase())) return;
          t.name = v;
          changed({ structure: true });
        },
      },
    },
    { header: 'Remote address', width: 220, star: 2, cls: 'mono', render: (t, c) => { c.textContent = t.address; }, edit: { get: t => t.address, set: (t, v) => { t.address = v.trim(); changed(); } } },
    { header: 'Type', width: 90, render: (t, c) => { c.textContent = t.dataType; } },
    { header: 'Word order', width: 110, cls: 'combo', render: (t, c) => c.append(combo(app.schema.wordOrders, t.wordOrder, v => { t.wordOrder = v; changed(); }, { class: 'cb grid' })) },
    { header: 'Value', width: 140, star: 1, cls: 'mono', update: (t, c) => { const v = liveTag(t)?.value ?? ''; if (c.textContent !== v) c.textContent = v; } },
    ...(allowWrites ? [{ header: 'Allow writes', width: 100, cls: 'lcheck', render: (t, c) => c.append(checkbox(!!t.writable, v => { t.writable = v; changed(); })) }] : []),
    {
      header: 'Remote writeable', width: 130, cls: 'lcheck',
      render: (t, c) => { const b = checkbox(false, null, { tabindex: '-1' }); b.style.pointerEvents = 'none'; c.append(b); },
      update: (t, c) => { c.firstChild.checked = !!liveTag(t)?.writable; },
    },
    { header: 'Error', width: 220, star: 2, cls: 'errorCell', update: (t, c) => { const v = liveTag(t)?.error || ''; if (c.textContent !== v) { c.textContent = v; c.title = v; } } },
  ], {
    rows: () => client.tags,
    selection: 'single',
    onSelect: list => { selected = list[0] || null; sync(); },
  });

  function sync() {
    removeBtn.disabled = !selected;
    writeBtn.disabled = !(selected && liveTag(selected)?.writable && !liveTag(selected)?.error);
  }
  writeBtn.addEventListener('click', async () => {
    error.textContent = '';
    try { await flush(); await api.put(`/clients/${enc(client.id)}/tags/${enc(selected.id)}/value`, { value: value.value }); } catch (e) { error.textContent = e.message; }
  });
  removeBtn.addEventListener('click', () => {
    if (!selected) return;
    client.tags.splice(client.tags.indexOf(selected), 1);
    selected = null;
    changed({ structure: true });
    grid.refresh();
    sync();
  });

  body.append(
    h('div', { class: 'toolbar-row', style: { marginBottom: '0' } },
      btn('Add tag', {
        toolbar: true,
        onclick: () => {
          const t = { id: newId(32), name: uniqueName(`Tag ${client.tags.length + 1}`, client.tags.map(x => x.name)), address: '', dataType: 'Float32', wordOrder: 'ABCD', writable: false };
          client.tags.push(t);
          changed({ structure: true });
          grid.refresh();
          grid.select([t]);
        },
      }),
      removeBtn),
    h('div', { class: 'help-text', style: { marginBottom: '8px' } }, plugin.addressHelp || ''),
    h('div', { class: 'help-text' }, 'Enter remote addresses, then read to validate. For protocols without access metadata, Writeable declares remote write access; rejected writes are shown as errors.'),
    grid.element,
    h('div', { class: 'row', style: { marginTop: '8px', flex: 'none' } }, value, writeBtn, error));
  grid.refresh();
  sync();
  return { live: () => { grid.update(); sync(); } };
}

function browseTab(client, body) {
  body.classList.add('pad');
  let found = [];
  let selected = null;
  const browse = btn('Browse remote device', { toolbar: true });
  const add = btn('Add selected tag', { toolbar: true, disabled: true });
  const error = h('span', { class: 'error-text', style: { marginLeft: '8px' } });
  const grid = dataGrid([
    { header: 'Name', width: 200, star: 1, render: (t, c) => { c.textContent = t.name; } },
    { header: 'Remote address', width: 300, star: 2, cls: 'mono', render: (t, c) => { c.textContent = t.address; } },
    { header: 'Type', width: 90, render: (t, c) => { c.textContent = t.dataType; } },
    { header: 'Writeable', width: 90, cls: 'lcheck', render: (t, c) => { const b = checkbox(t.writable, null, { tabindex: '-1' }); b.style.pointerEvents = 'none'; c.append(b); } },
  ], { rows: () => found, selection: 'single', onSelect: l => { selected = l[0] || null; add.disabled = !selected; } });
  browse.addEventListener('click', async () => {
    browse.disabled = true;
    error.textContent = '';
    try { await flush(); found = await api.get(`/clients/${enc(client.id)}/browse`); selected = null; grid.refresh(); } catch (e) { error.textContent = e.message; } finally { browse.disabled = false; }
  });
  add.addEventListener('click', async () => {
    if (!selected) return;
    if (!client.tags.some(t => t.address === selected.address)) {
      client.tags.push({ id: newId(32), name: selected.name, address: selected.address, dataType: selected.dataType, wordOrder: 'ABCD', writable: selected.writable });
      changed({ structure: true });
    }
  });
  body.append(h('div', { class: 'toolbar-row' }, browse, add, error), grid.element);
  grid.refresh();
  return null;
}

function trafficTab(client, body) {
  body.classList.add('pad');
  const log = logView({ name: client.name });
  body.append(log.element);
  let after = 0, stopped = false, busy = false;
  const pull = async () => {
    if (stopped || busy) return;
    busy = true;
    try {
      const entries = await api.get(`/clients/${enc(client.id)}/log?after=${after}`);
      if (entries.length) { after = entries[entries.length - 1].seq; log.add(entries); }
    } catch { /* not on the server yet, or offline */ } finally { busy = false; }
  };
  pull();
  const timer = setInterval(pull, 1000);
  return { dispose: () => { stopped = true; clearInterval(timer); } };
}
