// SPDX-License-Identifier: AGPL-3.0-or-later
import { describe, expect, it } from 'vitest';
import en from '../../i18n/locales/en.json';
import ro from '../../i18n/locales/ro.json';
import { SCAN_STEP_LABEL_KEYS, SCAN_STEP_STATUS, scanStepDuration, scanStepProgram } from './scanSteps.ts';

/** The words and the times of the table that lists what a scan's last run did. */
describe('the steps of a scan', () => {
  it('have words in both languages for every step and every end', () => {
    const at = (locale: unknown, key: string) =>
      key.split('.').reduce<unknown>((node, part) => (node as Record<string, unknown> | undefined)?.[part], locale);
    for (const key of [...Object.values(SCAN_STEP_LABEL_KEYS), ...Object.values(SCAN_STEP_STATUS).map((s) => s.labelKey)]) {
      expect(at(en, key), key).toBeTypeOf('string');
      expect(at(ro, key), key).toBeTypeOf('string');
    }
  });

  it('take as long as the worker measured, else as long as they were under way', () => {
    const ends = { startedAt: '2026-10-25T10:00:00Z', finishedAt: '2026-10-25T12:05:00Z' };
    expect(scanStepDuration({ ...ends, status: 'succeeded', seconds: 65 })).toBe('1 min');
    expect(scanStepDuration({ ...ends, status: 'succeeded', seconds: null })).toBe('2 h 5 min');
    expect(scanStepDuration({ ...ends, status: 'kept', seconds: null })).toBeNull();
    expect(scanStepDuration({ ...ends, status: 'running', seconds: null })).toBeNull();
    expect(scanStepDuration({ ...ends, status: 'lost', seconds: null, finishedAt: null })).toBeNull();
  });

  it('name their program, with no more of a commit than finds it', () => {
    expect(scanStepProgram('hdmapping', '0.1.0@0123456789abcdef0123456789abcdef01234567')).toBe('hdmapping 0.1.0@01234567');
    expect(scanStepProgram('laspy', '2.7.0')).toBe('laspy 2.7.0');
    expect(scanStepProgram('laspy', null)).toBe('laspy');
  });
});
