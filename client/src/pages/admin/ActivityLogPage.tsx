// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import {
  Checkbox,
  DatePicker,
  Descriptions,
  Flex,
  Input,
  Segmented,
  Select,
  Space,
  Table,
  Tag,
  Typography,
} from 'antd';
import { keepPreviousData, useQuery } from '@tanstack/react-query';
import dayjs from 'dayjs';
import { useTranslation } from 'react-i18next';
import { api, ApiError } from '../../api/client.ts';
import type { ActivityEvent, ActivityGroup, AuditEntry } from '../../api/hooks.ts';
import { useSearchParamsAtOnce } from '../../hooks/useSearchParamsAtOnce.ts';
import ReadFailedAlert from '../../components/ReadFailedAlert.tsx';
import HiddenTitle from '../../components/a11y/HiddenTitle.tsx';
import Button from '../../components/Button.tsx';
import { referenceOf } from '../../api/errorReference.ts';
import { entityLabelKey, humanize } from '../../components/history/historyModel.ts';
import { labelledCells, STACKED_TABLE_CLASS } from '../../components/table/stackedOnPhone.ts';
import { useIsMobile } from '../../hooks/useIsMobile.ts';
import { FONT_SIZE } from '../../theme.ts';
import { AUDIT_ACTION_KEYS } from './auditActions.ts';
import {
  ACTIVITY_CLIENT_KEYS,
  ACTIVITY_DEVICE_KEYS,
  ACTIVITY_GROUPING_KEYS,
  ACTIVITY_KIND_COLORS,
  ACTIVITY_KIND_KEYS,
  ACTIVITY_OUTCOME_KEYS,
  ACTIVITY_SORT_KEYS,
  type ActivityClient,
  type ActivityGrouping,
  type ActivityOutcome,
  type ActivitySort,
  type ActivityView,
  isNarrowed,
  paramsFromView,
  searchedWords,
  serverFilter,
  viewFromParams,
  viewOfGroup,
} from './activityLogModel.ts';

const failedRead = (status: number, error: unknown) =>
  new ApiError(status, (error as { code?: string } | undefined)?.code);

/**
 * What was done on the installation, and by whom: sign-ins, changes, exports, refusals, failures,
 * pages opened. Listed with filters, or counted by one property; every filter lives in the address,
 * so a view can be sent to another administrator as a link.
 */
