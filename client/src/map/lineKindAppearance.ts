// SPDX-License-Identifier: AGPL-3.0-or-later
import { interpretedPalette as palette } from './markerPalette.ts';

export const LINEAMENT_TYPE_CODE = 'lineament';
export const GEOPHYSICAL_LINE_TYPE_CODE = 'geophysical_line';
export const GEOPHYSICAL_ANOMALY_TYPE_CODE = 'geophysical_anomaly';

export interface LineKindAppearance {
  stroke: string;
  width: number;
  lineDash: number[];
  /** Null for a kind that is only ever a line. */
  fill: string | null;
}

/**
 * How the kinds that record a reading rather than a thing are drawn: broken lines in colours of
 * their own, so that a lineament is not taken for a mapped fault, a survey line for a path, or an
 * anomaly's outline for something found in the ground. Undefined for every other kind.
 */
const APPEARANCES: Readonly<Record<string, LineKindAppearance>> = {
  [LINEAMENT_TYPE_CODE]: { stroke: palette.lineament, width: 2.5, lineDash: [10, 6], fill: null },
  [GEOPHYSICAL_LINE_TYPE_CODE]: { stroke: palette.geophysics, width: 2.5, lineDash: [12, 5, 2, 5], fill: null },
  [GEOPHYSICAL_ANOMALY_TYPE_CODE]: {
    stroke: palette.geophysics,
    width: 2,
    lineDash: [4, 4],
    fill: palette.geophysicsFill,
  },
};

export function lineKindAppearance(typeCode: unknown): LineKindAppearance | undefined {
  return typeof typeCode === 'string' && Object.hasOwn(APPEARANCES, typeCode) ? APPEARANCES[typeCode] : undefined;
}
