// Logic designer: programs of function blocks wired on a canvas, their instances, the block palette and the project tags.

import { api } from './api.js';
import { h, clear, toast, showError, confirmBox, promptBox, uniqueName, newId, pickFile, editing } from './ui.js';
import { app, on, emit, changed, flush, reload, projectTags, displayRef, resolveRef } from './state.js';

const BLOCK_W = 176;
const HEAD_H = 44;
const ROW_H = 22;
const TAG_MIME = 'application/x-protosim-tag';
const BLOCK_MIME = 'application/x-protosim-block';

const view = {
  programId: localStorage.getItem('protosim.logic.program') || null,
  instanceId: null,
  selection: null, // { block: id } | { wire: index }
};

const program = () => app.doc?.logic.find(p => p.id === view.programId) || null;
const instancesOf = p => (app.doc?.logicInstances || []).filter(i => i.programId === p?.id);

function blockHeight(b, def) {
  const rows = Math.max(1, def ? Math.max(def.inputs.length, def.outputs.length) : 1);
  const min = HEAD_H + rows * ROW_H + 8;
  return b.height > 0 ? Math.max(min, b.height) : min;
}
const blockWidth = b => (b.width > 0 ? Math.max(BLOCK_W, b.width) : BLOCK_W);

function substitute(text, p, inst) {
  if (typeof text !== 'string' || !text.includes('{')) return text;
  return text.replace(/\{([^{}]+)\}/g, (m, name) => {
    const prm = p.parameters.find(x => x.name.toLowerCase() === name.toLowerCase());
    if (!prm) return m;
    const arg = inst ? Object.entries(inst.arguments).find(([k]) => k.toLowerCase() === name.toLowerCase())?.[1] : '';
    return arg || prm.default || m;
  });
}

function fmt(v) {
  if (typeof v !== 'number' || !Number.isFinite(v)) return '';
  if (Number.isInteger(v)) return String(v);
  return Math.abs(v) >= 1000 ? v.toFixed(1) : v.toFixed(3).replace(/0+$/, '').replace(/\.$/, '');
}

// ---- Palette and project tags panels ----

export function palettePanel(addAtCenter) {
  const filter = h('input', { type: 'search', class: 'panel-filter', placeholder: 'Filter blocks', oninput: () => build() });
  const list = h('div', { class: 'palette' });
  function build() {
    clear(list);
    const f = filter.value.trim().toLowerCase();
    const categories = [...new Set(app.blocks.map(b => b.category))];
    for (const c of categories) {
      const items = app.blocks.filter(b => b.category === c && (!f || `${b.displayName} ${b.type} ${b.description}`.toLowerCase().includes(f)));
      if (!items.length) continue;
      list.append(h('h5', null, c));
      for (const b of items) {
        list.append(h('div', {
          class: 'palette-item', draggable: 'true', title: `${b.description}\nDrag onto the canvas, or double-click to add.`,
          ondragstart: e => { e.dataTransfer.setData(BLOCK_MIME, b.type); e.dataTransfer.setData('text/plain', b.displayName); e.dataTransfer.effectAllowed = 'copy'; },
          ondblclick: () => addAtCenter(b.type),
        }, h('span', null, b.displayName), h('span', { class: 'ty' }, b.type)));
      }
    }
  }
  on('blocks', build);
  build();
  return h('div', null, filter, list);
}

export function tagsPanel() {
  const filter = h('input', { type: 'search', class: 'panel-filter', placeholder: 'Filter tags', oninput: () => build() });
  const list = h('div', { class: 'tag-list' });
  function build() {
    clear(list);
    const f = filter.value.trim().toLowerCase();
    const tags = projectTags().filter(t => !f || t.display.toLowerCase().includes(f));
    for (const t of tags) {
      list.append(h('div', {
        class: 'tag-item' + (t.remote ? ' remote' : ''), draggable: 'true',
        title: `${t.display}${t.remote ? ' (remote endpoint tag)' : ''}\nDrag onto the canvas for a Tag in block, or onto a Tag in/out block to change its tag.`,
        ondragstart: e => { e.dataTransfer.setData(TAG_MIME, t.ref); e.dataTransfer.setData('text/plain', t.display); e.dataTransfer.effectAllowed = 'copy'; },
      }, h('span', { class: 'nm' }, t.display), h('span', { class: 'ty' }, t.dataType)));
    }
    if (!tags.length) list.append(h('div', { class: 'empty' }, app.doc?.devices.length || app.doc?.clients.length ? 'No matching tags.' : 'Add endpoints to see their tags here.'));
  }
  on('project', build);
  on('structure', build);
  return h('div', null, filter, list);
}

/** One shared list of tag references for every tag field. */
function tagDatalist() {
  let dl = document.getElementById('tagRefs');
  if (!dl) { dl = h('datalist', { id: 'tagRefs' }); document.body.append(dl); }
  clear(dl);
  for (const t of projectTags()) dl.append(h('option', { value: t.ref }, t.display));
  return dl;
}
on('project', tagDatalist);
on('structure', tagDatalist);

// ---- Designer ----

