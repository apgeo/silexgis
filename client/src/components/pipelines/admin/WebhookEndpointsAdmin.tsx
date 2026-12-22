// SPDX-License-Identifier: AGPL-3.0-or-later
import { Alert, App, Checkbox, Drawer, Flex, Form, Input, Modal, Popconfirm, Radio, Select, Space, Switch, Table, Tag, Typography } from 'antd';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useCavingGroups } from '../../../api/hooks/people.ts';
import {
  useWebhookDeliveries,
  useWebhookEndpointActions,
  useWebhookEndpoints,
  type WebhookDelivery,
  type WebhookEndpoint,
  type WebhookEndpointRequest,
} from '../../../api/hooks/pipelineWebhookAdmin.ts';
import Button from '../../Button.tsx';
import ReadFailedAlert from '../../ReadFailedAlert.tsx';
import { pipelineRequestErrorText } from '../pipelineProblems.ts';
import { webhookReasonText } from './webhookReasons.ts';

const EVENT_TYPES = ['release.published', 'run.finished'] as const;

interface Props {
  /** Whether the caller may change addresses; only then is the whole address shown. */
  canWrite: boolean;
  /** Whether the caller may send a check. */
  canExecute: boolean;
}

interface FormValues {
  key: string;
  name: string;
  url: string;
  events: string[];
  scope: 'club' | 'installation';
  cavingGroupId?: string;
  active: boolean;
}

/**
 * "Outside addresses": where SilexGIS sends a short signed message when a repository is built or
 * published, for readers of the settings.
 *
 * The address is shown by its host; the rest only to somebody who may change it. A secret is shown
 * once, in a dialog of its own, and kept in no cache: closing the dialog forgets it. What was sent
 * to an address is there to read — nothing here sends a delivery again.
 */
