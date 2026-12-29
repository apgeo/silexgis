// SPDX-License-Identifier: AGPL-3.0-or-later
import { Card, Empty, Typography } from 'antd';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';

import { useAreaStructureComparison } from '../../api/hooks.ts';
import { structureLinesOf, type StructureLines } from '../geology/structureLines.ts';
import StructureLinesSelect from '../geology/StructureLinesSelect.tsx';
import StructureComparisonView from '../statistics/StructureComparisonView.tsx';

/**
 * Whether the closed depressions of an area lie along the structure mapped in it.
 *
 * <p>
 * The surface half of the same question the cave view asks underground. A depression opens where
 * the rock is already broken, so a doline field whose long axes line up with the mapped fracture
 * set is the same structure seen twice; one that does not is being steered by something else.
 * </p>
 * <p>
 * Each outline is weighted by how much longer it is than it is wide, so a round hollow — whose
 * "long axis" is whatever direction its least noise happened to favour — contributes next to
 * nothing rather than an equal vote.
 * </p>
 */
export default function AreaStructureCard({
  featureId,
  geometryType,
}: {
  featureId: string;
  geometryType: string | null;
}) {
  const { t } = useTranslation();
  const enabled = geometryType === 'Polygon' || geometryType === 'MultiPolygon';
  const [structureLines, setStructureLines] = useState<StructureLines>('faults');
  const { data, isLoading, isError } = useAreaStructureComparison(featureId, enabled, structureLines);

  if (!enabled || isError) return null;
  // What the answer was built from, not what is picked: the two differ while the next one loads.
  const lines = structureLinesOf(data?.structureLines);

  return (
    <Card title={t('structureComparison.areaTitle')} style={{ marginBottom: 16 }}>
      <StructureLinesSelect value={structureLines} onChange={setStructureLines} testId="area-structure-lines" />
      {isLoading || !data ? (
        <Empty description={t('structureComparison.loading')} />
      ) : (
        <StructureComparisonView
          testId="area-structure-comparison"
          leftTitle={t('structureComparison.dolineRose', { count: data.dolineCount })}
          rightTitle={t(`structureComparison.areaStructureRose.${lines}`, {
            count: data.structureFeatureCount,
          })}
          left={
            data.dolines
              ? { bins: data.dolines.bins, meanAxisDegrees: data.dolines.byLength.meanAxisDegrees }
              : null
          }
          right={
            data.structure
              ? {
                  bins: data.structure.bins,
                  meanAxisDegrees: data.structure.byLength.meanAxisDegrees,
                }
              : null
          }
          divergence={data.divergence ?? null}
          leftEmpty={t('structureComparison.noDolines')}
          rightEmpty={t(`structureComparison.noStructureInArea.${lines}`)}
        />
      )}
      {data && data.unmeasuredDolineCount > 0 && (
        <Typography.Paragraph type="secondary" style={{ marginTop: 8, marginBottom: 0 }} data-testid="area-structure-unmeasured">
          {t('structureComparison.unmeasuredDolines', { count: data.unmeasuredDolineCount })}
        </Typography.Paragraph>
      )}
      {data?.structureTruncated && (
        <Typography.Paragraph type="secondary" style={{ marginTop: 8, marginBottom: 0 }} data-testid="area-structure-truncated">
          {t('structureComparison.truncatedArea')}
        </Typography.Paragraph>
      )}
    </Card>
  );
}
