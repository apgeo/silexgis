// SPDX-License-Identifier: AGPL-3.0-or-later
import { describe, expect, it } from 'vitest';
import {
  audienceOf,
  audienceRequest,
  configurationOf,
  documentAsYaml,
  givenInputs,
  inputOfPointer,
  levelFor,
  outputEntry,
  outputRow,
  problemsIn,
  simpleDocument,
  targetFieldOfPointer,
  targetFieldsOf,
  targetOfFields,
} from './pipelineDefinition.ts';

describe('a link settings document', () => {
  it('opens on the template form only when it takes its sections from a template', () => {
    expect(levelFor({ version: 1, kind: 'therion-project', extends: 'silexgis/default@1', inputs: { thconfig: 'a' } })).toBe('simple');
    expect(levelFor({ version: 1, kind: 'therion-project', targets: [{ id: 'main', thconfig: 'a' }] })).toBe('all');
    // A document that names a template and gives its own targets takes nothing from the template.
    expect(
      levelFor({ version: 1, kind: 'therion-project', extends: 'silexgis/default@1', targets: [{ id: 'main', thconfig: 'a' }] }),
    ).toBe('all');
  });

  it('names the configuration it builds from the template input, else the first target, else nothing', () => {
    expect(configurationOf({ version: 1, kind: 'therion-project', extends: 'silexgis/default@1', inputs: { thconfig: 'cave/a.th' } })).toBe('cave/a.th');
    expect(configurationOf({ version: 1, kind: 'therion-project', targets: [{ id: 'main', thconfig: 'b.th' }, { id: 'two', thconfig: 'c.th' }] })).toBe('b.th');
    expect(configurationOf({ version: 1, kind: 'therion-project', extends: 'local/sketch@1', inputs: { target: 'x' } })).toBeNull();
    expect(configurationOf(null)).toBeNull();
  });

  it('leaves an input left empty out, so the template default applies', () => {
    expect(givenInputs({ a: '', b: '  ', c: [], d: null, e: 'x', f: 0, g: false })).toEqual({ e: 'x', f: 0, g: false });
    expect(simpleDocument('local/x@1', { a: '' })).toEqual({ version: 1, kind: 'therion-project', extends: 'local/x@1' });
  });

  it('writes an output as its short name when its id is the name, and as an object otherwise', () => {
    expect(outputEntry({ id: 'lox', export: 'lox' })).toBe('lox');
    expect(outputEntry({ id: '', export: 'lox' })).toBe('lox');
    expect(outputEntry({ id: 'plan', export: 'plan-pdf' })).toEqual({
      id: 'plan',
      export: { type: 'map', format: 'pdf', projection: 'plan' },
    });
    expect(outputRow({ id: 'plan', export: { type: 'map', format: 'pdf', projection: 'plan' } })).toEqual({ id: 'plan', export: 'plan-pdf' });
  });

  it('reads a target into the form and back without losing what it gave', () => {
    const target = { id: 'main', thconfig: 'cave/thconfig', scale: 500, outputs: ['lox', { id: 'p', export: { type: 'map', format: 'svg', projection: 'extended' } }] };
    expect(targetOfFields(targetFieldsOf(target as never))).toEqual(target);
    expect(targetOfFields({ id: ' main ', thconfig: 'x', scale: null, outputs: [{ id: '', export: '' }] })).toEqual({ id: 'main', thconfig: 'x' });
  });

  it('finds the field a problem names by its pointer', () => {
    expect(inputOfPointer('/inputs/scale')).toBe('scale');
    expect(inputOfPointer('/inputs/a~1b/0')).toBe('a/b');
    expect(inputOfPointer('/targets/0/scale')).toBeNull();
    expect(targetFieldOfPointer('/targets/0/outputs/2')).toBe('outputs');
    expect(targetFieldOfPointer('/targets/0/thconfig')).toBe('thconfig');
    expect(targetFieldOfPointer('/extends')).toBeNull();
    expect(targetFieldOfPointer(null)).toBeNull();
  });

  it('reads the problems a refusal carries, and nothing from one that carries none', () => {
    expect(problemsIn({ problems: [{ code: 'x', message: 'm', pointer: '/inputs/a' }, { nope: 1 }] })).toEqual([
      { code: 'x', message: 'm', line: null, column: null, pointer: '/inputs/a' },
    ]);
    expect(problemsIn(undefined)).toEqual([]);
  });

  it('writes the document as a block pipeline file, every text quoted', () => {
    expect(
      documentAsYaml({
        version: 1,
        kind: 'therion-project',
        extends: 'silexgis/default@1',
        inputs: { thconfig: 'cave/thconfig', scale: 500, outputs: ['lox', 'plan-pdf'] },
      }),
    ).toBe(
      [
        'version: 1',
        'kind: "therion-project"',
        'extends: "silexgis/default@1"',
        'inputs:',
        '  thconfig: "cave/thconfig"',
        '  scale: 500',
        '  outputs:',
        '    - "lox"',
        '    - "plan-pdf"',
        '',
      ].join('\n'),
    );
    expect(
      documentAsYaml({ version: 1, kind: 'k', targets: [{ id: 'main', thconfig: 'a: b # c', outputs: [{ id: 'p', export: { type: 'map', format: 'pdf' } }] }] }),
    ).toBe(
      [
        'version: 1',
        'kind: "k"',
        'targets:',
        '  - id: "main"',
        '    thconfig: "a: b # c"',
        '    outputs:',
        '      - id: "p"',
        '        export:',
        '          type: "map"',
        '          format: "pdf"',
        '',
      ].join('\n'),
    );
  });

  it('says what each audience choice sends', () => {
    expect(audienceRequest('private', 'g1')).toEqual({ visibility: 'private', cavingGroupId: null });
    expect(audienceRequest('club', 'g1')).toEqual({ visibility: 'cavingGroup', cavingGroupId: 'g1' });
    expect(audienceRequest('everyone', 'g1')).toEqual({ visibility: 'authenticated', cavingGroupId: 'g1' });
    expect(audienceOf('cavingGroup')).toBe('club');
    expect(audienceOf('public')).toBe('everyone');
  });
});
