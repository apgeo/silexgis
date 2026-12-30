// SPDX-License-Identifier: AGPL-3.0-or-later
import { readFileSync } from 'node:fs';
import path from 'node:path';
import { describe, expect, it } from 'vitest';
import { placeOf, suggestionsAt, type SchemaNode } from './schemaCompletion.ts';

/** The schema the server publishes, read out of its source, so the completion is proved against what it will be given. */
function published(): SchemaNode {
  const source = readFileSync(path.resolve(process.cwd(), '../server/src/SilexGis.Domain/Pipelines/PipelineSchemas.cs'), 'utf8');
  const found = [...source.matchAll(/"""\n([\s\S]*?)\n\s*"""/g)].map((m) => m[1]!).find((text) => text.includes('"after-build"') && text.includes('"targets"'));
  return JSON.parse(found!) as SchemaNode;
}

const schema = published();

/** What is offered at the bar in the text. */
function offered(text: string, by: SchemaNode = schema): string[] {
  const place = placeOf(text.slice(0, text.indexOf('¦')));
  return place ? suggestionsAt(place, by).map((s) => s.label) : [];
}

describe('what a pipeline file can say at the cursor', () => {
  it('offers the file’s own keys, without those it has', () => {
    const keys = offered('version: 1\nkind: therion-project\n¦');
    expect(keys).toEqual(expect.arrayContaining(['targets', 'checks', 'steps', 'stages']));
    expect(keys).not.toContain('version');
    expect(keys).not.toContain('uses');
  });

  it('offers a fixed value after its key', () => {
    expect(offered('kind: ¦')).toContain('therion-project');
  });

  it('offers the keys of a list’s item, on the dash’s line and under it', () => {
    expect(offered('targets:\n  - ¦')).toContain('thconfig');
    const keys = offered('targets:\n  - id: main\n    ¦');
    expect(keys).toContain('thconfig');
    expect(keys).not.toContain('id');
    expect(offered('targets:\n- id: main\n  ¦')).toContain('thconfig');
  });

  it('offers what the chosen step takes, not what another does', () => {
    expect(offered('steps:\n  - id: a\n    uses: ¦')).toEqual(['files.bundle', 'survey.loops', 'run.shell']);
    expect(offered('steps:\n  - id: a\n    uses: run.shell\n    with:\n      ¦')).toEqual(['image', 'script', 'seconds', 'outputs', 'steps']);
    expect(offered('steps:\n  - id: a\n    uses: files.bundle\n    with:\n      ¦')).toEqual(['outputs', 'steps']);
    expect(offered('steps:\n  - id: a\n    uses: survey.loops\n    ¦')).toEqual(['target', 'needs']);
  });

  it('offers what a named scan has', () => {
    expect(offered('sc¦')).toContain('scans');
    expect(offered('scans:\n  - ¦')).toEqual(['id', 'scan', 'target', 'warn-over']);
  });

  it('goes back out where the indentation does', () => {
    expect(offered('steps:\n  - id: a\n    uses: survey.loops\n¦')).toContain('stages');
    expect(offered('steps:\n  - id: a\n    uses: survey.loops\n  - ¦')).toContain('uses');
  });

  it('reads brackets, over several lines and in JSON', () => {
    expect(offered('steps:\n  - { id: a, uses: survey.loops, ¦')).toEqual(['target', 'needs']);
    expect(offered('steps:\n  - { id: a, with: { x: 1 }, uses: ¦')).toContain('survey.loops');
    expect(offered('{\n  "kind": "therion-project",\n  "steps": [\n    { "id": "a", "uses": "files.bundle", "with": { "¦')).toEqual(['outputs', 'steps']);
    expect(offered('steps: [ { id: a, uses: survey.loops } ]\n¦')).toContain('checks');
  });

  it('is silent in a comment, in a longer text and after a value', () => {
    expect(offered('# tar¦')).toEqual([]);
    expect(offered('version: 1 # k¦')).toEqual([]);
    expect(offered('steps:\n  - id: a\n    uses: run.shell\n    with:\n      script: |\n        im¦')).toEqual([]);
    expect(offered('steps:\n  - id: a\n    uses: run.shell\n    with:\n      script: |\n        im\n      ¦')).toContain('image');
  });

  it('takes a name every object has for the unknown key it is', () => {
    expect(offered('constructor:\n  ¦')).toEqual([]);
    expect(offered('steps:\n  - uses: __proto__\n    ¦')).toEqual([]);
    expect(offered('toString: ¦')).toEqual([]);
  });

  it('ends on hostile text: deep brackets, a schema that refers to itself', () => {
    expect(offered(`${'['.repeat(50_000)}¦`)).toEqual([]);
    expect(offered(`${'- '.repeat(20_000)}¦`)).toEqual([]);
    const loop: SchemaNode = { $ref: '#/$defs/a', $defs: { a: { $ref: '#/$defs/a', properties: { b: { $ref: '#/$defs/a' } } } } };
    expect(offered('b:\n  b:\n    ¦', loop)).toEqual(['b']);
  });
});
