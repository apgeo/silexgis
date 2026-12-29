// SPDX-License-Identifier: AGPL-3.0-or-later

/**
 * What can be written at a place in a pipeline file or a template's document, read from the JSON
 * Schema the server publishes for it. Nothing here knows a key of the format: a server of another
 * version completes by its own schema.
 *
 * The text is half-written while somebody types, so it is not parsed as YAML: a small reader follows
 * indentation, dashes and brackets up to the cursor, which is enough to say which mapping or list
 * the cursor is in. JSON is read as what it is in YAML, one mapping in braces.
 */
export interface SchemaNode {
  $ref?: string;
  $defs?: Record<string, SchemaNode>;
  type?: string | readonly string[];
  properties?: Record<string, SchemaNode>;
  items?: SchemaNode;
  oneOf?: readonly SchemaNode[];
  anyOf?: readonly SchemaNode[];
  allOf?: readonly SchemaNode[];
  enum?: readonly unknown[];
  const?: unknown;
  description?: string;
}

/** A mapping or a list the cursor is in, from the outside in. */
interface Frame {
  kind: 'map' | 'seq';
  /** The column its keys or dashes are at; -1 for one in brackets. */
  indent: number;
  /** In a mapping, the key whose value is being read. */
  key: string | null;
  /** In a mapping, the keys before the cursor and their plain values. */
  seen: Map<string, string>;
}

export interface CursorPlace {
  frames: readonly Frame[];
  /** Whether a key of the innermost mapping is being written, a value, or — on a fresh line — either. */
  at: 'key' | 'value' | 'start';
  /** What is written of it so far. */
  word: string;
  /** The word is in a double quote that is still open. */
  quoted: boolean;
}

export interface Suggestion {
  label: string;
  kind: 'key' | 'value';
  description?: string;
  /** For a key: whether its value is written on the lines below. */
  nested?: boolean;
}

const frame = (kind: Frame['kind'], indent: number): Frame => ({ kind, indent, key: null, seen: new Map() });

/** Deeper than any document of the format goes: the server refuses a file long before it. */
const MAX_DEPTH = 64;

