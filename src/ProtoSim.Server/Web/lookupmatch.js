// Lookup tables: matching tag names to patterns, by the same rules as ProtoSim.Core's LookupTable.cs (change both together).

/** Compiled patterns by their text: matching runs for every visible tag on every live update. */
const compiled = new Map();

/** x or # is one digit (a lower-case x also matches the letter x), * is any text, everything else is itself in any case. */
function compile(pattern) {
  let re = compiled.get(pattern);
  if (re) return re;
  const source = pattern.trim().replace(/[x#]+|\*+|[^x#*]+/g, part => {
    if (part[0] === '*') return '.*';
    if (part[0] === 'x' || part[0] === '#') return `(${[...part].map(c => (c === 'x' ? '[0-9x]' : '[0-9]')).join('')})`;
    return part.replace(/[.*+?^${}()|[\]\\\-/]/g, '\\$&');
  });
  re = new RegExp(`^${source}$`, 'ids');
  if (compiled.size > 1000) compiled.clear(); // patterns being typed
  compiled.set(pattern, re);
  return re;
}

/** null when the name doesn't match, else { number }: the number at the pattern's last x or #, or null without one. */
export function matchPattern(pattern, name) {
  const m = compile(pattern).exec(name);
  if (!m) return null;
  for (let g = m.length - 1; g > 0; g--) {
    if (!/^[0-9]+$/.test(m[g])) continue; // an x that was the letter x
    let [start, end] = m.indices[g];
    while (start > 0 && /[0-9]/.test(name[start - 1])) start--;
    while (end < name.length && /[0-9]/.test(name[end])) end++;
    const number = Number(name.slice(start, end));
    return { number: number <= 0x7fffffff ? number : null };
  }
  return { number: null };
}

/** The first table with a pattern that matches: { table, number, value } (value null: none for the number), or null. */
export function matchTables(tables, name) {
  for (const table of tables || []) {
    for (const pattern of table.patterns) {
      if (!pattern.trim()) continue;
      const m = matchPattern(pattern, name);
      if (m) return { table, number: m.number, value: m.number >= 1 ? table.values[m.number - 1] ?? null : null };
    }
  }
  return null;
}

/** Why a tag whose name matches doesn't get its value from the table; null when it does. */
export function matchProblem(match, tag) {
  if (tag.dataType !== 'String') return 'Not a String tag';
  if (tag.clientId) return 'Uses a remote tag';
  if (match.number === null) return 'The pattern has no x or #';
  return match.value === null ? `No value for number ${match.number}` : null;
}

/** Why the tag can't be changed when a lookup table sets its value (the desktop's SimTag.ReadOnlyReason), else null. */
export function lookupHint(tables, tag) {
  if (tag.dataType !== 'String' || tag.clientId || !tables?.length) return null;
  const match = matchTables(tables, tag.name);
  return match && match.value !== null ? `Set by the lookup table '${match.table.name}'.` : null;
}
