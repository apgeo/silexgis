// SPDX-License-Identifier: AGPL-3.0-or-later
import { App, Flex, Form, Select, Space, Tag, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import {
  useAllowPipelineWebhook,
  usePipelineWebhooks,
  type AvailableEndpoint,
  type LinkWebhooks,
  type NamedEndpoint,
} from '../../api/hooks/pipelineWebhooks.ts';
import Button from '../Button.tsx';
import { pipelineRequestErrorText } from './pipelineProblems.ts';
import type { EndpointLists } from './pipelineWebhookSteps.ts';

const RUN_FINISHED = 'run.finished';
const RELEASE_PUBLISHED = 'release.published';

interface Props {
  /** The repository whose settings these are. */
  projectId: string;
  /** The addresses the settings name now. */
  value: EndpointLists;
  /** Called with both lists whenever one changes; not called while the repository's file decides them. */
  onChange: (next: EndpointLists) => void;
  disabled?: boolean;
}

type Kind = 'build' | 'publish';

/**
 * "Other systems": which outside addresses a repository tells after every build and after every
 * publication, from those that admit it on this server.
 *
 * An address the settings name that is not available here is kept, struck through, until somebody
 * removes it. When the repository's own file decides, the lists are shown as the file gives them
 * and cannot be changed here; an address the file asks for and nobody has allowed yet says so,
 * with Allow. Nothing is shown when no address admits the repository and none is named.
 */
export default function PipelineWebhooksField({ projectId, value, onChange, disabled }: Props) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const { data } = usePipelineWebhooks(projectId);
  const allow = useAllowPipelineWebhook();
  if (!data) return null;

  const named = data.named;
  const listed = value.afterBuild.length + value.afterPublish.length;
  if (data.available.length === 0 && named.length === 0 && listed === 0) return null;

  const decide = (key: string, kind: Kind, allowed: boolean) =>
    allow.mutate(
      { projectId, key, kind, allow: allowed },
      { onError: (error) => void message.error(pipelineRequestErrorText(error, t)) },
    );

  return (
    <Form.Item label={t('pipelines.webhooks.title')} data-testid="pipeline-webhooks-field">
      {data.fromRepository ? (
        <FromFile data={data} busy={allow.isPending || disabled === true} onAllow={(key, kind) => decide(key, kind, true)} />
      ) : (
        <Flex vertical gap="small">
          {named.some((n) => n.state === 'protectedCave') && (
            <Typography.Text type="warning" data-testid="pipeline-webhooks-protected">
              {t('pipelines.webhooks.protectedCave')}
            </Typography.Text>
          )}
          <KindSelect
            kind="build"
            data={data}
            keys={value.afterBuild}
            disabled={disabled}
            onChange={(afterBuild) => onChange({ ...value, afterBuild })}
          />
          <KindSelect
            kind="publish"
            data={data}
            keys={value.afterPublish}
            disabled={disabled}
            onChange={(afterPublish) => onChange({ ...value, afterPublish })}
          />
        </Flex>
      )}
    </Form.Item>
  );
}

function takes(endpoint: AvailableEndpoint, kind: Kind) {
  return endpoint.events.includes(kind === 'build' ? RUN_FINISHED : RELEASE_PUBLISHED);
}

function KindSelect({
  kind,
  data,
  keys,
  disabled,
  onChange,
}: {
  kind: Kind;
  data: LinkWebhooks;
  keys: string[];
  disabled?: boolean;
  onChange: (keys: string[]) => void;
}) {
  const { t } = useTranslation();
  const offered = data.available.filter((endpoint) => takes(endpoint, kind));
  const offeredKeys = new Set(offered.map((endpoint) => endpoint.key));
  const missing = keys.filter((key) => !offeredKeys.has(key));
  const label = t(kind === 'build' ? 'pipelines.webhooks.afterBuild' : 'pipelines.webhooks.afterPublish');
  return (
    <Flex vertical gap={4}>
      <Typography.Text>{label}</Typography.Text>
      <Select
        mode="multiple"
        aria-label={label}
        data-testid={`pipeline-webhooks-${kind}`}
        value={keys}
        disabled={disabled}
        onChange={onChange}
        options={[
          ...offered.map((endpoint) => ({ value: endpoint.key, label: endpoint.name })),
          ...missing.map((key) => ({ value: key, label: key, disabled: true })),
        ]}
        tagRender={({ value: key, label: shown, closable, onClose }) => {
          const unavailable = !offeredKeys.has(String(key));
          return (
            <Tag
              closable={closable || unavailable}
              onClose={onClose}
              data-testid={`pipeline-webhook-tag-${String(key)}`}
              title={unavailable ? t('pipelines.webhooks.unavailable') : undefined}
            >
              {unavailable ? (
                <Typography.Text delete>
                  {String(key)} — {t('pipelines.webhooks.unavailable')}
                </Typography.Text>
              ) : (
                shown
              )}
            </Tag>
          );
        }}
      />
    </Flex>
  );
}

function FromFile({ data, busy, onAllow }: { data: LinkWebhooks; busy: boolean; onAllow: (key: string, kind: Kind) => void }) {
  const { t } = useTranslation();
  const names = new Map(data.available.map((endpoint) => [endpoint.key, endpoint.name]));
  const row = (kind: Kind) => data.named.filter((n) => n.kind === kind);
  return (
    <Flex vertical gap="small">
      <Typography.Text type="secondary">{t('pipelines.webhooks.fromFile')}</Typography.Text>
      {(['build', 'publish'] as const).map((kind) =>
        row(kind).length === 0 ? null : (
          <Flex key={kind} vertical gap={4}>
            <Typography.Text>{t(kind === 'build' ? 'pipelines.webhooks.afterBuild' : 'pipelines.webhooks.afterPublish')}</Typography.Text>
            <Space wrap>
              {row(kind).map((n) => (
                <NamedTag key={`${kind}-${n.key}`} named={n} name={names.get(n.key)} busy={busy} onAllow={(key) => onAllow(key, kind)} />
              ))}
            </Space>
          </Flex>
        ),
      )}
    </Flex>
  );
}

function NamedTag({ named, name, busy, onAllow }: { named: NamedEndpoint; name?: string; busy: boolean; onAllow: (key: string) => void }) {
  const { t } = useTranslation();
  const shown = name ?? named.key;
  switch (named.state) {
    case 'asked':
      return (
        <Space size={4} data-testid={`pipeline-webhook-named-${named.key}`}>
          <Tag color="gold">
            {shown} — {t('pipelines.webhooks.asked')}
          </Tag>
          <Button size="small" disabled={busy} onClick={() => onAllow(named.key)}>
            {t('pipelines.webhooks.allow')}
          </Button>
        </Space>
      );
    case 'unavailable':
      return (
        <Tag data-testid={`pipeline-webhook-named-${named.key}`}>
          <Typography.Text delete>
            {named.key} — {t('pipelines.webhooks.unavailable')}
          </Typography.Text>
        </Tag>
      );
    case 'protectedCave':
      return (
        <Tag color="red" data-testid={`pipeline-webhook-named-${named.key}`}>
          {shown} — {t('pipelines.webhooks.protectedCave')}
        </Tag>
      );
    case 'paused':
      return (
        <Tag color="orange" data-testid={`pipeline-webhook-named-${named.key}`}>
          {shown} — {t('pipelines.webhooks.paused')}
        </Tag>
      );
    default:
      return (
        <Tag color="green" data-testid={`pipeline-webhook-named-${named.key}`}>
          {shown}
        </Tag>
      );
  }
}