export default function ActivityLogPage() {
  const { t, i18n } = useTranslation();
  const phone = useIsMobile();
  const [params, setParams] = useSearchParamsAtOnce();
  const view = viewFromParams(params);
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(50);

  const show = (next: ActivityView) => {
    setPage(1);
    setParams(paramsFromView(next));
  };

  const list = useQuery({
    queryKey: ['admin', 'activity', 'list', params.toString(), page, pageSize],
    enabled: view.by === undefined,
    queryFn: async () => {
      const { data, error, response } = await api.GET('/api/v1/admin/activity', {
        params: { query: { ...serverFilter(view), sort: view.sort, page, pageSize } },
      });
      if (error !== undefined || data === undefined) {
        throw failedRead(response.status, error);
      }
      return data;
    },
    placeholderData: keepPreviousData,
  });

  const summary = useQuery({
    queryKey: ['admin', 'activity', 'summary', params.toString()],
    enabled: view.by !== undefined,
    queryFn: async () => {
      const { data, error, response } = await api.GET('/api/v1/admin/activity/summary', {
        params: { query: { ...serverFilter(view), by: view.by } },
      });
      if (error !== undefined || data === undefined) {
        throw failedRead(response.status, error);
      }
      return data;
    },
    placeholderData: keepPreviousData,
  });

  const when = (value: string) => new Date(value).toLocaleString(i18n.resolvedLanguage);
  const nameOfUser = view.user ? list.data?.items.find((e) => e.userId === view.user)?.userName : undefined;

  /** A filter that came from a click in a row, shown so it can be taken off again. */
  const chips: { key: string; label: string; clear: Partial<ActivityView> }[] = [];
  if (view.user) chips.push({ key: 'user', label: t('activityLog.chips.user', { name: nameOfUser ?? view.user }), clear: { user: undefined } });
  if (view.session) chips.push({ key: 'session', label: t('activityLog.chips.session', { id: view.session }), clear: { session: undefined } });
  if (view.target) chips.push({ key: 'target', label: t('activityLog.chips.target', { type: view.target }), clear: { target: undefined } });
  if (view.targetId) chips.push({ key: 'targetId', label: t('activityLog.chips.targetId', { id: view.targetId }), clear: { targetId: undefined } });
  if (view.changeSet) chips.push({ key: 'changeSet', label: t('activityLog.chips.changeSet', { id: view.changeSet }), clear: { changeSet: undefined } });

  const who = (event: ActivityEvent) => {
    if (event.userId) {
      return (
        <Typography.Link onClick={() => show({ ...view, user: event.userId ?? undefined })}>
          {event.userName ?? t('activityLog.unknownAccount')}
        </Typography.Link>
      );
    }
    if (event.context.client === 'server') {
      return t('activityLog.server');
    }
    return <Typography.Text type="secondary">{t('activityLog.visitor', { key: event.visitorKey ?? '—' })}</Typography.Text>;
  };

  return (
    <div style={{ padding: 24 }}>
      <Typography.Title level={1} className="page-title-3" style={{ marginTop: 0 }}>
        {t('activityLog.title')}
      </Typography.Title>
      <Typography.Paragraph type="secondary">{t('activityLog.intro')}</Typography.Paragraph>

      <Flex gap={8} wrap style={{ marginBottom: 8 }}>
        <DatePicker.RangePicker
          showTime
          allowEmpty={[true, true]}
          value={[view.from ? dayjs(view.from) : null, view.to ? dayjs(view.to) : null]}
          onChange={(range) =>
            show({ ...view, from: range?.[0]?.toISOString() ?? undefined, to: range?.[1]?.toISOString() ?? undefined })
          }
          data-testid="activity-dates"
        />
        <Select
          mode="multiple"
          allowClear
          placeholder={t('activityLog.kind')}
          style={{ minWidth: 220 }}
          value={view.kinds}
          onChange={(kinds) => show({ ...view, kinds })}
          options={Object.entries(ACTIVITY_KIND_KEYS).map(([value, key]) => ({ value, label: t(key) }))}
          data-testid="activity-kinds"
        />
        <Select<ActivityOutcome>
          allowClear
          placeholder={t('activityLog.outcome')}
          style={{ minWidth: 150 }}
          value={view.outcome}
          onChange={(outcome) => show({ ...view, outcome })}
          options={Object.entries(ACTIVITY_OUTCOME_KEYS).map(([value, key]) => ({ value: value as ActivityOutcome, label: t(key) }))}
          data-testid="activity-outcome"
        />
        <Select<ActivityClient>
          allowClear
          placeholder={t('activityLog.client')}
          style={{ minWidth: 150 }}
          value={view.client}
          onChange={(client) => show({ ...view, client })}
          options={Object.entries(ACTIVITY_CLIENT_KEYS).map(([value, key]) => ({ value: value as ActivityClient, label: t(key) }))}
        />
        <Input.Search
          key={`op-${view.operation ?? ''}`}
          allowClear
          defaultValue={view.operation}
          placeholder={t('activityLog.operationPlaceholder')}
          style={{ maxWidth: 220 }}
          onSearch={(value) => show({ ...view, operation: value.trim() || undefined })}
        />
        <Input.Search
          key={`ref-${view.reference ?? ''}`}
          allowClear
          defaultValue={view.reference}
          placeholder={t('activityLog.referencePlaceholder')}
          style={{ maxWidth: 200 }}
          onSearch={(value) => show({ ...view, reference: value.trim() || undefined })}
          data-testid="activity-reference"
        />
        <Checkbox checked={view.visitors ?? false} onChange={(e) => show({ ...view, visitors: e.target.checked || undefined, user: undefined })}>
          {t('activityLog.visitorsOnly')}
        </Checkbox>
      </Flex>

      <Flex gap={8} wrap align="center" style={{ marginBottom: 12 }}>
        <Segmented<ActivityGrouping | 'list'>
          value={view.by ?? 'list'}
          onChange={(value) => show({ ...view, by: value === 'list' ? undefined : value })}
          options={[
            { value: 'list', label: t('activityLog.list') },
            ...Object.entries(ACTIVITY_GROUPING_KEYS).map(([value, key]) => ({ value: value as ActivityGrouping, label: t(key) })),
          ]}
          data-testid="activity-grouping"
        />
        {view.by === undefined && (
          <Select<ActivitySort>
            style={{ minWidth: 140 }}
            value={view.sort}
            onChange={(sort) => show({ ...view, sort })}
            options={Object.entries(ACTIVITY_SORT_KEYS).map(([value, key]) => ({ value: value as ActivitySort, label: t(key) }))}
            aria-label={t('activityLog.sort')}
          />
        )}
        {chips.map((chip) => (
          <Tag key={chip.key} closable onClose={() => show({ ...view, ...chip.clear })}>
            {chip.label}
          </Tag>
        ))}
        {isNarrowed(view) && (
          <Button type="link" onClick={() => show({ kinds: [], sort: view.sort, by: view.by })}>
            {t('activityLog.clearFilters')}
          </Button>
        )}
      </Flex>

      {view.by === undefined ? (
        <>
          <ReadFailedAlert
            isError={list.isError}
            error={list.error}
            held={list.data !== undefined}
            onRetry={list.refetch}
            title={t('activityLog.loadFailed')}
            testId="activity-load-failed"
          />
          <Table<ActivityEvent>
            className={phone ? STACKED_TABLE_CLASS : undefined}
            scroll={phone ? undefined : { x: 'max-content' }}
            rowKey="id"
            size="small"
            loading={list.isFetching && !list.data}
            dataSource={list.data?.items}
            onChange={(pagination) => {
              setPage(pagination.current ?? 1);
              setPageSize(pagination.pageSize ?? 50);
            }}
            pagination={{
              current: list.data?.page,
              pageSize: list.data?.pageSize,
              total: list.data?.totalItems,
              showSizeChanger: true,
            }}
            expandable={{
              columnTitle: <HiddenTitle>{t('a11y.expandColumn')}</HiddenTitle>,
              expandedRowRender: (event) => <ActivityDetails event={event} onShow={(narrowed) => show({ ...view, ...narrowed })} />,
            }}
            columns={labelledCells<ActivityEvent>([
              { title: t('activityLog.at'), dataIndex: 'at', width: 180, render: when },
              { title: t('activityLog.who'), key: 'who', width: 180, render: (_, event) => who(event) },
              {
                title: t('activityLog.kind'),
                dataIndex: 'kind',
                width: 140,
                render: (_, event) => <Tag color={ACTIVITY_KIND_COLORS[event.kind]}>{t(ACTIVITY_KIND_KEYS[event.kind])}</Tag>,
              },
              {
                title: t('activityLog.operation'),
                dataIndex: 'operation',
                width: 200,
                render: (value: string) => <Typography.Text code>{value}</Typography.Text>,
              },
              {
                title: t('activityLog.target'),
                key: 'target',
                width: 200,
                render: (_, event) => <TargetCell event={event} onShow={(narrowed) => show({ ...view, ...narrowed })} />,
              },
              {
                title: t('activityLog.result'),
                key: 'result',
                width: 160,
                render: (_, event) =>
                  event.status === null ? '—' : (
                    <Space size={4}>
                      <Tag color={event.status >= 500 ? 'red' : event.status >= 400 ? 'orange' : 'green'}>{event.status}</Tag>
                      {event.problemCode && <Typography.Text type="secondary">{event.problemCode}</Typography.Text>}
                    </Space>
                  ),
              },
              {
                title: t('activityLog.duration'),
                dataIndex: 'durationMs',
                width: 90,
                align: 'right',
                render: (value: number | null) => (value === null ? '—' : t('activityLog.ms', { value })),
              },
              {
                title: t('activityLog.client'),
                key: 'client',
                width: 110,
                render: (_, event) => t(ACTIVITY_CLIENT_KEYS[event.context.client]),
              },
            ])}
          />
        </>
      ) : (
        <>
          <ReadFailedAlert
            isError={summary.isError}
            error={summary.error}
            held={summary.data !== undefined}
            onRetry={summary.refetch}
            title={t('activityLog.loadFailed')}
            testId="activity-summary-load-failed"
          />
          <Table<ActivityGroup>
            className={phone ? STACKED_TABLE_CLASS : undefined}
            rowKey={(group) => group.key ?? ''}
            size="small"
            loading={summary.isFetching && !summary.data}
            dataSource={summary.data}
            pagination={false}
            data-testid="activity-summary"
            columns={labelledCells<ActivityGroup>([
              {
                title: t(ACTIVITY_GROUPING_KEYS[view.by]),
                key: 'key',
                render: (_, group) => (
                  <Typography.Link onClick={() => show(viewOfGroup(view, view.by!, group.key))}>
                    {groupLabel(group, view.by!, t)}
                  </Typography.Link>
                ),
              },
              { title: t('activityLog.count'), dataIndex: 'count', width: 120, align: 'right' },
              { title: t('activityLog.lastAt'), dataIndex: 'lastAt', width: 200, render: when },
            ])}
          />
        </>
      )}
    </div>
  );
}

