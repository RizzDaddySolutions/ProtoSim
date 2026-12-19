// The settings editor, like the desktop's Controls/PropertyGrid.cs: one row per property (label, editor), grouped as
// cards (UseCards) or under small section headers.

import { h, clear } from './ui.js';

/**
 * props: the server's property descriptions; obj: the settings object; onEdit(key, value) after every valid change.
 * options: { cards, disabled, prepend: [elements before the groups] }
 */
export function propertyGrid(props, obj, onEdit, { cards = false, disabled = false } = {}) {
  const root = h('div', { class: 'pgrid' });
  const groups = new Map();
  for (const p of [...props].sort((a, b) => (a.order ?? 0) - (b.order ?? 0))) {
    const g = p.group || 'General';
    if (!groups.has(g)) groups.set(g, []);
    groups.get(g).push(p);
  }
  // Keep the groups in the order their first property appears, like GroupBy in the desktop grid.
  const ordered = [];
  for (const p of props) { const g = p.group || 'General'; if (!ordered.includes(g)) ordered.push(g); }
  for (const g of ordered) {
    const rows = h('div', { class: 'pg-rows' });
    for (const p of groups.get(g)) rows.append(...row(p, obj, onEdit, disabled));
    if (cards) root.append(h('div', { class: 'card pg-card' }, h('div', { class: 'card-heading' }, g), rows));
    else root.append(h('div', { class: 'sectionHeader pg-section' }, g), rows);
  }
  if (!props.length) root.append(h('p', { class: 'caption' }, 'Nothing to set.'));
  // One label column for every group, as in the desktop grid: as wide as the longest label.
  const widest = Math.max(0, ...props.map(p => textWidth(p.displayName || p.name)));
  root.style.setProperty('--pg-label', `${Math.ceil(widest) + 2}px`);
  return root;
}

let measure = null;
function textWidth(text) {
  measure ||= document.createElement('canvas').getContext('2d');
  measure.font = '14px Inter, "Segoe UI", system-ui, sans-serif';
  return measure.measureText(text).width;
}

function row(p, obj, onEdit, disabled) {
  const key = Object.keys(obj).find(k => k.toLowerCase() === p.name.toLowerCase()) ?? p.name;
  const value = obj[key];
  const set = v => { obj[key] = v; onEdit(key, v); };
  let input;
  switch (p.kind) {
    case 'bool':
      input = h('input', { type: 'checkbox', class: 'chk', checked: !!value, onchange: e => set(e.target.checked) });
      break;
    case 'enum':
      input = h('select', { class: 'cb', onchange: e => set(e.target.value || null) },
        p.nullable ? h('option', { value: '' }, '') : null,
        (p.choices || []).map(c => h('option', { value: c }, c)));
      input.value = value ?? '';
      break;
    case 'multiline':
      input = h('textarea', { class: 'tb', rows: 8, spellcheck: 'false', oninput: e => set(e.target.value) });
      input.value = value ?? '';
      break;
    case 'integer':
    case 'number': {
      // Whole numbers apply while typing; decimals when focus leaves, as in the desktop grid.
      const apply = e => {
        const text = e.target.value.trim();
        if (text === '' && p.nullable) { e.target.classList.remove('invalid'); set(null); return; }
        const n = Number(text);
        const ok = text !== '' && Number.isFinite(n) && (p.kind !== 'integer' || Number.isInteger(n))
          && (p.min == null || n >= p.min) && (p.max == null || n <= p.max);
        e.target.classList.toggle('invalid', !ok);
        e.target.title = ok ? p.description || '' : `Enter ${p.kind === 'integer' ? 'a whole number' : 'a number'}${p.min != null ? ` from ${p.min}` : ''}${p.max != null ? ` to ${p.max}` : ''}.`;
        if (ok) set(n);
      };
      input = h('input', { type: 'text', class: 'tb', spellcheck: 'false', inputmode: 'decimal', value: value ?? '' });
      input.addEventListener(p.kind === 'integer' ? 'input' : 'change', apply);
      break;
    }
    default:
      input = h('input', { type: 'text', class: 'tb', spellcheck: 'false', value: value ?? '', oninput: e => set(e.target.value) });
  }
  if (disabled) input.disabled = true;
  input.id = 'f-' + Math.random().toString(36).slice(2);
  const label = h('label', { for: input.id, title: p.description || '' }, p.displayName);
  if (p.description) input.title ||= p.description;
  return [label, input];
}

/** Re-enables or disables every editor in a grid (the device's settings lock while it runs). */
export function setGridEnabled(grid, enabled) {
  for (const el of grid.querySelectorAll('input,select,textarea')) el.disabled = !enabled;
}

export { clear };
