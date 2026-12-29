// SPDX-License-Identifier: AGPL-3.0-or-later
import { describe, expect, it } from 'vitest';
import type { TerrainDerivativeLayerInfo } from '../../api/hooks.ts';
import { compassPointOf, hillshadeSets, stepDirection } from './hillshadeDirections.ts';

/** A stored settings record as the server writes it: every choice as its number. */
function settings(azimuthDegrees: number, more: Record<string, unknown> = {}): string {
  return JSON.stringify({
    lighting: 0,
    azimuthDegrees,
    altitudeDegrees: 45,
    zFactor: 1,
    surfaceFit: 0,
    computeEdges: true,
    ...more,
  });
}

function picture(id: string, overrides: Partial<TerrainDerivativeLayerInfo> = {}): TerrainDerivativeLayerInfo {
  return {
    id,
    terrainBuildId: 'build',
    derivative: 'hillshade',
    name: id,
    settings: settings(0),
    status: 'ready',
    stale: false,
    staleReason: null,
    sizeBytes: 1,
    rasters: [],
    ...overrides,
  } as unknown as TerrainDerivativeLayerInfo;
}

describe('the sets of light directions', () => {
  it('puts pictures that differ only in direction together, in order round the compass', () => {
    const sets = hillshadeSets([
      picture('nw', { settings: settings(315) }),
      picture('n', { settings: settings(0) }),
      picture('e', { settings: settings(90) }),
    ]);
    expect(sets).toHaveLength(1);
    expect(sets[0].directions.map((each) => each.id)).toEqual(['n', 'e', 'nw']);
  });

  it('leaves out what is not one light over the elevation now served', () => {
    const sets = hillshadeSets([
      picture('n', { settings: settings(0) }),
      picture('old', { settings: settings(45), stale: true, staleReason: 'elevationReplaced' }),
      picture('computing', { settings: settings(90), status: 'computing' }),
      picture('four', { settings: settings(135, { lighting: 1 }) }),
      picture('slope', { derivative: 'slope', settings: settings(180) }),
    ]);
    // One picture is left, and one direction is nothing to step through.
    expect(sets).toEqual([]);
  });

  it('keeps apart pictures that differ in anything else', () => {
    const sets = hillshadeSets([
      picture('a', { settings: settings(0) }),
      picture('b', { settings: settings(45) }),
      picture('low-a', { settings: settings(0, { altitudeDegrees: 20 }) }),
      picture('low-b', { settings: settings(45, { altitudeDegrees: 20 }) }),
      picture('steep', { settings: settings(90, { zFactor: 3 }) }),
      picture('elsewhere', { settings: settings(90), terrainBuildId: 'other' }),
    ]);
    expect(sets.map((set) => set.directions.map((each) => each.id))).toEqual([['a', 'b'], ['low-a', 'low-b']]);
  });

  it('steps round past north, and opens near the north-west', () => {
    const [set] = hillshadeSets([
      picture('n', { settings: settings(0) }),
      picture('e', { settings: settings(90) }),
      picture('w', { settings: settings(270) }),
    ]);
    expect(stepDirection(set, 'w', 1).id).toBe('n');
    expect(stepDirection(set, 'n', -1).id).toBe('w');
    expect(stepDirection(set, 'n', 1).id).toBe('e');
    // North and west stand equally far from the north-west; the first of them is taken.
    expect(stepDirection(set, undefined, 1).id).toBe('n');
  });

  it('names the eight compass points and no direction between them', () => {
    expect([0, 45, 90, 135, 180, 225, 270, 315].map(compassPointOf)).toEqual(['n', 'ne', 'e', 'se', 's', 'sw', 'w', 'nw']);
    expect(compassPointOf(30)).toBeNull();
    expect(compassPointOf(22.5)).toBeNull();
  });
});
