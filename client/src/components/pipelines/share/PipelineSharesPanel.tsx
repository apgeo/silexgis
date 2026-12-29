// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import { Alert, App, Flex, Popconfirm, Table, Tag, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import type { PipelineProject } from '../../../api/hooks.ts';
import {
  CONFIRMABLE_SHARE_STATES,
  usePipelineShares,
  useWithdrawPipelineShare,
  type PipelineShare,
  type PipelineShareState,
} from '../../../api/hooks/pipelineShares.ts';
import Button from '../../Button.tsx';
import { pipelineRequestErrorText, PIPELINE_REQUEST_ERROR_KEYS } from '../pipelineProblems.ts';
import MakeShareDialog from './MakeShareDialog.tsx';
import ShareMarks, { HeldCavesMark, ProtectedCaveMark } from './ShareMarks.tsx';

interface PipelineSharesPanelProps {
  caveId: string;
  project: PipelineProject;
}

/** The colour of a share's state: open green, waiting blue, every closed state orange, the ended ones grey. */
const STATE_COLOUR: Record<PipelineShareState, string> = {
  open: 'green',
  waitingForAdministrator: 'blue',
  withdrawn: 'default',
  ended: 'default',
  empty: 'orange',
  switchedOff: 'orange',
  closedProtected: 'orange',
  closedConfirmationLapsed: 'orange',
  closedCaveGone: 'orange',
  closedCavesChanged: 'orange',
  closedAutomatic: 'orange',
  closed: 'orange',
};

/** States that are over: nothing brings the share back, so only a new one can be made. */
const OVER: ReadonlySet<string> = new Set(['withdrawn', 'ended']);

/**
 * A repository's public shares on its card, shown only where this server shares at all and only to
 * whom it concerns: somebody who may share the repository or manage its shares sees the list and
 * acts on it; somebody else who sees the repository is told only how many shares exist.
 *
 * Each share's state is the one the public read would give now, with what brings it back. The
 * address is copied only where the server gave it — to somebody who may share the repository now.
 */
