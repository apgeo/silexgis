// SPDX-License-Identifier: AGPL-3.0-or-later
import type { useTranslation } from 'react-i18next';
import type { PipelineReleaseScan } from '../../../api/hooks/pipelineScans.ts';
import { formatFigure } from '../../../i18n/numberFormat.ts';
import { scanComparisonProblemText } from '../../surveyUploads/scanComparisonProblems.ts';
import type { PublishNote } from '../PublishNotes.tsx';

type Translate = ReturnType<typeof useTranslation>['t'];

const metres = (value: number | null | undefined, language: string) => formatFigure(value, language, 2, 2);

/** The hint that nearly every station is off by the same height, which one distance does not show. */
const heightShiftText = (shiftM: number, t: Translate, language: string) =>
  t(shiftM > 0 ? 'scene3d.pointCloud.comparison.height.lower' : 'scene3d.pointCloud.comparison.height.higher', {
    metres: formatFigure(Math.abs(shiftM), language, 0),
  });

/**
 * What a release's scan figures say, a sentence for each: how many stations have rock near them is
 * said before any distance is, since the distances are of those alone.
 */
export function scanFigureTexts(figures: NonNullable<PipelineReleaseScan['figures']>, t: Translate, language: string): string[] {
  const whole = (value: number) => formatFigure(value, language, 0);
  const worst = { worst: metres(figures.worstM, language), station: figures.worstStation };
  return [
    ...(figures.stations > 0
      ? [t('pipelines.scans.covered', { covered: whole(figures.covered), stations: whole(figures.stations) })]
      : []),
    ...(figures.covered > 0
      ? [
          figures.nineOfTenM == null
            ? t('scene3d.pointCloud.comparison.tooFew', worst)
            : t('pipelines.scans.near', { nineOfTen: metres(figures.nineOfTenM, language), ...worst }),
        ]
      : []),
    ...(figures.legsThrough != null && figures.legs > 0
      ? [t('pipelines.scans.legsThrough', { through: whole(figures.legsThrough), legs: whole(figures.legs) })]
      : []),
    ...(figures.heightShiftM != null ? [heightShiftText(figures.heightShiftM, t, language)] : []),
    // Fewer found than placed on: the others have another name here, or are elsewhere, and are counted.
    ...(figures.placedOnStations > 0
      ? [t('pipelines.scans.fitted', { placedOn: whole(figures.placedOnStations), stations: whole(figures.fittedStations) })]
      : []),
    t('scene3d.pointCloud.comparison.caveat', { cell: whole(figures.cellM * 100) }),
  ];
}

/** How many stations a distance is about: ten of five thousand would otherwise read like all of them. */
function ofStations(figures: NonNullable<PipelineReleaseScan['figures']>, t: Translate, language: string): string {
  return t('pipelines.scans.ofStations', {
    covered: formatFigure(figures.covered, language, 0),
    stations: formatFigure(figures.stations, language, 0),
  });
}

/** What was done with the scan since a line was found; nothing for one that still holds. */
export const SCAN_AGE_KEYS = {
  scanReplaced: 'scene3d.pointCloud.comparison.age.scanReplaced',
  scanMoved: 'scene3d.pointCloud.comparison.age.scanMoved',
} as const;

const OUTLINE_MISSING = 'scan_comparison.outline_missing';

/** The scan only has to be prepared: said as something to do and not as something wrong, while it is so. */
export const isUnprepared = (line: PipelineReleaseScan) =>
  line.status === 'refused' && line.errorCode === OUTLINE_MISSING && line.age === 'current';

/** Refused because the scan was not prepared, which it is now: all that is left to say is that nobody measured. */
export const isPreparedSince = (line: PipelineReleaseScan) =>
  line.status === 'refused' && line.errorCode === OUTLINE_MISSING && line.age !== 'current';

/** Reasons that say the survey is off, and not only that nobody knows. */
const OFF = new Set(['scan_comparison.far_apart', 'scan_comparison.heights_apart']);

