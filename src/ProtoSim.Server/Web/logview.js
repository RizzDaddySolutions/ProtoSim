// The traffic view, like the desktop's Views/LogView.axaml: Pause, Clear, Export, Capture, Auto-scroll, Frames, Events,
// a minimum level and a search box over a grid of Time, Type, Remote, Summary and Bytes.

import { h, btn, checkbox, combo, saveText } from './ui.js';
import { dataGrid } from './grid.js';

const LEVELS = ['Trace', 'Information', 'Warning', 'Error'];
const MAX = 10000;
const dirText = d => ({ Rx: 'RX', Tx: 'TX', Warning: 'WARN', Error: 'ERROR' }[d] || 'INFO');
const level = d => ({ Error: 3, Warning: 2, Info: 1 }[d] ?? 0);
const time = ts => {
  const d = new Date(ts);
  return `${String(d.getHours()).padStart(2, '0')}:${String(d.getMinutes()).padStart(2, '0')}:${String(d.getSeconds()).padStart(2, '0')}.${String(d.getMilliseconds()).padStart(3, '0')}`;
};

export function logView({ name = 'traffic' } = {}) {
  const entries = [];
  const pending = [];
  const opts = { paused: false, capture: true, autoScroll: true, frames: true, events: true, min: 0, search: '' };

  const pause = btn('Pause', { icon: 'pause', title: 'Pause the display (traffic keeps being captured)' });
  pause.style.margin = '0 6px 0 0';
  pause.addEventListener('click', () => {
    opts.paused = !opts.paused;
    pause.classList.toggle('checked', opts.paused);
    if (!opts.paused) flushPending();
  });
  const clearBtn = btn('Clear', { icon: 'clear', toolbar: true, title: 'Clear the current viewer', onclick: () => { entries.length = 0; pending.length = 0; refresh(); } });
  const exportBtn = btn('Export', { icon: 'export', toolbar: true, onclick: () => exportLog() });
  const check = (label, key, title) => h('label', { class: 'check', title, style: { margin: '0 8px' } }, checkbox(opts[key], v => { opts[key] = v; if (key !== 'capture' && key !== 'autoScroll') refresh(); }), label);
  const levelBox = combo(LEVELS, 'Trace', v => { opts.min = LEVELS.indexOf(v); refresh(); }, { style: { width: '125px' } });
  const search = h('input', { type: 'text', class: 'tb', spellcheck: 'false', style: { width: '220px' }, title: 'Searches time, type, remote address, summary or bytes', oninput: e => { opts.search = e.target.value.trim().toLowerCase(); refresh(); } });

  const visible = e => {
    const frame = e.direction === 'Rx' || e.direction === 'Tx';
    if (frame ? !opts.frames : !opts.events) return false;
    if (level(e.direction) < opts.min) return false;
    if (!opts.search) return true;
    return `${e._time} ${dirText(e.direction)} ${e.remote || ''} ${e.summary || ''}`.toLowerCase().includes(opts.search);
  };

  const grid = dataGrid([
    { header: 'Time', width: 96, cls: 'mono', render: (e, c) => { c.textContent = e._time; } },
    { header: 'Type', width: 64, render: (e, c) => { c.textContent = dirText(e.direction); c.classList.add('dir', e.direction); } },
    { header: 'Remote', width: 150, render: (e, c) => { c.textContent = e.remote || ''; } },
    { header: 'Summary', width: 520, render: (e, c) => { c.textContent = e.summary || ''; c.title = e.summary || ''; } },
    { header: 'Bytes', width: 160, cls: 'mono', render: (e, c) => { c.textContent = e.hex || ''; } },
  ], { rows: () => entries.filter(visible), selection: 'extended' });
  grid.element.querySelector('.dg-body').style.fontSize = '12px';

  const element = h('div', { class: 'tab-body' },
    h('div', { class: 'toolbar-row' }, pause, clearBtn, exportBtn,
      check('Capture', 'capture', 'Turn off to stop recording traffic'), check('Auto-scroll', 'autoScroll'), check('Frames', 'frames'), check('Events', 'events'),
      h('span', { style: { margin: '0 6px 0 12px' } }, 'At least'), levelBox,
      h('span', { style: { margin: '0 6px 0 12px' } }, 'Search'), search),
    grid.element);

  function refresh() {
    exportBtn.disabled = entries.length === 0;
    const end = grid.atEnd;
    grid.refresh();
    if (opts.autoScroll || end) grid.scrollToEnd();
  }

  function flushPending() {
    if (!pending.length) return;
    entries.push(...pending.splice(0));
    if (entries.length > MAX) entries.splice(0, entries.length - MAX);
    refresh();
  }

  function exportLog() {
    const csv = ['Time,Type,Remote,Summary,Bytes', ...entries.map(e =>
      [new Date(e.timestamp).toISOString(), dirText(e.direction), e.remote || '', e.summary || '', e.hex || ''].map(v => /[",\n]/.test(v) ? `"${v.replaceAll('"', '""')}"` : v).join(','))].join('\n');
    saveText(csv, `${name}-${new Date().toISOString().replace(/[:.]/g, '-')}.csv`, 'text/csv');
  }

  refresh();
  return {
    element,
    add(list) {
      if (!opts.capture || !list?.length) return;
      for (const e of list) { e._time = time(e.timestamp); pending.push(e); }
      if (!opts.paused) flushPending();
    },
    clear() { entries.length = 0; pending.length = 0; refresh(); },
  };
}
