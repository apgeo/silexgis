// SPDX-License-Identifier: AGPL-3.0-or-later
import { describe, expect, it } from 'vitest';
import { formatFigure } from './numberFormat.ts';

describe('formatFigure', () => {
  it('writes a measure in the page language, so Romanian takes a comma for the decimal point', () => {
    expect(formatFigure(1234.5, 'en')).toBe('1,234.5');
    expect(formatFigure(1234.5, 'ro')).toBe('1.234,5');
  });

  it('keeps a fixed number of decimals when asked, as a column of measures reads', () => {
    expect(formatFigure(100, 'en', 1, 1)).toBe('100.0');
    expect(formatFigure(87.25, 'ro', 1, 1)).toBe('87,3');
    expect(formatFigure(9, 'ro', 2, 2)).toBe('9,00');
  });

  it('says an unknown figure with a dash rather than nought', () => {
    expect(formatFigure(null, 'en')).toBe('—');
    expect(formatFigure(undefined, 'ro')).toBe('—');
  });
});
