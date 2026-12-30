// SPDX-License-Identifier: AGPL-3.0-or-later
import type { TerrainCandidate, TerrainSearchInfo } from '../../api/hooks/terrainSearch.ts';

/** An invented search, for the tests of the pages that show one. */
export function inventedSearch(over: Partial<TerrainSearchInfo> = {}): TerrainSearchInfo {
  return {
    id: 's-1',
    kind: 'depressions',
    areaFeatureId: 'a-1',
    areaName: 'Invented plateau',
    cellMeters: 1,
    parameters: {
      minDepthM: 1,
      minAreaM2: 100,
      maxAreaM2: null,
      minRoundness: 0.3,
      minSideSteepnessDegrees: 0,
      minDropSteepnessDegrees: 0,
    },
    status: 'ready',
    errorCode: null,
    message: null,
    terrainBuildId: null,
    resolutionM: 1,
    resolutionStated: true,
    coarse: false,
    toolVersion: 'v0',
    foundCount: 3,
    counts: { new: 3, accepted: 0, rejected: 0, unsure: 0 },
    canUndo: false,
    areaDeleted: false,
    mine: true,
    requestedByName: 'Ana Pop',
    computedAt: '2026-12-01T10:05:00Z',
    createdAt: '2026-12-01T10:00:00Z',
    ...over,
  };
}

/** An invented hollow, square and a few metres deep; `number` places it and names it. */
export function inventedCandidate(number: number, over: Partial<TerrainCandidate> = {}): TerrainCandidate {
  const west = 25 + number / 100;
  return {
    id: `c-${number}`,
    number,
    parentId: null,
    kind: 'depression',
    outline: {
      type: 'Polygon',
      coordinates: [[[west, 45], [west + 0.001, 45], [west + 0.001, 45.001], [west, 45.001], [west, 45]]],
    } as unknown as TerrainCandidate['outline'],
    longitude: west + 0.0005,
    latitude: 45.0005,
    depthM: 10 - number,
    rimElevationM: 900,
    floorElevationM: 890 + number,
    areaM2: 100 * number,
    perimeterM: 40 * number,
    roundness: 0.8,
    longAxisM: 12,
    shortAxisM: 10,
    longAxisAzimuthDegrees: 45,
    volumeM3: 300,
    steepnessDegrees: 25,
    touchesEdge: false,
    drainedM2: null,
    depthScore: null,
    steepnessScore: null,
    drainageScore: null,
    score: null,
    state: 'new',
    decidedAt: null,
    featureId: null,
    recorded: [],
    ...over,
  };
}
