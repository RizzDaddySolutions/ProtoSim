// The Equipment and dashboards page, laid out like the desktop's Views/DashboardView.axaml: the dashboard toolbar, the
// equipment model and the selected node's assigned tags on the left, and the dashboard on the right. Dragging a node
// onto the dashboard adds a simulation panel with a control for each input under it (a switch for Bool tags, a field
// for numbers and text). Outputs are left out, since they can't be written. The panel rules match ProtoSim.Core's
// EquipmentTree.PanelSections. Logic programs (templates) can be attached to a node as instances, with their
// parameters filled in for it.

import { h, clear, icon, btn, combo, textbox, showError, confirmBox, promptBox, dialog, newId, drag, openMenu, dropButton } from './ui.js';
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

/** The node's own inputs, then one section per node below it that has inputs, headed by its path ("Pump 1 / Motor"). */
function panelSections(node) {
  const sections = [];
  const add = (n, heading) => {
    const inputs = n.tags.filter(t => t.direction === 'Input' && t.reference);
    if (inputs.length) sections.push({ heading, inputs });
    for (const c of n.children) add(c, heading ? `${heading} / ${c.name}` : c.name);
  };
  add(node, '');
  return sections;
}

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

const uniqueName = (base, used) => { const set = new Set(used.map(x => x.toLowerCase())); for (let i = 1; ; i++) if (!set.has(`${base} ${i}`.toLowerCase())) return `${base} ${i}`; };

/** Assign tags (the desktop's TagPickerWindow.PickMany): a filter box and a check box per tag. */
async function pickTags(title, refs) {
  const filter = textbox('', { placeholder: 'Filter: type part of a device or tag name' });
  const list = h('div', { class: 'choice-list pick-many', style: { height: '360px' } });
  const count = h('div', { class: 'caption', style: { alignSelf: 'center', marginRight: '12px' } });
  const checked = new Set();
  const choices = refs.map(r => ({ ...r, box: null }));
  let assign = null;
  const update = () => {
    const shown = list.children.length;
    count.textContent = `${checked.size} selected · ${shown} of ${refs.length} tags`;
    if (assign) assign.disabled = checked.size === 0;
  };
  const build = () => {
    clear(list);
    const words = filter.value.trim().toLowerCase().split(/\s+/).filter(Boolean);
    for (const c of choices.filter(x => words.every(w => x.display.toLowerCase().includes(w)))) {
      const box = h('input', { type: 'checkbox', class: 'chk', checked: checked.has(c.ref) });
      box.addEventListener('change', () => { if (box.checked) checked.add(c.ref); else checked.delete(c.ref); update(); });
      list.append(h('label', { class: 'mi check' }, box, h('span', null, c.display)));
    }
    update();
  };
  filter.addEventListener('input', build);
  build();
  // Laid out like the desktop dialog: the count, then Cancel and Assign at the bottom right.
  return dialog(title, [filter, list], [{ label: 'Cancel', value: null }, { label: 'Assign', value: () => [...checked], primary: true }], {
    cls: 'medium',
    onOpen: modal => {
      assign = modal.querySelector('.modal-actions .btn.accent');
      modal.querySelector('.modal-actions').prepend(count);
      update();
      filter.focus();
    },
  });
}

const programOf = inst => app.doc.logic.find(p => p.id === inst.programId) || null;
const findInstance = id => app.doc.logicInstances.find(i => i.id === id && programOf(i)) || null;
/** The node's attached logic that still exists (an instance can be deleted in the logic designer). */
const logicOf = n => (n?.logic || []).map(findInstance).filter(Boolean);

