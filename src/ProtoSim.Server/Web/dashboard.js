// The Equipment and dashboards page, laid out like the desktop's Views/DashboardView.axaml: the dashboard toolbar, the
// equipment model and the selected node's assigned tags on the left, and the dashboard on the right. Dragging a node
// onto the dashboard adds a simulation panel with a control for each writable point under it (a switch for Bool tags, a field
// for numbers and text), and a panel of its own for each node under it with tags of its own. Points that can't be
// written (outputs, and tags that are read-only) are left out, or greyed out when the dashboard's Include R/O points is
// checked. The panel rules match ProtoSim.Core's EquipmentTree (PanelSections, PanelNodes and BuildFromTagNames).
// Logic programs (templates) can be attached to a node as instances, with their parameters filled in for it.

import { h, clear, icon, btn, combo, checkbox, textbox, showError, confirmBox, promptBox, alertBox, dialog, newId, drag, openMenu, dropButton, pickFile, saveText } from './ui.js';
import { app, on, off, changed, projectTags, displayRef, resolveRef } from './state.js';
import { dataGrid } from './grid.js';
import { instanceValues, check as checkInstance, summary as instanceSummary } from './logic.js';

const DIRECTIONS = ['Input', 'Output'];
const store = {
  get: (k, d) => { const v = localStorage.getItem(`protosim.dashboard.${k}`); return v === null ? d : JSON.parse(v); },
  set: (k, v) => localStorage.setItem(`protosim.dashboard.${k}`, JSON.stringify(v)),
};

// ---- The equipment model (the same rules as ProtoSim.Core EquipmentTree) ----

function* walk(nodes, parent = null) {
  for (const n of nodes) {
    yield { node: n, parent };
    yield* walk(n.children, n);
  }
}
const findNode = id => { for (const { node } of walk(app.doc.equipment)) if (node.id === id) return node; return null; };
const parentOf = node => { for (const x of walk(app.doc.equipment)) if (x.node === node) return x.parent; return null; };
const siblingsOf = node => parentOf(node)?.children || app.doc.equipment;
function parentPath(node) {
  const names = [];
  for (let p = parentOf(node); p; p = parentOf(p)) names.unshift(p.name);
  return names.join(' / ');
}

/** Whether a point can be written when nothing better is known: an input can, an output can't. */
const isInput = t => t.direction === 'Input';

/**
 * Whether the point is writable: an input whose tag has Writeable checked and can be written. Anything else is an R/O
 * point, left off panels unless the dashboard includes R/O points. A missing tag counts as writable so its panel item
 * stays and shows the problem.
 */
const isWritable = t => { if (!isInput(t)) return false; const r = resolveRef(t.reference); return !r || (r.writable && r.writeable); };

/** The node's own tags a panel shows: the points that can be written, and every point when includeReadOnly is set. */
const shownTags = (n, includeReadOnly, writable = isInput) => n.tags.filter(t => t.reference && (includeReadOnly || writable(t)));

/**
 * The node's own tags, then one section per node below it that has some, headed by its path ("Pump 1 / Motor").
 * Nodes in ownPanels (they have their own panel on the dashboard) are left out with everything under them.
 */
function panelSections(node, includeReadOnly = false, ownPanels = new Set(), panel = null, writable = isInput) {
  // The panel's own changes: items removed from it are left out, and items dragged into an order keep it.
  const hidden = new Set((panel?.hidden || []).map(r => r.toLowerCase()));
  const order = new Map();
  for (const r of panel?.order || []) if (!order.has(r.toLowerCase())) order.set(r.toLowerCase(), order.size);
  const rank = t => order.get(t.reference.toLowerCase()) ?? Infinity;
  const sections = [];
  const add = (n, heading) => {
    const inputs = shownTags(n, includeReadOnly, writable).filter(t => !hidden.has(t.reference.toLowerCase()))
      .map((t, i) => ({ t, i })).sort((a, b) => (rank(a.t) - rank(b.t)) || (a.i - b.i)).map(x => x.t);
    if (inputs.length) sections.push({ heading, inputs });
    for (const c of n.children) if (!ownPanels.has(c.id)) add(c, heading ? `${heading} / ${c.name}` : c.name);
  };
  add(node, '');
  return sections;
}

/** Moves the item ref before (or after) target in shown (the panel's items as shown) and stores that as the panel's order. */
function moveItem(panel, shown, ref, target, after) {
  const list = shown.filter(x => x !== ref);
  if (list.length === shown.length) return;
  const at = list.indexOf(target);
  if (at < 0) return;
  list.splice(after ? at + 1 : at, 0, ref);
  panel.order = list;
}

/** Moves the moving items (in their order) before the item at index of list as it is before the move. */
function moveTo(list, moving, index) {
  const items = list.filter(x => moving.includes(x));
  if (!items.length) return;
  const before = list.slice(0, Math.max(0, Math.min(index, list.length))).filter(x => !moving.includes(x)).length;
  const rest = list.filter(x => !moving.includes(x));
  rest.splice(before, 0, ...items);
  list.splice(0, list.length, ...rest);
}

/**
 * The nodes that get a panel when a node is dropped on a dashboard: every node at or below it with tags of its own
 * to show, depth first, so the node's panel keeps only the tags no child panel shows. A node with nothing to show
 * anywhere still gets its (empty) panel.
 */
function panelNodes(node, includeReadOnly = false, writable = isInput) {
  const list = [...walk([node])].map(x => x.node).filter(n => shownTags(n, includeReadOnly, writable).length);
  return list.length ? list : [node];
}

/** The parts of a tag name separated by '.' or '/': "Line1.Pump1/Speed" is Line1, Pump1 and Speed. */
const nameParts = name => name.split(/[./]/).map(x => x.trim()).filter(Boolean);

function inputLabel(tag, display) {
  if (tag.label?.trim()) return tag.label.trim();
  const slash = display.lastIndexOf('/');
  return slash >= 0 && slash < display.length - 1 ? display.slice(slash + 1) : display;
}

function summary(node) {
  if (!node.tags.length) return '';
  const inputs = node.tags.filter(t => t.direction === 'Input').length;
  return `${inputs} in · ${node.tags.length - inputs} out`;
}

const uniqueName = (base, used, from = 1) => { const set = new Set(used.map(x => x.toLowerCase())); for (let i = from; ; i++) if (!set.has(`${base} ${i}`.toLowerCase())) return `${base} ${i}`; };

/** Assign tags (the desktop's TagPickerWindow.PickMany): a filter box and a check box per tag. */
async function pickTags(title, refs) {
  const filter = textbox('', { placeholder: 'Filter: type part of a device or tag name' });
  const list = h('div', { class: 'choice-list pick-many', style: { height: '360px' } });
  const count = h('div', { class: 'caption', style: { alignSelf: 'center', marginRight: '12px' } });
  const checked = new Set();
  const choices = refs.map(r => ({ ...r, box: null }));
  let assign = null;
  // Shift+click checks (or unchecks, like the tag last clicked) every shown tag between the tag last clicked and this
  // one; a plain click or Ctrl+click checks or unchecks one tag. Matches the desktop's TagPickerWindow.
  let anchor = null, shownChoices = [];
  const update = () => {
    const shown = list.children.length;
    count.textContent = `${checked.size} selected · ${shown} of ${refs.length} tags`;
    if (assign) assign.disabled = checked.size === 0;
  };
  const build = () => {
    clear(list);
    const words = filter.value.trim().toLowerCase().split(/\s+/).filter(Boolean);
    shownChoices = choices.filter(x => words.every(w => x.display.toLowerCase().includes(w)));
    for (const c of shownChoices) {
      const box = c.box = h('input', { type: 'checkbox', class: 'chk', checked: checked.has(c.ref) });
      box.addEventListener('change', () => { if (box.checked) checked.add(c.ref); else checked.delete(c.ref); update(); });
      const row = h('label', { class: 'mi check' }, box, h('span', null, c.display));
      row.addEventListener('click', e => {
        const from = shownChoices.indexOf(anchor), to = shownChoices.indexOf(c);
        if (!e.shiftKey || from < 0 || to < 0) { if (e.target === box) anchor = c; return; }
        e.preventDefault();
        const value = checked.has(anchor.ref);
        for (let i = Math.min(from, to); i <= Math.max(from, to); i++) {
          const x = shownChoices[i];
          if (value) checked.add(x.ref); else checked.delete(x.ref);
          x.box.checked = value;
        }
        update();
      });
      list.append(row);
    }
    update();
  };
  filter.addEventListener('input', build);
  build();
  // Laid out like the desktop dialog: the count, then Cancel and Assign at the bottom right.
  const hint = h('div', { class: 'caption', style: { marginTop: '6px' } }, 'Shift+click checks or unchecks every tag from the last one clicked to this one.');
  return dialog(title, [filter, list, hint], [{ label: 'Cancel', value: null }, { label: 'Assign', value: () => [...checked], primary: true }], {
    cls: 'medium',
    onOpen: modal => {
      assign = modal.querySelector('.modal-actions .btn.accent');
      modal.querySelector('.modal-actions').prepend(count);
      update();
      filter.focus();
    },
  });
}

