// SPDX-License-Identifier: AGPL-3.0-or-later
import { describe, expect, it } from 'vitest';
import type { RegistryTimeline } from '../../api/hooks.ts';
import { cavePoints, depthPoints, lengthPoints, periodLabel, tripPoints } from './registryTimeline.ts';

const trips: RegistryTimeline['trips'] = {
  tripCount: 4,
  tripsWithDepth: 2,
  years: [
    { year: 2000, trips: 1, deepestM: null, deepestSoFarM: null },
    { year: 2001, trips: 2, deepestM: 80, deepestSoFarM: 80 },
    { year: 2002, trips: 0, deepestM: null, deepestSoFarM: 80 },
    { year: 2003, trips: 1, deepestM: 60, deepestSoFarM: 80 },
  ],
};

describe('the timeline as chart points', () => {
  it('names a single year as itself and a joined run by both its ends', () => {
    expect(periodLabel({ fromYear: 1952, toYear: 1952 })).toBe('1952');
    expect(periodLabel({ fromYear: 1952, toYear: 1959 })).toBe('1952–1959');
    expect(
      cavePoints([{ fromYear: 1952, toYear: 1959, count: 4, soFar: 9, joined: true }]),
    ).toEqual([{ label: '1952–1959', value: 4, soFar: 9, joined: true }]);
  });

  it('adds the trips up as the years go', () => {
    expect(tripPoints(trips).map((point) => point.soFar)).toEqual([1, 3, 3, 4]);
  });

  it('starts the depths at the first one written and leaves a year without any blank', () => {
    expect(depthPoints(trips).map((point) => [point.label, point.value, point.soFar])).toEqual([
      ['2001', 80, 80],
      ['2002', null, 80],
      ['2003', 60, 80],
    ]);
  });

  it('writes surveyed passage in whole metres', () => {
    expect(
      lengthPoints({
        surveyedCaveCount: 1,
        datedLengthM: 10.4,
        undatedLengthM: 0,
        years: [{ year: 2001, lengthM: 10.4, soFarM: 10.4 }],
      }),
    ).toEqual([{ label: '2001', value: 10, soFar: 10, joined: false }]);
  });
});