export default function PipelineSharesPanel({ caveId, project }: PipelineSharesPanelProps) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const counts = project.shares;
  const may = project.can.share || project.can.manageShares;
  const list = usePipelineShares(project.id, Boolean(counts) && project.can.manageShares);
  const withdraw = useWithdrawPipelineShare(caveId, project.id);
  const [dialog, setDialog] = useState<{ share?: PipelineShare } | null>(null);

  if (!counts || (!may && counts.live === 0)) {
    return null;
  }

  if (!may) {
    return (
      <Typography.Text type="secondary" data-testid={`pipeline-shares-count-${project.id}`}>
        {t('pipelines.share.exists', { count: counts.live })}
      </Typography.Text>
    );
  }

  const copy = async (address: string) => {
    try {
      await navigator.clipboard.writeText(address);
      message.success(t('pipelines.share.copied'));
    } catch {
      message.error(t('pipelines.share.copyFailed'));
    }
  };

  const remove = async (shareId: string) => {
    try {
      await withdraw.mutateAsync(shareId);
      message.success(t('pipelines.share.withdrawn'));
    } catch (error) {
      message.error(pipelineRequestErrorText(error, t));
    }
  };

  const reason = list.data?.cannotShare;
  const shares = list.data?.shares ?? [];
  return (
    <Flex vertical gap={8} data-testid={`pipeline-shares-${project.id}`}>
      <Flex align="center" justify="space-between" gap={8}>
        <Typography.Title level={5} style={{ margin: 0 }}>
          {t('pipelines.share.title')}
        </Typography.Title>
        {project.can.share && (
          <Button onClick={() => setDialog({})} data-testid={`pipeline-share-make-${project.id}`}>
            {t('pipelines.share.make')}
          </Button>
        )}
      </Flex>
      {!project.can.share && reason && (
        <Alert
          type="info"
          showIcon
          data-testid={`pipeline-shares-cannot-${project.id}`}
          title={t('pipelines.share.cannotShare', {
            reason: PIPELINE_REQUEST_ERROR_KEYS[reason] ? t(PIPELINE_REQUEST_ERROR_KEYS[reason]) : reason,
          })}
        />
      )}
      {list.isError && <Alert type="error" showIcon title={t('pipelines.share.loadFailed')} />}
      {project.can.manageShares && (
        <Table<PipelineShare>
          size="small"
          rowKey="id"
          loading={list.isPending}
          pagination={false}
          dataSource={shares}
          locale={{ emptyText: t('pipelines.share.none') }}
          columns={[
            {
              title: t('pipelines.share.columnTitle'),
              key: 'title',
              render: (_, share) => <Typography.Text>{share.title}</Typography.Text>,
            },
            {
              title: t('pipelines.share.columnCaves'),
              key: 'caves',
              render: (_, share) => (
                <Flex vertical gap={2}>
                  <span>{share.confirmedCaves.join(', ')}</span>
                  <HeldCavesMark share={share} />
                  <ProtectedCaveMark share={share} />
                </Flex>
              ),
            },
            {
              title: t('pipelines.share.columnFiles'),
              key: 'files',
              render: (_, share) => (
                <Flex vertical gap={2}>
                  {share.items.map((item) => (
                    <Typography.Text key={item.slug} type={item.state === 'resolves' ? undefined : 'warning'}>
                      {item.label ?? item.fileName ?? `${item.targetId} / ${item.outputId}`}
                      {' — '}
                      {item.state === 'resolves'
                        ? t(share.version ? 'pipelines.share.item.resolves' : 'pipelines.share.item.latest')
                        : t(`pipelines.share.item.${item.state}`)}
                    </Typography.Text>
                  ))}
                </Flex>
              ),
            },
            {
              title: t('pipelines.share.columnVersion'),
              key: 'version',
              render: (_, share) =>
                share.version ? (
                  <Flex vertical gap={2} data-testid={`pipeline-share-version-${share.id}`}>
                    <span>{t('pipelines.share.versionKept', { n: share.version.releaseNumber })}</span>
                    {share.version.newerExists && (
                      <Typography.Text type="secondary">{t('pipelines.share.versionNewer')}</Typography.Text>
                    )}
                  </Flex>
                ) : (
                  t('pipelines.share.versionLatest')
                ),
            },
            {
              title: t('pipelines.share.columnEnds'),
              key: 'ends',
              render: (_, share) => (share.expiresAt ? new Date(share.expiresAt).toLocaleDateString() : t('pipelines.share.never')),
            },
            {
              title: t('pipelines.share.columnState'),
              key: 'state',
              render: (_, share) => (
                <Flex vertical gap={2}>
                  <Tag color={STATE_COLOUR[share.state as PipelineShareState] ?? 'default'} data-testid={`pipeline-share-state-${share.id}`}>
                    {t(`pipelines.share.state.${share.state}`)}
                  </Tag>
                  {share.state === 'open' && <ShareMarks share={share} />}
                  {!OVER.has(share.state) && share.state !== 'open' && share.state !== 'switchedOff' && (
                    <Typography.Text type="secondary">{t(`pipelines.share.remedy.${share.state}`)}</Typography.Text>
                  )}
                </Flex>
              ),
            },
            {
              title: '',
              key: 'actions',
              render: (_, share) =>
                OVER.has(share.state) ? null : (
                  <Flex gap={4} wrap>
                    {share.address && (
                      <Button size="small" onClick={() => void copy(share.address!)} data-testid={`pipeline-share-copy-${share.id}`}>
                        {t('pipelines.share.copyAddress')}
                      </Button>
                    )}
                    {project.can.share && (
                      <Button size="small" onClick={() => setDialog({ share })} data-testid={`pipeline-share-edit-${share.id}`}>
                        {CONFIRMABLE_SHARE_STATES.has(share.state) ? t('pipelines.share.confirmAgain') : t('pipelines.share.edit')}
                      </Button>
                    )}
                    <Popconfirm
                      title={t('pipelines.share.withdrawTitle')}
                      description={t('pipelines.share.withdrawConfirm')}
                      okText={t('pipelines.share.withdraw')}
                      onConfirm={() => remove(share.id)}
                    >
                      <Button size="small" danger data-testid={`pipeline-share-withdraw-${share.id}`}>
                        {t('pipelines.share.withdraw')}
                      </Button>
                    </Popconfirm>
                  </Flex>
                ),
            },
          ]}
        />
      )}
      {dialog && (
        <MakeShareDialog
          caveId={caveId}
          project={project}
          share={dialog.share}
          onClose={() => setDialog(null)}
        />
      )}
    </Flex>
  );
}