/** A tag that can't be written (a read-only remote tag) is an output; everything else starts as an input. */
const directionOf = ref => { const r = resolveRef(ref); return r && !r.writable ? 'Output' : 'Input'; };
const count = (n, noun) => (n === 1 ? `1 ${noun}` : `${n} ${noun}s`);
const pathOf = n => { const p = parentPath(n); return p ? `${p} / ${n.name}` : n.name; };

/** Picks an equipment node (the desktop's TagPickerWindow.Pick, worded for nodes): a filter box and the node paths. */
function pickNode(title, nodes, current) {
  const filter = textbox('', { placeholder: 'Filter: type part of a node name' });
  const list = h('div', { class: 'choice-list', style: { height: '360px' } });
  const countText = h('div', { class: 'caption', style: { alignSelf: 'center', marginRight: '12px' } });
  let chosen = current, closeFn = null, ok = null;
  const build = () => {
    clear(list);
    const words = filter.value.trim().toLowerCase().split(/\s+/).filter(Boolean);
    const shown = nodes.filter(n => words.every(w => pathOf(n).toLowerCase().includes(w)));
    if (!shown.includes(chosen)) chosen = shown[0] || null;
    for (const n of shown) {
      const row = h('div', { class: 'mi' + (n === chosen ? ' open' : '') }, h('span', null, pathOf(n)));
      row.addEventListener('click', () => { chosen = n; for (const x of list.children) x.classList.toggle('open', x === row); });
      row.addEventListener('dblclick', () => closeFn?.(n));
      list.append(row);
    }
    countText.textContent = `${shown.length} of ${nodes.length} nodes`;
    if (ok) ok.disabled = !chosen;
  };
  filter.addEventListener('input', build);
  build();
  return dialog(title, [filter, list], [{ label: 'Cancel', value: null }, { label: 'Choose', value: () => chosen, primary: true }], {
    cls: 'medium',
    onOpen: (modal, close) => {
      closeFn = close;
      ok = modal.querySelector('.modal-actions .btn.accent');
      modal.querySelector('.modal-actions').prepend(countText);
      build();
      filter.focus();
    },
  });
}

/**
 * Add to node… on a device's Tags tab (the desktop's EquipmentViewModel.AddTagsToNode): assigns the selected tags
 * (Shift+click selects a range, Ctrl+click adds or removes single tags) to an equipment node the user picks.
 */
export async function addTagsToNode(refs) {
  if (!refs.length) return;
  const nodes = [...walk(app.doc.equipment)].map(x => x.node);
  if (!nodes.length) {
    await alertBox('Add to node', 'There are no equipment nodes yet. Add one on the Equipment page, or use Build equipment to build them from the tag names.');
    return;
  }
  const n = await pickNode(`Add ${count(refs.length, 'tag')} to a node`, nodes, findNode(lastNodeId) || null);
  if (!n) return;
  const assigned = new Set(n.tags.map(t => t.reference.toLowerCase()));
  const added = refs.filter(r => !assigned.has(r.toLowerCase()) && assigned.add(r.toLowerCase()));
  if (!added.length) { await alertBox('Add to node', `The selected tags are already assigned to ${n.name}.`); return; }
  for (const ref of added) n.tags.push({ reference: ref, direction: directionOf(ref), label: '' });
  lastNodeId = n.id;
  changed({ structure: true });
}

/**
 * Build equipment on a device's Tags tab (the desktop's EquipmentViewModel.BuildFromTagNames, with the rules of
 * ProtoSim.Core's EquipmentTree.BuildFromTagNames): the parts of a tag name separated by '.' or '/' become nested nodes
 * and the tag is assigned to the deepest one; the last part is the attribute, so it becomes the tag's label rather than
 * a node. The device's name is not part of a tag's name, so it never becomes a node. Nodes that already exist (same
 * name, any case) are reused. Tags with no '.' or '/' in their name, and tags already assigned to a node, are skipped.
 */
export async function buildEquipment(tags) {
  const assigned = new Set([...walk(app.doc.equipment)].flatMap(x => x.node.tags.map(t => t.reference.toLowerCase())));
  let nodes = 0, added = 0, withoutPath = 0, already = 0;
  for (const tag of tags) {
    const parts = nameParts(tag.name);
    if (parts.length < 2) { withoutPath++; continue; }
    if (assigned.has(tag.ref.toLowerCase())) { already++; continue; }
    assigned.add(tag.ref.toLowerCase());
    let list = app.doc.equipment, node = null;
    for (const part of parts.slice(0, -1)) {
      node = list.find(x => x.name.toLowerCase() === part.toLowerCase());
      if (!node) {
        node = { id: newId(12), name: part, description: '', children: [], tags: [], logic: [] };
        list.push(node);
        nodes++;
      }
      list = node.children;
    }
    node.tags.push({ reference: tag.ref, direction: directionOf(tag.ref), label: parts[parts.length - 1] });
    added++;
  }
  if (nodes || added) changed({ structure: true });
  let text = !added
    ? 'Nothing to add. Tag names need a \'.\' or \'/\' between the equipment and the attribute, for example Line1.Pump1.Speed.'
    : `Added ${count(nodes, 'node')} and assigned ${count(added, 'tag')} to the equipment model.`;
  if (withoutPath) text += ` Skipped ${count(withoutPath, 'tag')} with no '.' or '/' in the name.`;
  if (already) text += ` Skipped ${count(already, 'tag')} already assigned to a node.`;
  await alertBox('Build equipment', text);
}

// ---- Equipment and dashboard files (the same CSV and JSON as ProtoSim.Core's EquipmentFiles) ----

