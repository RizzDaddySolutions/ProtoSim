// Small DOM helpers, icons, menus, dialogs and notifications. Everything is built with DOM APIs (never innerHTML with data).

export function h(tag, attrs, ...children) {
  const el = document.createElement(tag);
  if (attrs) {
    for (const [key, value] of Object.entries(attrs)) {
      if (value === undefined || value === null || value === false) continue;
      if (key === 'class') el.className = value;
      else if (key === 'style' && typeof value === 'object') Object.assign(el.style, value);
      else if (key === 'dataset') Object.assign(el.dataset, value);
      else if (key.startsWith('on') && typeof value === 'function') el.addEventListener(key.slice(2), value);
      else if (key === 'value') el.value = value;
      else if (key === 'checked') el.checked = !!value;
      else if (key === 'disabled') el.disabled = !!value;
      else if (value === true) el.setAttribute(key, '');
      else el.setAttribute(key, value);
    }
  }
  append(el, children);
  return el;
}

function append(el, children) {
  for (const c of children) {
    if (c === null || c === undefined || c === false) continue;
    if (Array.isArray(c)) append(el, c);
    else el.append(c instanceof Node ? c : String(c));
  }
}

export function clear(el) { el.replaceChildren(); return el; }

// ---- Icons: the same 16x16 paths as App.axaml ----

const ICONS = {
  add: 'M7 2h2v5h5v2H9v5H7V9H2V7h5z',
  close: 'M3.4 2 8 6.6 12.6 2 14 3.4 9.4 8l4.6 4.6-1.4 1.4L8 9.4 3.4 14 2 12.6 6.6 8 2 3.4z',
  play: 'M4 2l10 6-10 6z',
  stop: 'M3 3h10v10H3z',
  pause: 'M4 2h3v12H4zM9 2h3v12H9z',
  left: 'M10.6 2 12 3.4 7.4 8l4.6 4.6-1.4 1.4-6-6z',
  edit: 'M11.3 1.3a1 1 0 0 1 1.4 0l2 2a1 1 0 0 1 0 1.4L6 13.4 2 14l.6-4zM10 4.4 3.9 10.5l-.3 1.9 1.9-.3L11.6 6z',
  copy: 'M5 1h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V3a2 2 0 0 1 2-2zm0 1.5a.5.5 0 0 0-.5.5v8a.5.5 0 0 0 .5.5h8a.5.5 0 0 0 .5-.5V3a.5.5 0 0 0-.5-.5zM1 5h1.5v8a.5.5 0 0 0 .5.5h8V15H3a2 2 0 0 1-2-2z',
  down: 'M2 5.4 3.4 4 8 8.6 12.6 4 14 5.4l-6 6z',
  up: 'M2 10.6 3.4 12 8 7.4 12.6 12 14 10.6l-6-6z',
  right: 'M5.4 2l6 6-6 6L4 12.6 8.6 8 4 3.4z',
  search: 'M6.5 1a5.5 5.5 0 0 1 4.4 8.8l4 4-1.4 1.4-4-4A5.5 5.5 0 1 1 6.5 1zm0 2a3.5 3.5 0 1 0 0 7 3.5 3.5 0 0 0 0-7z',
  send: 'M1 2l14 6-14 6 1.5-5L9 8 2.5 7z',
  delete: 'M6 1h4l1 1h3v2H2V2h3zM3 5h10l-1 10H4z',
  save: 'M2 2h9l3 3v9H2zm2 2v3h6V4zm1 6v3h6v-3z',
  record: 'M8 2a6 6 0 1 1 0 12A6 6 0 0 1 8 2z',
  clear: 'M9.5 1.5l5 5-7 7.5H4L1.5 11.5zM5 14h10v1H5z',
  sync: 'M8 2a6 6 0 0 1 5.2 3H15l-3 4-3-4h2a4 4 0 0 0-7 1H2.2A6 6 0 0 1 8 2zM4 7l3 4H5a4 4 0 0 0 7-1h1.8A6 6 0 0 1 2.8 11H1z',
  import: 'M7 1h2v7l2.5-2.5L13 7l-5 5-5-5 1.5-1.5L7 8zM2 13h12v2H2z',
  export: 'M8 1l5 5-1.5 1.5L9 5v7H7V5L4.5 7.5 3 6zM2 13h12v2H2z',
  connect: 'M6 1h4v3h2v4a4 4 0 0 1-3 3.9V15H7v-3.1A4 4 0 0 1 4 8V4h2z',
  device: 'M1 3h14v8H9v2h3v1.5H4V13h3v-2H1zm2 2v4h10V5z',
  grip: 'M4 3h2v2H4z M10 3h2v2h-2z M4 7h2v2H4z M10 7h2v2h-2z M4 11h2v2H4z M10 11h2v2h-2z',
  undock: 'M8 2h6v6h-2V5.4l-6 6L4.6 10l6-6H8z M2 4h4v2H4v6h6v-2h2v4H2z',
  check: 'M13.6 3.2 15 4.6 6 13.6 1 8.6 2.4 7.2 6 10.8z',
};

