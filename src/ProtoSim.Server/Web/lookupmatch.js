// Lookup tables: matching tag names to patterns, by the same rules as ProtoSim.Core's LookupTable.cs (change both together).

/** Compiled patterns by their text: matching runs for every visible tag on every live update. */
const compiled = new Map();

/**
 * x or # is a number of any length, which may also be missing (a lower-case x also matches the letter x), * is any text,
 * everything else is itself in any case. numbered wants a number at every placeholder and is tried first, so that an *
 * doesn't swallow the number; letters is how many letters x each placeholder stands for when it isn't a number.
 */
function compile(pattern) {
  let re = compiled.get(pattern);
  if (re) return re;
  const letters = [];
  let numbered = '^', optional = '^';
  for (const part of pattern.trim().match(/[x#]+|\*+|[^x#*]+/g) || []) {
    if (part[0] === 'x' || part[0] === '#') {
      const n = part.includes('#') ? 0 : part.length;
      letters.push(n);
      // Letters before the number are for names such as Max1, written as Maxx.
      numbered += n ? `(x{0,${n - 1}}[0-9]+|x{${n}})` : '([0-9]+)';
      optional += n ? `(x{0,${n}}[0-9]*)` : '([0-9]*)';
      continue;
    }
    const source = part[0] === '*' ? '.*' : part.replace(/[.*+?^${}()|[\]\\\-/]/g, '\\$&');
    numbered += source;
    optional += source;
  }
  re = { numbered: new RegExp(`${numbered}$`, 'ids'), optional: new RegExp(`${optional}$`, 'ids'), letters };
  if (compiled.size > 1000) compiled.clear(); // patterns being typed
  compiled.set(pattern, re);
  return re;
}

/** null when the name doesn't match, else { number }: the number at the pattern's last x or #, or null without one. */
export function matchPattern(pattern, name) {
  const { numbered, optional, letters } = compile(pattern);
  const m = numbered.exec(name) || optional.exec(name);
  if (!m) return null;
  for (let g = m.length - 1; g > 0; g--) {
    if (m[g] && !/[0-9]$/.test(m[g]) && m[g].length === letters[g - 1]) continue; // an x that was the letter x
    let start = m.indices[g][1], end = start;
    while (start > 0 && /[0-9]/.test(name[start - 1])) start--;
    while (end < name.length && /[0-9]/.test(name[end])) end++;
    return { number: end > start ? Math.min(Number(name.slice(start, end)), 0x7fffffff) : null };
  }
  return { number: null };
}

/** The first table with a pattern that matches the name: { table, number }, or null. */
function find(tables, name) {
  for (const table of tables) {
    for (const pattern of table.patterns) {
      const m = pattern.trim() && matchPattern(pattern, name);
      if (m) return { table, number: m.number };
    }
  }
  return null;
}

/** Only String tags with the internal source take their value from a table. */
const canLookUp = tag => tag.dataType === 'String' && !tag.clientId;

/**
 * Pairs of [tag, { table, number, value }] for one endpoint's tags that match a table (value null: it has none for the
 * tag). Takes all the endpoint's tags, in order, because a table without numbers hands out its values in that order.
 */
export function matchDevice(tables, tags) {
  const result = [], next = new Map();
  if (!tables?.length) return result;
  for (const tag of tags) {
    const m = find(tables, tag.name);
    if (!m) continue;
    const { table } = m, number = table.numbered ? m.number : null;
    let index = -1;
    if (table.numbered) index = (number ?? table.firstNumber) - table.firstNumber;
    else if (canLookUp(tag)) { index = next.get(table) ?? 0; next.set(table, index + 1); } // others don't use a value up
    result.push([tag, { table, number, value: table.values[index] ?? null }]);
  }
  return result;
}

/** Why a tag whose name matches doesn't get its value from the table; null when it does. */
export function matchProblem(match, tag) {
  if (tag.dataType !== 'String') return 'Not a String tag';
  if (tag.clientId) return 'Uses a remote tag';
  if (match.value !== null) return null;
  return match.number !== null ? `No value for number ${match.number}` : 'No value left in the list';
}

/** Each endpoint's matches, kept for a moment: the tag grid asks for every visible tag on every live update. */
const recent = new WeakMap();

/** Why the tag can't be changed when a lookup table sets its value (the desktop's SimTag.ReadOnlyReason), else null. */
export function lookupHint(tables, tag, device) {
  if (!canLookUp(tag) || !tables?.length) return null;
  let match;
  if (tables.some(t => !t.numbered)) {
    let known = recent.get(device);
    if (!known || known.tables !== tables || Date.now() - known.at > 500) {
      known = { tables, at: Date.now(), matches: new Map(matchDevice(tables, device.tags)) };
      recent.set(device, known);
    }
    match = known.matches.get(tag);
  } else match = matchDevice(tables, [tag])[0]?.[1];
  return match && match.value !== null ? `Set by the lookup table '${match.table.name}'.` : null;
}
