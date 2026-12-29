// SPDX-License-Identifier: AGPL-3.0-or-later
import { describe, expect, it } from 'vitest';

import i18n from '../../i18n';
import en from '../../i18n/locales/en.json';
import ro from '../../i18n/locales/ro.json';
import {
  readComparedCaves,
  RegistryMeasureNames,
  registryMeasureOptions,
  writeComparedCaves,
} from './registryStatisticsFilter.ts';

describe('the measurements a registry screen offers', () => {
  it('have a name of their own in both languages', () => {
    for (const labels of [en.registryStats.measures, ro.registryStats.measures]) {
      expect(Object.keys(labels).sort()).toEqual([...RegistryMeasureNames].sort());
      expect(new Set(Object.values(labels)).size).toBe(RegistryMeasureNames.length);
    }
  });

  it('are each offered once, under where they come from, without the one to leave out', () => {
    const groups = registryMeasureOptions(i18n.t);
    expect(groups.map((group) => group.title)).toEqual(['record', 'network', 'survey']);
    expect(groups.flatMap((group) => group.options.map((option) => option.value)).sort())
      .toEqual([...RegistryMeasureNames].sort());
    expect(registryMeasureOptions(i18n.t, 'depth').flatMap((group) => group.options.map((o) => o.value)))
      .not.toContain('depth');
  });
});

describe('the compared caves in the address', () => {
  it('come back in the order they were chosen, none twice', () => {
    expect(readComparedCaves(writeComparedCaves(['b', 'a']))).toEqual(['b', 'a']);
    expect(readComparedCaves(new URLSearchParams('caves=a, b,,a'))).toEqual(['a', 'b']);
    expect(writeComparedCaves([]).toString()).toBe('');
  });
});