type Translate = ReturnType<typeof useTranslation>['t'];

function groupLabel(group: ActivityGroup, by: ActivityGrouping, t: Translate): string {
  if (group.key === null) {
    return by === 'user' ? t('activityLog.nobodySignedIn') : t('activityLog.none');
  }
  switch (by) {
    case 'user':
      return group.label ?? group.key;
    case 'kind':
      return group.key in ACTIVITY_KIND_KEYS ? t(ACTIVITY_KIND_KEYS[group.key as keyof typeof ACTIVITY_KIND_KEYS]) : group.key;
    case 'client':
      return group.key in ACTIVITY_CLIENT_KEYS ? t(ACTIVITY_CLIENT_KEYS[group.key as ActivityClient]) : group.key;
    case 'target':
      return entityName(group.key, t);
    default:
      return group.key;
  }
}

/** A record type worded as the history panel words it; a type nobody has worded is spelt out. */
function entityName(type: string, t: Translate): string {
  const key = entityLabelKey(type);
  return t(`history.entity.${key}`, { defaultValue: humanize(key) });
}

function TargetCell({ event, onShow }: { event: ActivityEvent; onShow: (narrowed: Partial<ActivityView>) => void }) {
  const { t } = useTranslation();
  const words = searchedWords(event);
  if (words !== null) {
    return <Typography.Text data-testid="activity-words">{t('activityLog.searchedFor', { words })}</Typography.Text>;
  }
  if (!event.targetType && !event.targetKey) {
    return '—';
  }
  return (
    <Space size={4} wrap>
      {event.targetType && (
        <Typography.Link onClick={() => onShow({ target: event.targetType ?? undefined })}>
          {entityName(event.targetType, t)}
        </Typography.Link>
      )}
      {event.targetId && (
        <Typography.Link
          type="secondary"
          title={event.targetId}
          onClick={() => onShow({ targetId: event.targetId ?? undefined })}
        >
          {event.targetId.slice(0, 8)}
        </Typography.Link>
      )}
      {event.targetKey && <Typography.Text type="secondary">{event.targetKey}</Typography.Text>}
    </Space>
  );
}

