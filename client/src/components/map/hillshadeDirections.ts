// SPDX-License-Identifier: AGPL-3.0-or-later
import type { TerrainDerivativeLayerInfo } from '../../api/hooks.ts';
import {
  DEFAULT_ALTITUDE,
  DEFAULT_AZIMUTH,
  DEFAULT_Z_FACTOR,
  parseDerivativeSettings,
} from '../../pages/admin/terrain/terrainDerivative.ts';

/** One shaded relief of a set: the picture, and the direction its light comes from. */
export interface HillshadeDirection {
  id: string;
  azimuthDegrees: number;
}

/**
 * Shaded reliefs of the same ground that differ only in where the light stands.
 *
 * Nothing on the server says they belong together: each is an ordinary picture that can be
 * switched on, deleted and go out of date alone. They are a set because everything else about them
 * is equal, which is what makes stepping from one to the next show a change of light and nothing
 * else.
 */
export interface HillshadeSet {
  key: string;
  altitudeDegrees: number;
  zFactor: number;
  directions: HillshadeDirection[];
}

/**
 * The sets worth stepping through, out of the pictures the map may draw.
 *
 * Only finished pictures over the elevation now served are taken. An out-of-date one is still
 * offered in the list with its badge; in a switch it would put the shadows of one ground beside
 * the shadows of another, with nothing in the picture saying so. Pictures under four lights have
 * no direction, and one direction alone is nothing to step through.
 */
export function hillshadeSets(derivatives: readonly TerrainDerivativeLayerInfo[]): HillshadeSet[] {
  const sets = new Map<string, HillshadeSet>();
  for (const derivative of derivatives) {
    if (derivative.derivative !== 'hillshade' || derivative.status !== 'ready' || derivative.stale) {
      continue;
    }
    const settings = parseDerivativeSettings(derivative.settings);
    if (settings.lighting === 'multidirectional') {
      continue;
    }
    const altitudeDegrees = settings.altitudeDegrees ?? DEFAULT_ALTITUDE;
    const zFactor = settings.zFactor ?? DEFAULT_Z_FACTOR;
    const key = [
      derivative.terrainBuildId,
      altitudeDegrees,
      zFactor,
      settings.surfaceFit ?? 'horn',
      settings.computeEdges ?? true,
    ].join('|');
    const set = sets.get(key) ?? { key, altitudeDegrees, zFactor, directions: [] };
    sets.set(key, set);
    const azimuthDegrees = settings.azimuthDegrees ?? DEFAULT_AZIMUTH;
    // The server holds one picture per build and settings, so a second one from the same direction
    // is a newer version beside the one it replaces; the first listed stands for both.
    if (!set.directions.some((each) => each.azimuthDegrees === azimuthDegrees)) {
      set.directions.push({ id: derivative.id, azimuthDegrees });
    }
  }
  return [...sets.values()]
    .filter((set) => set.directions.length > 1)
    .map((set) => ({
      ...set,
      directions: set.directions.sort((a, b) => a.azimuthDegrees - b.azimuthDegrees),
    }));
}

/**
 * The picture one step round from the one shown, clockwise for +1 and back for -1, past north and
 * on. With nothing shown yet either step opens on the light nearest the north-west, which is the
 * one most readers see the ground the right way up under.
 */
export function stepDirection(
  set: HillshadeSet,
  shownId: string | undefined,
  step: 1 | -1,
): HillshadeDirection {
  const at = set.directions.findIndex((each) => each.id === shownId);
  if (at < 0) {
    const away = (degrees: number) => {
      const turn = Math.abs(degrees - DEFAULT_AZIMUTH) % 360;
      return Math.min(turn, 360 - turn);
    };
    return set.directions.reduce((best, each) =>
      away(each.azimuthDegrees) < away(best.azimuthDegrees) ? each : best);
  }
  return set.directions[(at + step + set.directions.length) % set.directions.length];
}

export const COMPASS_POINTS = ['n', 'ne', 'e', 'se', 's', 'sw', 'w', 'nw'] as const;
export type CompassPoint = (typeof COMPASS_POINTS)[number];

/** The compass point a direction stands exactly on, or null for one between two of the eight. */
export function compassPointOf(azimuthDegrees: number): CompassPoint | null {
  const at = azimuthDegrees / 45;
  return Number.isInteger(at) ? COMPASS_POINTS[at % 8] : null;
}
