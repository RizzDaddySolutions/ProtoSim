// The Lookup Tables page, laid out like the desktop's Views/LookupsView.axaml: fixed lists of values for the String tags
// whose names match a pattern. Files are the same as ProtoSim.Core's LookupFiles.cs reads and writes.

import { h, btn, textbox, checkbox, showError, confirmBox, alertBox, dialog, newId, dropButton, pickFile, saveText } from './ui.js';
import { app, changed } from './state.js';
import { dataGrid } from './grid.js';
import { matchDevice, matchProblem } from './lookupmatch.js';

let selectedId = null; // remembered while other pages are shown

export function lookupsPage() {
  const tables = () => app.doc.lookupTables;
  const current = () => tables().find(t => t.id === selectedId) || null;
  let matches = new Map(); // table id -> [{ tag, value, status }]
  let valueRows = [];
  let selectedValue = null;

  const isNameFree = (name, except) => !!name && !tables().some(t => t !== except && t.name.toLowerCase() === name.toLowerCase());
  const patternsOf = text => text.split(/\r?\n/).map(p => p.trim()).filter(Boolean);
  const edited = () => { changed(); findMatches(); };

  // ---- Lists ----

  const tableGrid = dataGrid([
    { header: 'Name', width: 90, star: 2, update: (t, c) => { c.textContent = t.name; } },
    { header: 'Tag Patterns', width: 110, star: 3, cls: 'mono', update: (t, c) => { c.textContent = t.patterns.join(', '); } },
    { header: 'Values', width: 90, update: (t, c) => { c.textContent = t.values.length; } },
    { header: 'Tags', width: 76, update: (t, c) => { c.textContent = (matches.get(t.id) || []).filter(m => !m.status).length; } },
  ], {
    rows: tables, selection: 'single', empty: 'Add a table, or import tables from a CSV or JSON file.',
    onSelect: ([t]) => { if (t && t.id !== selectedId) { selectedId = t.id; showTable(); } },
  });

  const valueGrid = dataGrid([
    { header: 'Number', width: 96, render: (r, c) => { c.textContent = current() ? firstRow(current()) + r.index : ''; } },
    { header: 'Value', width: 120, star: 1, render: (r, c) => { c.textContent = current()?.values[r.index] ?? ''; },
      edit: { get: r => current()?.values[r.index], set: (r, text) => { const t = current(); if (t) { t.values[r.index] = text; edited(); } } } },
  ], { rows: () => valueRows, selection: 'single', onSelect: ([r]) => { selectedValue = r || null; buttons(); } });

  let matchKey = '';
  const matchGrid = dataGrid([
    { header: 'Tag', width: 120, star: 3, render: (m, c) => { c.textContent = m.tag; } },
    { header: 'Value', width: 80, star: 2, render: (m, c) => { c.textContent = m.value; } },
    { header: 'Status', width: 80, star: 2, cls: 'errorCell', render: (m, c) => { c.textContent = m.status; c.title = m.status; } },
  ], { rows: () => matches.get(selectedId) || [], selection: 'single' });

  /** Which tags match which table; the grids are only redrawn when that changed. */
  function findMatches() {
    matches = new Map(tables().map(t => [t.id, []]));
    for (const d of app.doc.devices) {
      for (const [tag, m] of matchDevice(tables(), d.tags)) {
        if (!m) continue;
        const status = matchProblem(m, tag);
        matches.get(m.table.id).push({ tag: `${d.name}/${tag.name}`, value: status ? '' : m.value, status: status || '' });
      }
    }
    tableGrid.update();
    const key = JSON.stringify([selectedId, matches.get(selectedId)]);
    if (key !== matchKey) { matchKey = key; matchGrid.refresh(); }
  }

  // ---- The selected table ----

  const nameError = h('div', { class: 'error', hidden: true });
  const nameBox = textbox('', {
    onchange: () => {
      const t = current(), name = nameBox.value.trim();
      if (!t) return;
      const free = isNameFree(name, t);
      nameError.hidden = free;
      nameError.textContent = free ? '' : `'${name}' is empty or already used.`;
      if (free && name !== t.name) { t.name = name; edited(); }
      nameBox.value = t.name;
    },
  });
  const patternBox = h('textarea', {
    class: 'tb', spellcheck: 'false', placeholder: 'PMP-x.CNDx.DESC',
    oninput: () => { const t = current(); if (t) { t.patterns = patternsOf(patternBox.value); edited(); } },
  });

  const numberedBox = checkbox(true, on => { const t = current(); if (t) { t.numbered = on; edited(); showNumbering(); } });
  const firstBox = textbox('', {
    inputmode: 'numeric', title: 'The number that picks the first value',
    onchange: () => {
      const t = current(), text = firstBox.value.trim();
      if (!t) return;
      if (/^\d+$/.test(text) && Number(text) <= MAX_NUMBER && Number(text) !== t.firstNumber) { t.firstNumber = Number(text); edited(); }
      showNumbering();
    },
  });
  const numberingHint = h('div', { class: 'caption' });

  function showNumbering() {
    const t = current();
    if (!t) return;
    numberedBox.checked = t.numbered;
    firstBox.value = t.firstNumber;
    firstBox.disabled = !t.numbered;
    numberingHint.textContent = t.numbered
      ? 'The last x or # is the number that picks the value. A name without a number gets the first value.'
      : 'The matching String tags of each endpoint take the values in the order they are listed.';
    valueGrid.refresh();
  }

  function showTable() {
    const t = current();
    detail.hidden = !t;
    nameError.hidden = true;
    nameBox.value = t?.name ?? '';
    patternBox.value = t?.patterns.join('\n') ?? '';
    showNumbering();
    showValues();
    findMatches();
  }

  function showValues(select = -1) {
    valueRows = (current()?.values || []).map((_, index) => ({ index }));
    selectedValue = null;
    valueGrid.refresh();
    valueGrid.select(valueRows[select] ? [valueRows[select]] : []);
    buttons();
  }

  function buttons() {
    removeBtn.disabled = !current();
    exportBtn.disabled = !tables().length;
    removeValueBtn.disabled = !selectedValue;
  }

  function show(id) {
    selectedId = id;
    tableGrid.refresh();
    tableGrid.select(current() ? [current()] : [], false);
    showTable();
  }

  function addTable() {
    let n = 1;
    while (!isNameFree(`Lookup ${n}`)) n++;
    const table = { id: newId(), name: `Lookup ${n}`, patterns: [], numbered: true, firstNumber: 0, values: [] };
    tables().push(table);
    changed();
    show(table.id);
  }

  async function removeTable() {
    const t = current();
    if (!t || !await confirmBox('Remove Lookup Table?', `Remove the lookup table '${t.name}'? Its tags keep their values and can be changed again.`, 'Yes', 'No')) return;
    const index = tables().indexOf(t);
    if (index < 0) return;
    tables().splice(index, 1);
    changed();
    show(tables()[Math.min(index, tables().length - 1)]?.id ?? null);
  }

  // ---- Values ----

  function addValue() {
    const t = current();
    if (!t) return;
    t.values.push('');
    edited();
    showValues(t.values.length - 1);
    valueGrid.edit(valueRows.at(-1), 1); // so a list can be typed in without double-clicking each row
  }

  function removeValue() {
    const t = current();
    if (!t || !selectedValue) return;
    const index = selectedValue.index;
    t.values.splice(index, 1);
    edited();
    showValues(Math.min(index, t.values.length - 1));
  }

  async function editValues() {
    const t = current();
    if (!t) return;
    const box = h('textarea', { class: 'tb', spellcheck: 'false', style: { width: '100%', height: '320px', fontFamily: 'inherit' } }, t.values.join('\n'));
    const text = await dialog('Edit Values', [h('p', { class: 'caption' }, t.numbered ? `One value per line. The first line is number ${t.firstNumber}.` : 'One value per line, in the order the tags take them.'), box],
      [{ label: 'Cancel', value: null }, { label: 'OK', value: () => box.value, primary: true }]);
    if (text === null) return;
    const kept = text.trimEnd();
    t.values = kept ? kept.split('\n').map(v => v.trim()) : [];
    edited();
    showValues();
  }

  // ---- Files ----

  async function importTables() {
    const file = await pickFile('.csv,.json,text/csv,application/json');
    if (!file) return;
    let imported;
    try { imported = readLookups(await file.text()); } catch (e) { await alertBox('Import Lookup Tables', e.message); return; }
    let added = 0, replaced = 0;
    for (const t of imported) {
      const existing = tables().find(x => x.name.toLowerCase() === t.name.toLowerCase());
      if (existing) { existing.patterns = t.patterns; existing.numbered = t.numbered; existing.firstNumber = t.firstNumber; existing.values = t.values; replaced++; } else { tables().push(t); added++; }
    }
    changed();
    show(tables().find(x => x.name.toLowerCase() === imported[0].name.toLowerCase()).id);
    const count = n => (n === 1 ? '1 lookup table' : `${n} lookup tables`);
    await alertBox('Import Lookup Tables', `Added ${count(added)} and replaced ${count(replaced)}.`);
  }

  const exportTables = json => saveText(writeLookups(tables(), json), `lookup-tables.${json ? 'json' : 'csv'}`, json ? 'application/json' : 'text/csv',
    { title: `Export Lookup Tables as ${json ? 'JSON' : 'CSV'}` });

  // ---- Layout ----

  const removeBtn = btn('Remove', { toolbar: true, title: 'Remove the selected lookup table', onclick: () => removeTable().catch(showError) });
  const exportBtn = dropButton(btn('Export', { toolbar: true, chevron: true, title: 'Export all lookup tables to a CSV or JSON file' }), [
    { label: 'As CSV…', action: () => exportTables(false) }, { label: 'As JSON…', action: () => exportTables(true) }]);
  const removeValueBtn = btn('Remove', { toolbar: true, title: 'Remove the selected value; the values after it move up one number', onclick: removeValue });
  const detail = h('div', { class: 'lookup-detail' },
    h('div', { class: 'lookup-fields' },
      h('span', null, 'Name'), h('div', null, nameBox, nameError),
      h('span', { class: 'top' }, 'Tag Patterns'), patternBox,
      h('span'), h('div', { class: 'caption' }, 'One pattern per line: x or # is a number of any length, or none; * is any text.'),
      h('span', { class: 'numbering' }, 'Numbering'),
      h('div', { class: 'numbering' }, h('label', { class: 'check' }, numberedBox, 'Use the Number in the Tag Name'), h('span', null, 'First Number'), firstBox),
      h('span'), numberingHint),
    h('div', { class: 'toolbar-row values' },
      btn('Add Value', { icon: 'add', toolbar: true, onclick: addValue }),
      removeValueBtn,
      btn('Edit as Text…', { toolbar: true, title: 'Type, paste or reorder the values as text, one per line', onclick: () => editValues().catch(showError) })),
    valueGrid.element,
    h('div', { class: 'sectionHeader' }, 'MATCHING TAGS'),
    matchGrid.element);
  matchGrid.element.classList.add('matches');

  const element = h('div', { class: 'page' },
    h('div', { class: 'toolbar-row' },
      btn('Add Table', { icon: 'add', toolbar: true, onclick: addTable }), removeBtn,
      btn('Import…', { toolbar: true, title: 'Import lookup tables from a CSV or JSON file; a table with the same name is replaced', onclick: () => importTables().catch(showError) }),
      exportBtn),
    h('div', { class: 'help-text' }, 'String tags whose names match a table\'s pattern always hold a value from its list. When a tag matches several tables, the first one is used.'),
    h('div', { class: 'lookup-body' }, tableGrid.element, detail));

  show(current()?.id ?? tables()[0]?.id ?? null);
  return { element, live: findMatches };
}