export function icon(name, cls) {
  const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
  svg.setAttribute('viewBox', '0 0 16 16');
  svg.setAttribute('class', 'icon' + (cls ? ' ' + cls : ''));
  svg.setAttribute('aria-hidden', 'true');
  const path = document.createElementNS('http://www.w3.org/2000/svg', 'path');
  path.setAttribute('d', ICONS[name]);
  svg.append(path);
  return svg;
}

/** A Fluent button: btn('Label', { icon, accent, toolbar, title, onclick }). */
export function btn(label, { icon: ic, accent, toolbar, cls, title, onclick, disabled, chevron } = {}) {
  return h('button', {
    type: 'button', class: 'btn' + (accent ? ' accent' : '') + (toolbar ? ' toolbar' : '') + (cls ? ' ' + cls : '') + (!label ? ' icon-only' : ''),
    title, disabled, onclick,
  }, ic ? icon(ic) : null, label ? h('span', null, label) : null, chevron ? h('span', { class: 'chev' }, icon('down')) : null);
}

export function checkbox(checked, onchange, attrs = {}) {
  return h('input', { type: 'checkbox', class: 'chk', checked, onchange: e => onchange?.(e.target.checked, e), ...attrs });
}

export function textbox(value, attrs = {}) {
  return h('input', { type: 'text', class: 'tb', spellcheck: 'false', autocomplete: 'off', value: value ?? '', ...attrs });
}

export function combo(choices, value, onchange, attrs = {}) {
  const el = h('select', { class: 'cb', ...attrs, onchange: e => onchange?.(e.target.value, e) },
    choices.map(c => (typeof c === 'object' ? h('option', { value: c.value }, c.label) : h('option', { value: c }, c))));
  el.value = value ?? '';
  return el;
}

// ---- Menus (Menu, MenuFlyout and ContextMenu) ----

let openFlyouts = [];
let menuRoot = null;

export function closeMenus() {
  for (const f of openFlyouts) f.el.remove();
  openFlyouts = [];
  menuRoot?.classList.remove('open');
  menuRoot = null;
}

function itemsOf(items) { return typeof items === 'function' ? items() : items; }

/**
 * Opens a menu. items: [{ label, action, gesture, checked, disabled, items (submenu), title } | '-'].
 * at: an element (opens below it) or { x, y }.
 */
export function openMenu(at, items, { level = 0, root = null } = {}) {
  while (openFlyouts.length > level) openFlyouts.pop().el.remove();
  if (level === 0) { menuRoot?.classList.remove('open'); menuRoot = root; root?.classList.add('open'); }
  const el = h('div', { class: 'flyout', role: 'menu' });
  const list = itemsOf(items);
  if (!list.length) el.append(h('div', { class: 'menu-empty' }, '(none)'));
  for (const item of list) {
    if (item === '-') { el.append(h('hr')); continue; }
    const disabled = typeof item.disabled === 'function' ? item.disabled() : item.disabled;
    const checked = typeof item.checked === 'function' ? item.checked() : item.checked;
    const row = h('div', { class: 'mi' + (disabled ? ' disabled' : ''), role: 'menuitem', title: item.title || '' },
      h('span', { class: 'tick' }, checked ? icon('check') : null),
      h('span', null, item.label),
      h('span', { class: 'gesture' }, item.gesture || ''),
      h('span', { class: 'sub' }, item.items ? icon('right') : null));
    if (item.items) {
      const open = () => { if (!disabled) { for (const r of el.children) r.classList?.remove('open'); row.classList.add('open'); openMenu(row, item.items, { level: level + 1 }); } };
      row.addEventListener('mouseenter', open);
      row.addEventListener('click', e => { e.stopPropagation(); open(); });
    } else {
      row.addEventListener('mouseenter', () => { while (openFlyouts.length > level + 1) openFlyouts.pop().el.remove(); for (const r of el.children) r.classList?.remove('open'); });
      row.addEventListener('click', e => {
        e.stopPropagation();
        if (disabled) return;
        closeMenus();
        Promise.resolve().then(() => item.action?.()).catch(showError);
      });
    }
    el.append(row);
  }
  document.body.append(el);
  const r = el.getBoundingClientRect();
  let x, y;
  if (at instanceof Element) {
    const a = at.getBoundingClientRect();
    if (level > 0) { x = a.right + 2; y = a.top - 5; if (x + r.width > innerWidth - 4) x = a.left - r.width - 2; }
    else { x = a.left; y = a.bottom + 2; }
  } else { x = at.x; y = at.y; }
  x = Math.max(4, Math.min(x, innerWidth - r.width - 4));
  if (y + r.height > innerHeight - 4) y = Math.max(4, (at instanceof Element && level === 0 ? at.getBoundingClientRect().top - r.height - 2 : innerHeight - r.height - 4));
  el.style.left = `${x}px`;
  el.style.top = `${y}px`;
  openFlyouts.push({ el });
  return el;
}

