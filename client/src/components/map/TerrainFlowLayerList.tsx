// SPDX-License-Identifier: AGPL-3.0-or-later
import { Divider, Select, Tag, Tooltip, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import type { TerrainFlowProduct, TerrainFlowResultInfo } from '../../api/hooks/terrainFlow.ts';
import TerrainFlowLegend from './TerrainFlowLegend.tsx';
import { hollowsText, terrainFlowFailureText } from './terrainFlowText.ts';

interface Props {
  results: readonly TerrainFlowResultInfo[];
  /** The picture shown of each run that is on the map, by the run's id. */
  shown: Readonly<Record<string, TerrainFlowProduct>>;
  onShow: (id: string, product: TerrainFlowProduct | null) => void;
}

/**
 * The water-flow runs in the layer panel: for each, which one of its pictures is on the map, and
 * the key to it. One picture of a run at a time, since they cover the same ground exactly.
 */
export default function TerrainFlowLayerList({ results, shown, onShow }: Props) {
  const { t, i18n } = useTranslation();
  if (results.length === 0) {
    return null;
  }

  return (
    <>
      <Divider style={{ margin: '12px 0' }} />
      <Typography.Text strong>{t('terrainFlow.layers.title')}</Typography.Text>
      <div>
        <Typography.Text type="secondary" className="hint-text">{t('terrainFlow.layers.hint')}</Typography.Text>
      </div>
      <div
        data-testid="terrain-flow-list"
        style={{ marginTop: 8, display: 'flex', flexDirection: 'column', gap: 8 }}
      >
        {results.map((result) => {
          const name = result.areaName ?? t('terrainFlow.page.unnamedArea');
          const picture = result.pictures.find((candidate) => candidate.product === shown[result.id]);
          return (
            <div
              key={result.id}
              data-testid={`terrain-flow-${result.id}`}
              style={{ display: 'flex', alignItems: 'center', gap: 6, flexWrap: 'wrap' }}
            >
              <Typography.Text>{name}</Typography.Text>
              <Typography.Text type="secondary" className="hint-text">
                {[
                  t('terrainFlow.layers.cell', { meters: result.cellMeters }),
                  hollowsText(t, i18n.language, result),
                  result.computedAt ? new Date(result.computedAt).toLocaleDateString(i18n.resolvedLanguage) : null,
                ]
                  .filter(Boolean)
                  .join(' \u00b7 ')}
              </Typography.Text>
              {result.status === 'ready' && !result.filesMissing ? (
                <Select<TerrainFlowProduct>
                  size="small"
                  allowClear
                  style={{ flexBasis: '100%' }}
                  aria-label={t('terrainFlow.layers.pictureOf', { name })}
                  placeholder={t('terrainFlow.layers.notShown')}
                  value={shown[result.id]}
                  onChange={(product: TerrainFlowProduct | undefined) => onShow(result.id, product ?? null)}
                  options={result.pictures.map((candidate) => ({
                    value: candidate.product,
                    label: t(`terrainFlow.products.${candidate.product}`),
                  }))}
                />
              ) : (
                <Tooltip
                  title={
                    result.filesMissing
                      ? t('terrainFlow.page.filesMissing')
                      : result.status === 'failed'
                        ? terrainFlowFailureText(t, result.errorCode)
                        : undefined
                  }
                >
                  <Tag
                    color={result.status === 'failed' || result.filesMissing ? 'error' : undefined}
                    data-testid="terrain-flow-status"
                  >
                    {result.filesMissing
                      ? t('terrainFlow.page.filesMissingTag')
                      : t(`terrainFlow.statuses.${result.status}`)}
                  </Tag>
                </Tooltip>
              )}
              {picture && <TerrainFlowLegend picture={picture} />}
            </div>
          );
        })}
      </div>
    </>
  );
}
