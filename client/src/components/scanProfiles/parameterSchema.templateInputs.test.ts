// SPDX-License-Identifier: AGPL-3.0-or-later
import { describe, expect, it } from 'vitest';
import { parameterGroups } from './parameterSchema.ts';

/**
 * What a pipeline template's inputs add to the schema reader: a title, a required mark, and a
 * choice of several. A scan step's schema has none of the three, so its fields come out as before
 * (the scan profiles' own cases are in parameterSchema.test.ts, unchanged). The schema below is
 * invented in the shape a template's inputs take.
 */
const inputs = {
  type: 'object',
  required: ['thconfig'],
  additionalProperties: false,
  properties: {
    thconfig: { type: 'string', title: 'Configuration', description: 'Relative to the root.' },
    scale: { type: 'integer', minimum: 50, maximum: 100000, title: 'Scale' },
    outputs: { type: 'array', items: { enum: ['lox', 'plan-pdf'] }, title: 'Outputs' },
    note: { type: 'array', items: { type: 'string' }, title: 'Notes' },
    flavour: { type: 'string', enum: ['a', 'b'], title: 'Flavour' },
  },
};

describe('reading a template inputs schema', () => {
  const fields = parameterGroups(inputs, {})[0]!.fields;

  it('keeps the schema order, in one group', () => {
    expect(parameterGroups(inputs, {})).toHaveLength(1);
    expect(fields.map((field) => field.key)).toEqual(['thconfig', 'scale', 'outputs', 'note', 'flavour']);
  });

  it('reads each input title, and marks the required ones', () => {
    expect(fields.map((field) => field.title)).toEqual(['Configuration', 'Scale', 'Outputs', 'Notes', 'Flavour']);
    expect(fields.filter((field) => field.required).map((field) => field.key)).toEqual(['thconfig']);
  });

  it('reads an array of enumerated items as a choice of several, and any other array as before', () => {
    const outputs = fields.find((field) => field.key === 'outputs')!;
    expect(outputs.kind).toBe('choiceList');
    expect(outputs.options).toEqual(['lox', 'plan-pdf']);
    expect(fields.find((field) => field.key === 'note')!.kind).toBe('textList');
    expect(fields.find((field) => field.key === 'flavour')!.kind).toBe('choice');
  });

  it('adds no title or required mark where the schema gives none', () => {
    const [field] = parameterGroups({ type: 'object', properties: { x: { type: 'number' } } }, {})[0]!.fields;
    expect(field).not.toHaveProperty('title');
    expect(field).not.toHaveProperty('required');
  });

  it("reads an array of objects as a list of records, each member a field of its own", () => {
    const [take] = parameterGroups(
      {
        type: 'object',
        properties: {
          take: {
            type: 'array',
            maxItems: 16,
            title: 'Files',
            items: {
              type: 'object',
              required: ['id', 'path'],
              properties: { id: { type: 'string', title: 'Name' }, path: { type: 'string', title: 'File' }, to: { type: 'string', enum: ['none', 'document'] } },
            },
          },
        },
      },
      {},
    )[0]!.fields;
    expect(take!.kind).toBe('objectList');
    expect(take!.maxItems).toBe(16);
    expect(take!.itemFields!.map((member) => [member.key, member.kind, member.required ?? false])).toEqual([
      ['id', 'text', true],
      ['path', 'text', true],
      ['to', 'choice', false],
    ]);
    expect(take!.itemFields![0]!.path).toEqual(['id']);
  });
});
