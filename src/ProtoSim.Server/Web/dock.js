// Drag-and-drop docking for the browser client.
//
// The layout is a tree of splits ({ t: 'split', dir: 'row' | 'col', sizes, children }) and tab groups
// ({ t: 'tabs', ids, active }), plus floating windows ({ id, x, y, w, h }). Panels are persistent DOM elements that are
// moved between containers, so their state survives docking. Drag a tab (or a floating window's title bar) to see the
// drop zones: the sides or the middle of any group, or the edges of the window. Dropping elsewhere floats the panel.

const MIN_PX = 90;
const THRESHOLD = 6;
const EDGE = 0.28;
const ROOT_EDGE_PX = 26;

export class DockManager {
  constructor({ root, floatLayer, overlay, ghost, storageKey, defaultLayout, onChange }) {
    this.root = root;
    this.floatLayer = floatLayer;
    this.overlay = overlay;
    this.ghost = ghost;
    this.storageKey = storageKey;
    this.defaultLayout = defaultLayout;
    this.onChange = onChange;
    this.panels = new Map();
    this.layout = null;
    this.compass = document.createElement('div');
    this.compass.className = 'dock-compass';
    this.compass.hidden = true;
    for (const zone of ['none', 'top', 'none', 'left', 'center', 'right', 'none', 'bottom', 'none']) {
      const s = document.createElement('span');
      s.className = zone === 'none' ? 'none' : '';
      s.dataset.zone = zone;
      this.compass.append(s);
    }
    document.body.append(this.compass);
    window.addEventListener('resize', () => this.renderFloating());
  }

  /** home: { with: panelId, zone: 'center'|'top'|'bottom'|'left'|'right', side: 'left'|'right' } says where Dock puts it back. */
  register(id, title, element, home = {}) {
    element.classList.add('dock-panel');
    element.dataset.panel = id;
    this.panels.set(id, { id, title, element, home });
  }

  setTitle(id, title) {
    const p = this.panels.get(id);
    if (!p) return;
    p.title = title;
    for (const el of document.querySelectorAll(`[data-title-for="${CSS.escape(id)}"]`)) el.textContent = title;
  }

  // ---- Layout state ----

  load() {
    let layout = null;
    try { layout = JSON.parse(localStorage.getItem(this.storageKey) || 'null'); } catch { layout = null; }
    this.layout = this.sanitize(layout) || this.sanitize(structuredClone(this.defaultLayout));
    this.render();
  }

  reset() {
    this.layout = this.sanitize(structuredClone(this.defaultLayout));
    this.commit();
  }

  save() { localStorage.setItem(this.storageKey, JSON.stringify(this.layout)); }

  commit() {
    this.save();
    this.render();
    this.onChange?.();
  }

  sanitize(layout) {
    if (!layout || typeof layout !== 'object') return null;
    const seen = new Set();
    const clean = node => {
      if (!node || typeof node !== 'object') return null;
      if (node.t === 'tabs') {
        const ids = (Array.isArray(node.ids) ? node.ids : []).filter(id => this.panels.has(id) && !seen.has(id));
        ids.forEach(id => seen.add(id));
        if (!ids.length) return null;
        return { t: 'tabs', ids, active: ids.includes(node.active) ? node.active : ids[0] };
      }
      if (node.t === 'split' && (node.dir === 'row' || node.dir === 'col') && Array.isArray(node.children)) {
        const kids = [];
        const sizes = [];
        node.children.forEach((c, i) => {
          const k = clean(c);
          if (k) { kids.push(k); sizes.push(Number(node.sizes?.[i]) > 0 ? Number(node.sizes[i]) : 1); }
        });
        if (!kids.length) return null;
        if (kids.length === 1) return kids[0];
        const total = sizes.reduce((a, b) => a + b, 0);
        return { t: 'split', dir: node.dir, children: kids, sizes: sizes.map(s => s / total) };
      }
      return null;
    };
    const root = clean(layout.root);
    const floating = (Array.isArray(layout.floating) ? layout.floating : [])
      .filter(f => f && this.panels.has(f.id) && !seen.has(f.id) && (seen.add(f.id), true))
      .map(f => ({ id: f.id, x: +f.x || 80, y: +f.y || 80, w: Math.max(220, +f.w || 420), h: Math.max(140, +f.h || 360) }));
    return { root, floating };
  }

