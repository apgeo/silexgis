// SPDX-License-Identifier: AGPL-3.0-or-later
import { describe, expect, it } from 'vitest';
import { placeInJson } from './placeInJson.ts';

describe('where a pointer leads in a JSON text', () => {
  const text = '{\n  "a": [1, { "b/c": "x\\"}" }],\n  "d": { "constructor": true }\n}';

  it('finds a value in lists and mappings', () => {
    expect(placeInJson(text, ['a', '1', 'b~1c'])).toEqual({ line: 2, column: 21 });
    expect(placeInJson(text, ['d', 'constructor'])).toEqual({ line: 3, column: 25 });
    expect(placeInJson(text, [])).toEqual({ line: 1, column: 1 });
  });

  it('stops at the last part that is there', () => {
    expect(placeInJson(text, ['d', 'toString', 'x'])).toEqual({ line: 3, column: 8 });
  });

  it('says nothing of a text that is not JSON, and ends on one nested without end', () => {
    expect(placeInJson('{ "a": ', ['a'])).toBeNull();
    expect(placeInJson(`${'['.repeat(100_000)}${']'.repeat(100_000)}`, ['0'])?.line ?? 1).toBe(1);
  });
});
