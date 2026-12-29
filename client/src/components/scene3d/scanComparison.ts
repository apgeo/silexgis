// SPDX-License-Identifier: AGPL-3.0-or-later
import { useMemo } from 'react';
import {
  useCompareScanWithSurvey,
  useSurveyModelComparisons,
  useSurveyModelComparisonStations,
  type SurveyModelComparison,
  type SurveyModelComparisonDetail,
} from '../../api/hooks.ts';
import { sceneSurvey, type ScanSurvey } from './scanSurvey.ts';

export type ComparedStation = SurveyModelComparisonDetail['stations'][number];

/**
 * The colours a survey's legs are drawn in by how far their stations are from scanned rock: one hue,
 * the survey's own, darkest where the two agree and brightest where they do not, so the eye goes to
 * what is to be looked at and the order can be read without telling hues apart. Checked against the
 * viewer's dark ground: each step can be told from the next, and the darkest from the ground.
 */
export const COMPARISON_STEPS = [
  { upToM: 0.1, color: '#8a2f9e', labelKey: 'scene3d.pointCloud.comparison.step.under10cm' },
  { upToM: 0.25, color: '#b03fb8', labelKey: 'scene3d.pointCloud.comparison.step.under25cm' },
  { upToM: 0.5, color: '#d85fd0', labelKey: 'scene3d.pointCloud.comparison.step.under50cm' },
  { upToM: 1, color: '#f58ce4', labelKey: 'scene3d.pointCloud.comparison.step.under1m' },
  { upToM: Number.POSITIVE_INFINITY, color: '#ffd0f7', labelKey: 'scene3d.pointCloud.comparison.step.over1m' },
] as const;

/** A leg one end of which the scan has no rock near. */
export const NOT_SCANNED_COLOR = '#8a8a92';

/** The colour of a distance. */
export function comparisonColor(distanceM: number): string {
  return (COMPARISON_STEPS.find((step) => distanceM < step.upToM) ?? COMPARISON_STEPS[COMPARISON_STEPS.length - 1]).color;
}

/** How many stations are listed, and how many of them have their names written in the scene. */
export const WORST_LISTED = 20;
export const WORST_NAMED = 10;

/** The stations furthest from scanned rock, without those the scan was placed on. */
export function worstStations(comparison: SurveyModelComparison, stations: readonly ComparedStation[]): ComparedStation[] {
  const fitted = new Set(comparison.figures?.fitted.map(({ name }) => name));
  return stations.filter(({ name }) => !fitted.has(name)).slice(0, WORST_LISTED);
}

/** Every covered station is in the answer: one that is missing from it is not covered by the scan. */
export function hasEveryStation(comparison: SurveyModelComparison, stations: readonly ComparedStation[]): boolean {
  const { figures } = comparison;
  return (
    figures !== null &&
    stations.length >= figures.covered + figures.fitted.filter(({ distanceM }) => distanceM !== null).length
  );
}

/**
 * The colour of a leg by the worse of its two stations. A leg with a station the scan does not cover
 * is grey; where the answer holds only the furthest stations of a very large survey it has no colour
 * of its own instead, since nothing says which of the two it is.
 */
export function legColors(
  comparison: SurveyModelComparison,
  stations: readonly ComparedStation[],
): (from: string, to: string) => string | undefined {
  const distances = new Map(stations.map(({ name, distanceM }) => [name, distanceM]));
  const unknown = hasEveryStation(comparison, stations) ? NOT_SCANNED_COLOR : undefined;
  return (from, to) => {
    const a = distances.get(from);
    const b = distances.get(to);
    return a === undefined || b === undefined ? unknown : comparisonColor(Math.max(a, b));
  };
}

/**
 * How far apart the scan and the survey drawn in it are, for the viewer: the comparison there is,
 * the survey in the comparison's colours, and the asking for one.
 */
export function useScanComparison(survey: ScanSurvey) {
  const { choice, read, picked, canPlace } = survey;
  const { scan, lines = [], line, obstacle } = choice ?? {};
  const drawnLine = read.data;
  const { data: comparisons } = useSurveyModelComparisons(scan, lines, obstacle === undefined && line !== undefined);
  const comparison = comparisons?.find(({ lineModelId }) => lineModelId === line?.id);
  const { data: stations } = useSurveyModelComparisonStations(comparison);
  const compare = useCompareScanWithSurvey();

  // Figures made of the scan or the survey as they were say nothing of the picture as it is.
  const current = comparison?.age === 'current' && comparison.figures !== null ? comparison : undefined;
  const colored = current !== undefined && stations !== undefined;
  const drawn = useMemo(
    () => drawnLine && sceneSurvey(drawnLine, current && stations ? legColors(current, stations) : undefined),
    [drawnLine, current, stations],
  );
  const worst = useMemo(
    () => (comparison && stations ? worstStations(comparison, stations) : []),
    [comparison, stations],
  );
  const labels = useMemo(() => {
    const named = worst.slice(0, WORST_NAMED).map(({ name }) => name);
    return picked === undefined || named.includes(picked) ? named : [...named, picked];
  }, [worst, picked]);

  return {
    /** Whether the two can be compared as they are: there is a survey, and it is drawn. */
    possible: drawnLine !== undefined && obstacle === undefined,
    /** The scan stands where the coordinates in its own file put it, and those may be off by themselves. */
    placedByFile: scan?.placementSource === 'fileCrs',
    known: comparisons !== undefined,
    comparison,
    worst,
    colored,
    /** Whether a grey leg means one the scan does not cover. */
    complete: comparison !== undefined && stations !== undefined && hasEveryStation(comparison, stations),
    drawn,
    labels,
    canCompare: canPlace,
    asking: compare.isPending,
    /** Why the last asking was refused. */
    refusal: compare.variables?.lineId === line?.id ? compare.error : null,
    compare: () => {
      if (scan && line) {
        compare.mutate({ scanId: scan.id, lineId: line.id });
      }
    },
  };
}

export type ScanComparison = ReturnType<typeof useScanComparison>;