  // ---- Queries ----

  isVisible(id) { return this.isDocked(id) || this.isFloating(id); }
  isFloating(id) { return this.layout.floating.some(f => f.id === id); }
  isDocked(id) { return !!this.groupOf(id); }

  groupOf(id, node = this.layout.root) {
    if (!node) return null;
    if (node.t === 'tabs') return node.ids.includes(id) ? node : null;
    for (const c of node.children) { const g = this.groupOf(id, c); if (g) return g; }
    return null;
  }

  parentOf(target, node = this.layout.root) {
    if (!node || node.t !== 'split') return null;
    for (const c of node.children) {
      if (c === target) return node;
      const p = this.parentOf(target, c);
      if (p) return p;
    }
    return null;
  }

  /** Is the panel showing (docked as the active tab, or floating)? */
  isShowing(id) {
    if (this.isFloating(id)) return true;
    const g = this.groupOf(id);
    return !!g && g.active === id;
  }

  // ---- Commands ----

  activate(id) {
    const g = this.groupOf(id);
    if (g) {
      if (g.active !== id) { g.active = id; this.save(); this.updateGroup(g); this.onChange?.(); }
      return;
    }
    const i = this.layout.floating.findIndex(f => f.id === id);
    if (i >= 0) { this.layout.floating.push(...this.layout.floating.splice(i, 1)); this.renderFloating(); }
  }

  show(id) {
    if (this.isVisible(id)) { this.activate(id); return; }
    this.dockHome(id);
  }

  hide(id) {
    this.detach(id);
    this.commit();
  }

  toggle(id) { if (this.isVisible(id)) this.hide(id); else this.show(id); }

  float(id, rect) {
    const panel = this.panels.get(id);
    const current = panel.element.getBoundingClientRect();
    this.detach(id);
    const w = rect?.w ?? Math.min(Math.max(current.width || 420, 280), window.innerWidth - 40);
    const hgt = rect?.h ?? Math.min(Math.max(current.height || 360, 200), window.innerHeight - 80);
    this.layout.floating.push({ id, x: rect?.x ?? Math.max(20, (window.innerWidth - w) / 2), y: rect?.y ?? Math.max(50, (window.innerHeight - hgt) / 3), w, h: hgt });
    this.commit();
  }

  dockHome(id) {
    const home = this.panels.get(id).home || {};
    this.detach(id);
    const buddy = home.with && this.groupOf(home.with);
    if (buddy) this.insertAtGroup(id, buddy, home.zone || 'center');
    else this.insertAtRoot(id, home.side || 'right');
    this.layout.floating = this.layout.floating.filter(f => f.id !== id);
    this.commit();
  }

  /** Removes a panel from wherever it is, collapsing groups and splits that become empty. */
  detach(id) {
    this.layout.floating = this.layout.floating.filter(f => f.id !== id);
    const g = this.groupOf(id);
    if (!g) return;
    g.ids = g.ids.filter(x => x !== id);
    if (g.active === id) g.active = g.ids[0];
    if (!g.ids.length) this.removeNode(g);
  }

  removeNode(node) {
    const parent = this.parentOf(node);
    if (!parent) { this.layout.root = null; return; }
    const i = parent.children.indexOf(node);
    parent.children.splice(i, 1);
    const [freed] = parent.sizes.splice(i, 1);
    const neighbour = Math.min(i, parent.sizes.length - 1);
    parent.sizes[neighbour] += freed;
    if (parent.children.length === 1) this.replaceNode(parent, parent.children[0]);
  }

  replaceNode(oldNode, newNode) {
    const parent = this.parentOf(oldNode);
    if (!parent) { this.layout.root = newNode; return; }
    const i = parent.children.indexOf(oldNode);
    if (newNode.t === 'split' && newNode.dir === parent.dir) {
      // Flatten nested splits that run the same way.
      const share = parent.sizes[i];
      parent.children.splice(i, 1, ...newNode.children);
      parent.sizes.splice(i, 1, ...newNode.sizes.map(s => s * share));
    } else {
      parent.children[i] = newNode;
    }
  }

