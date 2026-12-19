// Small DOM helpers, dialogs and notifications. Everything is built with DOM APIs (never innerHTML with data).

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

export function clear(el) { while (el.firstChild) el.firstChild.remove(); return el; }

export function toast(message, isError = false) {
  const t = h('div', { class: 'toast' + (isError ? ' error' : ''), role: isError ? 'alert' : 'status' }, message);
  document.getElementById('toasts').append(t);
  setTimeout(() => t.remove(), isError ? 7000 : 3500);
}

export function showError(e) { toast(e?.message || String(e), true); }

/** Opens a dialog; buttons is [{ label, value, primary, danger }]. Resolves with the chosen value (Escape = cancelValue). */
export function dialog(title, body, buttons, { cancelValue = null, onOpen } = {}) {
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
      type: 'button', class: b.primary ? 'primary' : b.danger ? 'danger' : '',
      onclick: () => close(typeof b.value === 'function' ? b.value() : b.value),
    }, b.label));
    const modal = h('div', { class: 'modal', role: 'dialog', 'aria-modal': 'true', 'aria-label': title },
      h('h3', null, title), h('div', { class: 'modal-body' }, body), h('div', { class: 'modal-actions' }, actions));
    clear(layer).append(modal);
    layer.hidden = false;
    document.addEventListener('keydown', onKey, true);
    onOpen?.(modal, close);
    (modal.querySelector('input,select,textarea') || actions.find((_, i) => buttons[i].primary) || actions[0])?.focus();
  });
}

export const alertBox = (title, message) => dialog(title, h('p', null, message), [{ label: 'OK', value: true, primary: true }], { cancelValue: true });

export const confirmBox = (title, message, ok = 'OK') =>
  dialog(title, h('p', null, message), [{ label: 'Cancel', value: false }, { label: ok, value: true, primary: true }], { cancelValue: false });

export async function promptBox(title, label, value = '') {
  const input = h('input', { type: 'text', value, spellcheck: 'false' });
  return dialog(title, h('label', null, label, input),
    [{ label: 'Cancel', value: null }, { label: 'OK', value: () => input.value, primary: true }],
    { onOpen: () => setTimeout(() => input.select(), 0) });
}

/** Save / Discard / Cancel, for unsaved logic programs. Resolves 'save', 'discard' or 'cancel'. */
export const saveDiscardCancel = (title, message) =>
  dialog(title, h('p', null, message),
    [{ label: 'Cancel', value: 'cancel' }, { label: 'Discard', value: 'discard', danger: true }, { label: 'Save', value: 'save', primary: true }],
    { cancelValue: 'cancel' });

/** Lets the user choose one of several items: [{ label, description, value }]. */
export function chooseBox(title, items) {
  const list = h('div', { class: 'choice-list' });
  return dialog(title, list, [{ label: 'Cancel', value: null }], {
    onOpen: (_, close) => {
      for (const item of items) {
        list.append(h('button', { type: 'button', onclick: () => close(item.value) },
          h('b', null, item.label), item.description ? h('span', null, item.description) : null));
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
