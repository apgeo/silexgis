// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import { Flex, Input, Table, Tag, Typography } from 'antd';
import { useQuery, keepPreviousData } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { entityLabelKey, humanize } from '../../components/history/historyModel.ts';
import { api, ApiError } from '../../api/client.ts';
import ReadFailedAlert from '../../components/ReadFailedAlert.tsx';
import type { AuditEntry } from '../../api/hooks.ts';
import { useDebouncedValue } from '../../hooks/useDebouncedValue.ts';
import { AUDIT_ACTION_KEYS } from './auditActions.ts';
import { auditRecordRoute } from './auditRecordRoute.ts';
import { FONT_SIZE } from '../../theme.ts';
import HiddenTitle from '../../components/a11y/HiddenTitle.tsx';
import { labelledCells, STACKED_TABLE_CLASS } from '../../components/table/stackedOnPhone.ts';
import { useIsMobile } from '../../hooks/useIsMobile.ts';

const actionColor: Record<string, string> = {
  created: 'green',
  updated: 'blue',
  deleted: 'red',
};

/** Admin audit trail: who changed what, with per-property diffs. */
export default function AuditPage() {
  const { t, i18n } = useTranslation();
  const phone = useIsMobile();
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(50);
  const [entityTypeInput, setEntityTypeInput] = useState('');
  const entityType = useDebouncedValue(entityTypeInput);

  const { data, isFetching, isError, error: readError, refetch } = useQuery({
    queryKey: ['audit', page, pageSize, entityType],
    queryFn: async () => {
      const { data: result, error, response } = await api.GET('/api/v1/audit', {
        params: { query: { page, pageSize, entityType: entityType || undefined } },
      });
      if (error !== undefined || result === undefined) {
        // The status travels, so a refusal is told from a read that did not land.
        throw new ApiError(response.status, (error as { code?: string } | undefined)?.code);
      }
      return result;
    },
    placeholderData: keepPreviousData,
  });

  return (
    <div style={{ padding: 24 }}>
      <Typography.Title level={1} className="page-title-3" style={{ marginTop: 0 }}>
        {t('audit.title')}
      </Typography.Title>
      <Flex gap={8} style={{ marginBottom: 12 }}>
        <Input.Search
          placeholder={t('audit.entityTypePlaceholder')}
          allowClear
          style={{ maxWidth: 260 }}
          onChange={(e) => setEntityTypeInput(e.target.value)}
        />
      </Flex>
      <ReadFailedAlert
        isError={isError}
        error={readError}
        held={data !== undefined}
        onRetry={refetch}
        title={t('audit.loadFailed')}
        testId="audit-load-failed"
      />
      <Table<AuditEntry>
        // On a phone every entry is a card of its own: as a table only "When" and "User" were ever
        // on screen, and what was done to which record was off to the side.
        className={phone ? STACKED_TABLE_CLASS : undefined}
        scroll={phone ? undefined : { x: 'max-content' }}
        rowKey="id"
        size="small"
        loading={isFetching && !data}
        dataSource={data?.items}
        onChange={(pagination) => {
          setPage(pagination.current ?? 1);
          setPageSize(pagination.pageSize ?? 50);
        }}
        pagination={{
          current: data?.page,
          pageSize: data?.pageSize,
          total: data?.totalItems,
          showSizeChanger: true,
        }}
        expandable={{
          columnTitle: <HiddenTitle>{t('a11y.expandColumn')}</HiddenTitle>,
          rowExpandable: (record) => record.changes != null,
          expandedRowRender: (record) => (
            <pre style={{ margin: 0, fontSize: FONT_SIZE.sm, whiteSpace: 'pre-wrap' }}>
              {JSON.stringify(record.changes, null, 2)}
            </pre>
          ),
        }}
        columns={labelledCells<AuditEntry>([
          {
            title: t('audit.at'),
            dataIndex: 'at',
            width: 180,
            render: (value: string) => new Date(value).toLocaleString(i18n.resolvedLanguage),
          },
          {
            title: t('audit.user'),
            dataIndex: 'userName',
            width: 180,
            // A row with nobody behind it was written by the server itself: a job, a sweep.
            render: (value: string | null, record) =>
              value ?? (record.userId === null ? t('audit.system') : '—'),
          },
          {
            title: t('audit.action'),
            dataIndex: 'action',
            width: 120,
            render: (value: string) => (
              <Tag color={actionColor[value]}>{AUDIT_ACTION_KEYS[value] ? t(AUDIT_ACTION_KEYS[value]) : value}</Tag>
            ),
          },
          {
            title: t('audit.entityType'),
            dataIndex: 'entityType',
            width: 160,
            // Worded as the history panel words it; a kind nobody has worded is spelt out.
            render: (value: string | null) => {
              if (value === null) {
                return '—';
              }
              const key = entityLabelKey(value);
              return t(`history.entity.${key}`, { defaultValue: humanize(key) });
            },
          },
          {
            title: t('audit.record'),
            dataIndex: 'recordName',
            width: 220,
            // Named only where the reader may read the record; a record withheld or gone shows as
            // its identifier alone, in the next column.
            render: (value: string | null | undefined, record) => {
              if (!value) {
                return '—';
              }
              const route = auditRecordRoute(record.entityType, record.entityId);
              return route ? <Link to={route}>{value}</Link> : value;
            },
          },
          { title: t('audit.entityId'), dataIndex: 'entityId', ellipsis: !phone },
        ])}
      />
    </div>
  );
}
