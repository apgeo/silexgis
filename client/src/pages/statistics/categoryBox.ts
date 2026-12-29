// SPDX-License-Identifier: AGPL-3.0-or-later
import type { RegistryCategoryGroup } from '../../api/hooks.ts';
import type { FiveNumber } from '../../components/statistics/distributions.ts';

/** A group's box, or null where the answer withheld it. */
export function boxOf(group: RegistryCategoryGroup): FiveNumber | null {
  const { lowerDecile, lowerQuartile, median, upperQuartile, upperDecile } = group;
  return lowerDecile === null || lowerQuartile === null || median === null
    || upperQuartile === null || upperDecile === null
    ? null
    : // The whiskers end at the tenth and ninetieth percentiles, not at the least and greatest:
      // those two are single caves' values, which the registry publishes only as the bounds of a
      // whole scope.
      {
        min: lowerDecile,
        q1: lowerQuartile,
        median,
        q3: upperQuartile,
        max: upperDecile,
        count: group.measuredCount,
      };
}
