// SPDX-License-Identifier: AGPL-3.0-or-later
import { interpretedPalette as palette } from './markerPalette.ts';

export const LINEAMENT_TYPE_CODE = 'lineament';

export interface LineKindAppearance {
  stroke: string;
  width: number;
  lineDash: number[];
  /** Null for a kind that is only ever a line. */
  fill: string | null;
}

/**
 * How the kinds that record a reading rather than a thing are drawn: broken lines in colours of
 * their own, so that a lineament is not taken for a mapped fault. Undefined for every other kind.
 */
const APPEARANCES: Readonly<Record<string, LineKindAppearance>> = {
  [LINEAMENT_TYPE_CODE]: { stroke: palette.lineament, width: 2.5, lineDash: [10, 6], fill: null },
};

export function lineKindAppearance(typeCode: unknown): LineKindAppearance | undefined {
  return typeof typeCode === 'string' && Object.hasOwn(APPEARANCES, typeCode) ? APPEARANCES[typeCode] : undefined;
}
