// SPDX-License-Identifier: AGPL-3.0-or-later
import type { TFunction } from 'i18next';
import { describe, expect, it } from 'vitest';
import { clubOptions } from './clubOptions.ts';

const t = ((key: string) => key) as unknown as TFunction;
const club = (id: string, isMember: boolean) => ({ id, name: `Club ${id}`, isMember });

describe('clubOptions', () => {
  it('puts the reader’s own clubs first and every other under a heading of its own', () => {
    expect(clubOptions([club('a', false), club('b', true), club('c', false)], t)).toEqual([
      { label: 'cavingGroupPicker.own', title: 'cavingGroupPicker.own', options: [{ value: 'b', label: 'Club b' }] },
      {
        label: 'cavingGroupPicker.others',
        title: 'cavingGroupPicker.others',
        options: [{ value: 'a', label: 'Club a' }, { value: 'c', label: 'Club c' }],
      },
    ]);
  });

  it('warns even somebody in no club, and needs no headings when every club is theirs', () => {
    expect(clubOptions([club('a', false)], t)).toHaveLength(1);
    expect(clubOptions([club('a', false)], t)[0].label).toBe('cavingGroupPicker.others');
    expect(clubOptions([club('a', true)], t)).toEqual([{ value: 'a', label: 'Club a' }]);
    expect(clubOptions(undefined, t)).toEqual([]);
  });
});