  insertAtGroup(id, group, zone) {
    if (zone === 'center') { group.ids.push(id); group.active = id; return; }
    const tabs = { t: 'tabs', ids: [id], active: id };
    const dir = zone === 'left' || zone === 'right' ? 'row' : 'col';
    const before = zone === 'left' || zone === 'top';
    const parent = this.parentOf(group);
    if (parent && parent.dir === dir) {
      const i = parent.children.indexOf(group);
      const half = parent.sizes[i] / 2;
      parent.sizes[i] = half;
      parent.children.splice(before ? i : i + 1, 0, tabs);
      parent.sizes.splice(before ? i : i + 1, 0, half);
    } else {
      const split = { t: 'split', dir, sizes: [0.5, 0.5], children: before ? [tabs, group] : [group, tabs] };
      if (parent) parent.children[parent.children.indexOf(group)] = split;
      else this.layout.root = split;
    }
  }

  insertAtRoot(id, zone) {
    const tabs = { t: 'tabs', ids: [id], active: id };
    const root = this.layout.root;
    if (!root) { this.layout.root = tabs; return; }
    const dir = zone === 'left' || zone === 'right' ? 'row' : 'col';
    const before = zone === 'left' || zone === 'top';
    if (root.t === 'split' && root.dir === dir) {
      root.sizes = root.sizes.map(s => s * 0.75);
      if (before) { root.children.unshift(tabs); root.sizes.unshift(0.25); }
      else { root.children.push(tabs); root.sizes.push(0.25); }
    } else {
      this.layout.root = { t: 'split', dir, sizes: before ? [0.25, 0.75] : [0.75, 0.25], children: before ? [tabs, root] : [root, tabs] };
    }
  }

  // ---- Rendering ----

  render() {
    for (const p of this.panels.values()) p.element.remove();
    this.root.replaceChildren();
    this.groupElements = new Map();
    if (this.layout.root) this.root.append(this.build(this.layout.root));
    else this.root.append(Object.assign(document.createElement('div'), { className: 'dock-empty', textContent: 'All panels are closed. Use View to show them, or drop a panel here.' }));
    this.renderFloating();
  }

  build(node) {
    if (node.t === 'tabs') return this.buildGroup(node);
    const el = document.createElement('div');
    el.className = `dock-split ${node.dir}`;
    node.children.forEach((child, i) => {
      if (i > 0) el.append(this.buildSplitter(node, i - 1, el));
      const cell = document.createElement('div');
      cell.className = 'dock-cell';
      cell.style.flex = `${node.sizes[i]} 1 0px`;
      cell.append(this.build(child));
      el.append(cell);
    });
    return el;
  }

  buildGroup(group) {
    const el = document.createElement('section');
    el.className = 'dock-group';
    const strip = document.createElement('div');
    strip.className = 'dock-tabs';
    strip.setAttribute('role', 'tablist');
    const body = document.createElement('div');
    body.className = 'dock-body';
    for (const id of group.ids) {
      const panel = this.panels.get(id);
      strip.append(this.buildTab(group, panel));
      panel.element.hidden = group.active !== id;
      body.append(panel.element);
    }
    el.append(strip, body);
    this.groupElements.set(group, el);
    el._group = group;
    return el;
  }

  buildTab(group, panel) {
    const tab = document.createElement('div');
    tab.className = 'dock-tab' + (group.active === panel.id ? ' active' : '');
    tab.setAttribute('role', 'tab');
    tab.dataset.id = panel.id;
    tab.title = 'Drag to dock somewhere else or to float. Double-click to float.';
    const grip = document.createElement('span');
    grip.className = 'grip';
    const label = document.createElement('span');
    label.textContent = panel.title;
    label.dataset.titleFor = panel.id;
    const actions = document.createElement('span');
    actions.className = 'tab-actions';
    actions.append(
      this.button('⧉', 'Float this panel', () => this.float(panel.id)),
      this.button('✕', 'Close this panel (View brings it back)', () => this.hide(panel.id)));
    tab.append(grip, label, actions);
    tab.addEventListener('pointerdown', e => this.beginPress(e, panel.id, null));
    tab.addEventListener('dblclick', e => { if (!e.target.closest('button')) this.float(panel.id); });
    return tab;
  }

  button(text, title, action) {
    const b = document.createElement('button');
    b.type = 'button';
    b.textContent = text;
    b.title = title;
    b.setAttribute('aria-label', title);
    b.addEventListener('click', e => { e.stopPropagation(); action(); });
    b.addEventListener('pointerdown', e => e.stopPropagation());
    return b;
  }

