// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import { DeleteOutlined, PlusOutlined, UnorderedListOutlined } from '@ant-design/icons';
import { Alert, App, Card, Flex, Popconfirm, Space, Table, Tag, Tooltip, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router-dom';
import { useCan } from '../../api/hooks/access.ts';
import { useDeleteTerrainSearch, useTerrainSearches, type TerrainSearchInfo } from '../../api/hooks/terrainSearch.ts';
import Button from '../../components/Button.tsx';
import { formatFigure } from '../../i18n/numberFormat.ts';
import TerrainSearchRunForm from './TerrainSearchRunForm.tsx';
import { searchFailureText } from './terrainSearchWords.ts';

/**
 * The searches of the elevation this reader has asked for. A search and what was decided in it are
 * its asker's own, so the list is short and holds nobody else's except for an administrator.
 */
export default function TerrainSearchPage() {
  const { t, i18n } = useTranslation();
  const { message } = App.useApp();
  const mayReadTerrain = useCan('terrain', 'read');
  const { data: searches, isLoading } = useTerrainSearches(mayReadTerrain);
  const remove = useDeleteTerrainSearch();
  const [asking, setAsking] = useState(false);

  const deleteSearch = async (search: TerrainSearchInfo) => {
    try {
      await remove.mutateAsync(search.id);
      message.success(t('common.deleted'));
    } catch {
      message.error(t('common.deleteFailed'));
    }
  };

  return (
    <div style={{ padding: 24 }} data-testid="terrain-search-page">
      <Typography.Title level={1} className="page-title-3" style={{ marginTop: 0 }}>
        {t('terrainSearch.title')}
      </Typography.Title>
      <Typography.Paragraph type="secondary">{t('terrainSearch.intro')}</Typography.Paragraph>
      {!mayReadTerrain ? (
        <Alert type="info" showIcon data-testid="terrain-search-needs-terrain" title={t('terrainSearch.needsTerrain')} />
      ) : (
        <Card
          size="small"
          title={t('terrainSearch.searches')}
          extra={
            <Button type="primary" icon={<PlusOutlined />} data-testid="terrain-search-new" onClick={() => setAsking(true)}>
              {t('terrainSearch.new')}
            </Button>
          }
        >
          <Table<TerrainSearchInfo>
            size="small"
            rowKey="id"
            loading={isLoading}
            dataSource={searches ?? []}
            pagination={false}
            scroll={{ x: 'max-content' }}
            data-testid="terrain-searches"
            locale={{ emptyText: t('terrainSearch.none') }}
            columns={[
              {
                title: t('terrainSearch.columns.kind'),
                key: 'kind',
                render: (_, search) => t(`terrainSearch.kinds.${search.kind}`),
              },
              {
                title: t('terrainSearch.columns.area'),
                key: 'area',
                render: (_, search) =>
                  search.areaDeleted ? (
                    <Tooltip title={t('terrainSearch.areaDeleted')}>
                      <Tag data-testid="terrain-search-area-deleted">{t('terrainSearch.areaDeletedTag')}</Tag>
                    </Tooltip>
                  ) : (
                    <Link to={`/features/${search.areaFeatureId}`}>{search.areaName ?? t('terrainSearch.unnamedArea')}</Link>
                  ),
              },
              {
                title: t('terrainSearch.columns.ground'),
                key: 'ground',
                render: (_, search) => (
                  <Flex vertical>
                    <span>{t('terrainSearch.cell', { meters: formatFigure(search.cellMeters, i18n.language, 2) })}</span>
                    {search.resolutionM !== null && (
                      <Typography.Text type="secondary" className="hint-text">
                        {t('terrainSearch.measured', { meters: formatFigure(search.resolutionM, i18n.language, 1) })}
                      </Typography.Text>
                    )}
                    {search.coarse && (
                      <Tooltip title={t('terrainSearch.coarse')}>
                        <Tag color="warning" data-testid="terrain-search-coarse-tag">{t('terrainSearch.coarseTag')}</Tag>
                      </Tooltip>
                    )}
                  </Flex>
                ),
              },
              {
                title: t('terrainSearch.columns.status'),
                key: 'status',
                render: (_, search) => (
                  <Flex vertical>
                    <span>
                      <Tag
                        color={search.status === 'failed' ? 'error' : search.status === 'ready' ? 'success' : 'processing'}
                        data-testid="terrain-search-status"
                      >
                        {t(`terrainSearch.statuses.${search.status}`)}
                      </Tag>
                    </span>
                    {search.status === 'failed' && (
                      <Typography.Text type="secondary" className="hint-text" data-testid="terrain-search-failure">
                        {searchFailureText(t, search.errorCode)}
                      </Typography.Text>
                    )}
                    {search.status === 'ready' && (
                      <Typography.Text type="secondary" className="hint-text" data-testid="terrain-search-counts">
                        {t('terrainSearch.counts', { ...search.counts })}
                      </Typography.Text>
                    )}
                  </Flex>
                ),
              },
              {
                title: t('terrainSearch.columns.asked'),
                key: 'asked',
                render: (_, search) => (
                  <Flex vertical>
                    <span>{new Date(search.createdAt).toLocaleDateString(i18n.resolvedLanguage)}</span>
                    {!search.mine && search.requestedByName && (
                      <Typography.Text type="secondary" className="hint-text">{search.requestedByName}</Typography.Text>
                    )}
                  </Flex>
                ),
              },
              {
                title: t('terrainSearch.columns.actions'),
                key: 'actions',
                render: (_, search) => (
                  <Space size={4}>
                    {search.status === 'ready' && !search.areaDeleted && (
                      <Link to={`/terrain-searches/${search.id}`} data-testid="terrain-search-open">
                        <UnorderedListOutlined aria-hidden /> {t('terrainSearch.review')}
                      </Link>
                    )}
                    <Popconfirm
                      title={t('terrainSearch.deleteConfirm')}
                      okText={t('common.ok')}
                      cancelText={t('common.cancel')}
                      onConfirm={() => void deleteSearch(search)}
                    >
                      <Button
                        size="small"
                        danger
                        icon={<DeleteOutlined />}
                        aria-label={t('terrainSearch.delete')}
                        data-testid="terrain-search-delete"
                      />
                    </Popconfirm>
                  </Space>
                ),
              },
            ]}
          />
        </Card>
      )}
      {asking && <TerrainSearchRunForm onClose={() => setAsking(false)} onStarted={() => setAsking(false)} />}
    </div>
  );
}
