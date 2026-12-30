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
  newTarget,
  publishChoicesFor,
  targetFieldOfPointer,
  targetFieldsOf,
  targetOfFields,
  targetsDocument,
  targetsFieldsOf,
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
    expect(
      targetOfFields({ id: ' main ', thconfig: 'x', scale: null, ownExports: false, caveRecord: { length: 'keep', depth: 'keep' }, outputs: [{ id: '', export: '' }] }),
    ).toEqual({ id: 'main', thconfig: 'x' });
  });

  it('carries the members of a target the form does not show', () => {
    const target = { id: 'main', thconfig: 'a.th', everyCommit: true };
    expect(targetOfFields(targetFieldsOf(target))).toEqual(target);
  });

  it('writes ownExports and the cave record only when they differ from leaving them out', () => {
    const plain = targetFieldsOf({ id: 'main', thconfig: 'a.th' });
    expect(plain.ownExports).toBe(false);
    expect(plain.caveRecord).toEqual({ length: 'keep', depth: 'keep' });
    expect(targetOfFields(plain)).toEqual({ id: 'main', thconfig: 'a.th' });
    expect(targetOfFields({ ...plain, ownExports: true, caveRecord: { length: 'update', depth: 'keep' } })).toEqual({
      id: 'main',
      thconfig: 'a.th',
      ownExports: true,
      caveRecord: { length: 'update' },
    });
  });

  it('reads and writes where an output is published, the map sheet of a plan and a file of the project\'s own', () => {
    const target = {
      id: 'main',
      thconfig: 'a.th',
      ownExports: true,
      outputs: [
        { id: 'plan', export: { type: 'map', format: 'pdf', projection: 'plan' }, publish: { to: 'document', overlay: { kind: 'map-sheet' } } },
        { id: 'lox', export: { type: 'model', format: 'loch' }, publish: { to: 'survey-model', current: false } },
        { id: 'outline', 'from-thconfig': 'cave/outline.kml', publish: { to: 'vector-layer' } },
        { id: 'sheet', 'from-thconfig': 'cave/sheet.pdf' },
      ],
    };
    const fields = targetFieldsOf(target as never);
    expect(fields.outputs[0]).toMatchObject({ export: 'plan-pdf', publishTo: 'document', mapSheet: true });
    expect(fields.outputs[1]).toMatchObject({ export: 'lox', publishTo: 'survey-model', publishRest: { current: false } });
    expect(fields.outputs[2]).toMatchObject({ fromThconfig: 'cave/outline.kml', publishTo: 'vector-layer' });
    expect(targetOfFields(fields)).toEqual(target);
    // An export with a publish choice is written as an object even when its id is its name.
    expect(outputEntry({ id: 'kml', export: 'kml', publishTo: 'vector-layer' })).toEqual({
      id: 'kml',
      export: { type: 'model', format: 'kml' },
      publish: { to: 'vector-layer' },
    });
    // The map sheet goes with a document only.
    expect(outputEntry({ id: 'plan', export: 'plan-pdf', publishTo: 'none', mapSheet: true })).toEqual({
      id: 'plan',
      export: { type: 'map', format: 'pdf', projection: 'plan' },
      publish: { to: 'none' },
    });
  });

  it('offers for each output only the places the server accepts it in', () => {
    expect(publishChoicesFor({ id: 'lox', export: 'lox' })).toEqual(['none', 'survey-model', 'document']);
    expect(publishChoicesFor({ id: 'kml', export: 'kml' })).toEqual(['none', 'document', 'vector-layer']);
    expect(publishChoicesFor({ id: 'shp', export: 'shp' })).toEqual(['none', 'document', 'vector-layer']);
    expect(publishChoicesFor({ id: 's', export: '', fromThconfig: 'gis/plan.shp' })).toEqual(['none', 'document', 'vector-layer']);
    expect(publishChoicesFor({ id: 'csv', export: 'csv' })).toEqual(['none', 'document']);
    expect(publishChoicesFor({ id: 'o', export: '', fromThconfig: 'a/outline.KML' })).toEqual(['none', 'document', 'vector-layer']);
    expect(publishChoicesFor({ id: 'm', export: '', fromThconfig: 'a/model.3d' })).toEqual(['none', 'survey-model', 'document']);
    expect(publishChoicesFor({ id: 'sql', export: 'sql' })).toEqual(['none', 'document', 'data']);
    expect(publishChoicesFor({ id: 'db', export: '', fromThconfig: 'a/out.SQL' })).toEqual(['none', 'document', 'data']);
  });

  it("keeps what is read of the survey's data with data alone", () => {
    const row = outputRow({ id: 'db', export: { type: 'database', format: 'sql' }, publish: { to: 'data', bind: { sessions: 'off' } } });
    expect(row.publishTo).toBe('data');
    expect(outputEntry(row)).toEqual({ id: 'db', export: { type: 'database', format: 'sql' }, publish: { to: 'data', bind: { sessions: 'off' } } });
    expect(outputEntry({ ...row, publishTo: 'none' })).toEqual({ id: 'db', export: { type: 'database', format: 'sql' }, publish: { to: 'none' } });
  });

  it('keeps several targets, and adds one under a name the others do not use', () => {
    const fields = targetsFieldsOf([
      { id: 'main', thconfig: 'a.th' },
      { id: 'target3', thconfig: 'b.th' },
    ]);
    expect(fields).toHaveLength(2);
    expect(newTarget(fields)).toMatchObject({ id: 'target4', thconfig: 'a.th' });
    expect(newTarget([...fields, newTarget(fields)]).id).toBe('target5');
    expect(targetsDocument(fields.map(targetOfFields)).targets).toEqual([
      { id: 'main', thconfig: 'a.th' },
      { id: 'target3', thconfig: 'b.th' },
    ]);
    expect(targetsFieldsOf(undefined, 'c.th')).toEqual([expect.objectContaining({ id: 'main', thconfig: 'c.th' })]);
  });

  it('finds the field a problem names by its pointer', () => {
    expect(inputOfPointer('/inputs/scale')).toBe('scale');
    expect(inputOfPointer('/inputs/a~1b/0')).toBe('a/b');
    expect(inputOfPointer('/targets/0/scale')).toBeNull();
    expect(targetFieldOfPointer('/targets/0/outputs/2')).toEqual({ index: 0, member: 'outputs' });
    expect(targetFieldOfPointer('/targets/0/thconfig')).toEqual({ index: 0, member: 'thconfig' });
    expect(targetFieldOfPointer('/targets/2/caveRecord/length')).toEqual({ index: 2, member: 'caveRecord' });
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