export const menuOpen = () => openFlyouts.length > 0;

document.addEventListener('pointerdown', e => { if (openFlyouts.length && !e.target.closest('.flyout') && !e.target.closest('.menu-top.open')) closeMenus(); }, true);
document.addEventListener('keydown', e => { if (e.key === 'Escape' && openFlyouts.length) { closeMenus(); e.stopPropagation(); } }, true);
window.addEventListener('blur', closeMenus);
window.addEventListener('resize', closeMenus);

/** A top-level menu bar like Avalonia's Menu: click opens, hovering moves between open menus. */
export function menuBar(bar, menus) {
  clear(bar);
  for (const m of menus) {
    const b = h('button', { type: 'button', class: 'menu-top' }, m.label);
    b.addEventListener('pointerdown', e => {
      e.preventDefault();
      if (menuRoot === b) { closeMenus(); return; }
      openMenu(b, m.items, { root: b });
    });
    b.addEventListener('mouseenter', () => { if (menuRoot && menuRoot !== b && menuRoot.parentElement === bar) openMenu(b, m.items, { root: b }); });
    bar.append(b);
  }
}

/** A button that drops down a menu (Button.Flyout with a MenuFlyout). */
export function dropButton(button, items) {
  button.addEventListener('click', e => { e.stopPropagation(); if (menuRoot === button) closeMenus(); else openMenu(button, items, { root: button }); });
  return button;
}

// ---- Notifications ----

export function toast(message, isError = false) {
  const t = h('div', { class: 'toast' + (isError ? ' error' : ''), role: isError ? 'alert' : 'status' }, message);
  document.getElementById('toasts').append(t);
  setTimeout(() => t.remove(), isError ? 7000 : 3500);
}

export function showError(e) { if (e?.status === 401) return; toast(e?.message || String(e), true); }

// ---- Dialogs ----

/** Opens a dialog; buttons is [{ label, value, primary }]. Resolves with the chosen value (Escape = cancelValue). */
export function dialog(title, body, buttons, { cancelValue = null, onOpen, cls = '' } = {}) {
  return new Promise(resolve => {
    const layer = document.getElementById('modalLayer');
    const previous = document.activeElement;
    const close = value => {
      layer.hidden = true;
      clear(layer);
      document.removeEventListener('keydown', onKey, true);
      previous?.focus?.();
      resolve(value);
    };
    const onKey = e => {
      if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); close(cancelValue); }
      else if (e.key === 'Enter' && e.target.tagName !== 'TEXTAREA' && e.target.tagName !== 'BUTTON') {
        const primary = buttons.find(b => b.primary);
        if (primary) { e.preventDefault(); close(typeof primary.value === 'function' ? primary.value() : primary.value); }
      }
    };
    const actions = buttons.map(b => h('button', {
      type: 'button', class: 'btn' + (b.primary ? ' accent' : ''),
      onclick: () => close(typeof b.value === 'function' ? b.value() : b.value),
    }, b.label));
    const modal = h('div', { class: 'modal ' + cls, role: 'dialog', 'aria-modal': 'true', 'aria-label': title },
      h('div', { class: 'modal-title' }, title), h('div', { class: 'modal-body' }, body), actions.length ? h('div', { class: 'modal-actions' }, actions) : null);
    clear(layer).append(modal);
    layer.hidden = false;
    document.addEventListener('keydown', onKey, true);
    onOpen?.(modal, close);
    (modal.querySelector('input,select,textarea') || actions.find((_, i) => buttons[i].primary) || actions[0])?.focus();
  });
}

export const alertBox = (title, message) => dialog(title, h('p', null, message), [{ label: 'OK', value: true, primary: true }], { cancelValue: true });

