// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import { DeleteOutlined, EnvironmentOutlined, PlusOutlined } from '@ant-design/icons';
import { Alert, App, Card, Flex, Popconfirm, Space, Table, Tag, Tooltip, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { Link, useNavigate } from 'react-router-dom';
import { useCan } from '../../api/hooks/access.ts';
import {
  useDeleteTerrainFlow,
  useTerrainFlowAvailability,
  useTerrainFlowResults,
  type TerrainFlowResultInfo,
} from '../../api/hooks/terrainFlow.ts';
import Button from '../../components/Button.tsx';
import { hollowsText, terrainFlowFailureText } from '../../components/map/terrainFlowText.ts';
import { formatFigure } from '../../i18n/numberFormat.ts';
import { mapAddressOf } from '../../map/urlHash.ts';
import { useWorkspaceStore } from '../../stores/workspaceStore.ts';
import TerrainFlowRunForm from './TerrainFlowRunForm.tsx';

/**
 * Water-flow runs: where surface water would run and gather over an area, from the shape of the
 * ground alone. Everything here needs the right to read the terrain, so a reader without it is
 * told so once and nothing is asked for. Which runs are listed is the server's decision: those
 * over an area the reader may place.
 */
export default function TerrainFlowPage() {
  const { t, i18n } = useTranslation();
  const { message } = App.useApp();
  const navigate = useNavigate();
  const mayReadTerrain = useCan('terrain', 'read');
  const { data: availability } = useTerrainFlowAvailability(mayReadTerrain);
  const { data: results, isLoading } = useTerrainFlowResults(mayReadTerrain);
  const remove = useDeleteTerrainFlow();
  const showPicture = useWorkspaceStore((s) => s.setTerrainFlowPicture);
  const [asking, setAsking] = useState(false);

  const mayAsk = availability?.analysisAvailable === true && availability.hasElevation;

  const deleteResult = async (result: TerrainFlowResultInfo) => {
    try {
      await remove.mutateAsync(result.id);
      showPicture(result.id, null);
      message.success(t('common.deleted'));
    } catch {
      message.error(t('common.deleteFailed'));
    }
  };

  return (
    <div style={{ padding: 24 }} data-testid="terrain-flow-page">
      <Typography.Title level={1} className="page-title-3" style={{ marginTop: 0 }}>
        {t('terrainFlow.page.title')}
      </Typography.Title>
      <Typography.Paragraph type="secondary">{t('terrainFlow.page.intro')}</Typography.Paragraph>
      <Typography.Paragraph type="secondary">{t('terrainFlow.page.catchmentHint')}</Typography.Paragraph>

      {!mayReadTerrain ? (
        <Alert type="info" showIcon data-testid="terrain-flow-needs-terrain" title={t('terrainFlow.page.needsTerrain')} />
      ) : (
        <Card
          size="small"
          title={t('terrainFlow.page.runs')}
          extra={
            <Button
              type="primary"
              icon={<PlusOutlined />}
              disabled={!mayAsk}
              data-testid="terrain-flow-new"
              onClick={() => setAsking(true)}
            >
              {t('terrainFlow.page.newRun')}
            </Button>
          }
        >
          {availability && !mayAsk && (
            <Alert
              type="info"
              showIcon
              style={{ marginBottom: 12 }}
              data-testid="terrain-flow-unavailable"
              title={
                availability.analysisAvailable
                  ? t('terrainFlow.page.noElevation')
                  : t('terrainFlow.page.noProgram')
              }
            />
          )}
          <Table<TerrainFlowResultInfo>
            size="small"
            rowKey="id"
            loading={isLoading}
            dataSource={results ?? []}
            pagination={false}
            scroll={{ x: 'max-content' }}
            data-testid="terrain-flow-results"
            locale={{ emptyText: t('terrainFlow.page.noRuns') }}
            columns={[
              {
                title: t('terrainFlow.page.columns.area'),
                key: 'area',
                render: (_, result) => (
                  <Flex gap={4} wrap align="center">
                    {result.areaDeleted ? (
                      <Tooltip title={t('terrainFlow.page.areaDeleted')}>
                        <Tag data-testid="terrain-flow-area-deleted">{t('terrainFlow.page.areaDeletedTag')}</Tag>
                      </Tooltip>
                    ) : (
                      <Link to={`/features/${result.areaFeatureId}`}>
                        {result.areaName ?? t('terrainFlow.page.unnamedArea')}
                      </Link>
                    )}
                    {result.terrainBuildActive === false && (
                      <Tooltip title={t('terrainFlow.page.groundReplacedHint')}>
                        <Tag>{t('terrainFlow.page.groundReplaced')}</Tag>
                      </Tooltip>
                    )}
                  </Flex>
                ),
              },
              {
                title: t('terrainFlow.page.columns.settings'),
                key: 'settings',
                render: (_, result) => (
                  <Flex vertical>
                    <span>{t('terrainFlow.layers.cell', { meters: result.cellMeters })}</span>
                    <Typography.Text type="secondary" className="hint-text">
                      {hollowsText(t, i18n.language, result)}
                    </Typography.Text>
                  </Flex>
                ),
              },
              {
                title: t('terrainFlow.page.columns.status'),
                key: 'status',
                render: (_, result) => (
                  <Flex vertical>
                    <span>
                      <Tag
                        color={result.status === 'failed' ? 'error' : result.status === 'ready' ? 'success' : 'processing'}
                        data-testid="terrain-flow-result-status"
                      >
                        {t(`terrainFlow.statuses.${result.status}`)}
                      </Tag>
                    </span>
                    {result.status === 'failed' && (
                      <Typography.Text type="secondary" className="hint-text">
                        {terrainFlowFailureText(t, result.errorCode)}
                      </Typography.Text>
                    )}
                    {result.filesMissing && (
                      <Typography.Text type="warning" className="hint-text">
                        {t('terrainFlow.page.filesMissing')}
                      </Typography.Text>
                    )}
                    {result.status === 'ready' && result.areaCells !== null && (
                      <Typography.Text type="secondary" className="hint-text">
                        {t('terrainFlow.page.summary', {
                          sinks: formatFigure(result.sinks, i18n.language, 0),
                          edge: formatFigure(
                            (100 * (result.edgeFedCells ?? 0)) / Math.max(1, result.areaCells),
                            i18n.language,
                            0,
                          ),
                        })}
                      </Typography.Text>
                    )}
                    {result.sourceMeters !== null && result.sourceMeters > result.cellMeters * 1.5 && (
                      <Typography.Text type="warning" className="hint-text" data-testid="terrain-flow-too-fine">
                        {t('terrainFlow.page.tooFine', {
                          source: formatFigure(result.sourceMeters, i18n.language, 0),
                        })}
                      </Typography.Text>
                    )}
                  </Flex>
                ),
              },
              {
                title: t('terrainFlow.page.columns.computed'),
                key: 'computed',
                render: (_, result) =>
                  new Date(result.computedAt ?? result.createdAt).toLocaleDateString(i18n.resolvedLanguage),
              },
              {
                title: t('terrainFlow.page.columns.requestedBy'),
                key: 'requestedBy',
                render: (_, result) =>
                  result.mine ? t('terrainFlow.page.you') : (result.requestedByName ?? t('terrainFlow.page.someone')),
              },
              {
                title: t('terrainFlow.page.columns.actions'),
                key: 'actions',
                render: (_, result) => (
                  <Space size={4}>
                    {result.status === 'ready' && !result.filesMissing && !result.areaDeleted && (
                      <Button
                        size="small"
                        icon={<EnvironmentOutlined />}
                        data-testid="terrain-flow-show"
                        onClick={() => {
                          showPicture(result.id, 'accumulation');
                          navigate(mapAddressOf(result));
                        }}
                      >
                        {t('terrainFlow.page.showOnMap')}
                      </Button>
                    )}
                    {result.mayDelete && (
                      <Popconfirm
                        title={t('terrainFlow.page.deleteConfirm')}
                        okText={t('common.ok')}
                        cancelText={t('common.cancel')}
                        onConfirm={() => void deleteResult(result)}
                      >
                        <Button
                          size="small"
                          danger
                          icon={<DeleteOutlined />}
                          aria-label={t('terrainFlow.page.deleteOf', {
                            name: result.areaDeleted
                              ? t('terrainFlow.page.areaDeletedName')
                              : (result.areaName ?? t('terrainFlow.page.unnamedArea')),
                          })}
                          data-testid="terrain-flow-delete"
                        />
                      </Popconfirm>
                    )}
                  </Space>
                ),
              },
            ]}
          />
        </Card>
      )}
      {asking && availability && <TerrainFlowRunForm limits={availability} onClose={() => setAsking(false)} />}
    </div>
  );
}