/** Everything one act carries beyond its row, and the changes it wrote, read when opened. */
function ActivityDetails({ event, onShow }: { event: ActivityEvent; onShow: (narrowed: Partial<ActivityView>) => void }) {
  const { t } = useTranslation();
  const { context } = event;
  const changes = useQuery({
    queryKey: ['admin', 'activity', 'changeSet', event.changeSetId],
    enabled: event.changeSetId !== null,
    queryFn: async () => {
      const { data, error, response } = await api.GET('/api/v1/audit', {
        params: { query: { changeSetId: event.changeSetId ?? undefined, pageSize: 100 } },
      });
      if (error !== undefined || data === undefined) {
        throw failedRead(response.status, error);
      }
      return data.items;
    },
  });
  const known = (value: string | number | null | undefined) => (value === null || value === undefined || value === '' ? '—' : value);
  const browser = [context.browser, context.browserVersion].filter(Boolean).join(' ');

  return (
    <Flex vertical gap={12} data-testid="activity-details">
      <Descriptions size="small" column={{ xs: 1, md: 2, xl: 3 }} bordered>
        <Descriptions.Item label={t('activityLog.reference')}>
          {event.traceId ? <Typography.Text code copyable={{ text: event.traceId }}>{referenceOf(event.traceId)}</Typography.Text> : '—'}
        </Descriptions.Item>
        <Descriptions.Item label={t('activityLog.session')}>
          <Typography.Link onClick={() => onShow({ session: event.sessionId })}>{event.sessionId}</Typography.Link>
          {event.tab !== null && <Typography.Text type="secondary">{` · ${t('activityLog.tab', { tab: event.tab })}`}</Typography.Text>}
        </Descriptions.Item>
        <Descriptions.Item label={t('activityLog.address')}>{known(context.ip)}</Descriptions.Item>
        <Descriptions.Item label={t('activityLog.browser')}>{known(browser)}</Descriptions.Item>
        <Descriptions.Item label={t('activityLog.system')}>{known(context.os)}</Descriptions.Item>
        <Descriptions.Item label={t('activityLog.device')}>
          {context.deviceClass ? t(ACTIVITY_DEVICE_KEYS[context.deviceClass]) : '—'}
        </Descriptions.Item>
        <Descriptions.Item label={t('activityLog.clientVersion')}>{known(context.clientVersion)}</Descriptions.Item>
        <Descriptions.Item label={t('activityLog.language')}>{known(context.language)}</Descriptions.Item>
        {event.changeSetId && (
          <Descriptions.Item label={t('activityLog.changeSet')}>
            <Typography.Link onClick={() => onShow({ changeSet: event.changeSetId ?? undefined })}>
              {event.changeSetId.slice(0, 8)}
            </Typography.Link>
          </Descriptions.Item>
        )}
      </Descriptions>
      {event.data !== null && (
        <pre style={{ margin: 0, fontSize: FONT_SIZE.sm, whiteSpace: 'pre-wrap' }}>{JSON.stringify(event.data, null, 2)}</pre>
      )}
      {event.changeSetId !== null && (
        <ChangeList changes={changes.data} loading={changes.isLoading} failed={changes.isError} />
      )}
    </Flex>
  );
}