  updateGroup(group) {
    const el = this.groupElements.get(group);
    if (!el) { this.render(); return; }
    for (const tab of el.querySelectorAll(':scope > .dock-tabs > .dock-tab')) tab.classList.toggle('active', tab.dataset.id === group.active);
    for (const id of group.ids) this.panels.get(id).element.hidden = id !== group.active;
  }

  buildSplitter(split, index, container) {
    const s = document.createElement('div');
    s.className = 'dock-splitter';
    s.setAttribute('role', 'separator');
    s.title = 'Drag to resize';
    s.addEventListener('pointerdown', e => {
      if (e.button !== 0) return;
      e.preventDefault();
      s.setPointerCapture(e.pointerId);
      s.classList.add('active');
      const row = split.dir === 'row';
      document.body.classList.add(row ? 'resizing-col' : 'resizing-row');
      const rect = container.getBoundingClientRect();
      const total = (row ? rect.width : rect.height) - (split.children.length - 1) * 6;
      const cells = [...container.children].filter(c => c.classList.contains('dock-cell'));
      const start = row ? e.clientX : e.clientY;
      const a0 = split.sizes[index], b0 = split.sizes[index + 1];
      const min = Math.min(MIN_PX / total, (a0 + b0) / 2);
      const move = ev => {
        let d = ((row ? ev.clientX : ev.clientY) - start) / total;
        d = Math.max(min - a0, Math.min(b0 - min, d));
        split.sizes[index] = a0 + d;
        split.sizes[index + 1] = b0 - d;
        cells[index].style.flex = `${split.sizes[index]} 1 0px`;
        cells[index + 1].style.flex = `${split.sizes[index + 1]} 1 0px`;
      };
      const up = () => {
        s.classList.remove('active');
        document.body.classList.remove('resizing-col', 'resizing-row');
        s.removeEventListener('pointermove', move);
        s.removeEventListener('pointerup', up);
        s.removeEventListener('lostpointercapture', up);
        this.save();
        window.dispatchEvent(new Event('dock-resized'));
      };
      s.addEventListener('pointermove', move);
      s.addEventListener('pointerup', up);
      s.addEventListener('lostpointercapture', up);
    });
    return s;
  }

  renderFloating() {
    if (!this.layout) return;
    const keep = new Set(this.layout.floating.map(f => f.id));
    for (const win of [...this.floatLayer.children]) if (!keep.has(win.dataset.id)) win.remove();
    this.layout.floating.forEach((f, z) => {
      f.w = Math.min(f.w, window.innerWidth - 10);
      f.h = Math.min(f.h, window.innerHeight - 10);
      f.x = Math.max(-f.w + 80, Math.min(window.innerWidth - 80, f.x));
      f.y = Math.max(0, Math.min(window.innerHeight - 36, f.y));
      let win = [...this.floatLayer.children].find(w => w.dataset.id === f.id);
      if (!win) win = this.buildFloating(f);
      Object.assign(win.style, { left: `${f.x}px`, top: `${f.y}px`, width: `${f.w}px`, height: `${f.h}px`, zIndex: String(10 + z) });
      const panel = this.panels.get(f.id);
      panel.element.hidden = false;
      if (panel.element.parentElement !== win) win.insertBefore(panel.element, win.querySelector('.float-resize'));
    });
  }

  buildFloating(f) {
    const panel = this.panels.get(f.id);
    const win = document.createElement('section');
    win.className = 'float-window';
    win.dataset.id = f.id;
    win.setAttribute('role', 'dialog');
    win.setAttribute('aria-label', panel.title);
    const title = document.createElement('div');
    title.className = 'float-title';
    title.title = 'Drag to move. Drop on a highlighted zone to dock. Double-click to dock.';
    const grip = document.createElement('span');
    grip.className = 'grip';
    const label = document.createElement('span');
    label.className = 'title';
    label.textContent = panel.title;
    label.dataset.titleFor = f.id;
    const actions = document.createElement('span');
    actions.className = 'tab-actions';
    actions.append(
      this.button('⇲', 'Dock this panel', () => this.dockHome(f.id)),
      this.button('✕', 'Close this panel (View brings it back)', () => this.hide(f.id)));
    title.append(grip, label, actions);
    title.addEventListener('pointerdown', e => this.beginPress(e, f.id, win));
    title.addEventListener('dblclick', e => { if (!e.target.closest('button')) this.dockHome(f.id); });
    win.addEventListener('pointerdown', () => this.activate(f.id), true);
    const resize = document.createElement('div');
    resize.className = 'float-resize';
    resize.title = 'Drag to resize';
    resize.addEventListener('pointerdown', e => this.beginResize(e, f, win));
    win.append(title, resize);
    this.floatLayer.append(win);
    return win;
  }

