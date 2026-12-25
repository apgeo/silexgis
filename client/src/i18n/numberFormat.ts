// SPDX-License-Identifier: AGPL-3.0-or-later

/**
 * A measure as the reader's language writes it — the one way a length, a depth, a size or a score
 * is put on a page, so a Romanian page that groups thousands with a dot (as the map's scale does)
 * never also uses the dot as its decimal point. At most `decimals` places, and at least
 * `minimumDecimals` where a column of figures should line up ("100,0 m" beside "23,5 m"). An
 * unknown figure is a dash, never nought.
 */
export function formatFigure(
  value: number | null | undefined,
  language: string,
  decimals = 1,
  minimumDecimals = 0,
): string {
  return value === null || value === undefined || !Number.isFinite(value)
    ? '—'
    : new Intl.NumberFormat(language, {
        maximumFractionDigits: decimals,
        minimumFractionDigits: Math.min(minimumDecimals, decimals),
      }).format(value);
}

/**
 * A figure whose size is not known beforehand, by its first `digits` significant digits: a conductance
 * of 0.00416 is that and not the nought a fixed number of places would make of it.
 */
export function formatSignificant(value: number | null | undefined, language: string, digits = 4): string {
  return value === null || value === undefined || !Number.isFinite(value)
    ? '—'
    : new Intl.NumberFormat(language, { maximumSignificantDigits: digits }).format(value);
}

/**
 * A figure rounded as far as it can be and still be told from its neighbours: a length in metres to the
 * whole metre, a ratio or a dimension, which is a small number, to two decimals.
 */
export function roundToSize(value: number): number {
  return Math.abs(value) < 10 ? Math.round(value * 100) / 100 : Math.round(value);
}
