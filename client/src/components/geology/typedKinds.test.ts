// SPDX-License-Identifier: AGPL-3.0-or-later
import { describe, expect, it } from 'vitest';
import type { TFunction } from 'i18next';
import en from '../../i18n/locales/en.json';
import ro from '../../i18n/locales/ro.json';
import { typedEnumLabel, typedFieldLabel, typedValueText } from './lithology.ts';
import { STRUCTURE_LINES } from './structureLines.ts';
import { TYPED_KIND_FIELDS } from './typedKinds.ts';

const t = ((key: string) => `t:${key}`) as unknown as TFunction;

describe('the words of lineaments and geophysical surveys', () => {
  it('names a shipped field and value in the reader language and anything else as stored', () => {
    expect(typedFieldLabel(t, 'lineament', 'seen_on', 'Seen on')).toBe('t:typedKinds.fields.seen_on');
    expect(typedFieldLabel(t, 'lineament', 'length', 'Length')).toBe('Length');
    expect(typedEnumLabel(t, 'geophysical_anomaly', 'interpretation', 'void')).toBe('t:typedKinds.interpretation.void');
    expect(typedEnumLabel(t, 'geophysical_anomaly', 'interpretation', 'ore')).toBe('ore');
    // Another kind's field of the same name is not this vocabulary's to translate.
    expect(typedEnumLabel(t, 'water_flow', 'method', 'ert')).toBe('ert');
    expect(typedFieldLabel(t, 'water_flow', 'method', 'Method')).toBe('Method');
    expect(typedValueText(t, 'geophysical_anomaly', 'depth_top_m', 6.5)).toBe('6.5');
  });

  it('ships words for every field and value in both languages', () => {
    for (const words of [en.typedKinds, ro.typedKinds] as unknown as Record<string, Record<string, string>>[]) {
      for (const fields of Object.values(TYPED_KIND_FIELDS)) {
        for (const [field, values] of Object.entries(fields)) {
          expect(words.fields[field], field).toBeTruthy();
          for (const value of values ?? []) {
            expect(words[field][value], `${field}.${value}`).toBeTruthy();
          }
        }
      }
    }
  });
});

describe('the words of the lines a structure comparison may use', () => {
  it('words every sentence for every choice in both languages, and no other', () => {
    for (const words of [en.structureComparison, ro.structureComparison]) {
      for (const family of [
        words.lines,
        words.structureRose,
        words.areaStructureRose,
        words.noStructureNearby,
        words.noStructureInArea,
      ]) {
        expect(Object.keys(family)).toEqual([...STRUCTURE_LINES]);
      }
    }
  });
});
