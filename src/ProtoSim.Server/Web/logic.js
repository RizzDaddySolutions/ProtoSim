// The logic designer, laid out like the desktop's Views/LogicView.axaml: its own Options / Programs / Panels menu, the
// program toolbar, block and Project tags panels on the left, the canvas, the Instances and Parameters tabs below it
// and the selection editor over the canvas.

import { api } from './api.js';
import {
  h, clear, icon, btn, checkbox, combo, textbox, toast, showError, confirmBox, promptBox, alertBox, dialog, newId, pickFile,
  menuBar, openMenu, drag, n0, floatWindow,
} from './ui.js';
import { app, on, changed, flush, reload, projectTags, displayRef, resolveRef } from './state.js';

const BLOCK_W = 176;
const HEAD_H = 44;
const ROW_H = 22;
// A comment starts as a 220 × 90 note and can be made as small as 120 × 40 (BlockViewModel uses the same sizes).
const COMMENT_W = 220;
const COMMENT_H = 90;
const COMMENT_MIN_W = 120;
const COMMENT_MIN_H = 40;
/** A comment (BlockLibrary.CommentType): a note on the canvas that never runs. */
const isComment = b => String(b?.type ?? '').toUpperCase() === 'COMMENT';
const SVG = 'http://www.w3.org/2000/svg';
const PARAM_KINDS = ['Tag', 'Number', 'Bool', 'Text'];
const store = {
  get: (k, d) => { const v = localStorage.getItem(`protosim.logic.${k}`); return v === null ? d : JSON.parse(v); },
  set: (k, v) => localStorage.setItem(`protosim.logic.${k}`, JSON.stringify(v)),
};

// ---- Parameters and binding (the same rules as ProtoSim.Core LogicBinding) ----

const REF = /\{\{|\}\}|\{([^{}]*)\}/g;
const references = text => [...String(text ?? '').matchAll(REF)].filter(m => m[1] !== undefined).map(m => m[1].trim());
const argOf = (inst, name) => (inst ? Object.entries(inst.arguments || {}).find(([k]) => k.toLowerCase() === name.toLowerCase())?.[1] ?? '' : '');
const parseBool = t => (/^(true|1|yes|on)$/i.test(t.trim()) ? true : /^(false|0|no|off)$/i.test(t.trim()) ? false : null);
const isNumber = t => /^[+-]?(\d+\.?\d*|\.\d+)(e[+-]?\d+)?$/i.test(t.trim());

function substitute(text, lookup, unknown) {
  text = String(text ?? '');
  if (!text.includes('{') && !text.includes('}')) return text;
  return text.replace(REF, (m, name) => {
    if (m === '{{') return '{';
    if (m === '}}') return '}';
    const v = lookup(name.trim());
    if (v != null) return v;
    unknown?.add(name.trim());
    return '';
  });
}

function values(p, inst, problems) {
  const raw = new Map();
  for (const prm of p.parameters) { const a = argOf(inst, prm.name).trim(); raw.set(prm.name.toLowerCase(), a || (prm.default || '').trim()); }
  const done = new Map(), resolving = new Set(), unknown = new Set(), loops = new Set();
  const resolve = name => {
    const key = name.toLowerCase();
    if (!raw.has(key)) return null;
    if (done.has(key)) return done.get(key);
    if (resolving.has(key)) { loops.add(name); return ''; }
    resolving.add(key);
    const v = substitute(raw.get(key), resolve, unknown).trim();
    resolving.delete(key);
    done.set(key, v);
    return v;
  };
  for (const prm of p.parameters) resolve(prm.name);
  if (problems) {
    for (const n of loops) problems.push(`Parameter '${n}' refers to itself`);
    for (const n of unknown) problems.push(n ? `No parameter named '${n}'` : 'A parameter value contains \'{}\'');
  }
  return done;
}
const usedBy = (p, name) => p.blocks.some(b => !isComment(b) && Object.values(b.params || {}).some(v => references(v).some(r => r.toLowerCase() === name.toLowerCase())));
const tagExists = ref => !!resolveRef(ref);

/** Checks an instance: { ok, params: Map(name -> { value, problem, fromDefault }), problems, describe }. */
export function check(p, inst) {
  const problems = [];
  const vals = values(p, inst, problems);
  const params = new Map();
  for (const prm of p.parameters) {
    const v = vals.get(prm.name.toLowerCase()) ?? '';
    let problem = null;
    if (!v) problem = usedBy(p, prm.name) ? 'No value' : null;
    else if (prm.kind === 'Number' && !isNumber(v)) problem = `'${v}' is not a number`;
    else if (prm.kind === 'Bool' && parseBool(v) === null) problem = `'${v}' is not true or false`;
    else if (prm.kind === 'Tag' && !tagExists(v)) problem = `No tag '${v}'`;
    params.set(prm.name, { value: v, problem, fromDefault: !argOf(inst, prm.name).trim() });
  }
  const lookup = name => { const v = vals.get(name.toLowerCase()); if (v == null) return null; const prm = p.parameters.find(x => x.name.toLowerCase() === name.toLowerCase()); return prm?.kind === 'Bool' && parseBool(v) !== null ? (parseBool(v) ? '1' : '0') : v; };
  const unknown = new Set();
  for (const b of p.blocks) {
    const def = app.blockMap.get(b.type);
    if (!def) continue;
    for (const s of def.parameters.filter(x => x.kind === 'Tag')) {
      const ref = substitute(b.params?.[s.name] ?? '', lookup, unknown).trim();
      if (ref && !tagExists(ref)) problems.push(`${b.label || def.displayName}: no tag '${ref}'`);
    }
  }
  for (const n of unknown) problems.push(n ? `No parameter named '${n}'` : 'A setting contains \'{}\'');
  const list = [...new Set(problems)];
  const bad = [...params].filter(([, c]) => c.problem);
  return {
    ok: !list.length && !bad.length, params, problems: list,
    describe: () => [...new Set([...bad.map(([n, c]) => `${n}: ${c.problem}`), ...list.filter(pr => !bad.some(([n]) => pr.includes(`'${n}'`)))])].join('\n'),
  };
}

export function summary(p, inst, c) {
  const total = p.parameters.length;
  if (!total) return 'No parameters';
  const set = p.parameters.filter(prm => argOf(inst, prm.name).trim());
  const shown = set.slice(0, 3).map(prm => `${prm.name} = ${argOf(inst, prm.name).trim()}`).join(' · ');
  const problems = [...c.params.values()].filter(x => x.problem).length;
  const text = !set.length ? 'All defaults' : shown + (set.length > 3 ? ` · +${set.length - 3} more` : '');
  return `${text}   (${set.length} of ${total} set${problems ? `, ${problems} problem${problems === 1 ? '' : 's'}` : ''})`;
}

function formatValue(v, kind) {
  if (kind === 'Bool') return v ? '1' : '0';
  if (Math.abs(v) >= 1e6 || (v !== 0 && Math.abs(v) < 1e-3)) {
    const [m, e] = v.toExponential(3).split('e');
    return `${Number(m)}E${Number(e)}`;
  }
  return String(Math.round(v * 1000) / 1000);
}

/** The project tag picker (TagPickerWindow): a filter box and the list of references. */
export async function pickTag(title, extra = [], current = '') {
  const refs = [...extra.map(x => ({ ref: x, display: x })), ...projectTags().map(t => ({ ref: t.ref, display: t.display }))];
  const filter = textbox('', { placeholder: 'Filter tags' });
  const list = h('div', { class: 'choice-list', style: { height: '360px' } });
  let chosen = null;
  let closeFn = null;
  const build = () => {
    clear(list);
    const f = filter.value.trim().toLowerCase();
    for (const r of refs.filter(x => !f || x.display.toLowerCase().includes(f))) {
      const row = h('div', { class: 'mi' + (r.ref === current ? ' open' : '') }, h('span', null, r.display));
      row.addEventListener('click', () => { chosen = r.ref; for (const x of list.children) x.classList.toggle('open', x === row); });
      row.addEventListener('dblclick', () => closeFn?.(r.ref));
      list.append(row);
    }
  };
  filter.addEventListener('input', build);
  build();
  return dialog(title, [filter, list], [{ label: 'OK', value: () => chosen, primary: true }, { label: 'Cancel', value: null }],
    { onOpen: (_, close) => { closeFn = close; }, cls: 'medium' });
}

// ---- The designer ----

/** Tags are shown by name; client tags are stored by id. */
function storedRef(text) {
  const t = projectTags().find(x => x.display.toLowerCase() === text.toLowerCase());
  return t ? t.ref : text;
}
const instancesOf = p => (app.doc?.logicInstances || []).filter(i => i.programId === p?.id);

/**
 * InstanceValuesWindow: every parameter of one instance, with what it resolves to. Used by the logic designer and
 * by the Equipment page when logic is attached to a node. onChange runs after each edit.
 */