export const confirmBox = (title, message, ok = 'OK', cancel = 'Cancel') =>
  dialog(title, h('p', null, message), [{ label: ok, value: true, primary: true }, { label: cancel, value: false }], { cancelValue: false });

/** TextPromptDialog: a message and one text box. */
export async function promptBox(title, message = '', value = '') {
  const input = textbox(value);
  return dialog(title, [message ? h('p', { class: 'caption' }, message) : null, input],
    [{ label: 'OK', value: () => input.value.trim(), primary: true }, { label: 'Cancel', value: null }],
    { onOpen: () => setTimeout(() => input.select(), 0) });
}

/** Save / Discard / Cancel. Resolves 'save', 'discard' or 'cancel'. */
export const saveDiscardCancel = (title, message) =>
  dialog(title, h('p', null, message),
    [{ label: 'Save', value: 'save', primary: true }, { label: 'Discard', value: 'discard' }, { label: 'Cancel', value: 'cancel' }],
    { cancelValue: 'cancel' });

/** Lets the user choose one of several items: [{ label, description, value }]. */
export function chooseBox(title, items) {
  const list = h('div', { class: 'choice-list' });
  return dialog(title, list, [{ label: 'Cancel', value: null }], {
    onOpen: (_, close) => {
      for (const item of items) {
        list.append(h('div', { class: 'mi', onclick: () => close(item.value) },
          h('div', null, h('div', null, item.label), item.description ? h('div', { class: 'caption' }, item.description) : null)));
      }
    },
  });
}

export function pickFile(accept) {
  return new Promise(resolve => {
    const input = document.getElementById('fileInput');
    input.value = '';
    input.accept = accept || '';
    input.onchange = () => resolve(input.files?.[0] || null);
    input.click();
  });
}

/** Lets the user choose a file name and location, then writes the text there (like the desktop's SaveFileDialog). */
export function saveText(text, name, type = 'text/plain', options) {
  return saveFileAs(new Blob([text], { type }), name, options);
}

const FILE_TYPES = {
  psim: { description: 'Simulator Project', accept: { 'application/json': ['.psim'] } },
  json: { description: 'JSON', accept: { 'application/json': ['.json'] } },
  csv: { description: 'CSV', accept: { 'text/csv': ['.csv'] } },
};

/**
 * The desktop's SaveFileDialog: asks for a file name and a folder, then saves the blob there. Resolves false when the
 * user cancels. Browsers with the File System Access API (Chrome, Edge) show the system's Save As dialog. Others
 * (Firefox, Safari, or a page not served over HTTPS) can't choose the folder from a page, so the user names the
 * file here and the browser saves it in its downloads folder, or asks where when it is set to ask.
 * `source` is a Blob, or a function that fetches one: it runs after the dialog, which browsers only show right after a click.
 */
export async function saveFileAs(source, name, { title = 'Save As' } = {}) {
  const content = async () => (typeof source === 'function' ? source() : source);
  const ext = (/\.([^.]+)$/.exec(name)?.[1] || '').toLowerCase();
  if (window.showSaveFilePicker) {
    let handle;
    try {
      const types = [FILE_TYPES[ext], ext === 'psim' ? FILE_TYPES.json : null].filter(Boolean);
      handle = await window.showSaveFilePicker({ suggestedName: name, id: 'protosim-save', ...(types.length ? { types } : {}) });
    } catch (e) {
      if (e?.name === 'AbortError') return false;
      handle = null; // e.g. a blocked file name: fall back to the browser's download below
    }
    if (handle) {
      const writable = await handle.createWritable();
      try { await writable.write(await content()); await writable.close(); } catch (e) { await writable.abort().catch(() => {}); throw e; }
      toast(`Saved ${handle.name}.`);
      return true;
    }
  }
  const chosen = await promptBox(title, 'File name. The browser saves it in its downloads folder, or asks where to save it if it is set to ask.', name);
  if (!chosen) return false;
  const url = URL.createObjectURL(await content());
  const a = h('a', { href: url, download: ext && !/\.[^.]+$/.test(chosen) ? `${chosen}.${ext}` : chosen });
  document.body.append(a);
  a.click();
  a.remove();
  setTimeout(() => URL.revokeObjectURL(url), 5000);
  return true;
}

export async function copyText(text) {
  try { await navigator.clipboard.writeText(text); toast('Copied.'); } catch { toast('The browser did not allow copying.', true); }
}