const unquoted = (text: string) => text.replace(/^(["'])(.*)\1$/, '$2');

const KEY = /^("(?:[^"\\]|\\.)*"|'[^']*'|[^\s#:{}[\],"'&*!|>%@`-][^:#]*?|-[^\s:#][^:#]*?)\s*:(?=\s|$)/;

/** Where the cursor is, given the text before it; null where nothing is to be completed: in a comment or a longer text. */
export function placeOf(before: string): CursorPlace | null {
  const frames: Frame[] = [];
  const top = () => frames.at(-1);
  let at = 0;
  let scalarIndent: number | null = null;

  while (at <= before.length) {
    const end = before.indexOf('\n', at);
    const last = end < 0;
    const line = before.slice(at, last ? undefined : end);
    const blank = line.trim() === '';
    let column = line.length - line.trimStart().length;
    if (scalarIndent !== null) {
      if ((blank && !last) || column > scalarIndent) {
        if (last) return null;
        at = end + 1;
        continue;
      }
      scalarIndent = null;
    }
    if (!last && blank) {
      at = end + 1;
      continue;
    }

    let rest = line.slice(column);
    const dash = /^-(?:\s+|$)/;
    for (let found = dash.exec(rest); found; found = dash.exec(rest)) {
      while (top() && (top()!.indent > column || (top()!.indent === column && top()!.kind === 'map' && top()!.key === null))) frames.pop();
      if (!(top()?.kind === 'seq' && top()!.indent === column)) frames.push(frame('seq', column));
      if (frames.length > MAX_DEPTH) return null;
      column += found[0].length;
      rest = rest.slice(found[0].length);
    }

    const comment = rest.startsWith('#');
    const key = comment ? null : KEY.exec(rest);
    if (comment || (!key && !last && !/^[[{]/.test(rest))) {
      if (last) return null;
      at = end + 1;
      continue;
    }

    while (top() && (top()!.indent > column || (top()!.indent === column && top()!.kind === 'seq'))) frames.pop();
    let value = rest;
    if (key) {
      if (!(top()?.kind === 'map' && top()!.indent === column)) frames.push(frame('map', column));
      top()!.key = unquoted(key[1]!);
      top()!.seen.set(top()!.key!, '');
      value = rest.slice(key[0].length);
      if (last && value === '') return null;
    }

    const spaces = value.length - value.trimStart().length;
    const start = at + line.length - value.length + spaces;
    value = value.slice(spaces);
    if (/^[[{]/.test(value)) {
      const flow = inBrackets(before, start, frames);
      if (typeof flow !== 'number') return flow;
      const next = before.indexOf('\n', flow);
      if (next < 0) return null;
      at = next + 1;
      continue;
    }
    if (key && /^[|>]/.test(value)) {
      if (last) return null;
      scalarIndent = column;
    } else if (last) {
      if (/\s#/.test(value)) return null;
      const quoted = value.startsWith('"');
      const word = quoted ? value.slice(1) : value;
      if (key) return word.includes('"') ? null : { frames, at: 'value', word, quoted };
      const same = top()?.kind === 'map' && top()!.indent === column;
      return { frames, at: same || frames.length === 0 ? 'key' : 'start', word, quoted };
    } else if (key) {
      top()!.seen.set(top()!.key!, unquoted(value.replace(/\s+#.*$/, '').trim()));
    }
    at = end + 1;
  }
  return null;
}

/** Reads brackets from the one at `start`: the place after the one that closes it, or where the cursor is inside. */
function inBrackets(text: string, start: number, outer: readonly Frame[]): number | CursorPlace | null {
  const frames = [...outer];
  const depth = frames.length;
  let word = '';
  let quote = '';
  let afterQuote = false;
  const settle = () => {
    const inner = frames.at(-1)!;
    if (inner.kind === 'map' && inner.key !== null) inner.seen.set(inner.key, word.trim());
    word = '';
    afterQuote = false;
  };
  for (let i = start; i < text.length; i++) {
    const c = text[i]!;
    if (quote) {
      if (c === '\\' && quote === '"') word += text[++i] ?? '';
      else if (c === quote) {
        quote = '';
        afterQuote = true;
      } else word += c;
    } else if (c === '"' || (c === "'" && word.trim() === '')) {
      quote = c;
      word = '';
    } else if (c === '{' || c === '[') {
      frames.push(frame(c === '{' ? 'map' : 'seq', -1));
      if (frames.length > MAX_DEPTH) return null;
      word = '';
      afterQuote = false;
    } else if (c === '}' || c === ']') {
      settle();
      frames.pop();
      if (frames.length === depth) return i + 1;
    } else if (c === ',') {
      settle();
      frames.at(-1)!.key = null;
    } else if (c === ':' && frames.at(-1)!.kind === 'map' && frames.at(-1)!.key === null && (afterQuote || /\s|$/.test(text[i + 1] ?? ' '))) {
      frames.at(-1)!.key = word.trim();
      frames.at(-1)!.seen.set(word.trim(), '');
      word = '';
      afterQuote = false;
      if (i === text.length - 1) return null;
    } else if (c === '#' && /\s/.test(text[i - 1] ?? ' ')) {
      const next = text.indexOf('\n', i);
      if (next < 0) return null;
      i = next;
    } else word += c;
  }
  if (afterQuote || quote === "'") return null;
  const inner = frames.at(-1)!;
  return { frames, at: inner.kind === 'map' && inner.key === null ? 'key' : 'value', word: word.trimStart(), quoted: quote === '"' };
}

/** Own members only: a key named like something every object has is no key of the schema. */
const own = <T>(record: Record<string, T> | undefined, key: string): T | undefined =>
  record && Object.hasOwn(record, key) ? record[key] : undefined;

/** The plain nodes a node stands for: references followed, alternatives and combinations taken apart. */
function plain(node: SchemaNode | undefined, root: SchemaNode, left = 24): SchemaNode[] {
  if (!node || left === 0) return [];
  const found: SchemaNode[] = [node];
  const name = node.$ref?.startsWith('#/$defs/') ? node.$ref.slice('#/$defs/'.length) : null;
  if (name) found.push(...plain(own(root.$defs, name), root, left - 1));
  for (const part of [...(node.oneOf ?? []), ...(node.anyOf ?? []), ...(node.allOf ?? [])]) found.push(...plain(part, root, left - 1));
  return found;
}

/** Whether a mapping with these values can still be this alternative: its fixed values are not contradicted. */
const possible = (node: SchemaNode, seen: ReadonlyMap<string, string>) =>
  [...seen].every(([key, value]) => {
    const fixed = own(node.properties, key)?.const;
    return fixed === undefined || value === '' || String(fixed) === value;
  });

/** What the schema lets be written at the place, keys that are already there left out. */
export function suggestionsAt(place: CursorPlace, schema: SchemaNode): Suggestion[] {
  let nodes = plain(schema, schema);
  let inner: Frame | undefined;
  for (const [index, step] of place.frames.entries()) {
    if (step.kind === 'seq') {
      nodes = nodes.flatMap((node) => plain(node.items, schema));
      continue;
    }
    const alternatives = nodes.filter((node) => possible(node, step.seen));
    if (index === place.frames.length - 1 && place.at === 'key') {
      nodes = alternatives;
      inner = step;
      break;
    }
    // The value being written says nothing yet of which alternative it belongs to.
    const others = new Map([...step.seen].filter(([key]) => key !== step.key));
    nodes = nodes.filter((node) => possible(node, others)).flatMap((node) => plain(own(node.properties, step.key ?? ''), schema));
  }

  const found = new Map<string, Suggestion>();
  const add = (suggestion: Suggestion) => {
    const known = found.get(suggestion.label);
    if (!known || (!known.description && suggestion.description)) found.set(suggestion.label, suggestion);
  };
  for (const node of nodes) {
    if (place.at !== 'value') {
      for (const [key, value] of Object.entries(node.properties ?? {})) {
        if (inner?.seen.has(key)) continue;
        const parts = plain(value, schema);
        add({
          label: key,
          kind: 'key',
          description: parts.find((part) => part.description)?.description,
          nested: parts.some((part) => part.type === 'object' || part.type === 'array' || part.properties || part.items),
        });
      }
    }
    if (place.at !== 'key') {
      const values = [...(node.enum ?? []), ...(node.const === undefined ? [] : [node.const]), ...(node.type === 'boolean' ? [true, false] : [])];
      for (const value of values) {
        if (value !== null && typeof value !== 'object') add({ label: String(value), kind: 'value', description: node.description });
      }
    }
  }
  return [...found.values()];
}