export function instanceValues(p, first, onChange) {
  let inst = first;
  const heading = h('div', { style: { fontSize: '18px', fontWeight: '600' } });
  const sub = h('div', { class: 'caption' });
  const picker = h('select', { class: 'cb', style: { minWidth: '200px', height: '32px' } });
  const prev = btn('', { icon: 'left', title: 'Previous instance' });
  const next = btn('', { icon: 'right', title: 'Next instance' });
  const filter = textbox('', { placeholder: 'Filter parameters', style: { flex: '1', minHeight: '30px' } });
  const onlyProblems = h('label', { class: 'check', style: { marginLeft: '12px' } }, checkbox(false, () => build()), 'Only problems');
  const rows = h('div', { class: 'iv-rows' });
  const blockProblems = h('div', { class: 'error-text', style: { marginBottom: '8px', whiteSpace: 'pre-wrap' } });
  const goto = i => { inst = i; build(); };
  const list = () => instancesOf(p);
  picker.addEventListener('change', () => goto(list().find(i => i.id === picker.value)));
  prev.addEventListener('click', () => { const l = list(); goto(l[(l.indexOf(inst) - 1 + l.length) % l.length]); });
  next.addEventListener('click', () => { const l = list(); goto(l[(l.indexOf(inst) + 1) % l.length]); });
  filter.addEventListener('input', () => build());
  function build() {
    const c = check(p, inst);
    heading.textContent = `${inst.name} · ${p.name}`;
    const set = p.parameters.filter(x => argOf(inst, x.name).trim()).length;
    sub.textContent = `${set} of ${p.parameters.length} values set · ${c.ok ? 'every value and tag binds' : 'some values have problems'}`;
    clear(picker);
    for (const i of list()) picker.append(h('option', { value: i.id }, i.name));
    picker.value = inst.id;
    prev.disabled = next.disabled = list().length < 2;
    clear(rows);
    const f = filter.value.trim().toLowerCase();
    const only = onlyProblems.querySelector('input').checked;
    for (const prm of p.parameters) {
      const pc = c.params.get(prm.name);
      if (f && !`${prm.name} ${prm.description}`.toLowerCase().includes(f)) continue;
      if (only && !pc?.problem) continue;
      const key = Object.keys(inst.arguments || {}).find(k => k.toLowerCase() === prm.name.toLowerCase()) ?? prm.name;
      const value = textbox(prm.kind === 'Tag' ? displayRef(inst.arguments?.[key] || '') : inst.arguments?.[key] || '', { placeholder: prm.default ? (prm.kind === 'Tag' ? displayRef(prm.default) : prm.default) : '(required)', style: { minHeight: '30px' } });
      if (prm.kind === 'Tag') value.setAttribute('list', 'ivTagRefs');
      const apply = v => { inst.arguments ||= {}; if (v) inst.arguments[key] = v; else delete inst.arguments[key]; changed(); onChange?.(); build(); };
      value.addEventListener('change', () => apply(prm.kind === 'Tag' ? storedRef(value.value.trim()) : value.value.trim()));
      const pick = prm.kind === 'Tag' ? btn('', { icon: 'search', title: 'Choose from the project\'s tags', onclick: async () => { const t = await pickTag(`Tag for ${prm.name}`, [], pc?.value); if (t != null) apply(t); } }) : h('span');
      const dot = h('span', { class: 'iv-status' + (pc?.problem ? ' bad' : pc?.value ? ' ok' : ''), title: pc?.problem || (pc?.fromDefault ? 'Uses the default' : 'Set for this instance') });
      rows.append(h('div', { class: 'iv-row' }, dot,
        h('div', { title: prm.description || '' }, h('div', { style: { fontWeight: '600' } }, prm.name), prm.description ? h('div', { class: 'caption' }, prm.description) : null),
        h('span', { class: 'caption' }, prm.kind), value, pick,
        h('div', { style: { marginLeft: '8px', minWidth: '0' } },
          h('div', { class: 'mono', style: { fontSize: '12px', overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }, title: pc?.value || '' }, prm.kind === 'Tag' ? displayRef(pc?.value || '') : pc?.value || ''),
          pc?.problem ? h('div', { class: 'error-text', style: { fontSize: '11.5px' } }, pc.problem) : null)));
    }
    if (!p.parameters.length) rows.append(h('div', { class: 'caption', style: { padding: '8px' } }, 'This program has no parameters. Add them on the Parameters tab.'));
    blockProblems.textContent = c.problems.join('\n');
  }
  build();
  const refList = h('datalist', { id: 'ivTagRefs' }, ...projectTags().map(t => h('option', { value: t.display })));
  return dialog('Instance values', [
    refList,
    h('div', { class: 'row', style: { marginBottom: '10px', flex: 'none' } }, h('div', { style: { flex: '1' } }, heading, sub), prev, picker, next),
    h('div', { class: 'row', style: { marginBottom: '8px', flex: 'none' } }, filter, onlyProblems),
    h('div', { class: 'iv-table' },
      h('div', { class: 'iv-row iv-head' }, h('span'), h('span', { class: 'sectionHeader' }, 'Parameter'), h('span', { class: 'sectionHeader' }, 'Type'), h('span', { class: 'sectionHeader' }, 'Value'), h('span'), h('span', { class: 'sectionHeader', style: { marginLeft: '8px' } }, 'Resolves to')),
      rows),
    blockProblems,
    h('div', { class: 'caption', style: { flex: 'none' } }, 'Changes apply straight away. A value can use other parameters, e.g. TANK{Tank Number}.LEVEL. Leave a value empty to use the default.'),
  ], [{ label: 'Close', value: true, primary: true }], { cls: 'wide', cancelValue: true });
}