  beginResize(e, f, win) {
    if (e.button !== 0) return;
    e.preventDefault();
    e.stopPropagation();
    const target = e.currentTarget;
    target.setPointerCapture(e.pointerId);
    const sx = e.clientX, sy = e.clientY, w0 = f.w, h0 = f.h;
    const move = ev => {
      f.w = Math.max(220, w0 + ev.clientX - sx);
      f.h = Math.max(140, h0 + ev.clientY - sy);
      win.style.width = `${f.w}px`;
      win.style.height = `${f.h}px`;
    };
    const up = () => {
      target.removeEventListener('pointermove', move);
      target.removeEventListener('pointerup', up);
      target.removeEventListener('lostpointercapture', up);
      this.save();
      window.dispatchEvent(new Event('dock-resized'));
    };
    target.addEventListener('pointermove', move);
    target.addEventListener('pointerup', up);
    target.addEventListener('lostpointercapture', up);
  }

  // ---- Drag and drop ----

  beginPress(e, id, floatingWindow) {
    if (e.button !== 0 || e.target.closest('button,input,select,textarea')) return;
    const handle = e.currentTarget;
    const start = { x: e.clientX, y: e.clientY };
    let session = null;
    const move = ev => {
      if (!session) {
        if (Math.hypot(ev.clientX - start.x, ev.clientY - start.y) < THRESHOLD) return;
        session = this.startDrag(id, floatingWindow, start, ev);
      }
      this.dragMove(session, ev);
    };
    const finish = (ev, cancel) => {
      handle.removeEventListener('pointermove', move);
      handle.removeEventListener('pointerup', up);
      handle.removeEventListener('pointercancel', onCancel);
      document.removeEventListener('keydown', onKey, true);
      if (handle.hasPointerCapture?.(e.pointerId)) handle.releasePointerCapture(e.pointerId);
      if (session) this.endDrag(session, ev, cancel);
      else if (!cancel && !floatingWindow) this.activate(id);
    };
    const up = ev => finish(ev, false);
    const onCancel = ev => finish(ev, true);
    const onKey = ev => { if (ev.key === 'Escape') { ev.preventDefault(); finish(null, true); } };
    handle.setPointerCapture(e.pointerId);
    handle.addEventListener('pointermove', move);
    handle.addEventListener('pointerup', up);
    handle.addEventListener('pointercancel', onCancel);
    document.addEventListener('keydown', onKey, true);
  }

  startDrag(id, floatingWindow, start, ev) {
    document.body.classList.add('dragging');
    const session = { id, floatingWindow, target: null };
    if (floatingWindow) {
      const f = this.layout.floating.find(x => x.id === id);
      session.f = f;
      session.origin = { x: f.x, y: f.y };
      session.offset = { x: start.x - f.x, y: start.y - f.y };
    } else {
      const rect = this.panels.get(id).element.getBoundingClientRect();
      session.size = { w: Math.min(Math.max(rect.width, 300), 640), h: Math.min(Math.max(rect.height, 220), 520) };
      this.ghost.textContent = this.panels.get(id).title;
      this.ghost.hidden = false;
    }
    return session;
  }

  dragMove(session, ev) {
    if (session.floatingWindow) {
      session.f.x = ev.clientX - session.offset.x;
      session.f.y = ev.clientY - session.offset.y;
      session.floatingWindow.style.left = `${session.f.x}px`;
      session.floatingWindow.style.top = `${session.f.y}px`;
    } else {
      this.ghost.style.left = `${ev.clientX + 14}px`;
      this.ghost.style.top = `${ev.clientY + 12}px`;
    }
    session.target = this.hitTest(ev.clientX, ev.clientY, session);
    this.showTarget(session, ev);
  }