/** Why it is not known whether a release keeps to the distance asked for, or null when it does. */
function unknownReason(line: PipelineReleaseScan, t: Translate, language: string): string | null {
  const { figures } = line;
  if (!line.scan) {
    return t('pipelines.scans.notFound');
  }
  if (!figures) {
    if (isUnprepared(line)) {
      return t('pipelines.scans.notPrepared');
    }
    if (isPreparedSince(line)) {
      return t('pipelines.scans.notMeasured');
    }
    switch (line.status) {
      case 'refused':
      case 'failed':
        return line.age === 'current'
          ? scanComparisonProblemText(line.errorCode ?? null, t)
          : `${scanComparisonProblemText(line.errorCode ?? null, t)} ${t('pipelines.scans.refusedBefore')}`;
      case 'pending':
      case 'running':
        return t('pipelines.scans.beingMeasured');
      default:
        return t('pipelines.scans.notMeasured');
    }
  }
  const reasons = [
    ...(line.age === 'current' ? [] : [t(SCAN_AGE_KEYS[line.age])]),
    ...(figures.nineOfTenM == null ? [t('pipelines.scans.tooFewNear', { of: ofStations(figures, t, language) })] : []),
    ...(figures.heightShiftM == null ? [] : [heightShiftText(figures.heightShiftM, t, language)]),
  ];
  return reasons.length > 0 ? reasons.join(' ') : null;
}

/**
 * What the scans tell somebody about to publish a release: a line for each a warning was asked for,
 * when its survey is further off than that and also when it is not known, since silence would read as
 * near enough. It stops nothing, and says so.
 */
export function scanNotes(
  lines: readonly PipelineReleaseScan[], targets: readonly string[] | null, t: Translate, language: string,
): PublishNote[] {
  return lines.flatMap((line, index): PublishNote[] => {
    if (line.warnOver == null || (targets !== null && !targets.includes(line.targetId))) {
      return [];
    }
    const reason = unknownReason(line, t, language);
    const words = { scan: line.name ?? t('pipelines.scans.unnamed'), limit: formatFigure(line.warnOver, language, 2) };
    // The file's scan and one a person named may have the same name, and one the reader is not told has none.
    const key = `scan-${line.fromFile ? 'file' : 'added'}-${line.targetId}-${line.name ?? index}`;
    if (line.warned && line.figures?.nineOfTenM != null) {
      return [{
        key,
        level: 'warning',
        title: t('pipelines.scans.publishWarned', {
          ...words, nineOfTen: metres(line.figures.nineOfTenM, language), of: ofStations(line.figures, t, language),
        }),
        detail: reason ?? undefined,
      }];
    }
    return reason === null
      ? []
      : [{
          key,
          level: OFF.has(line.errorCode ?? '') || line.figures?.heightShiftM != null ? 'warning' : 'info',
          title: t('pipelines.scans.publishUnknown', words),
          detail: reason,
        }];
  });
}

/** One release's distance from a scan, with how many stations it is about. */
interface ScanDistance {
  nineOfTenM: number;
  of: string;
}

interface ComparedScan {
  key: string;
  name: string;
  targetId: string;
  /** The two distances, or null when one of them is of the scan as it no longer is. */
  distances: { here: ScanDistance; there: ScanDistance } | null;
  hereOutdated: boolean;
  thereOutdated: boolean;
}

/**
 * Nine of ten stations' distance from the scans in one release and in another, for the scans both have
 * figures of. Set side by side only when both are of the scan as it is and where it is now: a scan
 * placed anew in between would otherwise look like a survey that got better.
 */
export function comparedScans(
  ours: readonly PipelineReleaseScan[], theirs: readonly PipelineReleaseScan[], t: Translate, language: string,
): ComparedScan[] {
  return ours.flatMap((line) => {
    const other = theirs.find((l) => l.name === line.name && l.targetId === line.targetId && l.fromFile === line.fromFile);
    if (!line.name || line.figures?.nineOfTenM == null || other?.figures?.nineOfTenM == null) {
      return [];
    }
    const of = (figures: NonNullable<PipelineReleaseScan['figures']>) => ({
      nineOfTenM: figures.nineOfTenM!, of: ofStations(figures, t, language),
    });
    const [hereOutdated, thereOutdated] = [line.age !== 'current', other.age !== 'current'];
    return [{
      key: `${line.targetId}/${line.name}/${line.fromFile}`,
      name: line.name,
      targetId: line.targetId,
      distances: hereOutdated || thereOutdated ? null : { here: of(line.figures), there: of(other.figures) },
      hereOutdated,
      thereOutdated,
    }];
  });
}
