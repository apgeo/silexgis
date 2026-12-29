// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import { Alert, App, Card, Flex, Input, Modal, Spin, Table, Tag, Typography } from 'antd';
import { DownloadOutlined } from '@ant-design/icons';
import { useTranslation } from 'react-i18next';
import { downloadFile } from '../../../api/download.ts';
import { pipelineLatestUrl, pipelineReleaseOutputUrl } from '../../../api/hooks.ts';
import {
  shareIsMarked,
  useOpenPipelineShare,
  usePipelineSharesAdmin,
  useRevokeAllPipelineShares,
  type PipelineShareAdminItem,
} from '../../../api/hooks/pipelineShares.ts';
import Button from '../../Button.tsx';
import { DOWNLOAD_BUTTON } from '../../../theme.ts';
import { pipelineRequestErrorText } from '../pipelineProblems.ts';
import ShareMarks, { HeldCavesMark, ProtectedCaveMark } from '../share/ShareMarks.tsx';

/**
 * Public sharing for a full administrator: whether this server shares at all — the operator's
 * switch, not something this page can change — the shares that wait to be opened, each with its
 * repository, its caves and its files to look at first, and every share that is neither withdrawn
 * nor ended, with one way to withdraw them all.
 *
 * Opening a share is the administrator saying they looked at the files: SilexGIS checks the caves the
 * repository is linked to, and cannot see what else a drawing shows. A repository the administrator
 * may not see is shown only as that, with its share's state and dates.
 *
 * An open share whose files were published again, or whose words changed, after the last look stays
 * open and is listed with the waiting ones, marked, until somebody looks again. Both acts send what the
 * page showed; when the share changed in between the server refuses and the list is loaded again.
 */