export function logicPanel() {
  const programSelect = h('select', { title: 'Program', onchange: e => openProgram(e.target.value) });
  const instanceSelect = h('select', { title: 'Instance whose live values are shown', onchange: e => { view.instanceId = e.target.value; renderLive(); renderBottom(); } });
  const enabled = h('input', { type: 'checkbox', onchange: e => { const p = program(); if (p) { p.enabled = e.target.checked; changed(); } } });
  const runBtn = h('button', { type: 'button', class: 'primary' }, 'Run');
  const scan = h('input', { type: 'number', min: String(app.schema?.minScanMs ?? 10), step: '10', style: { width: '80px' }, title: 'Scan interval (ms) for every program' });
  const autoRun = h('input', { type: 'checkbox', onchange: e => { app.doc.logicAutoRun = e.target.checked; changed(); } });
  const zoomLabel = h('span', { class: 'zoom-label' }, '100%');
  const stats = h('span', { class: 'caption' });

  const world = h('div', { class: 'world' });
  const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
  svg.setAttribute('width', '1');
  svg.setAttribute('height', '1');
  world.append(svg);
  const canvas = h('div', { class: 'canvas', tabindex: '0' }, world);
  const empty = h('div', { class: 'empty', style: { position: 'absolute', inset: '0', display: 'grid', placeItems: 'center', pointerEvents: 'none' } });
  canvas.append(empty);

  const bottomTabs = h('div', { class: 'tabs' });
  const bottomBody = h('div', { class: 'tab-body' });
  const bottom = h('div', { class: 'logic-bottom' }, bottomTabs, bottomBody);
  const splitter = h('div', { class: 'logic-bottom-splitter', title: 'Drag to resize' });
  let bottomTab = 'Block';

  const el = h('div', { class: 'logic' },
    h('div', { class: 'logic-toolbar' },
      h('label', { class: 'check' }, 'Program', programSelect),
      h('button', { type: 'button', title: 'New program', onclick: () => newProgram().catch(showError) }, '+ New'),
      h('button', { type: 'button', title: 'Rename program', onclick: () => renameProgram().catch(showError) }, 'Rename'),
      h('button', { type: 'button', class: 'danger', title: 'Delete program', onclick: () => deleteProgram().catch(showError) }, 'Delete'),
      h('label', { class: 'check', title: 'Disabled programs do not run' }, enabled, 'Enabled'),
      h('span', { class: 'caption' }, '|'),
      h('label', { class: 'check' }, 'Instance', instanceSelect),
      h('span', { class: 'spacer' }),
      runBtn,
      h('label', { class: 'check' }, 'Scan (ms)', scan),
      h('label', { class: 'check', title: 'Start the logic when the project opens' }, autoRun, 'Run on open'),
      h('button', { type: 'button', title: 'Import programs and instances (JSON or CSV)', onclick: () => importLogic().catch(showError) }, 'Import…'),
      h('button', { type: 'button', title: 'Export programs and instances as JSON', onclick: () => flush().then(() => api.download('/logic/export?format=json', 'logic.json')).catch(showError) }, 'Export'),
      h('button', { type: 'button', class: 'icon', title: 'Zoom out', onclick: () => zoomBy(1 / 1.2) }, '−'),
      zoomLabel,
      h('button', { type: 'button', class: 'icon', title: 'Zoom in', onclick: () => zoomBy(1.2) }, '+'),
      h('button', { type: 'button', class: 'icon', title: 'Fit the program in view', onclick: () => fit() }, '⤢'),
      stats),
    h('div', { class: 'logic-body' }, canvas, splitter, bottom));

  // ---- View transform ----
  let pan = { x: 20, y: 20 };
  let zoom = 1;
  const applyTransform = () => {
    world.style.transform = `translate(${pan.x}px, ${pan.y}px) scale(${zoom})`;
    zoomLabel.textContent = `${Math.round(zoom * 100)}%`;
  };
  const toWorld = (cx, cy) => {
    const r = canvas.getBoundingClientRect();
    return { x: (cx - r.left - pan.x) / zoom, y: (cy - r.top - pan.y) / zoom };
  };
  function zoomBy(f, cx, cy) {
    const r = canvas.getBoundingClientRect();
    const px = cx ?? r.left + r.width / 2;
    const py = cy ?? r.top + r.height / 2;
    const before = toWorld(px, py);
    zoom = Math.min(3, Math.max(0.25, zoom * f));
    pan.x = px - r.left - before.x * zoom;
    pan.y = py - r.top - before.y * zoom;
    applyTransform();
  }
  function fit() {
    const p = program();
    if (!p?.blocks.length) { pan = { x: 20, y: 20 }; zoom = 1; applyTransform(); return; }
    const minX = Math.min(...p.blocks.map(b => b.x)) - 30, minY = Math.min(...p.blocks.map(b => b.y)) - 30;
    const maxX = Math.max(...p.blocks.map(b => b.x + blockWidth(b))) + 30;
    const maxY = Math.max(...p.blocks.map(b => b.y + blockHeight(b, app.blockMap.get(b.type)))) + 30;
    const r = canvas.getBoundingClientRect();
    zoom = Math.min(1.5, Math.max(0.25, Math.min(r.width / (maxX - minX), r.height / (maxY - minY))));
    pan = { x: -minX * zoom, y: -minY * zoom };
    applyTransform();
  }
  canvas.addEventListener('wheel', e => { e.preventDefault(); zoomBy(e.deltaY < 0 ? 1.1 : 1 / 1.1, e.clientX, e.clientY); }, { passive: false });

  // ---- Programs ----
  function fillPrograms() {
    clear(programSelect);
    const list = app.doc?.logic || [];
    if (!list.some(p => p.id === view.programId)) view.programId = list[0]?.id || null;
    for (const p of list) programSelect.append(h('option', { value: p.id }, p.name));
    if (!list.length) programSelect.append(h('option', { value: '' }, '(no programs)'));
    programSelect.value = view.programId || '';
    const p = program();
    enabled.checked = !!p?.enabled;
    enabled.disabled = !p;
    fillInstances();
  }
  function fillInstances() {
    clear(instanceSelect);
    const list = instancesOf(program());
    if (!list.some(i => i.id === view.instanceId)) view.instanceId = list[0]?.id || null;
    for (const i of list) instanceSelect.append(h('option', { value: i.id }, i.name));
    if (!list.length) instanceSelect.append(h('option', { value: '' }, '(none)'));
    instanceSelect.value = view.instanceId || '';
  }
  function openProgram(id) {
    view.programId = id;
    localStorage.setItem('protosim.logic.program', id || '');
    view.selection = null;
    fillPrograms();
    render();
    renderBottom();
  }
  async function newProgram() {
    const name = (await promptBox('New program', 'Program name', uniqueName('Program', app.doc.logic.map(p => p.name))))?.trim();
    if (!name) return;
    const p = { id: newId(12), name, enabled: true, description: '', parameters: [], blocks: [], wires: [] };
    app.doc.logic.push(p);
    app.doc.logicInstances.push({ id: newId(12), name, programId: p.id, enabled: true, arguments: {} });
    changed({ structure: true });
    openProgram(p.id);
  }
  async function renameProgram() {
    const p = program();
    if (!p) return;
    const name = (await promptBox('Rename program', 'Program name', p.name))?.trim();
    if (!name || name === p.name) return;
    p.name = name;
    changed({ structure: true });
    fillPrograms();
  }
  async function deleteProgram() {
    const p = program();
    if (!p) return;
    if (!await confirmBox('Delete program', `Delete ${p.name} and its ${instancesOf(p).length} instance(s)?`, 'Delete')) return;
    app.doc.logic.splice(app.doc.logic.indexOf(p), 1);
    app.doc.logicInstances = app.doc.logicInstances.filter(i => i.programId !== p.id);
    changed({ structure: true });
    openProgram(app.doc.logic[0]?.id || null);
  }
  async function importLogic() {
    const file = await pickFile('.json,.csv,application/json,text/csv');
    if (!file) return;
    await flush();
    const r = await api.post('/logic/import', await file.text(), { contentType: 'text/plain' });
    await reload();
    toast(`Programs: ${r.programsAdded} added, ${r.programsReplaced} replaced. Instances: ${r.instancesAdded} added, ${r.instancesUpdated} updated.${r.warnings?.length ? '\n' + r.warnings.join('\n') : ''}`);
  }

  runBtn.addEventListener('click', async () => {
    try {
      await flush();
      await api.post(app.live?.logicRunning ? '/logic/stop' : '/logic/run');
    } catch (e) { showError(e); }
  });
  scan.addEventListener('change', async () => {
    const ms = Number(scan.value);
    try { await flush(); await api.put('/logic/scan-rate', { scanMs: ms }); app.doc.logicScanMs = ms; } catch (e) { showError(e); scan.value = app.doc.logicScanMs; }
  });

  // ---- Canvas rendering ----
  const blockEls = new Map();
  const portEls = new Map(); // `${blockId}:in:${i}` -> pin element

  function portPos(b, inputSide, index) {
    return { x: b.x + (inputSide ? 0 : blockWidth(b)), y: b.y + HEAD_H + index * ROW_H + ROW_H / 2 };
  }

  function render() {
    for (const e of blockEls.values()) e.remove();
    blockEls.clear();
    portEls.clear();
    const p = program();
    empty.textContent = !p ? 'No logic programs yet. Use + New to create one.' : p.blocks.length ? '' : 'Drag blocks from the palette and tags from Project tags onto the canvas. Drag from an output pin to an input pin to wire them.';
    empty.hidden = !!p?.blocks.length;
    if (p) for (const b of p.blocks) world.append(renderBlock(b));
    renderWires();
    renderLive();
  }

  function renderBlock(b) {
    const def = app.blockMap.get(b.type);
    const sub = h('div', { class: 's' });
    const head = h('div', { class: 'block-head' }, h('div', { class: 't' }, b.label || def?.displayName || b.type), sub);
    const el = h('div', { class: 'block', dataset: { id: b.id }, title: def?.description || '' }, head);
    el.style.left = `${b.x}px`;
    el.style.top = `${b.y}px`;
    el.style.width = `${blockWidth(b)}px`;
    el.style.height = `${blockHeight(b, def)}px`;
    (def?.inputs || []).forEach((port, i) => {
      const pin = h('span', { class: 'pin', title: `${port.name} (${port.kind})${port.help ? ': ' + port.help : ''}` });
      const v = h('span', { class: 'v' });
      const row = h('div', { class: 'port in' + (port.kind === 'Bool' ? ' bool' : '') }, pin, h('span', null, port.name), v);
      row.style.top = `${HEAD_H + i * ROW_H}px`;
      pin.addEventListener('pointerdown', e => beginWire(e, b, false, i));
      portEls.set(`${b.id}:in:${i}`, { pin, v, port });
      el.append(row);
    });
    (def?.outputs || []).forEach((port, i) => {
      const pin = h('span', { class: 'pin', title: `${port.name} (${port.kind}). Drag to an input to wire.` });
      const v = h('span', { class: 'v' });
      const row = h('div', { class: 'port out' + (port.kind === 'Bool' ? ' bool' : '') }, pin, h('span', null, port.name), v);
      row.style.top = `${HEAD_H + i * ROW_H}px`;
      pin.addEventListener('pointerdown', e => beginWire(e, b, true, i));
      portEls.set(`${b.id}:out:${i}`, { pin, v, port });
      el.append(row);
    });
    const resize = h('div', { class: 'resize', title: 'Drag to resize' });
    resize.addEventListener('pointerdown', e => beginResize(e, b, el));
    el.append(resize);
    head.addEventListener('pointerdown', e => beginMove(e, b, el));
    el.addEventListener('pointerdown', e => { if (e.button === 0) selectItem({ block: b.id }); });
    sub.addEventListener('dblclick', e => { e.stopPropagation(); editTagValue(b); });
    // Tags dropped on Tag in / Tag out blocks change their tag.
    if (def?.parameters.some(x => x.kind === 'Tag')) {
      el.addEventListener('dragover', e => { if (e.dataTransfer.types.includes(TAG_MIME)) { e.preventDefault(); e.stopPropagation(); el.classList.add('tag-drop'); } });
      el.addEventListener('dragleave', () => el.classList.remove('tag-drop'));
      el.addEventListener('drop', e => {
        el.classList.remove('tag-drop');
        const ref = e.dataTransfer.getData(TAG_MIME);
        if (!ref) return;
        e.preventDefault();
        e.stopPropagation();
        b.params.Tag = ref;
        changed();
        refreshBlock(b);
        renderBottom();
      });
    }
    blockEls.set(b.id, el);
    el._sub = sub;
    refreshBlock(b, el);
    if (view.selection?.block === b.id) el.classList.add('selected');
    return el;
  }

  function subtitle(b) {
    const def = app.blockMap.get(b.type);
    const p = program();
    const inst = app.doc.logicInstances.find(i => i.id === view.instanceId);
    if ('Tag' in b.params || def?.parameters.some(x => x.name === 'Tag')) {
      const tag = b.params.Tag || '';
      if (!tag.trim()) return { text: '(choose a tag)' };
      const resolved = substitute(tag, p, inst);
      const r = resolveRef(resolved);
      if (app.live?.logicRunning && r) return { text: `${displayRef(resolved)} = ${r.value ?? '?'}`, live: true, writable: r.writable };
      return { text: displayRef(resolved) };
    }
    const shown = (def?.parameters || []).filter(x => x.kind === 'Number' || x.kind === 'Choice').slice(0, 3)
      .map(x => `${x.name} ${b.params[x.name] ?? x.default}`);
    return { text: shown.join(' · ') };
  }

  function refreshBlock(b, el = blockEls.get(b.id)) {
    if (!el) return;
    const def = app.blockMap.get(b.type);
    el.querySelector('.t').textContent = b.label || def?.displayName || b.type;
    const s = subtitle(b);
    el._sub.textContent = s.text;
    el._sub.className = 's' + (s.live ? ' live' : '') + (s.writable ? ' writable' : '');
    el._sub.title = s.live ? (s.writable ? 'Double-click to change the tag value' : 'Read-only tag') : s.text;
  }

  async function editTagValue(b) {
    if (!b.params.Tag) return;
    const inst = app.doc.logicInstances.find(i => i.id === view.instanceId);
    const r = resolveRef(substitute(b.params.Tag, program(), inst));
    if (!r) { toast('That tag is not in the project.', true); return; }
    if (!r.writable) { toast(`${r.display} can't be written.`, true); return; }
    const value = await promptBox(`Write ${r.display}`, 'New value', r.value ?? '');
    if (value == null) return;
    try { await r.write(value); } catch (e) { showError(e); }
  }

  function wirePath(x1, y1, x2, y2) {
    const dx = Math.max(40, Math.abs(x2 - x1) / 2);
    return `M${x1},${y1} C${x1 + dx},${y1} ${x2 - dx},${y2} ${x2},${y2}`;
  }

  function renderWires() {
    while (svg.firstChild) svg.firstChild.remove();
    const p = program();
    if (!p) return;
    p.wires.forEach((w, index) => {
      const from = p.blocks.find(b => b.id === w.fromBlock);
      const to = p.blocks.find(b => b.id === w.toBlock);
      const fd = from && app.blockMap.get(from.type);
      const td = to && app.blockMap.get(to.type);
      const oi = fd?.outputs.findIndex(o => o.name === w.fromPort) ?? -1;
      const ii = td?.inputs.findIndex(o => o.name === w.toPort) ?? -1;
      if (oi < 0 || ii < 0) return;
      const a = portPos(from, false, oi), c = portPos(to, true, ii);
      const path = document.createElementNS('http://www.w3.org/2000/svg', 'path');
      path.setAttribute('d', wirePath(a.x, a.y, c.x, c.y));
      path.dataset.index = index;
      path.dataset.from = `${from.id}:out:${oi}`;
      if (view.selection?.wire === index) path.classList.add('selected');
      path.addEventListener('pointerdown', e => { e.stopPropagation(); selectItem({ wire: index }); canvas.focus(); });
      svg.append(path);
    });
    liveWires();
  }

  function selectItem(sel) {
    view.selection = sel;
    for (const [id, el] of blockEls) el.classList.toggle('selected', sel?.block === id);
    for (const path of svg.querySelectorAll('path')) path.classList.toggle('selected', sel?.wire === Number(path.dataset.index));
    if (bottomTab !== 'Block' && sel?.block) bottomTab = 'Block';
    renderBottom();
  }

  // ---- Live values ----
  function liveState() {
    return app.live?.logicRunning && view.instanceId ? app.live.logic?.[view.instanceId] : null;
  }
  function renderLive() {
    const p = program();
    const s = liveState();
    for (const [key, { pin, v, port }] of portEls) {
      const [id, side, i] = key.split(':');
      const bs = s?.blocks?.[id];
      const value = bs ? (side === 'in' ? bs.inputs : bs.outputs)?.[Number(i)] : undefined;
      v.textContent = value === undefined ? '' : port.kind === 'Bool' ? (value ? '1' : '0') : fmt(value);
      pin.classList.toggle('on', port.kind === 'Bool' && !!value);
    }
    if (p) {
      for (const b of p.blocks) {
        const el = blockEls.get(b.id);
        if (!el) continue;
        const err = s?.blocks?.[b.id]?.error;
        el.classList.toggle('error', !!err);
        el.title = err || app.blockMap.get(b.type)?.description || '';
        refreshBlock(b, el);
      }
    }
    liveWires();
    runBtn.textContent = app.live?.logicRunning ? 'Stop' : 'Run';
    runBtn.className = app.live?.logicRunning ? '' : 'primary';
    const ls = app.live?.logicStats;
    stats.textContent = ls?.running ? `${ls.cycles} scans · last ${ls.lastCycleMs.toFixed(2)} ms · max ${ls.maxCycleMs.toFixed(2)} ms${ls.overruns ? ` · ${ls.overruns} overruns` : ''}` : '';
    if (document.activeElement !== scan) scan.value = app.doc?.logicScanMs ?? 100;
    autoRun.checked = !!app.doc?.logicAutoRun;
  }
  function liveWires() {
    const s = liveState();
    for (const path of svg.querySelectorAll('path[data-from]')) {
      const [id, , i] = path.dataset.from.split(':');
      const port = portEls.get(path.dataset.from)?.port;
      const value = s?.blocks?.[id]?.outputs?.[Number(i)];
      path.classList.toggle('on', port?.kind === 'Bool' && !!value);
    }
  }

  // ---- Interactions ----
  function beginMove(e, b, el) {
    if (e.button !== 0) return;
    e.preventDefault();
    e.stopPropagation();
    selectItem({ block: b.id });
    canvas.focus();
    const start = toWorld(e.clientX, e.clientY);
    const origin = { x: b.x, y: b.y };
    let moved = false;
    const move = ev => {
      const now = toWorld(ev.clientX, ev.clientY);
      b.x = Math.round((origin.x + now.x - start.x) / 10) * 10;
      b.y = Math.round((origin.y + now.y - start.y) / 10) * 10;
      el.style.left = `${b.x}px`;
      el.style.top = `${b.y}px`;
      moved = true;
      renderWires();
    };
    const up = () => {
      window.removeEventListener('pointermove', move);
      window.removeEventListener('pointerup', up);
      if (moved) changed();
    };
    window.addEventListener('pointermove', move);
    window.addEventListener('pointerup', up);
  }

  function beginResize(e, b, el) {
    e.preventDefault();
    e.stopPropagation();
    const def = app.blockMap.get(b.type);
    const start = toWorld(e.clientX, e.clientY);
    const origin = { w: blockWidth(b), h: blockHeight(b, def) };
    const move = ev => {
      const now = toWorld(ev.clientX, ev.clientY);
      b.width = Math.min(800, Math.max(BLOCK_W, Math.round(origin.w + now.x - start.x)));
      b.height = Math.max(blockHeight({ height: 0 }, def), Math.round(origin.h + now.y - start.y));
      el.style.width = `${blockWidth(b)}px`;
      el.style.height = `${blockHeight(b, def)}px`;
      renderWires();
    };
    const up = () => { window.removeEventListener('pointermove', move); window.removeEventListener('pointerup', up); changed(); };
    window.addEventListener('pointermove', move);
    window.addEventListener('pointerup', up);
  }

  function beginWire(e, b, fromOutput, index) {
    if (e.button !== 0) return;
    e.preventDefault();
    e.stopPropagation();
    const p = program();
    const def = app.blockMap.get(b.type);
    const anchor = portPos(b, !fromOutput, index);
    const pending = document.createElementNS('http://www.w3.org/2000/svg', 'path');
    pending.classList.add('pending');
    svg.append(pending);
    let hot = null;
    const move = ev => {
      const w = toWorld(ev.clientX, ev.clientY);
      pending.setAttribute('d', fromOutput ? wirePath(anchor.x, anchor.y, w.x, w.y) : wirePath(w.x, w.y, anchor.x, anchor.y));
      const target = document.elementFromPoint(ev.clientX, ev.clientY)?.closest?.('.pin');
      hot?.classList.remove('hot');
      hot = null;
      if (target) {
        const key = [...portEls].find(([, v]) => v.pin === target)?.[0];
        if (key && key.split(':')[1] === (fromOutput ? 'in' : 'out')) { hot = target; hot.classList.add('hot'); }
      }
    };
    const up = () => {
      window.removeEventListener('pointermove', move);
      window.removeEventListener('pointerup', up);
      pending.remove();
      if (!hot) return;
      hot.classList.remove('hot');
      const key = [...portEls].find(([, v]) => v.pin === hot)?.[0];
      const [otherId, , otherIndex] = key.split(':');
      const other = p.blocks.find(x => x.id === otherId);
      const otherDef = app.blockMap.get(other.type);
      const wire = fromOutput
        ? { fromBlock: b.id, fromPort: def.outputs[index].name, toBlock: other.id, toPort: otherDef.inputs[Number(otherIndex)].name }
        : { fromBlock: other.id, fromPort: otherDef.outputs[Number(otherIndex)].name, toBlock: b.id, toPort: def.inputs[index].name };
      if (wire.fromBlock === wire.toBlock) return;
      // An input takes one wire: a new wire replaces the old one.
      p.wires = p.wires.filter(w => !(w.toBlock === wire.toBlock && w.toPort === wire.toPort));
      p.wires.push(wire);
      changed();
      renderWires();
    };
    window.addEventListener('pointermove', move);
    window.addEventListener('pointerup', up);
  }

  canvas.addEventListener('pointerdown', e => {
    if (e.target !== canvas && e.target !== world && e.target !== svg) return;
    canvas.focus();
    selectItem(null);
    const start = { x: e.clientX - pan.x, y: e.clientY - pan.y };
    const move = ev => { pan.x = ev.clientX - start.x; pan.y = ev.clientY - start.y; applyTransform(); };
    const up = () => { window.removeEventListener('pointermove', move); window.removeEventListener('pointerup', up); };
    window.addEventListener('pointermove', move);
    window.addEventListener('pointerup', up);
  });

  canvas.addEventListener('keydown', e => {
    if (e.key !== 'Delete' && e.key !== 'Backspace') return;
    if (editing(canvas)) return;
    e.preventDefault();
    deleteSelection();
  });

  function deleteSelection() {
    const p = program();
    if (!p || !view.selection) return;
    if (view.selection.block) {
      const id = view.selection.block;
      p.blocks = p.blocks.filter(b => b.id !== id);
      p.wires = p.wires.filter(w => w.fromBlock !== id && w.toBlock !== id);
    } else if (view.selection.wire !== undefined) {
      p.wires.splice(view.selection.wire, 1);
    }
    view.selection = null;
    changed();
    render();
    renderBottom();
  }

  canvas.addEventListener('dragover', e => {
    if (!program()) return;
    if (e.dataTransfer.types.includes(BLOCK_MIME) || e.dataTransfer.types.includes(TAG_MIME)) { e.preventDefault(); canvas.classList.add('drop'); }
  });
  canvas.addEventListener('dragleave', () => canvas.classList.remove('drop'));
  canvas.addEventListener('drop', e => {
    canvas.classList.remove('drop');
    const p = program();
    if (!p) return;
    const pos = toWorld(e.clientX, e.clientY);
    const type = e.dataTransfer.getData(BLOCK_MIME);
    const tag = e.dataTransfer.getData(TAG_MIME);
    if (!type && !tag) return;
    e.preventDefault();
    addBlock(type || 'TAG_IN', pos.x - 20, pos.y - 15, tag ? { Tag: tag } : {});
  });

  function addBlock(type, x, y, params = {}) {
    const p = program();
    if (!p) { toast('Create a program first (+ New).'); return; }
    const def = app.blockMap.get(type);
    if (!def) return;
    const b = { id: newId(12), type, x: Math.round(x / 10) * 10, y: Math.round(y / 10) * 10, width: 0, height: 0, label: '', params: {} };
    for (const prm of def.parameters) b.params[prm.name] = prm.default ?? '';
    Object.assign(b.params, params);
    p.blocks.push(b);
    changed();
    world.append(renderBlock(b));
    empty.hidden = true;
    selectItem({ block: b.id });
  }

  function addAtCenter(type) {
    const r = canvas.getBoundingClientRect();
    const c = toWorld(r.left + r.width / 2, r.top + r.height / 2);
    addBlock(type, c.x - BLOCK_W / 2, c.y - 40);
  }

  // ---- Bottom panel: Block, Parameters, Instances ----
  function renderBottom() {
    clear(bottomTabs);
    for (const n of ['Block', 'Parameters', 'Instances', 'Problems']) {
      bottomTabs.append(h('button', { type: 'button', class: n === bottomTab ? 'active' : '', onclick: () => { bottomTab = n; renderBottom(); } }, n));
    }
    clear(bottomBody);
    const p = program();
    if (!p) { bottomBody.append(h('p', { class: 'caption' }, 'No program selected.')); return; }
    if (bottomTab === 'Block') renderBlockProps(p);
    else if (bottomTab === 'Parameters') renderParameters(p);
    else if (bottomTab === 'Instances') renderInstances(p);
    else renderProblems();
  }

  function renderBlockProps(p) {
    const b = p.blocks.find(x => x.id === view.selection?.block);
    if (!b) {
      bottomBody.append(h('p', { class: 'caption' }, view.selection?.wire !== undefined
        ? 'Wire selected. Press Delete to remove it.'
        : 'Select a block to edit its settings. Use {Parameter} in any setting to take the value from each instance.'));
      return;
    }
    const def = app.blockMap.get(b.type);
    const grid = h('div', { class: 'settings' });
    grid.append(h('label', null, 'Label'), h('input', {
      type: 'text', value: b.label, placeholder: def?.displayName,
      oninput: e => { b.label = e.target.value.trim(); changed(); refreshBlock(b); },
    }), h('span', { class: 'help' }, `${def?.displayName || b.type}: ${def?.description || ''}`));
    for (const prm of def?.parameters || []) {
      let input;
      const set = v => { b.params[prm.name] = v; changed(); refreshBlock(b); };
      const value = b.params[prm.name] ?? prm.default ?? '';
      if (prm.kind === 'Choice') {
        input = h('select', { onchange: e => set(e.target.value) }, (prm.choices || []).map(c => h('option', { value: c }, c)));
        input.value = value;
      } else if (prm.kind === 'Bool') {
        input = h('select', { onchange: e => set(e.target.value) }, ['true', 'false'].map(c => h('option', { value: c }, c)));
        input.value = String(value).toLowerCase() === 'false' || value === '0' ? 'false' : 'true';
        if (value.startsWith?.('{')) input.append(h('option', { value }, value)), input.value = value;
      } else {
        input = h('input', { type: 'text', spellcheck: 'false', value, oninput: e => set(e.target.value.trim()) });
        if (prm.kind === 'Tag') { input.setAttribute('list', 'tagRefs'); input.placeholder = 'Device/Tag, a client tag, or {Parameter}'; input.title = displayRef(value); }
      }
      grid.append(h('label', { title: prm.help }, prm.name), input, h('span', { class: 'help' }, prm.kind === 'Tag' && value ? displayRef(value) : prm.help));
    }
    bottomBody.append(grid, h('div', { class: 'row' }, h('button', { type: 'button', class: 'danger', onclick: () => deleteSelection() }, 'Delete block')));
  }

  function renderParameters(p) {
    const tbody = h('tbody');
    const rebuild = () => { renderBottom(); };
    for (const prm of p.parameters) {
      const kind = h('select', { onchange: e => { prm.kind = e.target.value; changed(); } }, ['Tag', 'Number', 'Bool', 'Text'].map(k => h('option', { value: k }, k)));
      kind.value = prm.kind;
      const def = h('input', { type: 'text', value: prm.default, oninput: e => { prm.default = e.target.value; changed(); } });
      if (prm.kind === 'Tag') def.setAttribute('list', 'tagRefs');
      tbody.append(h('tr', null,
        h('td', null, h('input', {
          type: 'text', value: prm.name,
          onchange: e => {
            const v = e.target.value.trim();
            if (!v || p.parameters.some(x => x !== prm && x.name.toLowerCase() === v.toLowerCase())) { e.target.value = prm.name; toast('Parameter names must be unique and not empty.', true); return; }
            renameParameter(p, prm, v);
          },
        })),
        h('td', null, kind), h('td', null, def),
        h('td', null, h('input', { type: 'text', value: prm.description, oninput: e => { prm.description = e.target.value; changed(); } })),
        h('td', null, h('button', { type: 'button', class: 'icon danger', title: 'Remove', onclick: () => { p.parameters.splice(p.parameters.indexOf(prm), 1); changed(); rebuild(); } }, '✕'))));
    }
    bottomBody.append(
      h('div', { class: 'row' },
        h('button', { type: 'button', onclick: () => { p.parameters.push({ name: uniqueName('Param', p.parameters.map(x => x.name)), kind: 'Tag', default: '', description: '' }); changed(); rebuild(); } }, '+ Add parameter'),
        h('span', { class: 'caption' }, 'Parameters are filled in by each instance. Use {Name} in block settings.')),
      h('div', { class: 'grid-wrap' }, h('table', { class: 'grid' },
        h('thead', null, h('tr', null, ['Name', 'Kind', 'Default', 'Description', ''].map(c => h('th', null, c)))), tbody)));
  }

  function renameParameter(p, prm, name) {
    const old = prm.name;
    const re = new RegExp(`\\{${old.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}\\}`, 'gi');
    for (const b of p.blocks) for (const k of Object.keys(b.params)) if (typeof b.params[k] === 'string') b.params[k] = b.params[k].replace(re, `{${name}}`);
    for (const i of instancesOf(p)) {
      const key = Object.keys(i.arguments).find(k => k.toLowerCase() === old.toLowerCase());
      if (key !== undefined) { i.arguments[name] = i.arguments[key]; delete i.arguments[key]; }
    }
    prm.name = name;
    changed();
    renderBottom();
    render();
  }

  function renderInstances(p) {
    const tbody = h('tbody');
    for (const inst of instancesOf(p)) {
      const cells = p.parameters.map(prm => {
        const key = Object.keys(inst.arguments).find(k => k.toLowerCase() === prm.name.toLowerCase()) ?? prm.name;
        const input = h('input', { type: 'text', spellcheck: 'false', value: inst.arguments[key] ?? '', placeholder: prm.default || '(required)', oninput: e => { inst.arguments[key] = e.target.value.trim(); changed(); } });
        if (prm.kind === 'Tag') input.setAttribute('list', 'tagRefs');
        return h('td', null, input);
      });
      tbody.append(h('tr', { class: inst.id === view.instanceId ? 'selected' : '' },
        h('td', null, h('input', { type: 'text', value: inst.name, onchange: e => { inst.name = e.target.value.trim() || inst.name; changed({ structure: true }); fillInstances(); } })),
        h('td', { class: 'check' }, h('input', { type: 'checkbox', checked: inst.enabled, onchange: e => { inst.enabled = e.target.checked; changed(); } })),
        cells,
        h('td', null,
          h('button', { type: 'button', title: 'Show this instance\'s live values', onclick: () => { view.instanceId = inst.id; fillInstances(); renderLive(); renderBottom(); } }, 'Show'),
          h('button', { type: 'button', class: 'icon danger', title: 'Remove', onclick: () => { app.doc.logicInstances.splice(app.doc.logicInstances.indexOf(inst), 1); changed({ structure: true }); fillInstances(); renderBottom(); } }, '✕'))));
    }
    bottomBody.append(
      h('div', { class: 'row' },
        h('button', {
          type: 'button',
          onclick: () => {
            const inst = { id: newId(12), name: uniqueName(p.name, app.doc.logicInstances.map(i => i.name)), programId: p.id, enabled: true, arguments: {} };
            app.doc.logicInstances.push(inst);
            changed({ structure: true });
            fillInstances();
            renderBottom();
          },
        }, '+ Add instance'),
        h('span', { class: 'caption' }, 'Each instance runs the program with its own parameter values.')),
      h('div', { class: 'grid-wrap' }, h('table', { class: 'grid' },
        h('thead', null, h('tr', null, h('th', null, 'Name'), h('th', null, 'Enabled'), p.parameters.map(prm => h('th', { title: prm.description }, `${prm.name} (${prm.kind})`)), h('th', null, ''))), tbody)));
  }

  function renderProblems() {
    const s = liveState();
    if (!app.live?.logicRunning) { bottomBody.append(h('p', { class: 'caption' }, 'Problems are shown while the logic runs.')); return; }
    const list = s?.problems || [];
    bottomBody.append(list.length ? h('ul', null, list.map(x => h('li', { class: 'error' }, x))) : h('p', { class: 'caption' }, 'No problems.'));
  }

  // ---- Bottom splitter ----
  splitter.addEventListener('pointerdown', e => {
    e.preventDefault();
    const startY = e.clientY;
    const startH = bottom.getBoundingClientRect().height;
    document.body.classList.add('resizing-row');
    const move = ev => { bottom.style.height = `${Math.max(60, Math.min(window.innerHeight - 200, startH - (ev.clientY - startY)))}px`; };
    const up = () => { document.body.classList.remove('resizing-row'); window.removeEventListener('pointermove', move); window.removeEventListener('pointerup', up); localStorage.setItem('protosim.logic.bottom', bottom.style.height); };
    window.addEventListener('pointermove', move);
    window.addEventListener('pointerup', up);
  });
  if (localStorage.getItem('protosim.logic.bottom')) bottom.style.height = localStorage.getItem('protosim.logic.bottom');

  // ---- Wiring up ----
  let lastProblems = '';
  on('project', () => { fillPrograms(); render(); renderBottom(); });
  on('structure', () => { fillPrograms(); });
  on('refs-rewritten', () => { render(); });
  on('live', () => {
    renderLive();
    if (bottomTab === 'Problems') {
      const key = JSON.stringify(liveState()?.problems || []) + app.live?.logicRunning;
      if (key !== lastProblems) { lastProblems = key; renderBottom(); }
    }
  });
  applyTransform();

  return { element: el, addAtCenter };
}