const EQUIPMENT_COLUMNS = ['Path', 'Tag', 'Direction', 'Label'];
const DASHBOARD_COLUMNS = ['Dashboard', 'IncludeReadOnly', 'Node', 'Order', 'Hidden'];
const csvQuote = s => (/[,"\r\n]/.test(s) ? `"${s.replaceAll('"', '""')}"` : s);
const isJson = text => /^\s*[[{]/.test(text);
const splitPath = path => path.split('/').map(x => x.trim()).filter(Boolean);
const nodePath = (roots, node) => {
  const names = [];
  const find = (list, trail) => { for (const n of list) { if (n === node) { names.push(...trail, n.name); return true; } if (find(n.children, [...trail, n.name])) return true; } return false; };
  find(roots, []);
  return names.join(' / ');
};
function findPath(roots, path) {
  let node = null, list = roots;
  for (const name of splitPath(path)) {
    node = list.find(n => n.name.toLowerCase() === name.toLowerCase());
    if (!node) return null;
    list = node.children;
  }
  return node;
}

/** Records of CSV text; quoted fields may hold commas, quotes and line breaks. */
function csvRecords(text) {
  const records = [];
  let fields = [], cur = '', q = false;
  for (let i = 0; i < text.length; i++) {
    const c = text[i];
    if (q) { if (c === '"' && text[i + 1] === '"') { cur += '"'; i++; } else if (c === '"') q = false; else cur += c; }
    else if (c === '"') q = true;
    else if (c === ',') { fields.push(cur); cur = ''; }
    else if (c === '\n' || c === '\r') { if (c === '\r' && text[i + 1] === '\n') i++; fields.push(cur); cur = ''; records.push(fields); fields = []; }
    else cur += c;
  }
  if (cur || fields.length) { fields.push(cur); records.push(fields); }
  if (records[0]?.length) records[0][0] = records[0][0].replace(/^\uFEFF/, '');
  return records;
}

function csvRows(text, columns, required) {
  const records = csvRecords(text);
  if (!records.length) return [];
  const header = records[0].map(x => x.trim().toLowerCase());
  if (!header.includes(required.toLowerCase())) throw new Error(`The CSV file has no ${required} column. Expected columns: ${columns.join(', ')}.`);
  return records.slice(1).filter(f => f.some(x => x.trim())).map(f => Object.fromEntries(columns.map(c => { const i = header.indexOf(c.toLowerCase()); return [c, i >= 0 && i < f.length ? f[i] : '']; })));
}

function writeEquipment(roots, json) {
  if (json) {
    const toFile = n => ({ name: n.name, description: n.description || '', tags: n.tags.map(t => ({ reference: t.reference, direction: t.direction, label: t.label || '' })), children: n.children.map(toFile) });
    return JSON.stringify({ equipment: roots.map(toFile) }, null, 2);
  }
  const lines = [EQUIPMENT_COLUMNS.join(',')];
  for (const { node } of walk(roots)) {
    const path = csvQuote(nodePath(roots, node));
    // A node without tags still gets a row, so the hierarchy comes back as it was.
    if (!node.tags.length) lines.push(`${path},,,`);
    for (const t of node.tags) lines.push([path, csvQuote(t.reference), t.direction, csvQuote(t.label || '')].join(','));
  }
  return lines.join('\r\n') + '\r\n';
}

/** Imports an equipment file into roots: nodes at the same path are reused, and tags already on their node are skipped. */
function readEquipment(roots, text) {
  let nodes = 0, tags = 0, skipped = 0;
  const ensure = (list, name) => {
    let n = list.find(x => x.name.toLowerCase() === name.toLowerCase());
    if (!n) { n = { id: newId(12), name, description: '', children: [], tags: [], logic: [] }; list.push(n); nodes++; }
    return n;
  };
  const addTag = (n, reference, direction, label) => {
    if (!reference) return;
    if (n.tags.some(t => t.reference.toLowerCase() === reference.toLowerCase())) { skipped++; return; }
    n.tags.push({ reference, direction: /^output$/i.test(direction) ? 'Output' : 'Input', label: (label || '').trim() });
    tags++;
  };
  if (isJson(text)) {
    const file = JSON.parse(text);
    const add = (list, f) => {
      const name = String(f?.name || '').trim();
      if (!name) return;
      const n = ensure(list, name);
      if (!n.description) n.description = f.description || '';
      for (const t of f.tags || []) addTag(n, String(t.reference || '').trim(), String(t.direction ?? 'Input'), t.label);
      for (const c of f.children || []) add(n.children, c);
    };
    for (const f of file?.equipment || []) add(roots, f);
    return { nodes, tags, skipped };
  }
  for (const row of csvRows(text, EQUIPMENT_COLUMNS, 'Path')) {
    const names = splitPath(row.Path);
    if (!names.length) continue;
    let list = roots, n = null;
    for (const name of names) { n = ensure(list, name); list = n.children; }
    addTag(n, row.Tag.trim(), row.Direction.trim(), row.Label);
  }
  return { nodes, tags, skipped };
}

function writeDashboard(roots, d, json) {
  const panels = d.panels.map(p => ({ p, n: findNode(p.nodeId) })).filter(x => x.n)
    .map(x => ({ node: nodePath(roots, x.n), order: [...(x.p.order || [])], hidden: [...(x.p.hidden || [])] }));
  if (json) return JSON.stringify({ name: d.name, includeReadOnly: !!d.includeReadOnly, panels }, null, 2);
  const lines = [DASHBOARD_COLUMNS.join(',')];
  const head = `${csvQuote(d.name)},${d.includeReadOnly ? 'True' : 'False'}`;
  for (const p of panels) lines.push([head, csvQuote(p.node), csvQuote(p.order.join(';')), csvQuote(p.hidden.join(';'))].join(','));
  if (!panels.length) lines.push(`${head},,,`);
  return lines.join('\r\n') + '\r\n';
}

/** Reads a dashboard file into a new dashboard; panels whose node isn't in roots are skipped. */
function readDashboard(roots, text) {
  let file;
  const list = v => String(v || '').split(';').map(x => x.trim()).filter(Boolean);
  if (isJson(text)) file = JSON.parse(text) || {};
  else {
    // Files exported when the check box was Include outputs have that column instead.
    const rows = csvRows(text.replace(/^(\uFEFF?[^\r\n]*?)\bIncludeOutputs\b/i, '$1IncludeReadOnly'), DASHBOARD_COLUMNS, 'Node');
    file = {
      name: rows.map(r => r.Dashboard.trim()).find(Boolean) || 'Dashboard',
      includeReadOnly: rows.some(r => /^true$/i.test(r.IncludeReadOnly.trim())),
      panels: rows.filter(r => r.Node.trim()).map(r => ({ node: r.Node, order: list(r.Order), hidden: list(r.Hidden) })),
    };
  }
  const d = { id: newId(12), name: String(file.name || '').trim() || 'Dashboard', includeReadOnly: !!(file.includeReadOnly ?? file.includeOutputs), panels: [] };
  let skipped = 0;
  for (const p of file.panels || []) {
    const n = findPath(roots, String(p.node || ''));
    if (!n || d.panels.some(x => x.nodeId === n.id)) { skipped++; continue; }
    d.panels.push({ id: newId(12), nodeId: n.id, order: [...(p.order || [])], hidden: [...(p.hidden || [])] });
  }
  return { dashboard: d, skipped };
}

/** The node last selected on the Equipment page: Add to node… offers it first, like the desktop. */
let lastNodeId = null;

const programOf = inst => app.doc.logic.find(p => p.id === inst.programId) || null;
const findInstance = id => app.doc.logicInstances.find(i => i.id === id && programOf(i)) || null;
/** The node's attached logic that still exists (an instance can be deleted in the logic designer). */
const logicOf = n => (n?.logic || []).map(findInstance).filter(Boolean);

/** onOpenProgram(program, instance) shows a program in the logic designer. */
export function dashboardPage({ onOpenProgram } = {}) {
  // The selected node outlives the page, like the desktop's EquipmentViewModel.SelectedNode (Add to node… selects it).
  const view = { get nodeId() { return lastNodeId; }, set nodeId(v) { lastNodeId = v; }, dashboardId: store.get('selected', null), tag: null, logic: null };
  const collapsed = new Set();
  const dashboard = () => app.doc.dashboards.find(d => d.id === view.dashboardId) || null;
  const node = () => (view.nodeId ? findNode(view.nodeId) : null);

  // ---- Toolbar ----
  const dashBox = h('select', { class: 'cb program', title: 'Dashboard' });
  dashBox.addEventListener('change', () => openDashboard(dashBox.value));
  const toolbar = h('div', { class: 'logic-toolbar' }, dashBox,
    btn('', { icon: 'edit', title: 'Rename this dashboard', onclick: () => renameDashboard().catch(showError) }),
    btn('Dashboard', { icon: 'add', title: 'Add a dashboard', onclick: () => addDashboard().catch(showError) }),
    btn('', { icon: 'delete', title: 'Delete this dashboard', onclick: () => deleteDashboard().catch(showError) }),
    btn('', { icon: 'import', title: 'Import a dashboard from a CSV or JSON file', onclick: () => importDashboard().catch(showError) }),
    dropButton(btn('', { icon: 'export', chevron: true, title: 'Export this dashboard to a CSV or JSON file' }), [
      { label: 'As CSV…', action: () => exportDashboard(false) }, { label: 'As JSON…', action: () => exportDashboard(true) }]),
    h('label', { class: 'check dash-readonly', title: 'Show read-only points (outputs, and tags without Writeable or that can\'t be written) on the panels too, greyed out' },
      checkbox(false, v => { const d = dashboard(); if (!d) return; d.includeReadOnly = v; changed(); renderPanels(); }), 'Include R/O points'),
    btn('Full screen', { title: 'Show the dashboard on the whole screen (Esc leaves full screen)', onclick: () => toggleFullScreen() }),
    h('span', { class: 'caption', style: { marginLeft: '12px' } }, 'Drag a node from the equipment model onto the dashboard to add its simulation panel.'));
  const [renameBtn, , deleteBtn, , exportDashBtn] = toolbar.querySelectorAll('.btn');
  const readOnlyBox = toolbar.querySelector('.dash-readonly input');

  // ---- Left: equipment model and assigned tags ----
  const nodeButtons = {
    add: btn('Node', { icon: 'add', cls: 'small', title: 'Add a top-level node', onclick: () => addNode(null).catch(showError) }),
    child: btn('Child', { icon: 'add', cls: 'small', title: 'Add a node under the selected node', onclick: () => addNode(node()).catch(showError) }),
    rename: btn('', { icon: 'edit', cls: 'small', title: 'Rename the selected node', onclick: () => renameNode().catch(showError) }),
    remove: btn('', { icon: 'delete', cls: 'small', title: 'Delete the selected node and the nodes under it', onclick: () => removeNode().catch(showError) }),
    panel: btn('', { icon: 'right', cls: 'small', title: 'Add the selected node\'s panel to the dashboard (or drag the node onto it)', onclick: () => { const n = node(); if (n) addPanel(n, -1); } }),
    import: btn('', { icon: 'import', cls: 'small', title: 'Import an equipment model from a CSV or JSON file; nodes with the same path are reused', onclick: () => importEquipment().catch(showError) }),
    export: dropButton(btn('', { icon: 'export', cls: 'small', chevron: true, title: 'Export the equipment model to a CSV or JSON file' }), [
      { label: 'As CSV…', action: () => exportEquipment(false) }, { label: 'As JSON…', action: () => exportEquipment(true) }]),
  };
  const tree = h('div', { class: 'eq-tree' });
  const treeHint = h('div', { class: 'caption eq-hint' }, 'Add a node, then assign tags to it.');
  const tagsHeader = h('div', { class: 'sectionHeader eq-head' });
  const assignBtn = btn('Assign tags…', { icon: 'add', cls: 'small', title: 'Assign project tags to the selected node', onclick: () => assignTags().catch(showError) });
  const unassignBtn = btn('', { icon: 'delete', cls: 'small', title: 'Unassign the selected tag', onclick: () => unassignTag() });
  const grid = dataGrid([
    { header: 'Tag', width: 120, star: 1, render: (t, c) => { c.textContent = displayRef(t.reference); c.title = displayRef(t.reference); } },
    { header: 'Direction', width: 110, cls: 'combo', render: (t, c) => c.append(combo(DIRECTIONS, t.direction, v => { t.direction = v; edited(); }, { class: 'cb grid', title: 'Inputs get a control on dashboards; outputs and read-only tags are shown greyed out when a dashboard includes R/O points' })) },
    { header: 'Label', width: 84, render: (t, c) => { c.textContent = t.label || ''; }, edit: { get: t => t.label || '', set: (t, v) => { t.label = v.trim(); edited(); } } },
    { header: 'Type', width: 80, render: (t, c) => { c.textContent = resolveRef(t.reference)?.dataType || 'Missing'; } },
  ], {
    rows: () => node()?.tags || [],
    selection: 'single',
    onSelect: rows => { view.tag = rows[0] || null; buttons(); },
    empty: () => (!node() ? 'Select a node to see its tags.' : 'No tags assigned. Inputs become editable controls on dashboards; outputs and read-only tags are shown greyed out when a dashboard includes R/O points.'),
  });
  // The logic attached to the selected node: instances of logic programs, with their parameters filled in for it.
  const logicHeader = h('div', { class: 'sectionHeader eq-head', style: { marginTop: '12px' } });
  const attachBtn = dropButton(btn('Attach logic…', { icon: 'add', cls: 'small', chevron: true, title: 'Attach a logic program to the selected node and fill in its parameters' }), () => [
    ...app.doc.logic.map(p => ({ label: p.name, action: () => attachLogic(p) })),
    ...(app.doc.logic.length ? ['-'] : []),
    { label: 'New program…', action: () => attachLogic(null) },
  ]);
  const valuesBtn = btn('Values…', { cls: 'small', title: 'Edit the selected logic\'s parameter values', onclick: () => editLogic(view.logic).catch(showError) });
  const openBtn = btn('Open in designer', { cls: 'small', title: 'Edit the selected logic\'s program in the logic designer', onclick: () => openLogic(view.logic) });
  const detachBtn = btn('', { icon: 'delete', cls: 'small', title: 'Remove the selected logic from the node', onclick: () => detachLogic().catch(showError) });
  const logicList = h('div', { class: 'eq-logic-list' });
  const logicHint = h('div', { class: 'caption eq-hint' });
  const logicBox = h('div', { class: 'eq-box eq-logic' }, logicList, logicHint);
  const treeBox = h('div', { class: 'eq-box' }, tree, treeHint);
  const tagsBox = h('div', { class: 'eq-box' }, grid.element);
  const vsplit = h('div', { class: 'dash-hsplit', title: '' });
  const side = h('div', { class: 'dash-side' },
    h('div', { class: 'sectionHeader eq-head' }, 'EQUIPMENT MODEL'),
    h('div', { class: 'eq-tools' }, nodeButtons.add, nodeButtons.child, nodeButtons.rename, nodeButtons.remove, nodeButtons.panel, nodeButtons.import, nodeButtons.export),
    treeBox, vsplit, tagsHeader, h('div', { class: 'eq-tools' }, assignBtn, unassignBtn), tagsBox,
    logicHeader, h('div', { class: 'eq-tools' }, attachBtn, valuesBtn, openBtn, detachBtn), logicBox);
  vsplit.addEventListener('pointerdown', e => {
    e.preventDefault();
    const sy = e.clientY, start = treeBox.getBoundingClientRect().height, total = treeBox.getBoundingClientRect().height + tagsBox.getBoundingClientRect().height;
    drag(e, ev => { const v = Math.max(60, Math.min(total - 60, start + ev.clientY - sy)); treeBox.style.flex = `0 0 ${v}px`; tagsBox.style.flex = '1 1 0'; });
  });

  // ---- Right: the dashboard ----
  const panels = h('div', { class: 'dash-panels' });
  const dashHint = h('div', { class: 'caption dash-hint' },
    'Drag a node from the equipment model here to add a simulation panel. Each writable point gets a control: a switch for booleans and a field for numbers and text. Nodes under it with tags of their own get their own panels. Check Include R/O points to show read-only points too, greyed out.');
  const surface = h('div', { class: 'dash-surface' }, panels, dashHint);
  // Full screen shows the dashboard's name and Exit full screen above the panels (the desktop's FullScreenBar).
  const fullTitle = h('div', { class: 'dash-full-title' });
  const fullBar = h('div', { class: 'dash-full-bar', hidden: true }, fullTitle,
    btn('Exit full screen', { icon: 'close', title: 'Leave full screen (Esc)', onclick: () => toggleFullScreen() }));
  const dashMain = h('div', { class: 'dash-main' }, fullBar, surface);
  const toggleFullScreen = () => {
    if (document.fullscreenElement === dashMain) document.exitFullscreen().catch(showError);
    else dashMain.requestFullscreen().catch(showError);
  };
  const onFullScreen = () => { fullBar.hidden = document.fullscreenElement !== dashMain; };
  document.addEventListener('fullscreenchange', onFullScreen);
  const hsplit = h('div', { class: 'logic-vsplit' });
  hsplit.addEventListener('pointerdown', e => {
    e.preventDefault();
    const sx = e.clientX, start = side.getBoundingClientRect().width;
    drag(e, ev => { const v = Math.max(220, Math.min(700, start + ev.clientX - sx)); side.style.width = `${v}px`; store.set('sideWidth', v); });
  });
  const sideWidth = store.get('sideWidth', null);
  if (sideWidth) side.style.width = `${sideWidth}px`;

  const element = h('div', { class: 'dash' }, toolbar, h('div', { class: 'dash-body' }, side, hsplit, dashMain));

  // ---- Rendering ----

  function edited() {
    changed();
    buttons();
    renderTree();
    renderTagsHeader();
    renderLogic();
    renderPanels();
  }

  function buttons() {
    const n = node(), d = dashboard();
    nodeButtons.child.disabled = nodeButtons.rename.disabled = nodeButtons.remove.disabled = nodeButtons.panel.disabled = !n;
    assignBtn.disabled = !n;
    unassignBtn.disabled = !n || !view.tag;
    attachBtn.disabled = !n;
    valuesBtn.disabled = openBtn.disabled = detachBtn.disabled = !view.logic;
    renameBtn.disabled = deleteBtn.disabled = readOnlyBox.disabled = exportDashBtn.disabled = !d;
    nodeButtons.export.disabled = !app.doc.equipment.length;
    readOnlyBox.checked = !!d?.includeReadOnly;
    fullTitle.textContent = d?.name || '';
  }

  function fillDashboards() {
    if (!dashboard()) view.dashboardId = app.doc.dashboards[0]?.id || null;
    clear(dashBox);
    if (!app.doc.dashboards.length) dashBox.append(h('option', { value: '', disabled: true }, 'No dashboards'));
    for (const d of app.doc.dashboards) dashBox.append(h('option', { value: d.id }, d.name));
    dashBox.value = view.dashboardId || '';
    buttons();
  }

  function renderTree() {
    clear(tree);
    treeHint.hidden = app.doc.equipment.length > 0;
    const add = (nodes, depth) => {
      for (const n of nodes) {
        const open = !collapsed.has(n.id);
        const chev = h('span', { class: 'chev' }, n.children.length ? icon(open ? 'down' : 'right') : null);
        chev.addEventListener('pointerdown', e => e.stopPropagation());
        chev.addEventListener('click', e => { e.stopPropagation(); if (open) collapsed.add(n.id); else collapsed.delete(n.id); renderTree(); });
        const row = h('div', { class: 'eq-node' + (n.id === view.nodeId ? ' selected' : ''), title: 'Drag onto the dashboard to add a simulation panel, or onto another node to move it there', style: { paddingLeft: `${8 + depth * 16}px` } },
          chev, h('span', { class: 'name' }, n.name), h('span', { class: 'caption' }, summary(n)));
        row.addEventListener('pointerdown', e => { if (e.button === 0) startNodeDrag(e, n); });
        row.dataset.id = n.id;
        tree.append(row);
        if (open) add(n.children, depth + 1);
      }
    };
    add(app.doc.equipment, 0);
  }

  function renderTagsHeader() {
    const n = node();
    tagsHeader.textContent = n ? `ASSIGNED TAGS · ${n.name.toUpperCase()}` : 'ASSIGNED TAGS';
  }

  // Rows of the logic list, so status dots and summaries update without rebuilding it.
  let logicRows = [];

  function renderLogic() {
    const n = node();
    logicHeader.textContent = n ? `LOGIC · ${n.name.toUpperCase()}` : 'LOGIC';
    const list = logicOf(n);
    if (view.logic && !list.includes(view.logic)) view.logic = null;
    clear(logicList);
    logicRows = [];
    for (const inst of list) {
      const dot = h('span', { class: 'iv-status ok' });
      const sum = h('div', { class: 'caption' });
      const row = h('div', { class: 'eq-logic-row' + (inst === view.logic ? ' selected' : '') }, dot,
        h('div', { class: 'texts' }, h('div', { class: 'name' }, inst.name, h('span', { class: 'prog' }, `  ·  ${programOf(inst).name}`)), sum));
      row.addEventListener('click', () => { view.logic = inst; renderLogic(); buttons(); });
      row.addEventListener('dblclick', () => editLogic(inst).catch(showError));
      logicList.append(row);
      logicRows.push({ inst, row, dot, sum });
    }
    logicHint.textContent = n && !list.length ? 'No logic attached. Attach a logic program to simulate this equipment, then fill in its parameters.' : '';
    logicHint.hidden = !logicHint.textContent;
    liveLogic();
  }

  function liveLogic() {
    for (const r of logicRows) {
      const p = programOf(r.inst);
      if (!p) continue;
      const c = checkInstance(p, r.inst);
      r.dot.classList.toggle('bad', !c.ok);
      r.row.title = c.ok ? 'All values are valid and every tag is found' : c.describe();
      const s = instanceSummary(p, r.inst, c);
      if (r.sum.textContent !== s) r.sum.textContent = s;
    }
  }

  function selectNode(n) {
    view.nodeId = n?.id || null;
    view.tag = null;
    renderTree();
    renderTagsHeader();
    renderLogic();
    grid.refresh();
    buttons();
  }

  // Controls on the shown panels, so live values update without rebuilding them.
  let controls = [];
  // Selected panels (by id): a click, Shift/Ctrl+click or a box dragged across them; Delete removes them.
  const selected = new Set();
  let anchorId = null;
  const selectedPanels = () => dashboard()?.panels.filter(p => selected.has(p.id)) || [];
  function selectPanels(list) {
    selected.clear();
    for (const p of list) selected.add(p.id);
    for (const el of panels.children) el.classList.toggle('selected', selected.has(el.dataset.id));
  }

  /** Removes panels from the dashboard (Delete, or the panel's Remove); asks first when there is more than one. */
  async function removePanels(list) {
    const d = dashboard();
    if (!d || !list.length) return;
    if (list.length > 1 && !await confirmBox('Confirm', `Remove ${list.length} panels from '${d.name}'?`, 'Yes', 'No')) return;
    d.panels = d.panels.filter(p => !list.includes(p));
    for (const p of list) selected.delete(p.id);
    changed();
    renderPanels();
  }

  // Without Include R/O points a tag that becomes writable, or stops being, comes onto its panel or leaves it.
  let shownWritable = '';
  const writableKey = d => (d.includeReadOnly ? '' : [...walk(app.doc.equipment)].flatMap(x => x.node.tags).map(t => isWritable(t) ? '1' : '0').join(''));

  function renderPanels() {
    clear(panels);
    controls = [];
    const d = dashboard();
    dashHint.hidden = !!d?.panels.length;
    if (!d) return;
    for (const id of [...selected]) if (!d.panels.some(p => p.id === id)) selected.delete(id);
    const readOnly = !!d.includeReadOnly;
    shownWritable = writableKey(d);
    for (const p of d.panels) {
      const n = findNode(p.nodeId);
      const path = n ? parentPath(n) : '';
      const close = h('button', { type: 'button', class: 'btn icon-only panel-close', title: 'Remove panel' }, icon('close'));
      close.addEventListener('click', () => removePanels([p]).catch(showError));
      const el = h('div', { class: 'dash-panel' + (selected.has(p.id) ? ' selected' : '') },
        h('div', { class: 'panel-head' }, h('div', { class: 'texts' }, h('div', { class: 'panel-title' }, n?.name || 'Missing node'), path ? h('div', { class: 'caption' }, path) : null), close));
      el.dataset.id = p.id;
      // Nodes below with a panel of their own on this dashboard are left out: that panel shows their tags.
      const ownPanels = new Set(d.panels.filter(x => x !== p).map(x => x.nodeId));
      const sections = n ? panelSections(n, readOnly, ownPanels, p, isWritable) : [];
      const shown = sections.flatMap(s => s.inputs.map(t => t.reference));
      if (!sections.length) el.append(h('div', { class: 'caption panel-empty' }, readOnly ? 'No tags. Assign tags to this node, or the nodes under it.' : 'No writable points. Assign tags to this node, or the nodes under it, as inputs.'));
      for (const s of sections) {
        if (s.heading) el.append(h('div', { class: 'panel-section' }, s.heading));
        for (const t of s.inputs) el.append(control(t, p, shown));
      }
      el.addEventListener('pointerdown', e => { if (e.button === 0 && !e.target.closest('input, button, .panel-input')) panelPressed(e, p); });
      // Right-click: the panel's context menu, like the desktop's.
      el.addEventListener('contextmenu', e => {
        if (e.target.closest('input')) return;
        e.preventDefault();
        if (e.target.closest('.panel-input')) return;
        const many = selected.has(p.id) ? selectedPanels() : [p];
        const hidden = p.hidden?.length || 0;
        openMenu({ x: e.clientX, y: e.clientY }, [
          { label: many.length > 1 ? `Remove ${many.length} panels` : 'Remove panel', action: () => removePanels(many).catch(showError) },
          ...(hidden ? [{ label: `Show removed items (${hidden})`, action: () => { p.hidden = []; changed(); renderPanels(); } }] : []),
        ]);
      });
      panels.append(el);
    }
    live();
  }

  /** A click on a panel selects it: Ctrl+click adds or removes it, Shift+click selects a range. Dragging moves the selected panels. */
  function panelPressed(e, p) {
    const d = dashboard();
    if (!d) return;
    e.preventDefault();
    surface.focus();
    let clicked = null;
    if (e.ctrlKey || e.metaKey) {
      selectPanels(selected.has(p.id) ? selectedPanels().filter(x => x !== p) : [...selectedPanels(), p]);
      anchorId = p.id;
    } else if (e.shiftKey && d.panels.some(x => x.id === anchorId)) {
      const a = d.panels.findIndex(x => x.id === anchorId), b = d.panels.indexOf(p);
      selectPanels(d.panels.slice(Math.min(a, b), Math.max(a, b) + 1));
    } else {
      // A click on one of several selected panels keeps them selected for a drag; on release it selects just that one.
      if (selected.has(p.id)) clicked = p;
      else selectPanels([p]);
      anchorId = p.id;
    }
    const moving = selectedPanels();
    if (!moving.length) return;
    let ghost = null;
    const sx = e.clientX, sy = e.clientY;
    drag(e, ev => {
      if (!ghost && Math.hypot(ev.clientX - sx, ev.clientY - sy) < 4) return;
      if (!ghost) { ghost = h('div', { class: 'drag-ghost' }, moving.length === 1 ? (findNode(moving[0].nodeId)?.name || 'Missing node') : `${moving.length} panels`); document.body.append(ghost); }
      ghost.style.left = `${ev.clientX + 12}px`;
      ghost.style.top = `${ev.clientY + 8}px`;
      document.body.style.cursor = 'move';
      showMark(panelDropAt(ev)?.mark);
    }, ev => {
      document.body.style.cursor = '';
      showMark(null);
      if (!ghost) { if (clicked) selectPanels([clicked]); return; }
      ghost.remove();
      const drop = panelDropAt(ev);
      if (!drop) return;
      const before = [...d.panels];
      moveTo(d.panels, moving, drop.index);
      if (before.every((x, i) => x === d.panels[i])) return;
      changed();
      renderPanels();
    });
  }

  const inside = (ev, el) => { const r = el.getBoundingClientRect(); return ev.clientX >= r.left && ev.clientX < r.right && ev.clientY >= r.top && ev.clientY < r.bottom; };

  /** Where dragged panels go: before the panel under the pointer, or after it past its middle; else at the end. */
  function panelDropAt(ev) {
    if (!inside(ev, surface)) return null;
    const els = [...panels.children];
    for (const el of els) {
      if (!inside(ev, el)) continue;
      const r = el.getBoundingClientRect();
      const after = ev.clientX > r.left + r.width / 2;
      return { index: els.indexOf(el) + (after ? 1 : 0), mark: { x: after ? r.right + 4 : r.left - 8, y: r.top, w: 3, h: r.height } };
    }
    if (!els.length) return { index: 0, mark: null };
    const r = els[els.length - 1].getBoundingClientRect();
    return { index: els.length, mark: { x: r.right + 4, y: r.top, w: 3, h: r.height } };
  }

  // Where a dragged panel or item lands.
  const dropMark = h('div', { class: 'drop-mark', hidden: true });
  document.body.append(dropMark);
  function showMark(m) {
    dropMark.hidden = !m;
    if (!m) return;
    Object.assign(dropMark.style, { left: `${m.x}px`, top: `${m.y}px`, width: `${m.w}px`, height: `${m.h}px` });
  }

  /** Pressing an item's name starts dragging it to another place on its panel. */
  function itemPressed(e, p, shown, ref, label) {
    e.preventDefault();
    e.stopPropagation();
    let ghost = null;
    const sx = e.clientX, sy = e.clientY;
    const panelEl = e.currentTarget.closest('.dash-panel');
    const dropAt = ev => {
      const target = document.elementFromPoint(ev.clientX, ev.clientY)?.closest('.panel-input');
      if (!target || target.closest('.dash-panel') !== panelEl) return null;
      const r = target.getBoundingClientRect();
      const after = ev.clientY > r.top + r.height / 2;
      return { ref: target.dataset.ref, after, mark: { x: r.left, y: after ? r.bottom + 1 : r.top - 4, w: r.width, h: 3 } };
    };
    drag(e, ev => {
      if (!ghost && Math.hypot(ev.clientX - sx, ev.clientY - sy) < 4) return;
      if (!ghost) { ghost = h('div', { class: 'drag-ghost' }, label); document.body.append(ghost); }
      ghost.style.left = `${ev.clientX + 12}px`;
      ghost.style.top = `${ev.clientY + 8}px`;
      document.body.style.cursor = 'move';
      showMark(dropAt(ev)?.mark);
    }, ev => {
      document.body.style.cursor = '';
      showMark(null);
      if (!ghost) return;
      ghost.remove();
      const drop = dropAt(ev);
      if (!drop || drop.ref === ref) return;
      const before = JSON.stringify(p.order || []);
      moveItem(p, shown, ref, drop.ref, drop.after);
      if (JSON.stringify(p.order || []) === before) return;
      changed();
      renderPanels();
    });
  }

  // Pressing the dashboard's empty space starts a selection box; without Shift or Ctrl it clears the selection.
  const selectBox = h('div', { class: 'select-box', hidden: true });
  surface.append(selectBox);
  surface.tabIndex = 0;
  surface.addEventListener('pointerdown', e => {
    if (e.button !== 0 || e.target.closest('.dash-panel') || e.offsetX > surface.clientWidth) return;
    e.preventDefault();
    surface.focus();
    const add = e.ctrlKey || e.shiftKey || e.metaKey;
    const start = add ? selectedPanels() : [];
    if (!add) selectPanels([]);
    const sx = e.clientX, sy = e.clientY;
    drag(e, ev => {
      const box = { left: Math.min(sx, ev.clientX), top: Math.min(sy, ev.clientY), right: Math.max(sx, ev.clientX), bottom: Math.max(sy, ev.clientY) };
      const r = surface.getBoundingClientRect();
      selectBox.hidden = false;
      Object.assign(selectBox.style, { left: `${box.left - r.left + surface.scrollLeft - 1}px`, top: `${box.top - r.top + surface.scrollTop - 1}px`, width: `${box.right - box.left}px`, height: `${box.bottom - box.top}px` });
      const d = dashboard();
      const touched = [...panels.children].filter(el => { const b = el.getBoundingClientRect(); return b.left < box.right && b.right > box.left && b.top < box.bottom && b.bottom > box.top; })
        .map(el => d?.panels.find(p => p.id === el.dataset.id)).filter(Boolean);
      selectPanels([...new Set([...start, ...touched])]);
    }, () => { selectBox.hidden = true; });
  });
  // Delete removes the selected panels.
  surface.addEventListener('keydown', e => {
    if (e.key !== 'Delete' || e.ctrlKey || e.shiftKey || e.altKey || e.target.closest('input')) return;
    const list = selectedPanels();
    if (!list.length) return;
    e.preventDefault();
    removePanels(list).catch(showError);
  });

  function control(tag, panel, shown) {
    const r = resolveRef(tag.reference);
    const display = r?.display || displayRef(tag.reference);
    const row = h('div', { class: 'panel-row' });
    const problem = h('div', { class: 'panel-problem' });
    // A read-only point (Include R/O points: an output, or a tag that can't be written) is greyed out: it shows the
    // value but isn't written.
    const output = tag.direction === 'Output';
    const readOnly = output || (!!r && !(r.writable && r.writeable));
    const label = h('span', { class: 'panel-label' + (readOnly ? ' readonly' : ''), title: r ? `${display} · ${r.dataType}${readOnly ? ' · Read-only' : ''}` : `No tag '${display}'` }, inputLabel(tag, display));
    const c = { reference: tag.reference, display, output, readOnly, problem, writeError: null, input: null, sw: null, text: null };
    const write = async value => {
      if (readOnly) return;
      const now = resolveRef(tag.reference);
      try { if (!now) throw new Error('The tag is unavailable.'); await now.write(value); c.writeError = null; } catch (e) { c.writeError = e?.message || String(e); }
      update(c, true);
    };
    if (!r) row.append(label, h('span', { class: 'panel-missing', title: `No tag '${display}'` }, 'Missing tag'));
    else if (r.dataType === 'Bool') {
      c.sw = h('input', { type: 'checkbox', class: 'sw' });
      c.text = h('span', { class: 'sw-text' }, 'Off');
      c.sw.addEventListener('change', () => { c.text.textContent = c.sw.checked ? 'On' : 'Off'; write(c.sw.checked ? 'true' : 'false'); });
      row.append(label, h('label', { class: 'switch' }, c.sw, c.text));
    } else {
      c.input = textbox('', { class: 'tb mono panel-field' });
      c.input.addEventListener('keydown', e => {
        if (e.key === 'Enter') { e.preventDefault(); commit(); c.input.select(); }
        else if (e.key === 'Escape') { e.preventDefault(); c.input.value = c.shown ?? ''; c.input.select(); }
      });
      const commit = () => { const v = c.input.value.trim(); if (v !== (c.shown ?? '')) { c.shown = v; write(v); } };
      c.input.addEventListener('change', commit);
      row.append(label, c.input);
    }
    controls.push(c);
    const item = h('div', { class: 'panel-input' }, row, problem);
    item.dataset.ref = tag.reference;
    // Drag an item (by its name, not its control) to rearrange it; right-click to remove it from the panel.
    item.addEventListener('pointerdown', e => { if (e.button === 0 && !e.target.closest('input, .switch')) itemPressed(e, panel, shown, tag.reference, label.textContent); });
    item.addEventListener('contextmenu', e => {
      if (e.target.closest('input')) return;
      e.preventDefault();
      openMenu({ x: e.clientX, y: e.clientY }, [{ label: 'Remove from panel', action: () => {
        panel.hidden ||= [];
        if (!panel.hidden.some(r => r.toLowerCase() === tag.reference.toLowerCase())) panel.hidden.push(tag.reference);
        changed();
        renderPanels();
      } }]);
    });
    return item;
  }

  function update(c, force = false) {
    const r = resolveRef(c.reference);
    const editable = !c.readOnly && !!r && r.writable;
    // A read-only point is greyed out, which already says it can't be written.
    const why = c.writeError || (!r ? `No tag '${c.display}'` : c.readOnly || editable ? null : r.error || 'The tag is read-only.');
    c.problem.textContent = why || '';
    c.problem.hidden = !why;
    const target = c.sw || c.input;
    if (!target) return;
    target.disabled = !editable;
    target.title = why || '';
    if (!r || r.value == null) return;
    if (c.input) {
      if (document.activeElement === c.input && !force) return;
      c.shown = r.value;
      if (c.input.value !== r.value) c.input.value = r.value;
    } else {
      const on = /^(true|1)$/i.test(String(r.value));
      if (c.sw.checked !== on) c.sw.checked = on;
      c.text.textContent = on ? 'On' : 'Off';
    }
  }

  function live() {
    const d = dashboard();
    if (d && writableKey(d) !== shownWritable) renderPanels();
    for (const c of controls) update(c);
    grid.update();
    liveLogic();
  }

  function rebuild() {
    if (view.nodeId && !node()) view.nodeId = null;
    fillDashboards();
    renderTree();
    renderTagsHeader();
    grid.refresh();
    renderLogic();
    renderPanels();
    buttons();
  }

  // ---- Dragging a node onto the dashboard, or onto another node to move it there ----

  function startNodeDrag(e, n) {
    selectNode(n);
    const sx = e.clientX, sy = e.clientY;
    let ghost = null;
    // The node row under the pointer (the node goes under it), or null for the tree's empty space.
    const targetRow = ev => document.elementFromPoint(ev.clientX, ev.clientY)?.closest('.eq-node');
    const showTarget = row => { for (const r of tree.children) r.classList.toggle('drop-target', r === row && r.dataset.id !== n.id); };
    drag(e, ev => {
      if (!ghost && Math.hypot(ev.clientX - sx, ev.clientY - sy) < 4) return;
      if (!ghost) { ghost = h('div', { class: 'drag-ghost' }, n.name); document.body.append(ghost); }
      ghost.style.left = `${ev.clientX + 12}px`;
      ghost.style.top = `${ev.clientY + 8}px`;
      const onSurface = inside(ev, surface), onTree = inside(ev, tree);
      ghost.style.opacity = onSurface || onTree ? '0.95' : '0.55';
      surface.classList.toggle('drop', onSurface);
      showTarget(onTree ? targetRow(ev) : null);
      document.body.style.cursor = onSurface || onTree ? 'copy' : 'no-drop';
    }, ev => {
      document.body.style.cursor = '';
      surface.classList.remove('drop');
      showTarget(null);
      if (!ghost) return;
      ghost.remove();
      if (inside(ev, surface)) {
        const target = document.elementFromPoint(ev.clientX, ev.clientY)?.closest('.dash-panel');
        addPanel(n, target ? [...panels.children].indexOf(target) : -1);
      } else if (inside(ev, tree)) {
        const row = targetRow(ev);
        const parent = row ? findNode(row.dataset.id) : null;
        if (parent !== n) moveNode(n, parent).catch(showError);
      }
    });
  }

  /**
   * Moves node n under parent (null: to the top level). A node can't go under itself or a node below it, nor next to a
   * node with its name.
   */
  async function moveNode(n, parent) {
    if (parentOf(n) === parent) return;
    for (let p = parent; p; p = parentOf(p)) if (p === n) return;
    const list = parent ? parent.children : app.doc.equipment;
    if (list.some(x => x.name.toLowerCase() === n.name.toLowerCase())) {
      await alertBox('Move node', `There is already a node named '${n.name}' under ${parent?.name ?? 'the top level'}.`);
      return;
    }
    const from = siblingsOf(n);
    from.splice(from.indexOf(n), 1);
    list.push(n);
    if (parent) collapsed.delete(parent.id);
    view.nodeId = n.id;
    edited();
  }

  // ---- Export and import ----

  const importText = r => {
    let text = `Imported ${count(r.nodes, 'node')} and ${count(r.tags, 'tag')} into the equipment model.`;
    if (r.skipped) text += ` Skipped ${count(r.skipped, 'tag')} already assigned to its node.`;
    return text;
  };

  function exportEquipment(json) {
    saveText(writeEquipment(app.doc.equipment, json), json ? 'equipment.json' : 'equipment.csv', json ? 'application/json' : 'text/csv');
  }

  /** Import…: adds an equipment file's nodes and tags to the model; nodes at the same path are reused. */
  async function importEquipment() {
    const file = await pickFile('.csv,.json,text/csv,application/json');
    if (!file) return;
    let result;
    try { result = readEquipment(app.doc.equipment, await file.text()); } catch (e) { await alertBox('Import equipment', e.message); return; }
    edited();
    await alertBox('Import equipment', importText(result));
  }

  function exportDashboard(json) {
    const d = dashboard();
    if (d) saveText(writeDashboard(app.doc.equipment, d, json), `${d.name}.${json ? 'json' : 'csv'}`, json ? 'application/json' : 'text/csv');
  }

  /** Import…: adds a dashboard from a file; its panels find their nodes by path. */
  async function importDashboard() {
    const file = await pickFile('.csv,.json,text/csv,application/json');
    if (!file) return;
    let read;
    try { read = readDashboard(app.doc.equipment, await file.text()); } catch (e) { await alertBox('Import dashboard', e.message); return; }
    const d = read.dashboard;
    if (app.doc.dashboards.some(x => x.name.toLowerCase() === d.name.toLowerCase())) d.name = uniqueName(d.name, app.doc.dashboards.map(x => x.name), 2);
    app.doc.dashboards.push(d);
    changed();
    openDashboard(d.id);
    let text = `Imported dashboard '${d.name}' with ${count(d.panels.length, 'panel')}.`;
    if (read.skipped) text += ` Skipped ${count(read.skipped, 'panel')} whose node isn't in the equipment model.`;
    await alertBox('Import dashboard', text);
  }

  // ---- Editing ----

  async function askName(title, initial, list, renaming, noun, here = '') {
    let message = '';
    for (;;) {
      const name = await promptBox(title, message, initial);
      if (name == null) return null;
      if (!name) message = `A ${noun} needs a name.`;
      else if (list.some(x => x !== renaming && x.name.toLowerCase() === name.toLowerCase())) message = `There is already a ${noun} named '${name}'${here}.`;
      else return name;
      initial = name;
    }
  }

  async function addNode(parent) {
    const list = parent ? parent.children : app.doc.equipment;
    const name = await askName('New node', uniqueName('Node', list.map(n => n.name)), list, null, 'node', ' here');
    if (!name) return;
    const n = { id: newId(12), name, description: '', children: [], tags: [], logic: [] };
    list.push(n);
    if (parent) collapsed.delete(parent.id);
    view.nodeId = n.id;
    view.tag = null;
    grid.refresh();
    edited();
    buttons();
  }

  async function renameNode() {
    const n = node();
    if (!n) return;
    const name = await askName('Rename node', n.name, siblingsOf(n), n, 'node', ' here');
    if (!name) return;
    n.name = name;
    edited();
  }

  async function removeNode() {
    const n = node();
    if (!n) return;
    const all = [...walk([n])].map(x => x.node);
    const logic = new Set(all.flatMap(logicOf));
    if ((n.children.length || n.tags.length || logic.size) &&
        !await confirmBox('ProtoSim', `Delete node '${n.name}' and everything under it? Dashboard panels and logic attached to these nodes are removed too.`, 'Yes')) return;
    const list = siblingsOf(n);
    const parent = parentOf(n);
    const index = list.indexOf(n);
    list.splice(index, 1);
    if (logic.size) app.doc.logicInstances = app.doc.logicInstances.filter(i => !logic.has(i));
    const gone = new Set(all.map(x => x.id));
    for (const d of app.doc.dashboards) d.panels = d.panels.filter(p => !gone.has(p.nodeId));
    const next = list.length ? list[Math.min(index, list.length - 1)] : parent;
    view.nodeId = next?.id || null;
    view.tag = null;
    grid.refresh();
    edited();
    buttons();
  }

  async function assignTags() {
    const n = node();
    if (!n) return;
    const assigned = new Set(n.tags.map(t => displayRef(t.reference).toLowerCase()));
    const refs = projectTags().filter(t => !assigned.has(t.display.toLowerCase())).map(t => ({ ref: t.ref, display: t.display }));
    const chosen = await pickTags(`Assign tags to ${n.name}`, refs);
    if (!chosen?.length) return;
    for (const ref of chosen) {
      // A tag that can't be written (a read-only remote tag) is an output; everything else starts as an input.
      const r = resolveRef(ref);
      n.tags.push({ reference: ref, direction: r && !r.writable ? 'Output' : 'Input', label: '' });
    }
    grid.refresh();
    edited();
  }

  function unassignTag() {
    const n = node();
    if (!n || !view.tag) return;
    n.tags.splice(n.tags.indexOf(view.tag), 1);
    view.tag = null;
    grid.refresh();
    edited();
    buttons();
  }

  // ---- Logic ----

  /**
   * Attaches an instance of program p (null: a new program) to the selected node, named after the node. A program
   * with parameters opens the values window so they can be filled in; a new one opens in the logic designer.
   */
  async function attachLogic(p) {
    const n = node();
    if (!n) return;
    const created = !p;
    if (!p) {
      const name = await askName('New program', uniqueName('Program', app.doc.logic.map(x => x.name)), app.doc.logic, null, 'program');
      if (!name) return;
      p = { id: newId(12), name, enabled: true, description: '', parameters: [], blocks: [], wires: [] };
      app.doc.logic.push(p);
    }
    const used = new Set(app.doc.logicInstances.filter(i => i.programId === p.id).map(i => i.name.toLowerCase()));
    let name = n.name;
    for (let k = 2; used.has(name.toLowerCase()); k++) name = `${n.name} ${k}`;
    const inst = { id: newId(12), name, programId: p.id, enabled: true, arguments: {} };
    app.doc.logicInstances.push(inst);
    (n.logic ||= []).push(inst.id);
    view.logic = inst;
    changed({ structure: true });
    if (created) openLogic(inst);
    else if (p.parameters.length) await editLogic(inst);
  }

  async function editLogic(inst) {
    const p = inst && programOf(inst);
    if (!p) return;
    await instanceValues(p, inst, liveLogic);
    renderLogic();
  }

  function openLogic(inst) {
    const p = inst && programOf(inst);
    if (p) onOpenProgram?.(p, inst);
  }

  async function detachLogic() {
    const n = node(), inst = view.logic;
    if (!n || !inst) return;
    if (!await confirmBox('ProtoSim', `Remove '${inst.name}' (${programOf(inst).name}) from ${n.name}? The instance and its values are deleted; the program stays.`, 'Yes')) return;
    n.logic = (n.logic || []).filter(id => id !== inst.id);
    app.doc.logicInstances = app.doc.logicInstances.filter(i => i !== inst);
    view.logic = null;
    changed({ structure: true });
  }

  function openDashboard(id) {
    view.dashboardId = id || null;
    store.set('selected', view.dashboardId);
    fillDashboards();
    renderPanels();
  }

  async function addDashboard() {
    const name = await askName('New dashboard', uniqueName('Dashboard', app.doc.dashboards.map(d => d.name)), app.doc.dashboards, null, 'dashboard');
    if (!name) return;
    const d = { id: newId(12), name, panels: [] };
    app.doc.dashboards.push(d);
    changed();
    openDashboard(d.id);
  }

  async function renameDashboard() {
    const d = dashboard();
    if (!d) return;
    const name = await askName('Rename dashboard', d.name, app.doc.dashboards, d, 'dashboard');
    if (!name) return;
    d.name = name;
    changed();
    fillDashboards();
  }

  async function deleteDashboard() {
    const d = dashboard();
    if (!d) return;
    if (d.panels.length && !await confirmBox('ProtoSim', `Delete dashboard '${d.name}' and its ${d.panels.length} panel(s)?`, 'Yes')) return;
    const index = app.doc.dashboards.indexOf(d);
    app.doc.dashboards.splice(index, 1);
    changed();
    openDashboard(app.doc.dashboards[Math.min(index, app.doc.dashboards.length - 1)]?.id || null);
  }

  /**
   * Adds panels for the node before the panel at index (-1: at the end): one for the node and one for each node below
   * it with tags of its own (panelNodes), so the node's panel keeps only the tags no child panel shows. Creates a
   * dashboard when there is none. A node already on the dashboard isn't added twice.
   */
  function addPanel(n, index) {
    let d = dashboard();
    if (!d) {
      d = { id: newId(12), name: uniqueName('Dashboard', app.doc.dashboards.map(x => x.name)), panels: [] };
      app.doc.dashboards.push(d);
      view.dashboardId = d.id;
      store.set('selected', d.id);
      fillDashboards();
    }
    const ids = panelNodes(n, !!d.includeReadOnly, isWritable).map(x => x.id).filter(id => !d.panels.some(p => p.nodeId === id));
    if (!ids.length) return;
    if (index < 0 || index > d.panels.length) index = d.panels.length;
    d.panels.splice(index, 0, ...ids.map(id => ({ id: newId(12), nodeId: id })));
    changed();
    renderPanels();
  }

  // Tags, devices or the whole project changed elsewhere: generate the panels again.
  const onStructure = () => rebuild();
  on('structure', onStructure);
  on('refs-rewritten', onStructure);
  rebuild();

  return {
    element,
    live,
    dispose: () => {
      off('structure', onStructure);
      off('refs-rewritten', onStructure);
      document.removeEventListener('fullscreenchange', onFullScreen);
      if (document.fullscreenElement === dashMain) document.exitFullscreen().catch(() => {});
    },
  };
}
