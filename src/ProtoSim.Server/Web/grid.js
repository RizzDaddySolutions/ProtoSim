// A data grid like the desktop's Avalonia DataGrid (Fluent): sticky column headers, 28 px rows with horizontal lines,
// resizable columns, single or extended selection, text cells edited with a double-click or F2.
// Rows are virtualised: only the rows in view exist in the page, so a grid with thousands of tags opens instantly.

import { h, clear } from './ui.js';

const ROW_H = 29; // 28 px row + 1 px grid line
const OVERSCAN = 8;

/**
 * columns: [{ header, width, min, star, cls, render(row, cell, grid), update(row, cell, grid), edit: { get(row), set(row, text) } }]
 * options: { rows() -> array, key(row), selection: 'none'|'single'|'extended', onSelect(rows), rowClass(row), empty: text | () => text,
 *            onKeyDown(e, grid), onRowDblClick(row, e), onContextMenu(row, e) }
 */
export function dataGrid(columns, options) {
  const widths = columns.map(c => c.width ?? 120);
  const head = h('div', { class: 'dg-head', role: 'row' });
  const body = h('div', { class: 'dg-body' });
  const empty = h('div', { class: 'dg-empty' });
  const inner = h('div', { class: 'dg-inner' }, head, body, empty);
  const el = h('div', { class: 'dg', tabindex: '0', role: 'grid' }, inner);
  const selected = new Set();
  let anchor = null;
  let rows = [];
  const live = new Map(); // row object -> row element (only rows in view)
  let range = [0, -1];
  let editingCell = null;

  function template() {
    return widths.map((w, i) => (columns[i].star ? `minmax(${w}px, ${columns[i].star}fr)` : `${w}px`)).join(' ') + (columns.some(c => c.star) ? '' : ' minmax(0, 1fr)');
  }
  function applyTemplate() {
    inner.style.setProperty('--cols', template());
    head.style.gridTemplateColumns = 'var(--cols)';
  }

  columns.forEach((c, i) => {
    const cell = h('div', { class: 'dg-hc' + (c.headerCls ? ' ' + c.headerCls : ''), role: 'columnheader' }, c.header ?? '');
    const resizer = h('div', { class: 'resizer' });
    resizer.addEventListener('pointerdown', e => {
      e.preventDefault();
      e.stopPropagation();
      const startX = e.clientX, start = widths[i];
      document.body.classList.add('dragging');
      const move = ev => { widths[i] = Math.max(c.min ?? 40, start + ev.clientX - startX); applyTemplate(); };
      const up = () => { document.body.classList.remove('dragging'); window.removeEventListener('pointermove', move); window.removeEventListener('pointerup', up); };
      window.addEventListener('pointermove', move);
      window.addEventListener('pointerup', up);
    });
    cell.append(resizer);
    head.append(cell);
  });
  if (!columns.some(c => c.star)) head.append(h('div', { class: 'dg-hc' }));
  applyTemplate();

  function makeRow(row, index) {
    const tr = h('div', { class: 'dg-row', role: 'row' });
    tr.style.gridTemplateColumns = 'var(--cols)';
    tr.style.top = `${index * ROW_H}px`;
    tr._row = row;
    tr._cells = columns.map(c => {
      const cell = h('div', { class: 'dg-c' + (c.cls ? ' ' + c.cls : ''), role: 'gridcell' });
      if (c.render) c.render(row, cell, api);
      if (c.update) c.update(row, cell, api);
      if (c.edit) cell.addEventListener('dblclick', e => { e.stopPropagation(); beginEdit(tr, columns.indexOf(c)); });
      tr.append(cell);
      return cell;
    });
    if (!columns.some(c => c.star)) tr.append(h('div', { class: 'dg-c' }));
    paintRow(tr);
    return tr;
  }

  function paintRow(tr) {
    tr.className = 'dg-row' + (selected.has(tr._row) ? ' selected' : '') + (options.rowClass ? ' ' + (options.rowClass(tr._row) || '') : '');
  }

  function renderRange(force = false) {
    const top = el.scrollTop - head.offsetHeight;
    const first = Math.max(0, Math.floor(top / ROW_H) - OVERSCAN);
    const last = Math.min(rows.length - 1, Math.ceil((top + el.clientHeight) / ROW_H) + OVERSCAN);
    if (!force && first === range[0] && last === range[1]) return;
    range = [first, last];
    const keep = new Set(rows.slice(first, last + 1));
    for (const [row, tr] of live) if (!keep.has(row) && !tr.contains(document.activeElement)) { tr.remove(); live.delete(row); }
    for (let i = first; i <= last; i++) {
      const row = rows[i];
      let tr = live.get(row);
      if (!tr) { tr = makeRow(row, i); live.set(row, tr); body.append(tr); }
      else tr.style.top = `${i * ROW_H}px`;
    }
  }

  let scheduled = false;
  el.addEventListener('scroll', () => {
    if (scheduled) return;
    scheduled = true;
    requestAnimationFrame(() => { scheduled = false; renderRange(); });
  });
  new ResizeObserver(() => renderRange()).observe(el);

  /** Rebuilds every row from the data (rows added, removed, filtered or changed). */
  function refresh() {
    if (editingCell) cancelEdit();
    rows = options.rows();
    for (const r of [...selected]) if (!rows.includes(r)) selected.delete(r);
    for (const tr of live.values()) tr.remove();
    live.clear();
    body.style.height = `${rows.length * ROW_H}px`;
    const text = typeof options.empty === 'function' ? options.empty() : options.empty;
    empty.hidden = rows.length > 0 || !text;
    empty.textContent = text || '';
    range = [0, -1];
    renderRange(true);
  }

  /** Updates the cells in view that show live values (cheap: nothing outside the view is touched). */
  function update() {
    for (const tr of live.values()) {
      columns.forEach((c, i) => { if (c.update && tr._cells[i] !== editingCell?.cell) c.update(tr._row, tr._cells[i], api); });
      paintRow(tr);
    }
  }

  /** Re-renders the cells of one row (after an edit changed what other cells show). */
  function updateRow(row) {
    const tr = live.get(row);
    if (!tr) return;
    columns.forEach((c, i) => {
      const cell = tr._cells[i];
      if (cell === editingCell?.cell || cell.contains(document.activeElement)) return;
      if (c.render) { clear(cell); c.render(row, cell, api); }
      if (c.update) c.update(row, cell, api);
    });
    paintRow(tr);
  }

  // ---- Selection ----
  function setSelection(list, notify = true) {
    selected.clear();
    for (const r of list) selected.add(r);
    for (const tr of live.values()) paintRow(tr);
    if (notify) options.onSelect?.([...selected]);
  }

  body.addEventListener('pointerdown', e => {
    const tr = e.target.closest('.dg-row');
    if (!tr || options.selection === 'none') return;
    const row = tr._row;
    if (options.selection === 'extended' && e.shiftKey && anchor && rows.includes(anchor)) {
      const a = rows.indexOf(anchor), b = rows.indexOf(row);
      setSelection(rows.slice(Math.min(a, b), Math.max(a, b) + 1));
    } else if (options.selection === 'extended' && (e.ctrlKey || e.metaKey)) {
      const next = new Set(selected);
      if (next.has(row)) next.delete(row); else next.add(row);
      anchor = row;
      setSelection(next);
    } else if (!(selected.size === 1 && selected.has(row))) {
      anchor = row;
      setSelection([row]);
    }
  });
  body.addEventListener('dblclick', e => { const tr = e.target.closest('.dg-row'); if (tr) options.onRowDblClick?.(tr._row, e); });
  body.addEventListener('contextmenu', e => {
    const tr = e.target.closest('.dg-row');
    if (!options.onContextMenu) return;
    e.preventDefault();
    if (tr && !selected.has(tr._row)) { anchor = tr._row; setSelection([tr._row]); }
    options.onContextMenu(tr?._row ?? null, e);
  });

  el.addEventListener('keydown', e => {
    if (editingCell || e.target.closest('input,select,textarea')) return;
    options.onKeyDown?.(e, api);
    if (e.defaultPrevented) return;
    const current = anchor && rows.includes(anchor) ? rows.indexOf(anchor) : -1;
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
      e.preventDefault();
      const next = Math.max(0, Math.min(rows.length - 1, current + (e.key === 'ArrowDown' ? 1 : -1)));
      if (rows[next]) { anchor = rows[next]; setSelection([anchor]); scrollToIndex(next); }
    } else if (e.key === 'F2' && current >= 0) {
      e.preventDefault();
      const tr = live.get(rows[current]);
      const ci = columns.findIndex(c => c.edit);
      if (tr && ci >= 0) beginEdit(tr, ci);
    } else if ((e.key === 'a' || e.key === 'A') && (e.ctrlKey || e.metaKey) && options.selection === 'extended') {
      e.preventDefault();
      setSelection(rows);
    }
  });

  function scrollToIndex(i) {
    const top = i * ROW_H + head.offsetHeight;
    if (top < el.scrollTop + head.offsetHeight) el.scrollTop = i * ROW_H;
    else if (top + ROW_H > el.scrollTop + el.clientHeight) el.scrollTop = top + ROW_H - el.clientHeight;
  }

  // ---- Editing text cells (DataGridTextColumn) ----
  function beginEdit(tr, ci) {
    const c = columns[ci];
    if (!c.edit || (c.edit.enabled && !c.edit.enabled(tr._row))) return;
    if (editingCell) commitEdit();
    const cell = tr._cells[ci];
    const input = h('input', { type: 'text', class: 'tb' + (c.cls?.includes('mono') ? ' mono' : ''), spellcheck: 'false', value: c.edit.get(tr._row) ?? '' });
    editingCell = { tr, ci, cell, input };
    clear(cell);
    cell.classList.add('edit');
    cell.append(input);
    input.focus();
    input.select();
    input.addEventListener('keydown', e => {
      if (e.key === 'Enter') { e.preventDefault(); commitEdit(); el.focus(); }
      else if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); cancelEdit(); el.focus(); }
      else if (e.key === 'Tab') {
        e.preventDefault();
        const { tr: row } = editingCell;
        commitEdit();
        const dir = e.shiftKey ? -1 : 1;
        for (let j = ci + dir; j >= 0 && j < columns.length; j += dir) if (columns[j].edit) { beginEdit(row, j); break; }
      }
    });
    input.addEventListener('blur', () => { if (editingCell?.input === input) commitEdit(); });
  }
  function finishEdit() {
    const { tr, ci, cell } = editingCell;
    editingCell = null;
    cell.classList.remove('edit');
    clear(cell);
    const c = columns[ci];
    c.render?.(tr._row, cell, api);
    c.update?.(tr._row, cell, api);
  }
  function commitEdit() {
    if (!editingCell) return;
    const { tr, ci, input } = editingCell;
    const text = input.value;
    const row = tr._row;
    finishEdit();
    if (text !== String(columns[ci].edit.get(row) ?? '')) columns[ci].edit.set(row, text);
    updateRow(row);
  }
  function cancelEdit() { if (editingCell) finishEdit(); }

  const api = {
    element: el,
    refresh,
    update,
    updateRow,
    get rows() { return rows; },
    get selected() { return [...selected].filter(r => rows.includes(r)); },
    select(list, notify = true) { setSelection(list, notify); if (list.length) { anchor = list[0]; const i = rows.indexOf(anchor); if (i >= 0) scrollToIndex(i); } },
    /** Starts editing a cell, like a double-click on it. */
    edit(row, ci) { const tr = live.get(row); if (tr) beginEdit(tr, ci); },
    scrollToEnd() { el.scrollTop = el.scrollHeight; },
    get atEnd() { return el.scrollTop + el.clientHeight >= el.scrollHeight - 4; },
  };
  return api;
}
