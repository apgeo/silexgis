// SPDX-License-Identifier: AGPL-3.0-or-later
import { describe, expect, it } from 'vitest';
import i18n from './index.ts';
import { BUILT_IN_NAMES, builtInName, permissionGroupDescription } from './builtInNames.ts';

const en = i18n.getFixedT('en');
const ro = i18n.getFixedT('ro');

describe('the names of built-in list entries', () => {
  // A Romanian reader used to see "Cave", "Pit / Aven" and "Administrators" in English: the lists
  // shipped with the application are stored under their English names.
  it('reads a built-in entry in the reader’s language, by its fixed code', () => {
    expect(builtInName('caveTypes', { code: 'pit', name: 'Pit / Aven' }, ro)).toBe('Aven / Puț');
    expect(builtInName('caveTypes', { code: 'pit', name: 'Pit / Aven' }, en)).toBe('Pit / Aven');
    expect(builtInName('permissionGroups', { code: 'administrators', name: 'Administrators' }, ro)).toBe(
      'Administratori',
    );
  });

  // An administrator who renamed a built-in entry chose words for their club; those are shown as
  // typed, in both languages, rather than a translation of a name nobody uses any more.
  it('shows an administrator’s rename exactly as typed, in either language', () => {
    expect(builtInName('featureTypes', { code: 'bivouac', name: 'Tabără' }, en)).toBe('Tabără');
    expect(builtInName('featureTypes', { code: 'bivouac', name: 'Tabără' }, ro)).toBe('Tabără');
  });

  it('shows an entry the installation added under its own name', () => {
    expect(builtInName('rockTypes', { code: 'club_marl', name: 'Marl' }, ro)).toBe('Marl');
  });

  it('has an English and a Romanian name for every built-in entry, and the English is the stored one', () => {
    for (const [list, entries] of Object.entries(BUILT_IN_NAMES)) {
      for (const [code, stored] of Object.entries(entries)) {
        const key = `builtIn.${list}.${code}`;
        expect(en(key), key).toBe(stored);
        expect(ro(key), key).not.toBe(key);
      }
    }
  });

  // "Administrators" and "Full Administrators" could not be told apart by name alone.
  it('says in one line what each built-in permission group is for, in both languages', () => {
    for (const slug of Object.keys(BUILT_IN_NAMES.permissionGroups)) {
      expect(permissionGroupDescription(slug, en), slug).toBeTruthy();
      expect(permissionGroupDescription(slug, ro), slug).not.toBe(permissionGroupDescription(slug, en));
    }
    expect(permissionGroupDescription('club-made-group', en)).toBeNull();
  });
});