/** onOpenProgram(program, instance) shows a program in the logic designer. */
export function dashboardPage({ onOpenProgram } = {}) {
  const view = { nodeId: null, dashboardId: store.get('selected', null), tag: null, logic: null };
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
    h('span', { class: 'caption', style: { marginLeft: '12px' } }, 'Drag a node from the equipment model onto the dashboard to add its simulation panel.'));
  const [renameBtn, , deleteBtn] = toolbar.querySelectorAll('.btn');

  // ---- Left: equipment model and assigned tags ----
  const nodeButtons = {
    add: btn('Node', { icon: 'add', cls: 'small', title: 'Add a top-level node', onclick: () => addNode(null).catch(showError) }),
    child: btn('Child', { icon: 'add', cls: 'small', title: 'Add a node under the selected node', onclick: () => addNode(node()).catch(showError) }),
    rename: btn('', { icon: 'edit', cls: 'small', title: 'Rename the selected node', onclick: () => renameNode().catch(showError) }),
    remove: btn('', { icon: 'delete', cls: 'small', title: 'Delete the selected node and the nodes under it', onclick: () => removeNode().catch(showError) }),
    panel: btn('', { icon: 'right', cls: 'small', title: 'Add the selected node\'s panel to the dashboard (or drag the node onto it)', onclick: () => { const n = node(); if (n) addPanel(n, -1); } }),
  };
  const tree = h('div', { class: 'eq-tree' });
  const treeHint = h('div', { class: 'caption eq-hint' }, 'Add a node, then assign tags to it.');
  const tagsHeader = h('div', { class: 'sectionHeader eq-head' });
  const assignBtn = btn('Assign tags…', { icon: 'add', cls: 'small', title: 'Assign project tags to the selected node', onclick: () => assignTags().catch(showError) });
  const unassignBtn = btn('', { icon: 'delete', cls: 'small', title: 'Unassign the selected tag', onclick: () => unassignTag() });
  const grid = dataGrid([
    { header: 'Tag', width: 120, star: 1, render: (t, c) => { c.textContent = displayRef(t.reference); c.title = displayRef(t.reference); } },
    { header: 'Direction', width: 110, cls: 'combo', render: (t, c) => c.append(combo(DIRECTIONS, t.direction, v => { t.direction = v; edited(); }, { class: 'cb grid', title: 'Inputs get a control on dashboards; outputs are left out' })) },
    { header: 'Label', width: 84, render: (t, c) => { c.textContent = t.label || ''; }, edit: { get: t => t.label || '', set: (t, v) => { t.label = v.trim(); edited(); } } },
    { header: 'Type', width: 80, render: (t, c) => { c.textContent = resolveRef(t.reference)?.dataType || 'Missing'; } },
  ], {
    rows: () => node()?.tags || [],
    selection: 'single',
    onSelect: rows => { view.tag = rows[0] || null; buttons(); },
    empty: () => (!node() ? 'Select a node to see its tags.' : 'No tags assigned. Inputs become editable controls on dashboards; outputs are left out.'),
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
    h('div', { class: 'eq-tools' }, nodeButtons.add, nodeButtons.child, nodeButtons.rename, nodeButtons.remove, nodeButtons.panel),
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
    'Drag a node from the equipment model here to add a simulation panel. Each input gets a control: a switch for booleans and a field for numbers and text. Outputs are left out.');
  const surface = h('div', { class: 'dash-surface' }, panels, dashHint);
  const hsplit = h('div', { class: 'logic-vsplit' });
  hsplit.addEventListener('pointerdown', e => {
    e.preventDefault();
    const sx = e.clientX, start = side.getBoundingClientRect().width;
    drag(e, ev => { const v = Math.max(220, Math.min(700, start + ev.clientX - sx)); side.style.width = `${v}px`; store.set('sideWidth', v); });
  });
  const sideWidth = store.get('sideWidth', null);
  if (sideWidth) side.style.width = `${sideWidth}px`;

  const element = h('div', { class: 'dash' }, toolbar, h('div', { class: 'dash-body' }, side, hsplit, surface));

  // ---- Rendering ----

  function edited() {
    changed();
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
    renameBtn.disabled = deleteBtn.disabled = !d;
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
        const row = h('div', { class: 'eq-node' + (n.id === view.nodeId ? ' selected' : ''), title: 'Drag onto the dashboard to add a simulation panel', style: { paddingLeft: `${8 + depth * 16}px` } },
          chev, h('span', { class: 'name' }, n.name), h('span', { class: 'caption' }, summary(n)));
        row.addEventListener('pointerdown', e => { if (e.button === 0) startNodeDrag(e, n); });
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

  function renderPanels() {
    clear(panels);
    controls = [];
    const d = dashboard();
    dashHint.hidden = !!d?.panels.length;
    if (!d) return;
    for (const p of d.panels) {
      const n = findNode(p.nodeId);
      const path = n ? parentPath(n) : '';
      const remove = () => { d.panels.splice(d.panels.indexOf(p), 1); changed(); renderPanels(); };
      const close = h('button', { type: 'button', class: 'btn icon-only panel-close', title: 'Remove panel' }, icon('close'));
      close.addEventListener('click', remove);
      const el = h('div', { class: 'dash-panel' },
        h('div', { class: 'panel-head' }, h('div', { class: 'texts' }, h('div', { class: 'panel-title' }, n?.name || 'Missing node'), path ? h('div', { class: 'caption' }, path) : null), close));
      const sections = n ? panelSections(n) : [];
      if (!sections.length) el.append(h('div', { class: 'caption panel-empty' }, 'No inputs. Assign tags to this node, or the nodes under it, as inputs.'));
      for (const s of sections) {
        if (s.heading) el.append(h('div', { class: 'panel-section' }, s.heading));
        for (const t of s.inputs) el.append(control(t));
      }
      // Right-click: the panel's context menu, like the desktop's.
      el.addEventListener('contextmenu', e => {
        if (e.target.closest('input')) return;
        e.preventDefault();
        openMenu({ x: e.clientX, y: e.clientY }, [{ label: 'Remove panel', action: remove }]);
      });
      panels.append(el);
    }
    live();
  }

  function control(tag) {
    const r = resolveRef(tag.reference);
    const display = r?.display || displayRef(tag.reference);
    const row = h('div', { class: 'panel-row' });
    const problem = h('div', { class: 'panel-problem' });
    const label = h('span', { class: 'panel-label', title: r ? `${display} · ${r.dataType}` : `No tag '${display}'` }, inputLabel(tag, display));
    const c = { reference: tag.reference, display, problem, writeError: null, input: null, sw: null, text: null };
    const write = async value => {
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
    return h('div', { class: 'panel-input' }, row, problem);
  }

  function update(c, force = false) {
    const r = resolveRef(c.reference);
    const editable = !!r && r.writable;
    const why = c.writeError || (!r ? `No tag '${c.display}'` : editable ? null : r.error || 'The tag is read-only.');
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

  function live() { for (const c of controls) update(c); grid.update(); liveLogic(); }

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

  // ---- Dragging a node onto the dashboard ----

  function startNodeDrag(e, n) {
    selectNode(n);
    const sx = e.clientX, sy = e.clientY;
    let ghost = null;
    const over = ev => { const r = surface.getBoundingClientRect(); return ev.clientX >= r.left && ev.clientX < r.right && ev.clientY >= r.top && ev.clientY < r.bottom; };
    drag(e, ev => {
      if (!ghost && Math.hypot(ev.clientX - sx, ev.clientY - sy) < 4) return;
      if (!ghost) { ghost = h('div', { class: 'drag-ghost' }, n.name); document.body.append(ghost); }
      ghost.style.left = `${ev.clientX + 12}px`;
      ghost.style.top = `${ev.clientY + 8}px`;
      const inside = over(ev);
      ghost.style.opacity = inside ? '0.95' : '0.55';
      surface.classList.toggle('drop', inside);
      document.body.style.cursor = inside ? 'copy' : 'no-drop';
    }, ev => {
      document.body.style.cursor = '';
      surface.classList.remove('drop');
      if (!ghost) return;
      ghost.remove();
      if (!over(ev)) return;
      const target = document.elementFromPoint(ev.clientX, ev.clientY)?.closest('.dash-panel');
      addPanel(n, target ? [...panels.children].indexOf(target) : -1);
    });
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

  /** Adds a panel for the node before the panel at index (-1: at the end); creates a dashboard when there is none. */
  function addPanel(n, index) {
    let d = dashboard();
    if (!d) {
      d = { id: newId(12), name: uniqueName('Dashboard', app.doc.dashboards.map(x => x.name)), panels: [] };
      app.doc.dashboards.push(d);
      view.dashboardId = d.id;
      store.set('selected', d.id);
      fillDashboards();
    }
    if (d.panels.some(p => p.nodeId === n.id)) return;
    const panel = { id: newId(12), nodeId: n.id };
    if (index < 0 || index > d.panels.length) d.panels.push(panel);
    else d.panels.splice(index, 0, panel);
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
    dispose: () => { off('structure', onStructure); off('refs-rewritten', onStructure); },
  };
}
