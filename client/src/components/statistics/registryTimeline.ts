// SPDX-License-Identifier: AGPL-3.0-or-later
import type { RegistryTimeline, RegistryYearPeriod } from '../../api/hooks.ts';

/** One bar of a series over years, and the running figure the line passes through at it. */
export interface YearPoint {
  label: string;
  /** Null where nothing was recorded, which is not the same as nought. */
  value: number | null;
  soFar: number | null;
  /** True for a run of years the registry joined because one of them held too few caves. */
  joined: boolean;
}

/** A single year is written as itself and a run as its two ends. */
export function periodLabel(period: Pick<RegistryYearPeriod, 'fromYear' | 'toYear'>): string {
  return period.fromYear === period.toYear ? String(period.fromYear) : `${period.fromYear}–${period.toYear}`;
}

export function cavePoints(periods: readonly RegistryYearPeriod[]): YearPoint[] {
  return periods.map((period) => ({
    label: periodLabel(period),
    value: period.count,
    soFar: period.soFar,
    joined: period.joined,
  }));
}

export function tripPoints(trips: RegistryTimeline['trips']): YearPoint[] {
  let soFar = 0;
  return trips.years.map((year) => {
    soFar += year.trips;
    return { label: String(year.year), value: year.trips, soFar, joined: false };
  });
}

/** The depth series starts at the first year a depth was written, so the line has a beginning. */
export function depthPoints(trips: RegistryTimeline['trips']): YearPoint[] {
  return trips.years
    .filter((year) => year.deepestSoFarM !== null)
    .map((year) => ({
      label: String(year.year),
      value: year.deepestM,
      soFar: year.deepestSoFarM,
      joined: false,
    }));
}

export function lengthPoints(surveyed: RegistryTimeline['surveyedLength']): YearPoint[] {
  return surveyed.years.map((year) => ({
    label: String(year.year),
    value: Math.round(year.lengthM),
    soFar: Math.round(year.soFarM),
    joined: false,
  }));
}
