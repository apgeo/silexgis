// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import { Card, Select, Table, Tag, Typography } from 'antd';
import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { api, ApiError } from '../../api/client.ts';
import type { ActivityEvent, ActivityKind } from '../../api/hooks.ts';
import ReadFailedAlert from '../../components/ReadFailedAlert.tsx';
import { labelledCells, STACKED_TABLE_CLASS } from '../../components/table/stackedOnPhone.ts';
import { useIsMobile } from '../../hooks/useIsMobile.ts';
import { ACTIVITY_CLIENT_KEYS, ACTIVITY_KIND_COLORS, ACTIVITY_KIND_KEYS } from '../admin/activityLogModel.ts';

/**
 * What the activity log holds about the person reading it: their own acts and nothing of anybody
 * else's, as far as the installation's settings record them.
 */
export default function ActivitySettingsPage() {
  const { t, i18n } = useTranslation();
  const phone = useIsMobile();
  const [kinds, setKinds] = useState<ActivityKind[]>([]);
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(25);

  const acts = useQuery({
    queryKey: ['me', 'activity', kinds.join(','), page, pageSize],
    queryFn: async () => {
      const { data, error, response } = await api.GET('/api/v1/me/activity', {
        params: { query: { kind: kinds.length > 0 ? kinds.join(',') : undefined, page, pageSize } },
      });
      if (error !== undefined || data === undefined) {
        throw new ApiError(response.status, (error as { code?: string } | undefined)?.code);
      }
      return data;
    },
    placeholderData: keepPreviousData,
  });

  return (
    <Card title={t('activityLog.mine.title')}>
      <Typography.Paragraph type="secondary">{t('activityLog.mine.intro')}</Typography.Paragraph>
      <Select
        mode="multiple"
        allowClear
        placeholder={t('activityLog.kind')}
        style={{ minWidth: 240, marginBottom: 12 }}
        value={kinds}
        onChange={(next) => {
          setPage(1);
          setKinds(next);
        }}
        options={Object.entries(ACTIVITY_KIND_KEYS).map(([value, key]) => ({ value, label: t(key) }))}
        data-testid="my-activity-kinds"
      />
      <ReadFailedAlert
        isError={acts.isError}
        error={acts.error}
        held={acts.data !== undefined}
        onRetry={acts.refetch}
        title={t('activityLog.loadFailed')}
        testId="my-activity-load-failed"
      />
      <Table<ActivityEvent>
        className={phone ? STACKED_TABLE_CLASS : undefined}
        rowKey="id"
        size="small"
        loading={acts.isFetching && !acts.data}
        dataSource={acts.data?.items}
        locale={{ emptyText: t('activityLog.mine.empty') }}
        onChange={(pagination) => {
          setPage(pagination.current ?? 1);
          setPageSize(pagination.pageSize ?? 25);
        }}
        pagination={{ current: acts.data?.page, pageSize: acts.data?.pageSize, total: acts.data?.totalItems }}
        columns={labelledCells<ActivityEvent>([
          {
            title: t('activityLog.at'),
            dataIndex: 'at',
            width: 180,
            render: (value: string) => new Date(value).toLocaleString(i18n.resolvedLanguage),
          },
          {
            title: t('activityLog.kind'),
            dataIndex: 'kind',
            width: 150,
            render: (_, act) => <Tag color={ACTIVITY_KIND_COLORS[act.kind]}>{t(ACTIVITY_KIND_KEYS[act.kind])}</Tag>,
          },
          { title: t('activityLog.operation'), dataIndex: 'operation' },
          {
            title: t('activityLog.client'),
            key: 'client',
            width: 120,
            render: (_, act) => t(ACTIVITY_CLIENT_KEYS[act.context.client]),
          },
          {
            title: t('activityLog.browser'),
            key: 'browser',
            render: (_, act) => [act.context.browser, act.context.os].filter(Boolean).join(' · ') || '—',
          },
          { title: t('activityLog.address'), key: 'ip', render: (_, act) => act.context.ip ?? '—' },
        ])}
      />
    </Card>
  );
}