export function logicPage({ onUndock, isUndocked } = {}) {
  const view = { programId: store.get('program', null), instanceId: null, selection: null, zoom: 1, editor: false };
  const program = () => app.doc?.logic.find(p => p.id === view.programId) || null;
  const liveInstance = () => instancesOf(program()).find(i => i.id === view.instanceId) || null;
  const running = () => !!app.live?.logicRunning;

  // ---- Menu ----
  const menu = h('nav', { class: 'menubar logic-menu' });
  const hidden = new Set(store.get('hiddenPanels', []));
  let sideVisible = store.get('side', true);
  const categories = () => [...new Set((app.blocks || []).map(b => b.category))];

  // ---- Toolbar ----
  const programBox = h('select', { class: 'cb program', title: 'Program' });
  programBox.addEventListener('change', () => openProgram(programBox.value));
  const renameBtn = btn('', { icon: 'edit', title: 'Rename this program', onclick: () => renameProgram().catch(showError) });
  const addBtn = btn('Program', { icon: 'add', title: 'Add a program', onclick: () => newProgram().catch(showError) });
  const deleteBtn = btn('', { icon: 'delete', title: 'Delete this program', onclick: () => deleteProgram().catch(showError) });
  const commentBtn = btn('Comment', { icon: 'add', title: 'Add a comment to the canvas and type its text', onclick: () => addComment().catch(showError) });
  const runBtn = btn('Run', { icon: 'play', title: 'Run every enabled program. Tags written by Tag out blocks stop simulating while logic runs.' });
  runBtn.querySelector('svg').style.color = '#2EA043';
  const stopBtn = btn('Stop', { icon: 'stop' });
  const scan = textbox('100', { class: 'tb scan', title: 'Fixed scan interval of the logic engine. Every instance of every enabled program runs once per scan, with this time step.' });
  const liveLabel = h('span', { style: { margin: '0 6px 0 0' } }, 'Live');
  const liveBox = h('select', { class: 'cb', title: 'The instance whose live values the canvas shows while running', style: { minWidth: '140px', height: '32px', marginRight: '12px' } });
  liveBox.addEventListener('change', () => { view.instanceId = liveBox.value; renderBlocksText(); renderLive(); });
  const status = h('span', { class: 'logic-status' }, 'Stopped');
  const grip = h('span', { class: 'grip', title: 'Drag to undock the designer into its own window, or drop it on the main window to dock it' }, icon('grip'));
  grip.addEventListener('dblclick', () => onUndock?.());
  const toolbar = h('div', { class: 'logic-toolbar' }, grip, programBox, renameBtn, addBtn, deleteBtn, commentBtn, runBtn, stopBtn,
    h('span', { style: { margin: '0 6px' } }, 'Scan'), scan, h('span', { style: { margin: '0 12px 0 6px' } }, 'ms'), liveLabel, liveBox, status);

  runBtn.addEventListener('click', async () => { try { await flush(); await api.post('/logic/run'); } catch (e) { showError(e); } });
  stopBtn.addEventListener('click', () => api.post('/logic/stop').catch(showError));
  scan.addEventListener('change', async () => {
    const ms = Math.max(1, Math.min(60000, Math.round(Number(scan.value))));
    if (!Number.isFinite(ms)) { scan.value = app.doc.logicScanMs; return; }
    try { await flush(); await api.put('/logic/scan-rate', { scanMs: ms }); app.doc.logicScanMs = ms; scan.value = ms; } catch (e) { showError(e); scan.value = app.doc.logicScanMs; }
  });
  scan.addEventListener('keydown', e => { if (e.key === 'Enter') scan.blur(); });

  // ---- Left column: block panels and Project tags ----
  const paletteStack = h('div', { class: 'palette-stack' });
  const tagFilter = textbox('', { placeholder: 'Filter tags', style: { minHeight: '30px', marginBottom: '4px', flex: 'none' } });
  const tagList = h('div', { class: 'tag-list' });
  tagFilter.addEventListener('input', () => buildTags());
  const tagsDock = h('button', { type: 'button', class: 'btn dockbtn', title: 'Dock or undock Project tags' }, '↕');
  const tagsChevron = h('span', { class: 'chev' }, icon('up'));
  const tagsHead = h('div', { class: 'exp-head', title: 'Drag to undock, move or dock Project tags' }, h('span', { class: 'grip' }, icon('grip')), h('span', null, 'Project tags'), tagsDock, h('span', { class: 't' }), tagsChevron);
  const tagsBody = h('div', { class: 'exp-body' }, tagFilter, h('div', { class: 'caption', style: { margin: '0 0 4px 2px', flex: 'none' } }, 'Drop = Tag in · Ctrl+drop = Tag out'), tagList);
  const tagsExpander = h('div', { class: 'expander tags' }, tagsHead, tagsBody);
  let tagsOpen = store.get('tagsOpen', true);
  const tagsPanel = h('div', { class: 'tags-panel' }, tagsExpander);
  const tagsSplit = h('div', { class: 'tags-split', title: 'Drag to resize Project tags' });
  const side = h('div', { class: 'logic-side' }, paletteStack, tagsSplit, tagsPanel);
  const vsplit = h('div', { class: 'logic-vsplit' });
  let tagsWindow = null;

  tagsHead.addEventListener('click', e => { if (e.target.closest('button')) return; tagsOpen = !tagsOpen; store.set('tagsOpen', tagsOpen); layoutTags(); });
  tagsDock.addEventListener('click', e => { e.stopPropagation(); toggleTagsWindow(); });
  function layoutTags() {
    tagsBody.hidden = !tagsOpen;
    clear(tagsChevron).append(icon(tagsOpen ? 'up' : 'down'));
    tagsPanel.classList.toggle('collapsed', !tagsOpen);
    const show = !hidden.has('Project tags') && !tagsWindow;
    tagsPanel.hidden = !show;
    tagsSplit.hidden = !show || !tagsOpen;
    const h0 = store.get('tagsHeight', null);
    tagsPanel.style.flex = tagsOpen && h0 ? `0 0 ${h0}px` : '';
  }
  function toggleTagsWindow() {
    if (tagsWindow) { tagsWindow.close(); tagsWindow = null; tagsExpander.append(tagsBody); tagsPanel.append(tagsExpander); layoutTags(); return; }
    tagsWindow = floatWindow('Project tags', tagsBody, { key: 'projectTags', width: 300, height: 480, onDock: () => { tagsWindow = null; tagsExpander.append(tagsBody); tagsPanel.append(tagsExpander); layoutTags(); } });
    tagsBody.hidden = false;
    layoutTags();
  }
  tagsSplit.addEventListener('pointerdown', e => {
    e.preventDefault();
    const sy = e.clientY, start = tagsPanel.getBoundingClientRect().height;
    drag(e, ev => { const v = Math.max(80, Math.min(side.clientHeight - 60, start - (ev.clientY - sy))); tagsPanel.style.flex = `0 0 ${v}px`; store.set('tagsHeight', v); });
  });
  vsplit.addEventListener('pointerdown', e => {
    e.preventDefault();
    const sx = e.clientX, start = side.getBoundingClientRect().width;
    drag(e, ev => { const v = Math.max(160, Math.min(600, start + ev.clientX - sx)); side.style.width = `${v}px`; store.set('sideWidth', v); });
  });
  if (store.get('sideWidth', null)) side.style.width = `${store.get('sideWidth')}px`;

  const openCats = new Set();
  function buildPalette() {
    clear(paletteStack);
    for (const c of categories()) {
      if (hidden.has(c)) continue;
      const open = openCats.has(c);
      const body = h('div', { class: 'exp-body', hidden: !open });
      for (const b of app.blocks.filter(x => x.category === c)) {
        const item = h('div', { class: 'palette-item', title: b.description }, b.displayName);
        item.addEventListener('pointerdown', e => startDrop(e, b.displayName, (pos, ev) => addBlock(b.type, pos.x, pos.y)));
        item.addEventListener('dblclick', () => addAtCenter(b.type).catch(showError));
        body.append(item);
      }
      const head = h('div', { class: 'exp-head' }, h('span', { class: 't' }, c), h('span', { class: 'chev' }, icon(open ? 'up' : 'down')));
      head.addEventListener('click', () => { if (openCats.has(c)) openCats.delete(c); else openCats.add(c); buildPalette(); });
      paletteStack.append(h('div', { class: 'expander' }, head, body));
    }
  }
  function buildTags() {
    clear(tagList);
    const f = tagFilter.value.trim().toLowerCase();
    for (const t of projectTags().filter(x => !f || x.display.toLowerCase().includes(f))) {
      const item = h('div', { class: 'palette-item', title: 'Drag onto the canvas: a Tag in block. Hold Ctrl while dropping for a Tag out block.' }, t.display);
      item.addEventListener('pointerdown', e => startDrop(e, t.display, (pos, ev, target) => {
        const blockEl = target?.closest?.('.block');
        const b = blockEl && program()?.blocks.find(x => x.id === blockEl.dataset.id);
        if (b && 'Tag' in (b.params || {})) { b.params.Tag = t.ref; changed(); renderBlocksText(); renderEditor(); return; }
        addBlock(ev.ctrlKey ? 'TAG_OUT' : 'TAG_IN', pos.x, pos.y, { Tag: t.ref });
      }));
      tagList.append(item);
    }
  }

  /** Drags a palette item: a ghost follows the pointer and the drop adds a block where it lands on the canvas. */
  function startDrop(e, label, drop) {
    if (e.button !== 0) return;
    e.preventDefault();
    let ghost = null;
    const sx = e.clientX, sy = e.clientY;
    drag(e, ev => {
      if (!ghost && Math.hypot(ev.clientX - sx, ev.clientY - sy) < 4) return;
      if (!ghost) { ghost = h('div', { class: 'drag-ghost' }, label); document.body.append(ghost); }
      ghost.style.left = `${ev.clientX + 12}px`;
      ghost.style.top = `${ev.clientY + 8}px`;
    }, ev => {
      if (!ghost) return;
      ghost.remove();
      // Anywhere over the canvas counts, also over the selection editor or a hint, like the desktop's IsOverCanvas.
      const r = canvas.getBoundingClientRect();
      if (ev.clientX < r.left || ev.clientX >= r.right || ev.clientY < r.top || ev.clientY >= r.bottom) return;
      const target = document.elementFromPoint(ev.clientX, ev.clientY);
      const ctrl = ev.ctrlKey;
      ensureProgram().then(ok => {
        if (!ok) return;
        const pos = toWorld(ev.clientX, ev.clientY);
        drop({ x: pos.x - 20, y: pos.y - 15 }, { ctrlKey: ctrl }, target);
      }).catch(showError);
    });
  }

  // ---- Canvas ----
  const svg = document.createElementNS(SVG, 'svg');
  const surface = h('div', { class: 'surface', tabindex: '0' }, svg);
  const zoomHost = h('div', { class: 'zoomhost' }, surface);
  const canvas = h('div', { class: 'canvas' }, zoomHost);
  const emptyHint = h('div', { class: 'empty-hint' }, h('div', null, 'Drag blocks or project tags from the panels onto the canvas, then drag from an output (right side) to an input (left side) to wire them. Tags from any device can be combined in one program.'));
  const zoomHint = h('div', { class: 'zoom-hint caption' }, 'Ctrl + wheel to zoom · Delete removes the selection');
  const editor = h('div', { class: 'selection-editor', hidden: true });
  const canvasWrap = h('div', { style: { position: 'relative', flex: '1', minHeight: '60px', display: 'flex' } }, canvas, emptyHint, zoomHint, editor);

  const applyZoom = () => {
    surface.style.transform = `scale(${view.zoom})`;
    zoomHost.style.width = `${4000 * view.zoom}px`;
    zoomHost.style.height = `${3000 * view.zoom}px`;
  };
  const toWorld = (cx, cy) => { const r = surface.getBoundingClientRect(); return { x: (cx - r.left) / view.zoom, y: (cy - r.top) / view.zoom }; };
  canvas.addEventListener('wheel', e => {
    if (!e.ctrlKey) return;
    e.preventDefault();
    const before = toWorld(e.clientX, e.clientY);
    view.zoom = Math.min(2.5, Math.max(0.35, view.zoom * (e.deltaY < 0 ? 1.1 : 1 / 1.1)));
    applyZoom();
    const r = canvas.getBoundingClientRect();
    canvas.scrollLeft = before.x * view.zoom - (e.clientX - r.left);
    canvas.scrollTop = before.y * view.zoom - (e.clientY - r.top);
  }, { passive: false });
  applyZoom();

  const blockEls = new Map();
  const portEls = new Map(); // `${blockId}:in|out:${i}` -> { pin, v, port, b }
  const minHeight = (b, def) => (isComment(b) ? COMMENT_MIN_H : HEAD_H + Math.max(1, Math.max(def?.inputs.length || 0, def?.outputs.length || 0)) * ROW_H + 8);
  const minWidth = b => (isComment(b) ? COMMENT_MIN_W : BLOCK_W);
  const blockHeight = (b, def) => { const min = minHeight(b, def); return b.height > 0 ? Math.max(min, b.height) : isComment(b) ? COMMENT_H : min; };
  const blockWidth = b => (b.width > 0 ? Math.max(minWidth(b), b.width) : isComment(b) ? COMMENT_W : BLOCK_W);
  const portPos = (b, input, i) => ({ x: b.x + (input ? 0 : blockWidth(b)), y: b.y + HEAD_H + i * ROW_H + ROW_H / 2 });
  const curve = (a, b) => { const dx = Math.max(40, Math.abs(b.x - a.x) / 2); return `M${a.x},${a.y} C${a.x + dx},${a.y} ${b.x - dx},${b.y} ${b.x},${b.y}`; };
  const title = b => (b.label?.trim() ? b.label : app.blockMap.get(b.type)?.displayName || b.type);

  function render() {
    for (const e of blockEls.values()) e.remove();
    blockEls.clear();
    portEls.clear();
    const p = program();
    emptyHint.hidden = !!p?.blocks.length;
    if (p) for (const b of p.blocks) surface.append(renderBlock(b));
    renderWires();
    renderLive();
  }

  function renderBlock(b) {
    if (isComment(b)) return renderComment(b);
    const def = app.blockMap.get(b.type);
    const t = h('div', { class: 't' }), s = h('div', { class: 's' });
    const head = h('div', { class: 'bhead' }, t, s);
    const ins = h('div', { class: 'ports in' }), outs = h('div', { class: 'ports out' });
    const el = h('div', { class: 'block', dataset: { id: b.id } }, head, ins, outs);
    const portRow = (port, i, input) => {
      const pin = h('span', { class: 'pin' });
      const v = h('span', { class: 'pv' });
      const name = h('span', { class: 'pn' }, port.name);
      const row = h('div', { class: 'port', title: `${port.name} (${port.kind === 'Bool' ? 'Bool' : 'Number'})${port.fallbackParam ? ` · uses the ${port.fallbackParam} parameter when not wired` : ''}` },
        pin, ...(input ? [name, v] : [v, name]));
      pin.addEventListener('pointerdown', e => beginWire(e, b, !input, i));
      v.addEventListener('dblclick', e => { if (b.type === 'TAG_IN' || (b.type === 'TAG_OUT' && i === 0 && input)) { e.stopPropagation(); editTagValue(b); } });
      portEls.set(`${b.id}:${input ? 'in' : 'out'}:${i}`, { pin, v, port, b });
      return row;
    };
    (def?.inputs || []).forEach((port, i) => ins.append(portRow(port, i, true)));
    (def?.outputs || []).forEach((port, i) => outs.append(portRow(port, i, false)));
    head.addEventListener('pointerdown', e => beginMove(e, b, el));
    el.addEventListener('pointerdown', e => { if (e.button === 0 && !e.target.closest('.pin')) { select({ block: b.id }); surface.focus({ preventScroll: true }); } });
    el.addEventListener('dblclick', e => { if (e.target.closest('.pv')) return; select({ block: b.id }); showEditor(true); });
    return finishBlock(b, el, t, s);
  }
  /** A comment: a sticky note dragged by its whole body, like the desktop's Border.comment. */
  function renderComment(b) {
    const t = h('div', { class: 't' }), s = h('div', { class: 'ctext' });
    const el = h('div', { class: 'block comment', dataset: { id: b.id } }, t, s);
    el.addEventListener('pointerdown', e => { if (!e.target.closest('.rz')) beginMove(e, b, el); });
    el.addEventListener('dblclick', () => { select({ block: b.id }); showEditor(true); });
    return finishBlock(b, el, t, s);
  }
  function finishBlock(b, el, t, s) {
    for (const dir of ['l', 'r', 't', 'b', 'tl', 'tr', 'bl', 'br']) {
      const handle = h('div', { class: `rz ${dir}` });
      handle.addEventListener('pointerdown', e => beginResize(e, b, el, dir));
      el.append(handle);
    }
    el.addEventListener('contextmenu', e => {
      e.preventDefault();
      select({ block: b.id });
      openMenu({ x: e.clientX, y: e.clientY }, [{ label: 'Edit properties', action: () => showEditor(true) }, { label: 'Delete', action: () => deleteSelection() }]);
    });
    el._t = t;
    el._s = s;
    blockEls.set(b.id, el);
    placeBlock(b, el);
    blockText(b, el);
    return el;
  }

  function placeBlock(b, el = blockEls.get(b.id)) {
    const def = app.blockMap.get(b.type);
    Object.assign(el.style, { left: `${b.x}px`, top: `${b.y}px`, width: `${blockWidth(b)}px`, height: `${blockHeight(b, def)}px` });
  }

  function subtitle(b) {
    const def = app.blockMap.get(b.type);
    const p = program();
    const vals = values(p, liveInstance());
    const show = v => (running() ? substitute(v, n => vals.get(n.toLowerCase()) ?? null) : v);
    if (b.params && 'Tag' in b.params) return b.params.Tag?.trim() ? displayRef(show(b.params.Tag)) : '(choose a tag)';
    return (def?.parameters || []).filter(x => x.kind === 'Number' || x.kind === 'Choice').slice(0, 3)
      .map(x => `${x.name} ${show(b.params?.[x.name] ?? x.default)}`).join(' · ');
  }
  function resolvedTag(b) {
    const vals = values(program(), liveInstance());
    return substitute(b.params?.Tag ?? '', n => vals.get(n.toLowerCase()) ?? null).trim();
  }
  function hoverTip(b, error) {
    if (isComment(b)) return 'Double-click to edit the comment';
    const def = app.blockMap.get(b.type);
    if (!b.params?.Tag?.trim()) return error || def?.description || '';
    const r = resolveRef(resolvedTag(b));
    const lines = [displayRef(resolvedTag(b)), r ? `Value: ${r.value ?? '?'}${r.writable ? ' · double-click the value to change it' : ''}` : 'This tag is not in the project.'];
    if (error) lines.push(error);
    return lines.join('\n');
  }
  function blockText(b, el = blockEls.get(b.id)) {
    if (!el) return;
    if (isComment(b)) {
      const label = b.label?.trim() || '', text = b.params?.Text || '';
      el._t.hidden = !label;
      if (el._t.textContent !== label) el._t.textContent = label;
      const shown = text || 'Double-click to write a comment';
      if (el._s.textContent !== shown) el._s.textContent = shown;
      el._s.classList.toggle('empty', !text);
      return;
    }
    const t = title(b), s = subtitle(b);
    if (el._t.textContent !== t) el._t.textContent = t;
    if (el._s.textContent !== s) el._s.textContent = s;
  }
  const renderBlocksText = () => { for (const b of program()?.blocks || []) blockText(b); };

  async function editTagValue(b) {
    const ref = resolvedTag(b);
    const r = resolveRef(ref);
    if (!r) { await alertBox('Cannot change tag value', `The tag '${ref}' is not in the project.`); return; }
    if (!r.writable) { await alertBox('Cannot change tag value', `${r.display} can't be written.`); return; }
    let value = r.value ?? '';
    for (;;) {
      const entered = await promptBox('Change tag value', hoverTip(b), value);
      if (entered == null) return;
      value = entered;
      try { await flush(); await r.write(entered); return; } catch (e) { await alertBox('Cannot change tag value', e.message); }
    }
  }

  function wireEnds(p, w) {
    const from = p.blocks.find(b => b.id === w.fromBlock), to = p.blocks.find(b => b.id === w.toBlock);
    const fd = from && app.blockMap.get(from.type), td = to && app.blockMap.get(to.type);
    const oi = fd?.outputs.findIndex(o => o.name === w.fromPort) ?? -1;
    const ii = td?.inputs.findIndex(o => o.name === w.toPort) ?? -1;
    return oi < 0 || ii < 0 ? null : { from, to, oi, ii };
  }
  function renderWires() {
    clear(svg);
    const p = program();
    if (!p) return;
    p.wires.forEach((w, index) => {
      const e = wireEnds(p, w);
      if (!e) return;
      const d = curve(portPos(e.from, false, e.oi), portPos(e.to, true, e.ii));
      const hit = document.createElementNS(SVG, 'path');
      hit.setAttribute('d', d);
      hit.setAttribute('class', 'hit');
      const tip = document.createElementNS(SVG, 'title');
      tip.textContent = `${title(e.from)}.${w.fromPort} → ${title(e.to)}.${w.toPort}`;
      hit.append(tip);
      hit.addEventListener('pointerdown', ev => { ev.stopPropagation(); select({ wire: index }); surface.focus({ preventScroll: true }); });
      const path = document.createElementNS(SVG, 'path');
      path.setAttribute('d', d);
      path.setAttribute('class', 'wire' + (view.selection?.wire === index ? ' selected' : ''));
      path.dataset.from = `${e.from.id}:out:${e.oi}`;
      path.dataset.index = index;
      svg.append(hit, path);
    });
    liveWires();
  }

  function select(sel) {
    view.selection = sel;
    for (const [id, el] of blockEls) el.classList.toggle('selected', sel?.block === id);
    for (const path of svg.querySelectorAll('path.wire')) path.classList.toggle('selected', sel?.wire === Number(path.dataset.index));
    renderEditor();
  }

  // ---- Live values ----
  const snapshot = id => (running() && id ? app.live?.logic?.[id] : null);
  function renderLive() {
    const p = program();
    const s = snapshot(view.instanceId);
    for (const { pin, v, port, b } of portEls.values()) {
      const bs = s?.blocks?.[b.id];
      const inputs = app.blockMap.get(b.type)?.inputs || [];
      const isIn = inputs.includes(port);
      const i = (isIn ? inputs : app.blockMap.get(b.type)?.outputs || []).indexOf(port);
      const value = bs ? (isIn ? bs.inputs : bs.outputs)?.[i] : undefined;
      const text = value === undefined || value === null ? '' : formatValue(value, port.kind);
      if (v.textContent !== text) v.textContent = text;
      pin.classList.toggle('on', port.kind === 'Bool' && !!value);
    }
    if (p) {
      for (const b of p.blocks) {
        const el = blockEls.get(b.id);
        if (!el) continue;
        const err = s?.blocks?.[b.id]?.error || null;
        el.classList.toggle('hasError', !!err);
        const tip = hoverTip(b, err);
        if (el.title !== tip) el.title = tip;
        blockText(b, el);
      }
    }
    liveWires();
    toolbarState();
  }
  function liveWires() {
    for (const path of svg.querySelectorAll('path.wire')) {
      const pe = portEls.get(path.dataset.from);
      path.classList.toggle('active', !!pe?.pin.classList.contains('on'));
    }
  }

  function toolbarState() {
    const p = program();
    const r = running();
    runBtn.disabled = r;
    stopBtn.disabled = !r;
    renameBtn.disabled = deleteBtn.disabled = !p;
    if (document.activeElement !== scan) scan.value = app.doc?.logicScanMs ?? 100;
    const hasInst = instancesOf(p).length > 0;
    liveLabel.hidden = liveBox.hidden = !hasInst;
    status.classList.toggle('running', r);
    if (!r) { status.textContent = 'Stopped'; return; }
    const progs = (app.doc?.logic || []).filter(x => x.enabled !== false);
    const insts = (app.doc?.logicInstances || []).filter(i => i.enabled !== false && progs.some(x => x.id === i.programId));
    const snaps = insts.map(i => app.live?.logic?.[i.id]).filter(Boolean);
    const errors = snaps.reduce((n, sn) => n + Object.values(sn.blocks || {}).filter(b => b.error).length + (sn.problems?.length || 0), 0);
    const st = app.live?.logicStats || {};
    status.textContent = `Running · ${insts.length} instance${insts.length === 1 ? '' : 's'} every ${app.doc.logicScanMs} ms · ${n0(st.cycles)} scans · ${(st.lastCycleMs || 0).toFixed(2)} ms/scan`
      + (st.overruns ? ` · ${n0(st.overruns)} overrun${st.overruns === 1 ? '' : 's'}` : '')
      + (errors ? ` · ${errors} problem${errors === 1 ? '' : 's'}` : '');
  }

  // ---- Canvas interactions ----
  function beginMove(e, b, el) {
    if (e.button !== 0) return;
    e.preventDefault();
    e.stopPropagation();
    select({ block: b.id });
    surface.focus({ preventScroll: true });
    const start = toWorld(e.clientX, e.clientY), origin = { x: b.x, y: b.y };
    let moved = false;
    drag(e, ev => {
      const now = toWorld(ev.clientX, ev.clientY);
      b.x = Math.max(0, Math.round(origin.x + now.x - start.x));
      b.y = Math.max(0, Math.round(origin.y + now.y - start.y));
      placeBlock(b, el);
      moved = true;
      renderWires();
    }, () => { if (moved) changed(); });
  }

  function beginResize(e, b, el, dir) {
    if (e.button !== 0) return;
    e.preventDefault();
    e.stopPropagation();
    const def = app.blockMap.get(b.type);
    const minH = minHeight(b, def), minW = minWidth(b);
    const start = toWorld(e.clientX, e.clientY);
    const o = { x: b.x, y: b.y, w: blockWidth(b), h: blockHeight(b, def) };
    drag(e, ev => {
      const now = toWorld(ev.clientX, ev.clientY);
      const dx = now.x - start.x, dy = now.y - start.y;
      let { x, y, w, h: hh } = o;
      if (dir.includes('r')) w = o.w + dx;
      if (dir.includes('l')) { w = o.w - dx; x = o.x + dx; }
      if (dir.includes('b')) hh = o.h + dy;
      if (dir.includes('t')) { hh = o.h - dy; y = o.y + dy; }
      const cw = Math.min(800, Math.max(minW, w)), ch = Math.max(minH, hh);
      if (dir.includes('l')) x = o.x + o.w - cw;
      if (dir.includes('t')) y = o.y + o.h - ch;
      Object.assign(b, { x: Math.round(x), y: Math.round(y), width: Math.round(cw), height: Math.round(ch) });
      placeBlock(b, el);
      renderWires();
    }, () => changed());
  }

  function beginWire(e, b, fromOutput, index) {
    if (e.button !== 0) return;
    e.preventDefault();
    e.stopPropagation();
    const p = program();
    const def = app.blockMap.get(b.type);
    const anchor = portPos(b, !fromOutput, index);
    const temp = document.createElementNS(SVG, 'path');
    temp.setAttribute('class', 'temp');
    svg.append(temp);
    let hot = null;
    const keyOf = pin => [...portEls].find(([, v]) => v.pin === pin)?.[0];
    drag(e, ev => {
      const w = toWorld(ev.clientX, ev.clientY);
      temp.setAttribute('d', fromOutput ? curve(anchor, w) : curve(w, anchor));
      const target = document.elementFromPoint(ev.clientX, ev.clientY)?.closest?.('.pin');
      hot?.classList.remove('hot');
      hot = null;
      const key = target && keyOf(target);
      if (key && key.split(':')[1] === (fromOutput ? 'in' : 'out') && !key.startsWith(b.id + ':')) { hot = target; hot.classList.add('hot'); }
    }, () => {
      temp.remove();
      if (!hot) return;
      hot.classList.remove('hot');
      const [otherId, , oi] = keyOf(hot).split(':');
      const other = p.blocks.find(x => x.id === otherId);
      const od = app.blockMap.get(other.type);
      const wire = fromOutput
        ? { fromBlock: b.id, fromPort: def.outputs[index].name, toBlock: other.id, toPort: od.inputs[Number(oi)].name }
        : { fromBlock: other.id, fromPort: od.outputs[Number(oi)].name, toBlock: b.id, toPort: def.inputs[index].name };
      p.wires = p.wires.filter(w => !(w.toBlock === wire.toBlock && w.toPort === wire.toPort));
      p.wires.push(wire);
      changed();
      view.selection = null;
      renderWires();
      renderEditor();
    });
  }

  surface.addEventListener('pointerdown', e => {
    if (e.target !== surface && e.target !== svg) return;
    surface.focus({ preventScroll: true });
    select(null);
  });
  surface.addEventListener('keydown', e => {
    if ((e.key === 'Delete' || e.key === 'Backspace') && !e.target.closest('input,textarea,select')) { e.preventDefault(); deleteSelection(); }
  });

  function deleteSelection() {
    const p = program();
    if (!p || !view.selection) return;
    if (view.selection.block) {
      const id = view.selection.block;
      p.blocks = p.blocks.filter(b => b.id !== id);
      p.wires = p.wires.filter(w => w.fromBlock !== id && w.toBlock !== id);
    } else if (view.selection.wire !== undefined) p.wires.splice(view.selection.wire, 1);
    view.selection = null;
    changed();
    render();
    renderEditor();
  }

  function addBlock(type, x, y, params = {}) {
    const p = program();
    const def = app.blockMap.get(type);
    if (!p || !def) return;
    const b = { id: newId(12), type, x: Math.max(0, Math.round(x)), y: Math.max(0, Math.round(y)), width: 0, height: 0, label: '', params: {} };
    for (const prm of def.parameters) b.params[prm.name] = prm.default ?? '';
    Object.assign(b.params, params);
    p.blocks.push(b);
    changed();
    surface.append(renderBlock(b));
    emptyHint.hidden = true;
    renderLive();
    select({ block: b.id });
  }
  /** The selected program; with none, asks for a name and adds one (the desktop's EnsureProgram). False when cancelled. */
  async function ensureProgram() {
    if (!program()) await newProgram();
    return !!program();
  }
  /** Adds a block in the middle of the visible canvas (double-click in a panel, or the Comment button). */
  async function addAtCenter(type) {
    if (!await ensureProgram()) return false;
    const r = canvas.getBoundingClientRect();
    const c = toWorld(r.left + r.width / 2, r.top + r.height / 2);
    addBlock(type, c.x - (type === 'COMMENT' ? COMMENT_W : BLOCK_W) / 2, c.y - 40);
    return true;
  }
  /** Adds a comment and opens the selection editor with the cursor in its text, ready to type. */
  async function addComment() {
    if (!await addAtCenter('COMMENT')) return;
    showEditor(true);
    editor.querySelector('textarea.comment-text')?.focus();
  }

  // ---- Selection editor ----
  function showEditor(on) {
    view.editor = on;
    editor.hidden = !on;
    renderEditor();
  }
  function field(label, input) { return h('div', { class: 'field' }, label ? h('div', null, label) : null, input); }
  function renderEditor() {
    if (!view.editor) return;
    const p = program();
    clear(editor);
    const close = btn('', { icon: 'close', cls: 'close', title: 'Close', onclick: () => showEditor(false) });
    const body = h('div', { class: 'body' });
    editor.append(close, body);
    if (p) {
      const name = textbox(p.name, { title: 'Program name' });
      name.addEventListener('change', () => {
        const v = name.value.trim();
        if (!v || app.doc.logic.some(x => x !== p && x.name.toLowerCase() === v.toLowerCase())) { name.value = p.name; return; }
        p.name = v; changed({ structure: true }); fillPrograms();
      });
      const desc = h('textarea', { class: 'tb', placeholder: 'Description', style: { marginTop: '6px', minHeight: '30px', fontFamily: 'inherit', whiteSpace: 'pre-wrap' } });
      desc.value = p.description || '';
      desc.addEventListener('change', () => { p.description = desc.value; changed(); });
      const problems = snapshot(view.instanceId)?.problems || [];
      body.append(h('div', { style: { marginBottom: '14px' } },
        h('div', { class: 'sectionHeader', style: { marginBottom: '6px' } }, 'PROGRAM'), name,
        h('label', { class: 'check', style: { marginTop: '6px' } }, checkbox(p.enabled !== false, v => { p.enabled = v; changed(); }), 'Enabled (all instances)'),
        desc,
        problems.length ? h('div', { class: 'error-text', style: { marginTop: '6px' } }, [...new Set(problems)].join('; ')) : null));
    }
    const b = p?.blocks.find(x => x.id === view.selection?.block);
    const w = view.selection?.wire !== undefined ? p?.wires[view.selection.wire] : null;
    if (b) {
      const def = app.blockMap.get(b.type);
      const label = textbox(b.label || '', { title: 'Optional name shown on the block' });
      label.addEventListener('change', () => { b.label = label.value.trim(); changed(); blockText(b); });
      const box = h('div', null,
        h('div', { class: 'sectionHeader', style: { marginBottom: '6px' } }, 'BLOCK'),
        h('div', { style: { fontWeight: '600', fontSize: '15px' } }, def?.displayName || b.type),
        h('div', { class: 'caption', style: { margin: '2px 0 10px' } }, def?.description || ''),
        field('Label', label));
      for (const prm of def?.parameters || []) {
        const value = b.params?.[prm.name] ?? prm.default ?? '';
        const set = v => { b.params[prm.name] = v; changed(); blockText(b); renderLive(); };
        let input;
        if (prm.kind === 'Bool') input = h('label', { class: 'check' }, checkbox(parseBool(String(value)) === true, v => set(v ? 'true' : 'false')), prm.name);
        else if (prm.kind === 'Choice') input = combo(prm.choices || [], value, set, { style: { width: '100%' } });
        else if (prm.kind === 'Tag') {
          const tb = textbox(displayRef(value), { list: 'logicTagRefs', placeholder: 'Device/Tag, a client tag, or {Parameter}' });
          tb.addEventListener('change', () => set(storedRef(tb.value.trim())));
          const pick = btn('', { icon: 'search', title: 'Choose a project tag or one of the program\'s Tag parameters' });
          pick.addEventListener('click', async () => {
            const chosen = await pickTag(`Tag for ${prm.name}`, p.parameters.filter(x => x.kind === 'Tag').map(x => `{${x.name}}`), value);
            if (chosen != null) { set(chosen); renderEditor(); }
          });
          input = h('div', { class: 'tagpick' }, tb, pick);
        } else if (isComment(b) && prm.kind === 'Text') {
          // A comment's text takes several lines, like the desktop's IsMultiline box.
          input = h('textarea', { class: 'tb comment-text', style: { minHeight: '90px', maxHeight: '260px', fontFamily: 'inherit', whiteSpace: 'pre-wrap', resize: 'vertical' } });
          input.value = value;
          input.addEventListener('change', () => set(input.value.trim().replace(/\r\n?/g, '\n')));
        } else {
          input = textbox(value);
          input.addEventListener('change', () => set(input.value.trim()));
        }
        box.append(h('div', { class: 'field' }, prm.kind === 'Bool' ? null : h('div', null, prm.name), input,
          prm.help ? h('div', { class: 'caption' }, prm.help) : null));
      }
      const err = snapshot(view.instanceId)?.blocks?.[b.id]?.error;
      if (err) box.append(h('div', { class: 'error-text', style: { marginTop: '4px' } }, err));
      const del = h('button', { type: 'button', class: 'btn', style: { marginTop: '10px', padding: '6px 12px', alignSelf: 'flex-start' }, onclick: () => deleteSelection() }, 'Delete block');
      box.append(del);
      body.append(box);
    } else if (w) {
      const e = wireEnds(p, w);
      body.append(h('div', null, h('div', { class: 'sectionHeader', style: { marginBottom: '6px' } }, 'WIRE'),
        h('div', null, e ? `${title(e.from)}.${w.fromPort} → ${title(e.to)}.${w.toPort}` : ''),
        h('button', { type: 'button', class: 'btn', style: { marginTop: '10px', padding: '6px 12px' }, onclick: () => deleteSelection() }, 'Delete wire')));
    } else {
      body.append(h('div', null, h('div', { class: 'sectionHeader', style: { marginBottom: '6px' } }, 'HOW IT WORKS'),
        h('div', { class: 'caption', style: { fontSize: '12px' } }, 'Programs are templates. Give a program parameters (Parameters tab) and use them in block settings as {Name}, e.g. a Tag in block reading {Level}, or {Unit}/Level. Each instance (Instances tab) runs the program with its own values and its own timers, counters and latches, so 20 identical pumps are one program and 20 instance rows. The engine runs every instance once per scan at the fixed scan rate: blocks are evaluated in wiring order, left to right through the data flow. Bool signals are 0/1 and wires carrying true turn green while running. Tag in reads any device\'s tag; Tag out writes one (its own simulation pauses while logic runs). Loops are allowed: a block fed by its own output sees the previous scan\'s value, so tanks, thermal models and control loops can be built from Integrator, Lag, PID and Hysteresis blocks. Edits apply immediately while running; timers and counters keep their state.')));
    }
  }
  const refList = h('datalist', { id: 'logicTagRefs' });
  const fillRefs = () => { clear(refList); for (const t of projectTags()) refList.append(h('option', { value: t.display })); };

  // ---- Bottom: Instances and Parameters ----
  const tabInstances = h('button', { type: 'button', class: 'tab' }, 'Instances');
  const tabParameters = h('button', { type: 'button', class: 'tab' }, 'Parameters');
  const bottomBody = h('div', { class: 'tab-body' });
  const bottom = h('div', { class: 'logic-bottom' }, h('div', { class: 'tabs' }, tabInstances, tabParameters), bottomBody);
  let bottomTab = 'Instances';
  tabInstances.addEventListener('click', () => { bottomTab = 'Instances'; renderBottom(); });
  tabParameters.addEventListener('click', () => { bottomTab = 'Parameters'; renderBottom(); });
  const hsplit = h('div', { class: 'logic-hsplit' });
  hsplit.addEventListener('pointerdown', e => {
    e.preventDefault();
    const sy = e.clientY, start = bottom.getBoundingClientRect().height;
    drag(e, ev => { const v = Math.max(80, Math.min(innerHeight - 200, start - (ev.clientY - sy))); bottom.style.height = `${v}px`; store.set('bottom', v); });
  });
  if (store.get('bottom', null)) bottom.style.height = `${store.get('bottom')}px`;

  const lbBtn = (label, ic, title, onclick) => btn(label, { icon: ic, title, onclick });
  let instanceRows = [];
  function renderBottom() {
    tabInstances.classList.toggle('active', bottomTab === 'Instances');
    tabParameters.classList.toggle('active', bottomTab === 'Parameters');
    clear(bottomBody);
    instanceRows = [];
    const p = program();
    bottom.classList.toggle('disabled', !p);
    if (bottomTab === 'Instances') renderInstances(p); else renderParameters(p);
  }

  function renderInstances(p) {
    bottomBody.append(h('div', { class: 'lb-toolbar' },
      lbBtn('Instance', 'add', 'Add an instance of this program', () => addInstance()),
      lbBtn('Import CSV/JSON', 'import', 'Import programs or instances from CSV or JSON', () => importLogic().catch(showError)),
      lbBtn('Export CSV', 'export', 'Export this program\'s instances as CSV', () => exportLogic('program-csv')),
      lbBtn('Export JSON', 'export', 'Export this program and its instances as JSON', () => exportLogic('program-json')),
      h('span', { class: 'caption', style: { marginLeft: '6px' } }, 'Each instance runs the program with its own values and its own state. Green: every value and tag binds. Red: hover for what doesn\'t.')));
    if (!p) return;
    const list = instancesOf(p);
    if (!list.length) bottomBody.append(h('div', { class: 'error-text', style: { margin: '0 0 6px 2px' } }, 'This program has no instances, so it doesn\'t run. Add one, or import a CSV/JSON file.'));
    const grid = h('div', { class: 'inst-grid' },
      h('span', { class: 'caption' }, 'Run'), h('span'), h('span', { class: 'caption' }, 'Instance'),
      h('span', { class: 'caption' }, 'Values (double-click a row or press Values… to edit them all)'), h('span'));
    for (const inst of list) {
      const dot = h('span', { class: 'bind-status' });
      const name = textbox(inst.name);
      name.addEventListener('change', () => { inst.name = name.value.trim() || 'Instance'; name.value = inst.name; changed({ structure: true }); fillInstances(); });
      const sum = h('span', { class: 'summary' });
      const row = [checkbox(inst.enabled !== false, v => { inst.enabled = v; changed(); }, { title: 'Run this instance' }), dot, name, sum,
        h('span', { class: 'row', style: { gap: '6px' } },
          h('button', { type: 'button', class: 'btn', style: { padding: '5px 10px' }, title: 'Edit this instance\'s parameter values', onclick: () => editValues(p, inst) }, 'Values…'),
          h('button', { type: 'button', class: 'btn icon-only', style: { padding: '6px 8px' }, title: 'Delete this instance', onclick: () => removeInstance(inst) }, icon('delete')))];
      for (const c of row) c.addEventListener?.('dblclick', e => { if (!e.target.closest('input,button')) editValues(p, inst); });
      grid.append(...row);
      instanceRows.push({ inst, dot, sum });
    }
    bottomBody.append(grid);
    refreshInstanceChecks();
  }
  function refreshInstanceChecks() {
    const p = program();
    if (!p) return;
    for (const r of instanceRows) {
      const c = check(p, r.inst);
      r.dot.classList.toggle('bad', !c.ok);
      r.dot.title = c.ok ? 'All values are valid and every tag is found' : c.describe();
      const s = summary(p, r.inst, c);
      if (r.sum.textContent !== s) r.sum.textContent = s;
      r.sum.title = r.dot.title;
    }
  }

  function addInstance() {
    const p = program();
    if (!p) return;
    const list = instancesOf(p);
    const used = new Set(list.map(i => i.name.toLowerCase()));
    let n = list.length + 1;
    while (used.has(`${p.name} ${n}`.toLowerCase())) n++;
    const inst = { id: newId(12), name: `${p.name} ${n}`, programId: p.id, enabled: true, arguments: {} };
    app.doc.logicInstances.push(inst);
    view.instanceId ||= inst.id;
    changed({ structure: true });
    fillInstances();
    renderBottom();
  }
  function removeInstance(inst) {
    app.doc.logicInstances.splice(app.doc.logicInstances.indexOf(inst), 1);
    if (view.instanceId === inst.id) view.instanceId = null;
    changed({ structure: true });
    fillInstances();
    renderBottom();
  }

  function renderParameters(p) {
    bottomBody.append(h('div', { class: 'lb-toolbar' },
      lbBtn('Parameter', 'add', 'Add a parameter to this program', () => {
        if (!p) return;
        let n = 1;
        while (p.parameters.some(x => x.name.toLowerCase() === `tag${n}`)) n++;
        p.parameters.push({ name: `Tag${n}`, kind: 'Tag', default: '', description: '' });
        changed();
        renderBottom();
        refreshInstanceChecks();
      }),
      h('span', { class: 'caption', style: { marginLeft: '6px' } }, 'Use a parameter in any block setting as {Name}: a Tag in or Tag out block\'s tag, or a number such as a setpoint. Renaming updates the blocks.')));
    if (!p) return;
    bottomBody.append(h('div', { class: 'param-row', style: { marginBottom: '4px' } },
      h('span', { class: 'caption', style: { width: '186px' } }, 'Name'), h('span', { class: 'caption', style: { width: '116px' } }, 'Type'),
      h('span', { class: 'caption', style: { width: '216px' } }, 'Default'), h('span', { class: 'caption', style: { width: '266px' } }, 'Description')));
    for (const prm of p.parameters) {
      const error = h('span', { class: 'error-text', style: { marginLeft: '8px' } });
      const name = textbox(prm.name, { style: { width: '180px' } });
      name.addEventListener('change', () => {
        const v = name.value.replace(/[{}]/g, '').trim();
        if (!v || p.parameters.some(x => x !== prm && x.name.toLowerCase() === v.toLowerCase())) { error.textContent = !v ? 'A parameter needs a name.' : `There is already a parameter named '${v}'.`; name.value = prm.name; return; }
        error.textContent = '';
        renameParameter(p, prm, v);
      });
      const def = textbox(prm.kind === 'Tag' ? displayRef(prm.default || '') : prm.default || '', { style: { width: '210px' }, placeholder: '(required)' });
      if (prm.kind === 'Tag') def.setAttribute('list', 'logicTagRefs');
      def.addEventListener('change', () => { prm.default = prm.kind === 'Tag' ? storedRef(def.value.trim()) : def.value.trim(); changed(); refreshInstanceChecks(); renderBlocksText(); });
      const desc = textbox(prm.description || '', { style: { width: '260px' } });
      desc.addEventListener('change', () => { prm.description = desc.value; changed(); });
      bottomBody.append(h('div', { class: 'param-row' }, name,
        combo(PARAM_KINDS, prm.kind, v => { prm.kind = v; changed(); renderBottom(); }, { style: { width: '110px' } }),
        def, desc,
        h('button', { type: 'button', class: 'btn icon-only', style: { padding: '6px 8px' }, title: 'Delete this parameter', onclick: () => removeParameter(p, prm).catch(showError) }, icon('delete')),
        error));
    }
  }
  async function removeParameter(p, prm) {
    const uses = p.blocks.filter(b => !isComment(b) && Object.values(b.params || {}).some(v => references(v).some(r => r.toLowerCase() === prm.name.toLowerCase()))).length;
    if (uses && !await confirmBox('ProtoSim', `${uses} block(s) use {${prm.name}}. Delete the parameter anyway?`, 'Yes')) return;
    p.parameters.splice(p.parameters.indexOf(prm), 1);
    changed();
    renderBottom();
  }
  function renameParameter(p, prm, newName) {
    const old = prm.name;
    for (const b of p.blocks) {
      for (const [k, v] of Object.entries(b.params || {})) {
        if (!String(v).includes('{')) continue;
        b.params[k] = String(v).replace(REF, (m, n) => (n !== undefined && n.trim().toLowerCase() === old.toLowerCase() ? `{${newName}}` : m));
      }
    }
    for (const inst of instancesOf(p)) {
      const key = Object.keys(inst.arguments || {}).find(k => k.toLowerCase() === old.toLowerCase());
      if (key !== undefined) { const v = inst.arguments[key]; delete inst.arguments[key]; inst.arguments[newName] = v; }
    }
    prm.name = newName;
    changed();
    renderBlocksText();
    renderEditor();
  }

  const editValues = (p, inst) => instanceValues(p, inst, refreshInstanceChecks).then(() => renderBottom());

  // ---- Programs ----
  function fillPrograms() {
    const list = app.doc?.logic || [];
    if (!list.some(p => p.id === view.programId)) view.programId = list[0]?.id || null;
    clear(programBox);
    for (const p of list) programBox.append(h('option', { value: p.id }, p.name));
    programBox.value = view.programId || '';
    fillInstances();
  }
  function fillInstances() {
    const list = instancesOf(program());
    if (!list.some(i => i.id === view.instanceId)) view.instanceId = list[0]?.id || null;
    clear(liveBox);
    for (const i of list) liveBox.append(h('option', { value: i.id }, i.name));
    liveBox.value = view.instanceId || '';
    toolbarState();
  }
  function openProgram(id) {
    view.programId = id || null;
    store.set('program', view.programId);
    view.selection = null;
    fillPrograms();
    render();
    renderBottom();
    renderEditor();
  }
  async function askName(title, initial, renaming) {
    let message = '';
    for (;;) {
      const name = await promptBox(title, message, initial);
      if (name == null) return null;
      if (!name) message = 'A program needs a name.';
      else if (app.doc.logic.some(p => p !== renaming && p.name.toLowerCase() === name.toLowerCase())) message = `There is already a program named '${name}'.`;
      else return name;
      initial = name;
    }
  }
  const uniqueProgramName = (base = 'Program') => { const used = new Set(app.doc.logic.map(p => p.name.toLowerCase())); for (let i = 1; ; i++) if (!used.has(`${base} ${i}`.toLowerCase())) return `${base} ${i}`; };
  async function newProgram() {
    const name = await askName('New program', uniqueProgramName(), null);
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
    const name = await askName('Rename program', p.name, p);
    if (!name) return;
    p.name = name;
    changed({ structure: true });
    fillPrograms();
    renderEditor();
  }
  async function deleteProgram() {
    const p = program();
    if (!p) return;
    const n = instancesOf(p).length;
    if ((p.blocks.length || n > 1) && !await confirmBox('ProtoSim', `Delete program '${p.name}', its ${p.blocks.length} blocks and its ${n} instance(s)?`, 'Yes')) return;
    app.doc.logic.splice(app.doc.logic.indexOf(p), 1);
    app.doc.logicInstances = app.doc.logicInstances.filter(i => i.programId !== p.id);
    changed({ structure: true });
    openProgram(app.doc.logic[0]?.id || null);
  }
  function duplicateProgram() {
    const src = program();
    if (!src) return;
    const copy = JSON.parse(JSON.stringify(src));
    copy.id = newId(12);
    copy.name = uniqueProgramName(src.name);
    app.doc.logic.push(copy);
    changed({ structure: true });
    openProgram(copy.id);
  }
  async function importLogic() {
    const file = await pickFile('.json,.csv,application/json,text/csv');
    if (!file) return;
    await flush();
    const r = await api.post('/logic/import', await file.text(), { contentType: 'text/plain' });
    await reload();
    await alertBox('Import logic', `Programs: ${r.programsAdded} added, ${r.programsReplaced} replaced.\nInstances: ${r.instancesAdded} added, ${r.instancesUpdated} updated.${r.warnings?.length ? '\n\n' + r.warnings.join('\n') : ''}`);
  }
  async function exportLogic(kind) {
    const p = program();
    const safe = s => s.replace(/[\\/:*?"<>|]/g, '_');
    const prog = p ? `&program=${encodeURIComponent(p.name)}` : '';
    const map = {
      'program-json': [`format=json${prog}`, `${safe(p?.name || 'logic')}.json`],
      'program-csv-def': [`format=csv${prog}`, `${safe(p?.name || 'logic')}.csv`],
      'program-csv': [`format=instances-csv${prog}`, `${safe(p?.name || 'logic')}-instances.csv`],
      'all-csv-def': ['format=csv', 'logic-programs.csv'],
      'all-csv': ['format=instances-csv', 'logic-instances.csv'],
      'all-json': ['format=json', 'logic-instances.json'],
    };
    if (kind.startsWith('program') && !p) return;
    const [q, name] = map[kind];
    try { await flush(); await api.download(`/logic/export?${q}`, name); } catch (e) { showError(e); }
  }

  // ---- Menus ----
  function setSide(v) { sideVisible = v; store.set('side', v); side.hidden = vsplit.hidden = !v; }
  menuBar(menu, [
    {
      label: 'Options', items: () => [
        { label: 'Edit selection', checked: view.editor, action: () => showEditor(!view.editor) },
        { label: 'Run when the project opens', checked: !!app.doc?.logicAutoRun, action: () => { app.doc.logicAutoRun = !app.doc.logicAutoRun; changed(); } },
        { label: 'Show blocks and tags panel', checked: sideVisible, action: () => setSide(!sideVisible) },
        { label: 'Restore panels', action: () => restorePanels() },
        { label: 'Undock designer', checked: !!isUndocked?.(), action: () => onUndock?.() },
      ],
    },
    {
      label: 'Programs', items: () => [
        { label: 'Import programs or instances (CSV/JSON)…', action: () => importLogic() },
        '-',
        { label: 'Export program and instances as JSON…', disabled: !program(), action: () => exportLogic('program-json') },
        { label: 'Export program as CSV…', disabled: !program(), action: () => exportLogic('program-csv-def') },
        { label: 'Export program\'s instances as CSV…', disabled: !program(), action: () => exportLogic('program-csv') },
        '-',
        { label: 'Export all programs as CSV…', disabled: !app.doc?.logic.length, action: () => exportLogic('all-csv-def') },
        { label: 'Export all instances as CSV…', disabled: !app.doc?.logic.length, action: () => exportLogic('all-csv') },
        { label: 'Export all programs and instances as JSON…', disabled: !app.doc?.logic.length, action: () => exportLogic('all-json') },
        '-',
        { label: 'Duplicate program', disabled: !program(), action: () => duplicateProgram() },
      ],
    },
    {
      label: 'Panels', items: () => [...categories(), 'Project tags'].map(c => ({
        label: c, checked: !hidden.has(c),
        action: () => { if (hidden.has(c)) hidden.delete(c); else hidden.add(c); store.set('hiddenPanels', [...hidden]); buildPalette(); layoutTags(); },
      })),
    },
  ]);
  function restorePanels() {
    hidden.clear();
    store.set('hiddenPanels', []);
    setSide(true);
    if (tagsWindow) toggleTagsWindow();
    tagsOpen = true;
    store.set('tagsOpen', true);
    localStorage.removeItem('protosim.logic.tagsHeight');
    localStorage.removeItem('protosim.logic.sideWidth');
    localStorage.removeItem('protosim.logic.bottom');
    side.style.width = '';
    bottom.style.height = '';
    buildPalette();
    layoutTags();
  }

  const element = h('div', { class: 'logic' }, menu, toolbar,
    h('div', { class: 'logic-body' }, side, vsplit, h('div', { class: 'logic-canvas-col' }, canvasWrap, hsplit, bottom)), refList);
  setSide(sideVisible);
  layoutTags();

  // ---- Wiring up ----
  const rebuildAll = () => { fillRefs(); buildPalette(); buildTags(); fillPrograms(); render(); renderBottom(); renderEditor(); };
  on('project', rebuildAll);
  on('structure', () => { fillRefs(); buildTags(); fillPrograms(); renderBlocksText(); refreshInstanceChecks(); });
  on('refs-rewritten', () => { render(); renderBottom(); });
  let lastLiveKey = '';
  function live() {
    if (!element.isConnected) return;
    renderLive();
    const key = `${running()}|${JSON.stringify(snapshot(view.instanceId)?.problems || [])}`;
    if (key !== lastLiveKey) { lastLiveKey = key; renderEditor(); }
  }
  if (app.doc) rebuildAll();
  return {
    element, live, addAtCenter, refresh: rebuildAll,
    /** Shows a program, with one of its instances live (logic attached to an equipment node). */
    openProgram: (id, instanceId) => {
      openProgram(id);
      if (instanceId && instancesOf(program()).some(i => i.id === instanceId)) { view.instanceId = instanceId; fillInstances(); renderBottom(); }
    },
  };
}
