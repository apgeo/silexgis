// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState, type HTMLAttributes } from 'react';
import { CodeOutlined } from '@ant-design/icons';
import { Alert, App, Card, Descriptions, Empty, Flex, Input, Modal, Skeleton, Table, Tag, Tooltip, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../api/client.ts';
import {
  useDeleteGitHostedRepository,
  useGitServerAdmin,
  useReleaseGitHostedRepository,
  useRemoveGitHostedRepositoryCave,
  useSyncGitServer,
  type GitHostedRepositoryState,
  type GitServerAdmin,
  type GitServerCave,
  type GitServerRepository,
} from '../../api/hooks.ts';
import Button from '../../components/Button.tsx';
import ReadFailedAlert from '../../components/ReadFailedAlert.tsx';
import HiddenTitle from '../../components/a11y/HiddenTitle.tsx';
import { formatSize } from '../../components/attachments/fileFormat.ts';
import { gitAccessProblemMessage, gitSyncErrorText } from '../../components/gitAccess/gitAccessProblems.ts';
import { ageText, repositoryDeletable } from '../../components/gitAccess/gitServerAdmin.ts';

const STATE_KEYS: Record<GitHostedRepositoryState, string> = {
  active: 'gitAccess.admin.states.active',
  archived: 'gitAccess.admin.states.archived',
  missing: 'gitAccess.admin.states.missing',
};

const STATE_COLOURS: Record<GitHostedRepositoryState, string | undefined> = {
  active: 'green',
  archived: undefined,
  missing: 'error',
};

type Confirming =
  | { kind: 'delete'; repository: GitServerRepository }
  | { kind: 'releaseCave'; repository: GitServerRepository; cave: GitServerCave }
  | { kind: 'resume'; repository: GitServerRepository };

/**
 * The installation's own git server, for a full administrator: whether it answers, its version,
 * when access on it was last brought in line with SilexGIS — in red when that is late — what the
 * last run found there that SilexGIS did not make, and the repositories with the caves each is held
 * to.
 *
 * A repository is held to every cave it ever covered, because its history holds everything ever
 * pushed to it: a cave no link covers any longer is still listed, marked as kept for the history.
 * Taking one out opens the repository to people who may not see that cave, so the dialog says so in
 * those words and asks for the repository's name typed out. Caves and links the reader may not see
 * are counted, never named.
 */
export default function GitServerPage() {
  const { t } = useTranslation();
  const admin = useGitServerAdmin();

  return (
    <Flex vertical gap={16} style={{ padding: 16, maxWidth: 1200 }} data-testid="git-server-page">
      <Typography.Title level={1} className="page-title-4" style={{ margin: 0 }}>
        <CodeOutlined /> {t('gitAccess.admin.title')}
      </Typography.Title>
      <Typography.Paragraph type="secondary" style={{ margin: 0 }}>
        {t('gitAccess.admin.intro')}
      </Typography.Paragraph>
      {admin.isPending ? (
        <Skeleton active paragraph={{ rows: 8 }} />
      ) : admin.isError ? (
        <ReadFailedAlert
          isError
          error={admin.error}
          held={false}
          onRetry={() => void admin.refetch()}
          title={t('gitAccess.admin.loadFailed')}
          refusedTitle={admin.error instanceof ApiError && admin.error.status === 403 ? t('admin.forbidden') : undefined}
        />
      ) : !admin.data.enabled ? (
        <Alert type="info" showIcon title={t('gitAccess.off')} data-testid="git-server-off" />
      ) : admin.data.inUseByOthers ? (
        // Nothing else is true of a server SilexGIS refused to touch: no account, repository or
        // check of its own is there, so nothing else is shown.
        <Alert type="error" showIcon title={t('gitAccess.admin.inUse')} data-testid="git-server-in-use" />
      ) : (
        <ServerView state={admin.data} />
      )}
    </Flex>
  );
}

function ServerView({ state }: { state: GitServerAdmin }) {
  const { t, i18n } = useTranslation();
  const { message } = App.useApp();
  const sync = useSyncGitServer();
  const [confirming, setConfirming] = useState<Confirming | null>(null);

  const checkNow = async () => {
    try {
      await sync.mutateAsync();
      message.success(t('gitAccess.admin.checkQueued'));
    } catch (error) {
      message.error(gitAccessProblemMessage(error, t));
    }
  };

  const lastOk = state.lastSyncOkAt ? new Date(state.lastSyncOkAt) : null;
  const age = lastOk ? ageText((Date.now() - lastOk.getTime()) / 1000, i18n.language) : null;

  return (
    <>
      <Card
        size="small"
        title={t('gitAccess.admin.state')}
        extra={
          <Button size="small" onClick={() => void checkNow()} loading={sync.isPending} data-testid="git-server-check-now">
            {t('gitAccess.admin.checkNow')}
          </Button>
        }
      >
        <Flex vertical gap={12}>
          <Descriptions size="small" column={1}>
            <Descriptions.Item label={t('gitAccess.admin.state')}>
              <Tag color={state.reachable ? 'green' : 'error'} data-testid="git-server-reachable" data-reachable={String(state.reachable)}>
                {state.reachable ? t('gitAccess.admin.reachable') : t('gitAccess.admin.notReachable')}
              </Tag>
            </Descriptions.Item>
            {state.version && (
              <Descriptions.Item label={t('gitAccess.admin.version')}>
                <Typography.Text code>{state.version}</Typography.Text>
              </Descriptions.Item>
            )}
            {state.publicUrl && (
              <Descriptions.Item label={t('gitAccess.admin.address')}>
                <Typography.Text copyable>{state.publicUrl}</Typography.Text>
              </Descriptions.Item>
            )}
            <Descriptions.Item label={t('gitAccess.admin.lastSync')}>
              {lastOk ? lastOk.toLocaleString(i18n.language) : t('gitAccess.admin.never')}
            </Descriptions.Item>
            <Descriptions.Item label={t('gitAccess.admin.accounts')}>{state.accounts}</Descriptions.Item>
            <Descriptions.Item label={t('gitAccess.admin.quota')}>
              {state.quotaBytes != null ? formatSize(state.quotaBytes) : t('gitAccess.admin.noQuota')}
            </Descriptions.Item>
          </Descriptions>
          {state.version && !state.versionTested && (
            <Alert type="warning" showIcon title={t('gitAccess.admin.versionUntested')} data-testid="git-server-version-untested" />
          )}
          {/* Late is said whatever the reason — the server away, the lane stuck, a backup running —
              because every one of them leaves access that should have been removed in place. */}
          <Typography.Text type={state.stale ? 'danger' : 'secondary'} data-testid="git-server-age" data-stale={String(state.stale)}>
            {age ? t('gitAccess.admin.stale', { age }) : t('gitAccess.admin.staleNever')}
          </Typography.Text>
          {state.lastSyncError && (
            <Alert
              type="warning"
              showIcon
              title={t('gitAccess.admin.lastError')}
              description={gitSyncErrorText(state.lastSyncError, t)}
              data-testid="git-server-last-error"
            />
          )}
        </Flex>
      </Card>

      <Card size="small" title={t('gitAccess.admin.found')} data-testid="git-server-found">
        <Flex vertical gap={12}>
          <Finding testId="git-server-unknown-accounts" title={t('gitAccess.admin.unknownAccounts')} names={state.unknownAccounts} />
          <Finding testId="git-server-unowned" title={t('gitAccess.admin.unowned')} names={state.unownedRepositories} />
          {state.tokensRemovedWithoutRow > 0 && (
            <Typography.Text data-testid="git-server-tokens-removed">
              {t('gitAccess.admin.tokensRemoved', { count: state.tokensRemovedWithoutRow })}
            </Typography.Text>
          )}
          {state.unknownAccounts.length === 0 && state.unownedRepositories.length === 0 && state.tokensRemovedWithoutRow === 0 && (
            <Typography.Text type="secondary">{t('gitAccess.admin.nothingFound')}</Typography.Text>
          )}
        </Flex>
      </Card>

      <Card size="small" title={t('gitAccess.admin.repositories')}>
        <Table<GitServerRepository>
          rowKey="name"
          size="small"
          pagination={false}
          scroll={{ x: 'max-content' }}
          dataSource={state.repositories}
          locale={{ emptyText: <Empty description={t('gitAccess.admin.noRepositories')} image={Empty.PRESENTED_IMAGE_SIMPLE} /> }}
          onRow={(repository) => ({ 'data-testid': 'git-server-repository', 'data-name': repository.name }) as HTMLAttributes<HTMLElement>}
          columns={[
            {
              title: t('gitAccess.admin.columns.name'),
              render: (_, repository) => <Typography.Text strong>{repository.name}</Typography.Text>,
            },
            {
              title: t('gitAccess.admin.columns.state'),
              render: (_, repository) => (
                <Flex gap={4} wrap>
                  <Tag color={STATE_COLOURS[repository.state]}>{t(STATE_KEYS[repository.state])}</Tag>
                  {repository.heldAt && (
                    <Tooltip title={t('gitAccess.admin.heldExplain')}>
                      <Tag color="error" data-testid="git-server-held">
                        {t('gitAccess.admin.held')}
                      </Tag>
                    </Tooltip>
                  )}
                </Flex>
              ),
            },
            {
              title: t('gitAccess.admin.columns.links'),
              render: (_, repository) => (
                <Flex vertical>
                  {repository.links.map((link) => (
                    <Typography.Text key={link.projectId}>
                      {link.name} <Typography.Text type="secondary">· {link.branch}</Typography.Text>
                    </Typography.Text>
                  ))}
                  {repository.hiddenLinks > 0 && (
                    <Typography.Text type="secondary">{t('gitAccess.admin.hidden', { count: repository.hiddenLinks })}</Typography.Text>
                  )}
                </Flex>
              ),
            },
            { title: t('gitAccess.admin.columns.collaborators'), dataIndex: 'collaborators' },
            {
              title: t('gitAccess.admin.columns.size'),
              render: (_, repository) => (
                <Flex gap={4} wrap>
                  {repository.sizeBytes != null ? formatSize(repository.sizeBytes) : '—'}
                  {repository.overFetchLimit && (
                    <Tag color="warning" data-testid="git-server-over-limit">
                      {t('gitAccess.admin.overFetchLimit')}
                    </Tag>
                  )}
                </Flex>
              ),
            },
            {
              title: t('gitAccess.admin.columns.caves'),
              render: (_, repository) => (
                <Flex vertical gap={4}>
                  {repository.caves.map((cave) => (
                    <Flex key={cave.caveId} gap={6} align="center" wrap data-testid="git-server-cave" data-linked={String(cave.linked)}>
                      <Typography.Text>{cave.name}</Typography.Text>
                      {!cave.exists ? (
                        <Tag>{t('gitAccess.admin.caveGone')}</Tag>
                      ) : (
                        !cave.linked && <Tag color="blue">{t('gitAccess.admin.keptForHistory')}</Tag>
                      )}
                      {/* While a link covers the cave the server refuses, so it is not offered. */}
                      {!cave.linked && (
                        <Button
                          size="small"
                          type="link"
                          danger
                          onClick={() => setConfirming({ kind: 'releaseCave', repository, cave })}
                          data-testid="git-server-release-cave"
                        >
                          {t('gitAccess.admin.releaseCaveAction', { cave: cave.name })}
                        </Button>
                      )}
                    </Flex>
                  ))}
                  {repository.hiddenCaves > 0 && (
                    <Typography.Text type="secondary">{t('gitAccess.admin.hidden', { count: repository.hiddenCaves })}</Typography.Text>
                  )}
                </Flex>
              ),
            },
            {
              title: <HiddenTitle>{t('a11y.actionsColumn')}</HiddenTitle>,
              render: (_, repository) => (
                <Flex gap={4} wrap>
                  {repository.heldAt && (
                    <Button size="small" onClick={() => setConfirming({ kind: 'resume', repository })} data-testid="git-server-resume">
                      {t('gitAccess.admin.resumeAction')}
                    </Button>
                  )}
                  {repositoryDeletable(repository) && (
                    <Button size="small" danger onClick={() => setConfirming({ kind: 'delete', repository })} data-testid="git-server-delete">
                      {t('gitAccess.admin.delete')}
                    </Button>
                  )}
                </Flex>
              ),
            },
          ]}
        />
      </Card>
      {confirming && <ConfirmByName confirming={confirming} onClose={() => setConfirming(null)} />}
    </>
  );
}

function Finding({ testId, title, names }: { testId: string; title: string; names: string[] }) {
  if (names.length === 0) return null;
  return (
    <Flex vertical gap={4} data-testid={testId}>
      <Typography.Text>{title}</Typography.Text>
      <Flex gap={4} wrap>
        {names.map((name) => (
          <Tag key={name}>{name}</Tag>
        ))}
      </Flex>
    </Flex>
  );
}

/** A dialog that does what it says only once the repository's name has been typed exactly. */
function ConfirmByName({ confirming, onClose }: { confirming: Confirming; onClose: () => void }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const remove = useDeleteGitHostedRepository();
  const release = useRemoveGitHostedRepositoryCave();
  const resume = useReleaseGitHostedRepository();
  const [typed, setTyped] = useState('');
  const { repository } = confirming;
  const busy = remove.isPending || release.isPending || resume.isPending;

  const go = async () => {
    try {
      if (confirming.kind === 'delete') {
        await remove.mutateAsync({ name: repository.name, confirm: typed });
        message.success(t('gitAccess.admin.deleted'));
      } else if (confirming.kind === 'resume') {
        await resume.mutateAsync({ name: repository.name, confirm: typed });
        message.success(t('gitAccess.admin.resumed'));
      } else {
        await release.mutateAsync({ name: repository.name, caveId: confirming.cave.caveId, confirm: typed });
        message.success(t('gitAccess.admin.caveReleased'));
      }
      onClose();
    } catch (error) {
      message.error(gitAccessProblemMessage(error, t));
    }
  };

  return (
    <Modal
      open
      title={
        confirming.kind === 'delete'
          ? t('gitAccess.admin.deleteTitle', { name: repository.name })
          : confirming.kind === 'resume'
            ? t('gitAccess.admin.resumeTitle', { name: repository.name })
            : t('gitAccess.admin.releaseCaveTitle', { name: repository.name, cave: confirming.cave.name })
      }
      onCancel={onClose}
      onOk={() => void go()}
      okText={
        confirming.kind === 'delete'
          ? t('gitAccess.admin.delete')
          : confirming.kind === 'resume'
            ? t('gitAccess.admin.resumeConfirm')
            : t('gitAccess.admin.releaseCaveConfirm')
      }
      okButtonProps={{ danger: true, disabled: typed !== repository.name }}
      confirmLoading={busy}
      destroyOnHidden
    >
      <Flex vertical gap={8}>
        <Typography.Paragraph style={{ margin: 0 }} data-testid="git-server-confirm-sentence">
          {confirming.kind === 'delete'
            ? t('gitAccess.admin.deleteRepository')
            : confirming.kind === 'resume'
              ? t('gitAccess.admin.resume')
              : t('gitAccess.admin.releaseCave', { cave: confirming.cave.name })}
        </Typography.Paragraph>
        <Input
          value={typed}
          onChange={(event) => setTyped(event.target.value)}
          placeholder={repository.name}
          aria-label={t('gitAccess.admin.typeName')}
          autoComplete="off"
          data-testid="git-server-confirm-name"
        />
      </Flex>
    </Modal>
  );
}