function ChangeList({ changes, loading, failed }: { changes: AuditEntry[] | undefined; loading: boolean; failed: boolean }) {
  const { t } = useTranslation();
  if (failed) {
    return <Typography.Text type="warning">{t('activityLog.changesFailed')}</Typography.Text>;
  }
  return (
    <Table<AuditEntry>
      size="small"
      rowKey="id"
      loading={loading}
      dataSource={changes}
      pagination={false}
      title={() => t('activityLog.changes')}
      expandable={{
        columnTitle: <HiddenTitle>{t('a11y.expandColumn')}</HiddenTitle>,
        rowExpandable: (entry) => entry.changes != null,
        expandedRowRender: (entry) => (
          <pre style={{ margin: 0, fontSize: FONT_SIZE.sm, whiteSpace: 'pre-wrap' }}>{JSON.stringify(entry.changes, null, 2)}</pre>
        ),
      }}
      columns={[
        {
          title: t('audit.action'),
          dataIndex: 'action',
          width: 120,
          render: (value: string) => (AUDIT_ACTION_KEYS[value] ? t(AUDIT_ACTION_KEYS[value]) : value),
        },
        {
          title: t('audit.entityType'),
          dataIndex: 'entityType',
          width: 160,
          render: (value: string | null) => (value === null ? '—' : entityName(value, t)),
        },
        { title: t('audit.record'), dataIndex: 'recordName', render: (value: string | null | undefined) => value || '—' },
        { title: t('audit.entityId'), dataIndex: 'entityId' },
      ]}
    />
  );
}