export function debounce(fn, ms) {
  let timer;
  const wrapped = (...args) => { clearTimeout(timer); timer = setTimeout(() => fn(...args), ms); };
  wrapped.flush = (...args) => { clearTimeout(timer); return fn(...args); };
  wrapped.cancel = () => clearTimeout(timer);
  return wrapped;
}

/** True when the user is typing in a field inside el, so live refreshes shouldn't replace it. */
export function editing(el) {
  const a = document.activeElement;
  return !!a && el.contains(a) && (a.tagName === 'INPUT' || a.tagName === 'TEXTAREA' || a.tagName === 'SELECT');
}

export function uniqueName(base, existing) {
  const names = new Set([...existing].map(n => n.toLowerCase()));
  if (!names.has(base.toLowerCase())) return base;
  for (let i = 2; ; i++) if (!names.has(`${base} ${i}`.toLowerCase())) return `${base} ${i}`;
}

export function newId(length = 32) {
  const bytes = crypto.getRandomValues(new Uint8Array(length / 2));
  return [...bytes].map(b => b.toString(16).padStart(2, '0')).join('');
}

export const clone = value => JSON.parse(JSON.stringify(value));

export const n0 = v => Number(v || 0).toLocaleString('en-US');

/** Starts a pointer drag: move(ev) on every move, up(ev) at the end. */
export function drag(e, move, up) {
  const onMove = ev => move?.(ev);
  const onUp = ev => {
    window.removeEventListener('pointermove', onMove);
    window.removeEventListener('pointerup', onUp);
    window.removeEventListener('pointercancel', onUp);
    up?.(ev);
  };
  window.addEventListener('pointermove', onMove);
  window.addEventListener('pointerup', onUp);
  window.addEventListener('pointercancel', onUp);
}

/**
 * An undocked panel: a window inside the page, like the desktop's own undocked windows.
 * Returns { element, body, close() }; onDock is called when the user docks it again (title-bar button or double-click).
 */
export function floatWindow(title, content, { key, width = 420, height = 520, onDock } = {}) {
  const saved = key ? JSON.parse(localStorage.getItem(`protosim.float.${key}`) || 'null') : null;
  const body = h('div', { class: 'float-body' }, content);
  const dockBtn = btn('', { icon: 'undock', cls: 'toolbar', title: 'Dock again' });
  const titleBar = h('div', { class: 'float-title', title: 'Drag to move · double-click to dock' }, h('span', { class: 't' }, title), dockBtn);
  const resize = h('div', { class: 'float-resize' });
  const el = h('div', { class: 'float-win' }, titleBar, body, resize);
  const r = saved || { x: Math.max(20, innerWidth / 2 - width / 2), y: Math.max(20, innerHeight / 2 - height / 2), w: width, h: height };
  const place = () => {
    r.x = Math.max(0, Math.min(r.x, innerWidth - 80));
    r.y = Math.max(0, Math.min(r.y, innerHeight - 40));
    Object.assign(el.style, { left: `${r.x}px`, top: `${r.y}px`, width: `${r.w}px`, height: `${r.h}px` });
  };
  const save = () => { if (key) localStorage.setItem(`protosim.float.${key}`, JSON.stringify(r)); };
  place();
  titleBar.addEventListener('pointerdown', e => {
    if (e.button !== 0 || e.target.closest('button')) return;
    e.preventDefault();
    const sx = e.clientX - r.x, sy = e.clientY - r.y;
    drag(e, ev => { r.x = ev.clientX - sx; r.y = ev.clientY - sy; place(); }, save);
  });
  resize.addEventListener('pointerdown', e => {
    e.preventDefault();
    const sx = e.clientX, sy = e.clientY, w = r.w, hh = r.h;
    drag(e, ev => { r.w = Math.max(240, w + ev.clientX - sx); r.h = Math.max(160, hh + ev.clientY - sy); place(); }, save);
  });
  // Raise with z-index, not by moving the node: moving it between pointerdown and pointerup
  // cancels the click, which made the dock buttons and double-click do nothing.
  el.addEventListener('pointerdown', () => raiseFloat(el));
  const dock = () => { el.remove(); onDock?.(); };
  dockBtn.addEventListener('click', dock);
  titleBar.addEventListener('dblclick', e => { if (!e.target.closest('button')) dock(); });
  document.getElementById('floatLayer').append(el);
  raiseFloat(el);
  return { element: el, body, close: () => el.remove() };
}

let floatZ = 1;
/** Brings an undocked window to the front without moving it in the DOM. */
export function raiseFloat(el) {
  if (Number(el.style.zIndex) !== floatZ) el.style.zIndex = String(++floatZ);
}
