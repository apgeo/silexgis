// SPDX-License-Identifier: AGPL-3.0-or-later

/**
 * Where a member of a JSON text begins, by the parts of its pointer: the line and column, from one,
 * of its value, or of the innermost part of the way that is there. Null for a text that is not JSON.
 */
export function placeInJson(text: string, parts: readonly string[]): { line: number; column: number } | null {
  try {
    JSON.parse(text);
  } catch {
    return null;
  }
  const wanted = parts.map((part) => part.replaceAll('~1', '/').replaceAll('~0', '~'));
  let at = 0;
  let found = 0;
  const space = () => {
    while (/\s/.test(text[at] ?? '')) at++;
  };
  const string = () => {
    const from = at++;
    while (text[at] !== '"') at += text[at] === '\\' ? 2 : 1;
    return JSON.parse(text.slice(from, ++at)) as string;
  };
  // Reads one value; `depth` is how much of the way leads to it, or null off the way.
  const value = (depth: number | null): void => {
    space();
    if (depth !== null) found = at;
    const open = text[at];
    if (open === '{' || open === '[') {
      at++;
      for (let index = 0; ; index++) {
        space();
        if (text[at] === '}' || text[at] === ']') break;
        let name = String(index);
        if (open === '{') {
          name = string();
          space();
          at++;
        }
        value(depth !== null && wanted[depth] === name ? depth + 1 : null);
        space();
        if (text[at] !== ',') break;
        at++;
      }
      at++;
    } else if (open === '"') string();
    else while (at < text.length && !/[\s,}\]]/.test(text[at]!)) at++;
  };
  try {
    value(0);
  } catch {
    // Nested past what the stack holds: what was found so far stands.
  }
  const before = text.slice(0, found).split('\n');
  return { line: before.length, column: before.at(-1)!.length + 1 };
}