export default function WebhookEndpointsAdmin({ canWrite, canExecute }: Props) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const endpoints = useWebhookEndpoints();
  const actions = useWebhookEndpointActions();
  const [editing, setEditing] = useState<WebhookEndpoint | 'new' | null>(null);
  const [secret, setSecret] = useState<string | null>(null);
  const [renewing, setRenewing] = useState<WebhookEndpoint | null>(null);
  const [deliveriesOf, setDeliveriesOf] = useState<WebhookEndpoint | null>(null);

  const failed = (error: unknown) => void message.error(pipelineRequestErrorText(error, t));

  if (endpoints.isPending) return null;
  if (endpoints.isError) {
    return (
      <ReadFailedAlert
        isError
        error={endpoints.error}
        held={false}
        onRetry={() => void endpoints.refetch()}
        title={t('admin.pipelines.webhooks.loadFailed')}
      />
    );
  }

  const scopeText = (e: WebhookEndpoint) =>
    e.scope === 'club'
      ? t('admin.pipelines.webhooks.scope.club', { club: e.cavingGroupName ?? '—' })
      : t('admin.pipelines.webhooks.scope.installation');

  return (
    <Flex vertical gap={12} data-testid="webhook-endpoints-admin">
      <Typography.Paragraph type="secondary" style={{ margin: 0 }}>
        {t('admin.pipelines.webhooks.intro')}
      </Typography.Paragraph>
      {canWrite && (
        <div>
          <Button type="primary" onClick={() => setEditing('new')} data-testid="webhook-add">
            {t('admin.pipelines.webhooks.add')}
          </Button>
        </div>
      )}
      <Table<WebhookEndpoint>
        size="small"
        rowKey="id"
        pagination={false}
        dataSource={endpoints.data}
        locale={{ emptyText: t('admin.pipelines.webhooks.none') }}
        columns={[
          { key: 'key', title: t('admin.pipelines.webhooks.key'), dataIndex: 'key' },
          { key: 'name', title: t('admin.pipelines.webhooks.name'), dataIndex: 'name' },
          {
            key: 'address',
            title: t('admin.pipelines.webhooks.address'),
            render: (_, e) =>
              e.url ? (
                <Typography.Text data-testid={`webhook-url-${e.key}`}>{e.url}</Typography.Text>
              ) : (
                <Space orientation="vertical" size={0}>
                  <Typography.Text data-testid={`webhook-host-${e.key}`}>{e.host}</Typography.Text>
                  {(e.hasPath || e.hasQuery) && (
                    <Typography.Text type="secondary">{t('admin.pipelines.webhooks.addressHidden')}</Typography.Text>
                  )}
                </Space>
              ),
          },
          { key: 'scope', title: t('admin.pipelines.webhooks.scopeLabel'), render: (_, e) => scopeText(e) },
          {
            key: 'health',
            title: t('admin.pipelines.webhooks.health'),
            render: (_, e) => (
              <Space orientation="vertical" size={0} data-testid={`webhook-health-${e.key}`}>
                {!e.active && <Tag>{t('admin.pipelines.webhooks.off')}</Tag>}
                {e.pausedCode && (
                  <Tag color="warning">
                    {t('admin.pipelines.webhooks.paused', { reason: webhookReasonText(e.pausedCode, t) })}
                  </Tag>
                )}
                {e.lastSuccessAt && (
                  <Typography.Text type="secondary">
                    {t('admin.pipelines.webhooks.lastSuccess', { at: new Date(e.lastSuccessAt).toLocaleString() })}
                  </Typography.Text>
                )}
                {e.consecutiveFailures > 0 && (
                  <Typography.Text type="danger">
                    {t('admin.pipelines.webhooks.failures', { count: e.consecutiveFailures })}
                  </Typography.Text>
                )}
              </Space>
            ),
          },
          {
            key: 'actions',
            title: '',
            render: (_, e) => (
              <Space wrap>
                <Button size="small" onClick={() => setDeliveriesOf(e)} data-testid={`webhook-deliveries-${e.key}`}>
                  {t('admin.pipelines.webhooks.deliveries')}
                </Button>
                {canWrite && (
                  <Button size="small" onClick={() => setEditing(e)} data-testid={`webhook-edit-${e.key}`}>
                    {t('admin.pipelines.webhooks.edit')}
                  </Button>
                )}
                {canWrite && (
                  <Button size="small" onClick={() => setRenewing(e)} data-testid={`webhook-renew-${e.key}`}>
                    {t('admin.pipelines.webhooks.newSecret')}
                  </Button>
                )}
                {canExecute && e.active && (
                  <Button
                    size="small"
                    loading={actions.test.isPending}
                    onClick={() =>
                      actions.test.mutate(e.id, {
                        onSuccess: () => void message.success(t('admin.pipelines.webhooks.testQueued')),
                        onError: failed,
                      })
                    }
                    data-testid={`webhook-test-${e.key}`}
                  >
                    {t('admin.pipelines.webhooks.test')}
                  </Button>
                )}
                {canWrite && e.pausedCode && (
                  <Button
                    size="small"
                    onClick={() => actions.resume.mutate(e.id, { onError: failed })}
                    data-testid={`webhook-resume-${e.key}`}
                  >
                    {t('admin.pipelines.webhooks.resume')}
                  </Button>
                )}
                {canWrite && (
                  <Popconfirm
                    title={t('admin.pipelines.webhooks.deleteConfirm', { name: e.name })}
                    okText={t('admin.pipelines.webhooks.delete')}
                    cancelText={t('common.cancel')}
                    onConfirm={() => actions.remove.mutate(e.id, { onError: failed })}
                  >
                    <Button size="small" danger data-testid={`webhook-delete-${e.key}`}>
                      {t('admin.pipelines.webhooks.delete')}
                    </Button>
                  </Popconfirm>
                )}
              </Space>
            ),
          },
        ]}
      />
      {editing && (
        <EndpointDialog
          endpoint={editing === 'new' ? null : editing}
          onClose={() => setEditing(null)}
          onSaved={(shown) => {
            setEditing(null);
            if (shown) setSecret(shown);
          }}
        />
      )}
      {renewing && (
        <RenewDialog
          endpoint={renewing}
          onClose={() => setRenewing(null)}
          onRenewed={(shown) => {
            setRenewing(null);
            setSecret(shown);
          }}
        />
      )}
      {/* Unmounted the moment it is closed: a dialog that animates out keeps its last content on the
          page until the animation ends, and the secret is not to outlive the dialog. */}
      {secret !== null && (
        <Modal
          open
          title={t('admin.pipelines.webhooks.secretTitle')}
          onCancel={() => setSecret(null)}
          footer={
            <Button onClick={() => setSecret(null)} data-testid="webhook-secret-close">
              {t('common.close')}
            </Button>
          }
        >
          <Alert type="warning" showIcon title={t('admin.pipelines.webhooks.secretOnce')} style={{ marginBottom: 12 }} />
          <Typography.Text code copyable={{ text: secret }} data-testid="webhook-secret">
            {secret}
          </Typography.Text>
        </Modal>
      )}
      <Drawer
        open={deliveriesOf !== null}
        size="large"
        title={deliveriesOf ? t('admin.pipelines.webhooks.deliveriesOf', { name: deliveriesOf.name }) : ''}
        onClose={() => setDeliveriesOf(null)}
        destroyOnHidden
      >
        {deliveriesOf && <DeliveriesTable endpointId={deliveriesOf.id} />}
      </Drawer>
    </Flex>
  );
}

