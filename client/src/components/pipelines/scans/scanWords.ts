// SPDX-License-Identifier: AGPL-3.0-or-later
import type { useTranslation } from 'react-i18next';
import type { PipelineReleaseScan } from '../../../api/hooks/pipelineScans.ts';
import { formatFigure } from '../../../i18n/numberFormat.ts';
import type { PublishNote } from '../PublishNotes.tsx';

type Translate = ReturnType<typeof useTranslation>['t'];

const metres = (value: number | null | undefined, language: string) => formatFigure(value, language, 2, 2);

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
    ...(figures.heightShiftM != null
      ? [
          t(figures.heightShiftM > 0 ? 'scene3d.pointCloud.comparison.height.lower' : 'scene3d.pointCloud.comparison.height.higher', {
            metres: whole(Math.abs(figures.heightShiftM)),
          }),
        ]
      : []),
    ...(figures.fittedStations > 0 ? [t('pipelines.scans.fitted', { stations: whole(figures.fittedStations) })] : []),
    t('scene3d.pointCloud.comparison.caveat', { cell: whole(figures.cellM * 100) }),
  ];
}

/**
 * What the scans tell somebody about to publish a release: a line for each that is further from its
 * survey than was asked for, and nothing for the rest. It stops nothing, and says so.
 */
export function scanNotes(
  lines: readonly PipelineReleaseScan[], targets: readonly string[] | null, t: Translate, language: string,
): PublishNote[] {
  return lines
    .filter((line) => line.warned && line.figures?.nineOfTenM != null && (targets === null || targets.includes(line.targetId)))
    .map((line) => ({
      key: `scan-${line.name}`,
      level: 'warning' as const,
      title: t('pipelines.scans.publishWarned', {
        nineOfTen: metres(line.figures!.nineOfTenM, language),
        scan: line.name,
        limit: formatFigure(line.warnOver, language, 2),
      }),
    }));
}

/** Nine of ten stations' distance from the scans in one release and in another, for the scans both have figures of. */
export function comparedScans(ours: readonly PipelineReleaseScan[], theirs: readonly PipelineReleaseScan[]) {
  return ours.flatMap((line) => {
    const other = theirs.find((l) => l.name === line.name && l.targetId === line.targetId && l.fromFile === line.fromFile);
    return line.figures?.nineOfTenM != null && other?.figures?.nineOfTenM != null
      ? [{ name: line.name, targetId: line.targetId, here: line.figures.nineOfTenM, there: other.figures.nineOfTenM }]
      : [];
  });
}
