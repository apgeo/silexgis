// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import { App, Badge, Flex, Segmented, Select, Table, Tag, Typography } from 'antd';
import Button from '../../components/Button.tsx';
import ReadFailedAlert from '../../components/ReadFailedAlert.tsx';
import { CheckOutlined } from '@ant-design/icons';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import {
  useMarkAllNotificationsRead,
  useUnreadNotificationCount,
  useMarkNotificationRead,
  useNotifications,
  type NotificationCategoryName,
  type NotificationItem,
} from '../../api/hooks.ts';
import HiddenTitle from '../../components/a11y/HiddenTitle.tsx';

/**
 * Every category the server can send, written out so the filter cannot silently miss one: the
 * record is closed in both directions, so a category added on the server fails to compile here
 * until it is named, and a name that is no longer one fails too.
 */
const everyCategory: Record<NotificationCategoryName, true> = {
  cavingGroupMembership: true,
  permissionGranted: true,
  tripParticipation: true,
  tripPublished: true,
  tripNeedsAttention: true,
  uploadAwaitingReview: true,
  uploadReviewed: true,
  tripPlanning: true,
  tripCallout: true,
  jobCompleted: true,
  securityAlerts: true,
  commentReply: true,
  commentOnMine: true,
  groupAnnouncement: true,
  expeditionUpdate: true,
  storageAlert: true,
  mapUpdated: true,
};
const filterableCategories = Object.keys(everyCategory) as NotificationCategoryName[];

type Scope = 'all' | 'unread';

/**
 * What happened, newest first.
 *
 * The wording of a line is rendered on the server, in the language the request was made in, so
 * that an operator who rewrites a template sees the new wording here without a client release.
 * This page decides only how a line is shown — and in particular how to show one whose subject the
 * reader may no longer see.
 */
export default function NotificationsPage() {
  const { t, i18n } = useTranslation();
  const { message } = App.useApp();
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(20);
  const [category, setCategory] = useState<NotificationCategoryName | undefined>(undefined);
  const [scope, setScope] = useState<Scope>('all');

  const { data, isFetching, isError, error: readError, refetch } = useNotifications({
    page,
    pageSize,
    category,
    unreadOnly: scope === 'unread' ? true : undefined,
  });
  const markRead = useMarkNotificationRead();
  const markAllRead = useMarkAllNotificationsRead();
  // Nothing unread is nothing to mark; a count that has not answered withholds nothing.
  const { data: unread } = useUnreadNotificationCount();
  const nothingUnread = unread?.unread === 0;

  /**
   * Reading a line is opening it, whether or not there is anywhere to go: a line whose subject
   * has been withheld has no link, and would otherwise stay unread for ever.
   */
  const open = (record: NotificationItem) => {
    if (record.readAt === null) {
      markRead.mutate(record.id, { onError: () => message.error(t('notifications.markFailed')) });
    }
  };

  function what(record: NotificationItem) {
    if (record.targetWithheld) {
      // Deliberate, not broken: that this happened is not the secret, so the line stays — but it
      // carries neither the name of the thing nor a link to it, and says so in as many words.
      return (
        <Typography.Text type="secondary" italic data-testid="notification-withheld">
          {t('notifications.withheld')}
        </Typography.Text>
      );
    }
    if (record.title === null || record.title === '') {
      // A different failure with the same shape: wording this installation no longer has, which
      // the server records as a dead delivery. Named separately because the reason differs.
      return (
        <Typography.Text type="secondary" italic data-testid="notification-unrenderable">
          {t('notifications.unrenderable')}
        </Typography.Text>
      );
    }
    const text = record.readAt === null ? <strong>{record.title}</strong> : record.title;
    return record.url === null ? <span>{text}</span> : <Link to={record.url}>{text}</Link>;
  }

  return (
    <div style={{ padding: 24, overflow: 'auto', height: '100%' }}>
      <Flex justify="space-between" align="center" style={{ marginBottom: 12 }}>
        <Typography.Title level={1} className="page-title-3" style={{ marginTop: 0, marginBottom: 0 }}>
          {t('notifications.title')}
        </Typography.Title>
        <Button
          icon={<CheckOutlined />}
          onClick={() =>
            markAllRead.mutate(undefined, { onError: () => message.error(t('notifications.markFailed')) })
          }
          loading={markAllRead.isPending}
          disabled={nothingUnread}
        >
          {t('notifications.markAllRead')}
        </Button>
      </Flex>
      <Flex gap={8} align="center" style={{ marginBottom: 12 }} wrap>
        <Segmented<Scope>
          value={scope}
          onChange={(value) => {
            setScope(value);
            setPage(1);
          }}
          options={[
            { value: 'all', label: t('notifications.scopeAll') },
            { value: 'unread', label: t('notifications.scopeUnread') },
          ]}
        />
        <Select<NotificationCategoryName | undefined>
          allowClear
          value={category}
          onChange={(value) => {
            setCategory(value);
            setPage(1);
          }}
          placeholder={t('notifications.allCategories')}
          aria-label={t('notifications.about')}
          style={{ minWidth: 280 }}
          options={filterableCategories.map((name) => ({
            value: name,
            label: t(`settings.notifications.events.${name}`),
          }))}
        />
      </Flex>
      {/* A failed read is not an empty inbox: this list carries security alerts and review
          decisions, so "nothing to read" would be the one wrong answer. */}
      <ReadFailedAlert
        error={readError}
        isError={isError}
        held={data !== undefined}
        onRetry={refetch}
        title={t('notifications.loadFailed')}
        testId="notifications-load-failed"
      />
      <Table<NotificationItem>
        scroll={{ x: 'max-content' }}
        rowKey="id"
        size="small"
        loading={isFetching && !data}
        dataSource={data?.items}
        locale={{
          emptyText:
            isError && !data ? (
              ' '
            ) : (
              <Flex vertical align="center" gap={4} style={{ padding: 16 }}>
                <Typography.Text strong>{t('notifications.empty')}</Typography.Text>
                <Typography.Text type="secondary">{t('notifications.emptyBody')}</Typography.Text>
                <Link to="/settings/notifications">{t('notifications.emptySettings')}</Link>
              </Flex>
            ),
        }}
        onRow={(record) => ({ onClick: () => open(record) })}
        onChange={(pagination) => {
          setPage(pagination.current ?? 1);
          setPageSize(pagination.pageSize ?? 20);
        }}
        pagination={{
          current: data?.page,
          pageSize: data?.pageSize,
          total: data?.totalItems,
          showSizeChanger: true,
        }}
        columns={[
          {
            title: <HiddenTitle>{t('a11y.unreadColumn')}</HiddenTitle>,
            dataIndex: 'readAt',
            width: 32,
            render: (readAt: NotificationItem['readAt']) =>
              readAt === null ? (
                <Badge status="processing" data-testid="notification-unread" />
              ) : null,
          },
          {
            title: t('notifications.what'),
            dataIndex: 'title',
            render: (_value: unknown, record: NotificationItem) => what(record),
          },
          {
            title: t('notifications.about'),
            dataIndex: 'category',
            width: 280,
            render: (value: NotificationItem['category']) =>
              value === null ? null : <Tag>{t(`settings.notifications.events.${value}`)}</Tag>,
          },
          {
            title: t('notifications.when'),
            dataIndex: 'createdAt',
            width: 180,
            render: (value: string) => new Date(value).toLocaleString(i18n.resolvedLanguage),
          },
        ]}
      />
    </div>
  );
}