function EndpointDialog({
  endpoint,
  onClose,
  onSaved,
}: {
  endpoint: WebhookEndpoint | null;
  onClose: () => void;
  onSaved: (secret: string | null) => void;
}) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const [form] = Form.useForm<FormValues>();
  const clubs = useCavingGroups();
  const { create, update } = useWebhookEndpointActions();
  const scope = Form.useWatch('scope', form);

  const submit = (values: FormValues) => {
    const body: WebhookEndpointRequest = {
      key: values.key.trim(),
      name: values.name.trim(),
      url: values.url.trim(),
      events: values.events,
      scope: values.scope,
      cavingGroupId: values.scope === 'club' ? (values.cavingGroupId ?? null) : null,
      active: values.active,
    };
    const failed = (error: unknown) => void message.error(pipelineRequestErrorText(error, t));
    if (endpoint) {
      update.mutate({ id: endpoint.id, body }, { onSuccess: (answer) => onSaved(answer.secret), onError: failed });
    } else {
      create.mutate(body, { onSuccess: (answer) => onSaved(answer.secret), onError: failed });
    }
  };

  return (
    <Modal
      open
      title={endpoint ? t('admin.pipelines.webhooks.editTitle') : t('admin.pipelines.webhooks.addTitle')}
      onCancel={onClose}
      onOk={() => form.submit()}
      okText={t('common.save')}
      cancelText={t('common.cancel')}
      confirmLoading={create.isPending || update.isPending}
      destroyOnHidden
    >
      <Form<FormValues>
        form={form}
        layout="vertical"
        onFinish={submit}
        initialValues={{
          key: endpoint?.key ?? '',
          name: endpoint?.name ?? '',
          url: endpoint?.url ?? '',
          events: endpoint?.events ?? [...EVENT_TYPES],
          scope: (endpoint?.scope as FormValues['scope']) ?? 'installation',
          cavingGroupId: endpoint?.cavingGroupId ?? undefined,
          active: endpoint?.active ?? true,
        }}
      >
        <Form.Item name="key" label={t('admin.pipelines.webhooks.key')} extra={t('admin.pipelines.webhooks.keyHelp')} rules={[{ required: true }]}>
          <Input data-testid="webhook-form-key" />
        </Form.Item>
        <Form.Item name="name" label={t('admin.pipelines.webhooks.name')} rules={[{ required: true }]}>
          <Input data-testid="webhook-form-name" />
        </Form.Item>
        <Form.Item name="url" label={t('admin.pipelines.webhooks.address')} extra={t('admin.pipelines.webhooks.addressHelp')} rules={[{ required: true }]}>
          <Input data-testid="webhook-form-url" />
        </Form.Item>
        <Form.Item name="events" label={t('admin.pipelines.webhooks.events')} rules={[{ required: true }]}>
          <Checkbox.Group
            options={EVENT_TYPES.map((type) => ({ value: type, label: t(`admin.pipelines.webhooks.eventTypes.${type.replace('.', '_')}`) }))}
          />
        </Form.Item>
        <Form.Item name="scope" label={t('admin.pipelines.webhooks.scopeLabel')}>
          <Radio.Group>
            <Radio value="installation">{t('admin.pipelines.webhooks.scope.installation')}</Radio>
            <Radio value="club">{t('admin.pipelines.webhooks.scopeClub')}</Radio>
          </Radio.Group>
        </Form.Item>
        {scope === 'club' && (
          <Form.Item name="cavingGroupId" label={t('admin.pipelines.webhooks.club')} rules={[{ required: true }]}>
            <Select
              showSearch
              optionFilterProp="label"
              options={(clubs.data ?? []).map((club) => ({ value: club.id, label: club.name }))}
            />
          </Form.Item>
        )}
        <Form.Item name="active" label={t('admin.pipelines.webhooks.active')} valuePropName="checked">
          <Switch />
        </Form.Item>
      </Form>
    </Modal>
  );
}