// ---- Files (the same as ProtoSim.Core's LookupFiles.cs) ----

const MAX_VALUES = 10000, MAX_NUMBER = 999999;
/** The number shown for the first value: without numbers, the values are counted from 1. */
const firstRow = t => (t.numbered ? t.firstNumber : 1);
const quote = s => (/[,"\r\n]/.test(s) ? `"${s.replaceAll('"', '""')}"` : s);
const clean = patterns => [...new Set(patterns.map(p => String(p ?? '').trim()).filter(Boolean))];

export function writeLookups(tables, json) {
  if (json) return JSON.stringify({ lookupTables: tables.map(t => ({ name: t.name, patterns: t.patterns, numbered: t.numbered, firstNumber: t.firstNumber, values: t.values })) }, null, 2);
  const lines = ['Table,Pattern,Numbered,Number,Value'];
  for (const t of tables) {
    const start = `${quote(t.name)},${quote(t.patterns.join('|'))},${t.numbered}`;
    if (!t.values.length) lines.push(`${start},,`); // so a table without values comes back
    t.values.forEach((v, i) => lines.push(`${start},${firstRow(t) + i},${quote(v)}`));
  }
  return lines.join('\r\n') + '\r\n';
}

export function readLookups(text) {
  text = text.replace(/^\uFEFF/, '');
  const tables = /^\s*[[{]/.test(text) ? readJson(text) : readCsv(text);
  if (!tables.length) throw new Error('The file contains no lookup tables.');
  return tables;
}

function tableNamed(tables, name) {
  let t = tables.find(x => x.name.toLowerCase() === name.toLowerCase());
  if (!t) { t = { id: newId(), name, patterns: [], numbered: true, firstNumber: 0, values: [] }; tables.push(t); }
  return t;
}

function readJson(text) {
  const lower = o => Object.fromEntries(Object.entries(o || {}).map(([k, v]) => [k.toLowerCase(), v]));
  const texts = (list, what) => {
    if (list == null) return [];
    if (!Array.isArray(list) || list.some(v => v !== null && typeof v !== 'string')) throw new Error(`Not a valid lookup table JSON file: ${what} must be a list of texts.`);
    return list.map(v => v ?? '');
  };
  let data;
  try { data = JSON.parse(text); } catch (e) { throw new Error(`Not a valid lookup table JSON file: ${e.message}`); }
  const list = Array.isArray(data) ? data : lower(data).lookuptables ?? [];
  if (!Array.isArray(list)) throw new Error('Not a valid lookup table JSON file: lookupTables must be a list.');
  const tables = [];
  for (const raw of list) {
    if (!raw) continue;
    const o = lower(raw);
    const patterns = clean([...texts(o.patterns, 'patterns'), o.pattern]);
    const name = String(o.name ?? '').trim() || patterns[0];
    if (!name) throw new Error('Every lookup table in the JSON file needs a name or a pattern.');
    const t = tableNamed(tables, name);
    t.patterns = clean([...t.patterns, ...patterns]);
    if (o.numbered != null && typeof o.numbered !== 'boolean') throw new Error('Not a valid lookup table JSON file: numbered must be true or false.');
    t.numbered = o.numbered ?? t.numbered;
    t.firstNumber = o.firstnumber ?? t.firstNumber;
    if (!Number.isInteger(t.firstNumber) || t.firstNumber < 0 || t.firstNumber > MAX_NUMBER) throw new Error(`The first number of table '${name}' must be from 0 to ${MAX_NUMBER}.`);
    t.values.push(...texts(o.values, 'values'));
  }
  return tables;
}

/** RFC 4180 CSV: quoted fields may contain commas, quotes ("") and line breaks. */
function csvRows(text) {
  const rows = [];
  let row = [], field = '', quoted = false;
  const end = () => { row.push(field); field = ''; };
  for (let i = 0; i < text.length; i++) {
    const c = text[i];
    if (quoted) {
      if (c === '"' && text[i + 1] === '"') { field += '"'; i++; } else if (c === '"') quoted = false; else field += c;
    } else if (c === '"') quoted = true;
    else if (c === ',') end();
    else if (c === '\n') { end(); rows.push(row); row = []; }
    else if (c !== '\r') field += c;
  }
  end();
  rows.push(row);
  return rows.filter(r => r.some(c => c.trim()));
}

function readCsv(text) {
  const [head, ...rows] = csvRows(text);
  if (!head) return [];
  const header = head.map(c => c.trim().toLowerCase());
  const at = { name: header.indexOf('table'), pattern: header.indexOf('pattern'), numbered: header.indexOf('numbered'), number: header.indexOf('number'), value: header.indexOf('value') };
  if (at.pattern < 0 || at.value < 0) throw new Error('CSV must have at least Pattern and Value columns.');
  const tables = [], values = new Map();
  for (const row of rows) {
    const cell = i => row[i] ?? '';
    const patterns = clean(cell(at.pattern).split('|'));
    const name = cell(at.name).trim() || patterns[0];
    if (!name) throw new Error('Every CSV row needs a table name or a pattern.');
    const t = tableNamed(tables, name);
    t.patterns = clean([...t.patterns, ...patterns]);
    const number = cell(at.number).trim(), value = cell(at.value);
    const numbered = cell(at.numbered).trim().toLowerCase();
    if (numbered && numbered !== 'true' && numbered !== 'false') throw new Error(`Numbered in table '${name}' must be true or false.`);
    if (numbered) t.numbered = numbered === 'true';
    if (!values.has(t)) values.set(t, new Map());
    const list = values.get(t);
    if (!number) { if (value) list.set(list.size ? Math.max(...list.keys()) + 1 : 0, value); continue; } // no number: the next value
    const n = Number(number);
    if (!/^\d+$/.test(number) || n > MAX_NUMBER) throw new Error(`'${number}' in table '${name}' isn't a valid number. Use whole numbers from 0 to ${MAX_NUMBER}.`);
    list.set(n, value);
  }
  for (const [t, list] of values) {
    if (!list.size) continue;
    const first = Math.min(...list.keys()), last = Math.max(...list.keys()); // the lowest number is the table's first
    if (last - first >= MAX_VALUES) throw new Error(`The numbers in table '${t.name}' are too far apart. A table can have ${MAX_VALUES} values.`);
    if (t.numbered) t.firstNumber = first;
    for (let n = first; n <= last; n++) t.values.push(list.get(n) ?? '');
  }
  return tables;
}