  hitTest(x, y, session) {
    const rootRect = this.root.getBoundingClientRect();
    const inRoot = x >= rootRect.left && x <= rootRect.right && y >= rootRect.top && y <= rootRect.bottom;
    if (!inRoot) return null;
    if (this.layout.root) {
      const edges = [['left', x - rootRect.left], ['right', rootRect.right - x], ['top', y - rootRect.top], ['bottom', rootRect.bottom - y]];
      const [zone, distance] = edges.sort((a, b) => a[1] - b[1])[0];
      if (distance < ROOT_EDGE_PX) return { root: true, zone, rect: rootRect };
    } else {
      return { root: true, zone: 'center', rect: rootRect };
    }
    // The dragged floating window sits under the pointer; look through it.
    const stack = document.elementsFromPoint(x, y);
    for (const el of stack) {
      if (session.floatingWindow?.contains(el)) continue;
      if (el.closest('.float-window')) return null;
      const groupEl = el.closest('.dock-group');
      if (!groupEl || !this.root.contains(groupEl)) continue;
      const group = groupEl._group;
      const rect = groupEl.getBoundingClientRect();
      const onTabs = el.closest('.dock-tabs');
      const fx = (x - rect.left) / rect.width, fy = (y - rect.top) / rect.height;
      let zone = 'center';
      if (!onTabs) {
        const candidates = [['left', fx], ['right', 1 - fx], ['top', fy], ['bottom', 1 - fy]].filter(c => c[1] < EDGE).sort((a, b) => a[1] - b[1]);
        if (candidates.length) zone = candidates[0][0];
      }
      // Dropping a panel onto its own lone group changes nothing.
      if (group.ids.length === 1 && group.ids[0] === session.id) return { none: true, group, rect };
      if (zone === 'center' && group.ids.includes(session.id)) return { none: true, group, rect };
      return { group, zone, rect };
    }
    return null;
  }

  showTarget(session, ev) {
    const t = session.target;
    const o = this.overlay;
    this.compass.hidden = true;
    if (!t || t.none) {
      if (session.floatingWindow || (t && t.none)) { o.hidden = true; return; }
      o.hidden = false;
      o.classList.add('float');
      Object.assign(o.style, { left: `${ev.clientX - 40}px`, top: `${ev.clientY - 14}px`, width: `${session.size.w}px`, height: `${session.size.h}px` });
      return;
    }
    o.classList.remove('float');
    o.hidden = false;
    const r = t.rect;
    let { left, top, width, height } = r;
    const part = t.root ? 0.25 : 0.5;
    if (t.zone === 'left') width *= part;
    else if (t.zone === 'right') { left += width * (1 - part); width *= part; }
    else if (t.zone === 'top') height *= part;
    else if (t.zone === 'bottom') { top += height * (1 - part); height *= part; }
    Object.assign(o.style, { left: `${left}px`, top: `${top}px`, width: `${width}px`, height: `${height}px` });
    if (!t.root) {
      this.compass.hidden = false;
      this.compass.style.left = `${r.left + r.width / 2 - 48}px`;
      this.compass.style.top = `${r.top + r.height / 2 - 48}px`;
      for (const s of this.compass.children) s.classList.toggle('on', s.dataset.zone === t.zone);
    }
  }

  endDrag(session, ev, cancel) {
    document.body.classList.remove('dragging');
    this.overlay.hidden = true;
    this.ghost.hidden = true;
    this.compass.hidden = true;
    const t = session.target;
    if (cancel) {
      if (session.floatingWindow) { Object.assign(session.f, session.origin); this.renderFloating(); }
      return;
    }
    if (t && !t.none) {
      this.detach(session.id);
      if (t.root) this.insertAtRoot(session.id, t.zone);
      else if (this.contains(t.group)) this.insertAtGroup(session.id, t.group, t.zone);
      else this.insertAtRoot(session.id, 'right');
      this.commit();
      return;
    }
    if (session.floatingWindow) { this.save(); return; }
    if (t && t.none) return;
    this.float(session.id, { x: ev.clientX - 40, y: ev.clientY - 14, w: session.size.w, h: session.size.h });
  }

  contains(node, current = this.layout.root) {
    if (!current) return false;
    if (current === node) return true;
    return current.t === 'split' && current.children.some(c => this.contains(node, c));
  }
}