function RenewDialog({
  endpoint,
  onClose,
  onRenewed,
}: {
  endpoint: WebhookEndpoint;
  onClose: () => void;
  onRenewed: (secret: string) => void;
}) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const { renew } = useWebhookEndpointActions();
  const [immediately, setImmediately] = useState(false);
  return (
    <Modal
      open
      title={t('admin.pipelines.webhooks.newSecretTitle', { name: endpoint.name })}
      onCancel={onClose}
      okText={t('admin.pipelines.webhooks.newSecret')}
      cancelText={t('common.cancel')}
      confirmLoading={renew.isPending}
      onOk={() =>
        renew.mutate(
          { id: endpoint.id, immediately },
          {
            onSuccess: (answer) => onRenewed(answer.secret),
            onError: (error) => void message.error(pipelineRequestErrorText(error, t)),
          },
        )
      }
      destroyOnHidden
    >
      <Typography.Paragraph>{t('admin.pipelines.webhooks.newSecretHelp')}</Typography.Paragraph>
      <Checkbox checked={immediately} onChange={(e) => setImmediately(e.target.checked)} data-testid="webhook-renew-now">
        {t('admin.pipelines.webhooks.newSecretNow')}
      </Checkbox>
    </Modal>
  );
}

function DeliveriesTable({ endpointId }: { endpointId: string }) {
  const { t } = useTranslation();
  const [page, setPage] = useState(1);
  const deliveries = useWebhookDeliveries(endpointId, page);
  return (
    <Table<WebhookDelivery>
      size="small"
      rowKey="id"
      loading={deliveries.isPending}
      dataSource={deliveries.data?.items}
      pagination={{
        current: page,
        pageSize: deliveries.data?.pageSize ?? 20,
        total: deliveries.data?.totalItems ?? 0,
        onChange: setPage,
      }}
      locale={{ emptyText: t('admin.pipelines.webhooks.noDeliveries') }}
      columns={[
        { key: 'at', title: t('admin.pipelines.webhooks.at'), render: (_, d) => new Date(d.createdAt).toLocaleString() },
        {
          key: 'type',
          title: t('admin.pipelines.webhooks.event'),
          render: (_, d) => t(`admin.pipelines.webhooks.eventTypes.${d.eventType.replace('.', '_')}`),
        },
        {
          key: 'repository',
          title: t('admin.pipelines.webhooks.repository'),
          render: (_, d) =>
            d.eventType === 'ping' ? '—' : (d.projectName ?? <Typography.Text type="secondary">{t('admin.pipelines.webhooks.hiddenProject')}</Typography.Text>),
        },
        {
          key: 'status',
          title: t('admin.pipelines.webhooks.status'),
          render: (_, d) => (
            <Space orientation="vertical" size={0}>
              <Tag>{t(`admin.pipelines.webhooks.statuses.${d.status}`)}</Tag>
              {d.status === 'withheld' && !d.errorCode ? (
                <Typography.Text type="secondary">{t('admin.pipelines.webhooks.notSent')}</Typography.Text>
              ) : (
                d.errorCode && <Typography.Text type="secondary">{webhookReasonText(d.errorCode, t)}</Typography.Text>
              )}
            </Space>
          ),
        },
        { key: 'attempts', title: t('admin.pipelines.webhooks.attempts'), dataIndex: 'attempts' },
        {
          key: 'next',
          title: t('admin.pipelines.webhooks.nextAttempt'),
          render: (_, d) => (d.nextAttemptAt ? new Date(d.nextAttemptAt).toLocaleString() : '—'),
        },
      ]}
    />
  );
}