export default function PublicSharesAdmin() {
  const { t } = useTranslation();
  const { message, modal } = App.useApp();
  const shares = usePipelineSharesAdmin();
  const open = useOpenPipelineShare();
  const revokeAll = useRevokeAllPipelineShares();
  const [typing, setTyping] = useState<string | null>(null);

  if (shares.isPending) {
    return <Spin />;
  }
  if (shares.isError || !shares.data) {
    return <Alert type="error" showIcon title={t('admin.pipelines.shares.loadFailed')} />;
  }

  const { switchedOn, items } = shares.data;
  const marked = (i: PipelineShareAdminItem) => i.state === 'open' && i.share !== null && i.share !== undefined && shareIsMarked(i.share);
  const waiting = items.filter((i) => i.state === 'waitingForAdministrator' || marked(i));
  const word = t('admin.pipelines.shares.revokeAllWord');

  const download = async (item: PipelineShareAdminItem, targetId: string, outputId: string) => {
    try {
      // The file to look at is the one the share would serve: its own version's, for a share that keeps one.
      const version = item.share?.version;
      await downloadFile(
        version
          ? pipelineReleaseOutputUrl(item.projectId!, version.releaseNumber, outputId, targetId)
          : pipelineLatestUrl(item.projectId!, outputId, targetId),
      );
    } catch {
      message.error(t('admin.pipelines.shares.downloadFailed'));
    }
  };

  const confirmOpen = (item: PipelineShareAdminItem) => {
    const again = marked(item);
    const protection = item.share?.protection;
    const help = t(again ? 'admin.pipelines.shares.lookAgainHelp' : 'admin.pipelines.shares.openHelp');
    return modal.confirm({
      title: t(again ? 'admin.pipelines.shares.lookAgainTitle' : 'admin.pipelines.shares.openTitle'),
      content: (
        <Flex vertical gap={8}>
          {protection && (
            <Alert
              type="error"
              showIcon
              data-testid="public-share-open-protected"
              title={t('admin.pipelines.shares.openProtected', {
                caves: protection.caves.join(', '),
                name: protection.confirmedBy?.name ?? t('admin.pipelines.shares.openProtectedNobody'),
                interpolation: { escapeValue: false },
              })}
            />
          )}
          {item.share && <HeldCavesMark share={item.share} />}
          <span>{help}</span>
        </Flex>
      ),
      okText: t(again ? 'admin.pipelines.shares.lookAgainConfirm' : 'admin.pipelines.shares.openConfirm'),
      onOk: async () => {
        try {
          await open.mutateAsync(item.share!);
          message.success(t(again ? 'admin.pipelines.shares.lookedAgain' : 'admin.pipelines.shares.opened'));
        } catch (error) {
          message.error(pipelineRequestErrorText(error, t));
        }
      },
    });
  };

  const submitRevokeAll = async () => {
    try {
      const answer = await revokeAll.mutateAsync();
      message.success(t('admin.pipelines.shares.revoked', { count: answer.revoked }));
      setTyping(null);
    } catch (error) {
      message.error(pipelineRequestErrorText(error, t));
    }
  };

  const repository = (item: PipelineShareAdminItem) =>
    item.projectName ?? <Typography.Text type="secondary">{t('admin.pipelines.shares.hiddenProject')}</Typography.Text>;

  return (
    <Flex vertical gap={16} data-testid="public-shares-admin">
      <Alert
        type={switchedOn ? 'info' : 'warning'}
        showIcon
        data-testid="public-shares-switch"
        title={t('admin.pipelines.shares.switch', {
          state: t(switchedOn ? 'admin.pipelines.shares.switchOn' : 'admin.pipelines.shares.switchOff'),
        })}
        description={t('admin.pipelines.shares.switchHint')}
      />
      <Card size="small" title={t('admin.pipelines.shares.waitingTitle')}>
        <Flex vertical gap={12}>
          {waiting.length === 0 && <Typography.Text type="secondary">{t('admin.pipelines.shares.noneWaiting')}</Typography.Text>}
          {waiting.map((item) => (
            <Flex key={item.shareId} justify="space-between" align="start" gap={12} wrap data-testid={`public-share-waiting-${item.shareId}`}>
              <Flex vertical gap={4}>
                <Typography.Text strong>{item.share?.title ?? repository(item)}</Typography.Text>
                {item.share && <ShareMarks share={item.share} />}
                {item.share && <HeldCavesMark share={item.share} />}
                {item.share && <ProtectedCaveMark share={item.share} />}
                {item.share?.version && (
                  <Typography.Text type="secondary">
                    {t('pipelines.share.versionKept', { n: item.share.version.releaseNumber })}
                  </Typography.Text>
                )}
                <Typography.Text type="secondary">
                  {repository(item)}
                  {item.share && item.share.confirmedCaves.length > 0 ? ` · ${item.share.confirmedCaves.join(', ')}` : ''}
                </Typography.Text>
                {item.share?.items.map((file) => (
                  <Flex key={file.slug} gap={8} align="center">
                    <Typography.Text>{file.label ?? file.fileName ?? `${file.targetId} / ${file.outputId}`}</Typography.Text>
                    {file.state === 'resolves' && (
                      <Button
                        size="small"
                        icon={<DownloadOutlined />}
                        {...DOWNLOAD_BUTTON}
                        onClick={() => void download(item, file.targetId, file.outputId)}
                        data-testid={`public-share-download-${item.shareId}-${file.slug}`}
                      >
                        {t('admin.pipelines.shares.download')}
                      </Button>
                    )}
                  </Flex>
                ))}
              </Flex>
              {item.share && (
                <Button type="primary" onClick={() => confirmOpen(item)} data-testid={`public-share-open-${item.shareId}`}>
                  {t(marked(item) ? 'admin.pipelines.shares.lookAgain' : 'admin.pipelines.shares.open')}
                </Button>
              )}
            </Flex>
          ))}
        </Flex>
      </Card>
      <Card
        size="small"
        title={t('admin.pipelines.shares.liveTitle')}
        extra={
          <Button danger disabled={items.length === 0} onClick={() => setTyping('')} data-testid="public-shares-revoke-all">
            {t('admin.pipelines.shares.revokeAll')}
          </Button>
        }
      >
        <Table<PipelineShareAdminItem>
          size="small"
          rowKey="shareId"
          pagination={false}
          dataSource={items}
          locale={{ emptyText: t('admin.pipelines.shares.none') }}
          columns={[
            { title: t('admin.pipelines.shares.repository'), key: 'repository', render: (_, item) => repository(item) },
            { title: t('pipelines.share.columnTitle'), key: 'title', render: (_, item) => item.share?.title ?? '' },
            {
              title: t('admin.pipelines.shares.state'),
              key: 'state',
              render: (_, item) => (
                <Flex vertical gap={2}>
                  <Tag data-testid={`public-share-state-${item.shareId}`}>{t(`pipelines.share.state.${item.state}`)}</Tag>
                  {item.protectedCave && (
                    <Tag color="red" data-testid={`public-share-protected-${item.shareId}`}>
                      {t('pipelines.share.protected.mark')}
                    </Tag>
                  )}
                  {item.share && <HeldCavesMark share={item.share} />}
                  {item.share && item.state === 'open' && <ShareMarks share={item.share} />}
                </Flex>
              ),
            },
            { title: t('admin.pipelines.shares.created'), key: 'created', render: (_, item) => new Date(item.createdAt).toLocaleDateString() },
            {
              title: t('admin.pipelines.shares.ends'),
              key: 'ends',
              render: (_, item) => (item.expiresAt ? new Date(item.expiresAt).toLocaleDateString() : t('pipelines.share.never')),
            },
          ]}
        />
      </Card>
      <Modal
        open={typing !== null}
        title={t('admin.pipelines.shares.revokeAllTitle')}
        okText={t('admin.pipelines.shares.revokeAllConfirm')}
        okButtonProps={{ danger: true, disabled: typing !== word, 'data-testid': 'public-shares-revoke-all-confirm' } as never}
        confirmLoading={revokeAll.isPending}
        onOk={() => void submitRevokeAll()}
        onCancel={() => setTyping(null)}
        destroyOnHidden
      >
        <Flex vertical gap={8}>
          <Typography.Paragraph style={{ margin: 0 }}>{t('admin.pipelines.shares.revokeAllHelp', { word })}</Typography.Paragraph>
          <Input value={typing ?? ''} onChange={(e) => setTyping(e.target.value)} data-testid="public-shares-revoke-all-word" />
        </Flex>
      </Modal>
    </Flex>
  );
}
