// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import { App, Drawer, Empty, Flex, Modal, Popover, Table, Tabs, Tag, Typography } from 'antd';
import { DownloadOutlined } from '@ant-design/icons';
import { useTranslation } from 'react-i18next';
import { downloadFile } from '../../api/download.ts';
import {
  pipelineReleaseOutputUrl,
  usePipelinePublication,
  usePipelinePublications,
  usePipelineRelease,
  usePipelineReleases,
  type PipelineProject,
  type PipelinePublication,
  type PipelineRelease,
} from '../../api/hooks.ts';
import { usePipelineScans } from '../../api/hooks/pipelineScans.ts';
import Button from '../Button.tsx';
import { formatSize } from '../attachments/fileFormat.ts';
import BuildChecks from './BuildChecks.tsx';
import { checksSummary } from './checkWords.ts';
import { publishCodeText } from './pipelineProblems.ts';
import { actionNotes, recordValue, roleText } from './publishing.ts';
import ReleaseCompareModal from './ReleaseCompareModal.tsx';
import ReleaseScansModal from './scans/ReleaseScansModal.tsx';
import { StageLines, StagesButton, StageTags } from './ReleaseStages.tsx';

interface ReleasesDrawerProps {
  project: PipelineProject;
  /** Opens the publish dialog for a release, as a rollback when it is older than what is Live. */
  onPublish?: (release: number, rollback: boolean) => void;
  onClose: () => void;
}

/**
 * A repository's releases, newest first — number, commit, date, figures, which targets each is Live
 * for, and whether its files are still there — with each one's files, publishing or rolling back to
 * it for whoever may publish, and comparing it with another; and, in a second tab, the publications:
 * who published which release, when, by hand or automatically, and what each did.
 */
export default function ReleasesDrawer({ project, onPublish, onClose }: ReleasesDrawerProps) {
  const { t, i18n } = useTranslation();
  const { data: page, isError } = usePipelineReleases(project.id);
  const { data: scans } = usePipelineScans(project.id);
  const [filesOf, setFilesOf] = useState<number | null>(null);
  const [scansOf, setScansOf] = useState<number | null>(null);
  const [comparing, setComparing] = useState<PipelineRelease | null>(null);
  const releases = page?.items ?? [];
  const liveNumbers = (project.targets ?? []).map((target) => target.liveReleaseNumber).filter((n): n is number => n != null);
  // A release older than what is Live is published as a rollback; with no target listed, the
  // link's own Live line says what is.
  const newestLive = liveNumbers.length > 0 ? Math.max(...liveNumbers) : (project.live?.releaseNumber ?? null);
  // A release of sources alone has no target to be Live for: it is Live when the link's own Live
  // line names it, which it does only while no target holds anything newer.
  const sourcesLive = (release: PipelineRelease) => release.archiveOnly && project.live?.releaseNumber === release.number;

  const staged = releases.some((release) => (release.stages ?? []).length > 0);

  return (
    <Drawer open onClose={onClose} title={t('pipelines.releases.title')} size="large" destroyOnHidden data-testid="releases-drawer">
      <Tabs
        items={[
          {
            key: 'releases',
            label: t('pipelines.releases.title'),
            children: isError ? (
              <Typography.Text type="danger">{t('pipelines.releases.loadFailed')}</Typography.Text>
            ) : (
              <>
                <StageLines projectId={project.id} enabled={staged} />
                <Table<PipelineRelease>
                  size="small"
                  rowKey="number"
                  loading={!page}
                  pagination={false}
                  dataSource={releases}
                  scroll={{ x: 'max-content' }}
                  locale={{ emptyText: t('pipelines.releases.empty') }}
                  data-testid="releases-table"
                  columns={[
                    {
                      title: t('pipelines.releases.number'),
                      render: (_, release) => (
                        <Flex vertical gap={2} data-testid={`release-row-${release.number}`}>
                          <Typography.Text strong>{release.number}</Typography.Text>
                          <Flex gap={4} wrap>
                            {release.liveFor.length > 0 && (
                              <Tag color="green" data-testid={`release-live-${release.number}`}>
                                {(project.targets ?? []).length > 1
                                  ? t('pipelines.releases.liveFor', { targets: release.liveFor.join(', ') })
                                  : t('pipelines.releases.live')}
                              </Tag>
                            )}
                            {sourcesLive(release) && (
                              <Tag color="green" data-testid={`release-live-${release.number}`}>
                                {t('pipelines.releases.live')}
                              </Tag>
                            )}
                            {release.isNewest && <Tag color="blue">{t('pipelines.releases.newest')}</Tag>}
                            {!release.filesAvailable && <Tag color="warning">{t('pipelines.releases.filesGone')}</Tag>}
                            {release.archiveOnly && <Tag>{t('pipelines.releases.archiveOnly')}</Tag>}
                            <StageTags release={release} />
                            <ReleaseChecksTag release={release} />
                          </Flex>
                        </Flex>
                      ),
                    },
                    {
                      title: t('pipelines.releases.commit'),
                      render: (_, release) => <Typography.Text code>{release.commitSha.slice(0, 12)}</Typography.Text>,
                    },
                    {
                      title: t('pipelines.releases.date'),
                      render: (_, release) => new Date(release.createdAt).toLocaleString(i18n.language),
                    },
                    {
                      title: t('pipelines.releases.figures'),
                      render: (_, release) => (
                        <Flex vertical gap={0}>
                          {release.targets.map((figures) => (
                            <Typography.Text key={figures.targetId} type="secondary">
                              {t('pipelines.releases.figure', {
                                target: figures.targetId,
                                length: recordValue(figures.lengthM, t, i18n.language),
                                depth: recordValue(figures.depthM, t, i18n.language),
                              })}
                            </Typography.Text>
                          ))}
                          {release.missing.length > 0 && (
                            <Typography.Text type="warning">
                              {t('pipelines.releases.missing', {
                                outputs: release.missing.map((m) => `${m.targetId}/${m.outputId}`).join(', '),
                              })}
                            </Typography.Text>
                          )}
                        </Flex>
                      ),
                    },
                    {
                      title: '',
                      render: (_, release) => {
                        const older = newestLive != null && release.number < newestLive;
                        return (
                          <Flex gap={4} wrap>
                            <Button size="small" disabled={!release.filesAvailable} onClick={() => setFilesOf(release.number)} data-testid={`release-files-${release.number}`}>
                              {t('pipelines.releases.files')}
                            </Button>
                            {project.can.publish && onPublish && release.liveFor.length === 0 && !sourcesLive(release) && release.filesAvailable && (
                              <Button
                                size="small"
                                danger={older}
                                onClick={() => onPublish(release.number, older)}
                                data-testid={`release-publish-${release.number}`}
                              >
                                {older ? t('pipelines.releases.rollback') : t('pipelines.publish.action')}
                              </Button>
                            )}
                            <StagesButton projectId={project.id} release={release} />
                            {!release.archiveOnly && (scans?.named.length ?? 0) > 0 && (
                              <Button size="small" onClick={() => setScansOf(release.number)} data-testid={`release-scans-${release.number}`}>
                                {t('pipelines.scans.open')}
                              </Button>
                            )}
                            {releases.length > 1 && (
                              <Button size="small" onClick={() => setComparing(release)} data-testid={`release-compare-${release.number}`}>
                                {t('pipelines.releases.compare')}
                              </Button>
                            )}
                          </Flex>
                        );
                      },
                    },
                  ]}
                />
              </>
            ),
          },
          {
            key: 'publications',
            label: <span data-testid="releases-publications-tab">{t('pipelines.releases.publications')}</span>,
            children: <PublicationList projectId={project.id} />,
          },
        ]}
      />
      {filesOf != null && <ReleaseFiles projectId={project.id} number={filesOf} onClose={() => setFilesOf(null)} />}
      {scansOf != null && <ReleaseScansModal projectId={project.id} number={scansOf} onClose={() => setScansOf(null)} />}
      {comparing && (
        <ReleaseCompareModal projectId={project.id} release={comparing} releases={releases} onClose={() => setComparing(null)} />
      )}
    </Drawer>
  );
}

/** The mark of a release whose checks found something, opening to what they found. */
function ReleaseChecksTag({ release }: { release: PipelineRelease }) {
  const { t } = useTranslation();
  const checks = release.checks ?? [];
  const summary = checksSummary(checks);
  if (summary === 'none' || summary === 'passed') {
    return null;
  }
  const label = t(summary === 'held' ? 'pipelines.checks.releaseHeld' : 'pipelines.checks.releaseWarned');
  return (
    <Popover trigger="click" content={<BuildChecks checks={checks} several={release.targets.length > 1} />}>
      <Button size="small" danger={summary === 'held'} data-testid={`release-checks-${release.number}`}>
        {label}
      </Button>
    </Popover>
  );
}

/** A release's files, each a download fetched with the account's token. */
function ReleaseFiles({ projectId, number, onClose }: { projectId: string; number: number; onClose: () => void }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const { data: release } = usePipelineRelease(projectId, number);
  const outputs = release?.outputs ?? [];
  return (
    <Modal open title={t('pipelines.releases.filesTitle', { number })} footer={null} onCancel={onClose} destroyOnHidden data-testid="release-files">
      {release && outputs.length === 0 ? (
        <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} />
      ) : (
        <Flex vertical gap={6}>
          {outputs.map((output) => (
            <Button
              key={`${output.targetId}/${output.outputId}`}
              size="small"
              icon={<DownloadOutlined />}
              style={{ alignSelf: 'flex-start' }}
              onClick={() =>
                void downloadFile(pipelineReleaseOutputUrl(projectId, number, output.outputId, output.targetId)).catch(() =>
                  message.error(t('pipelines.slots.downloadFailed')),
                )
              }
              data-testid={`release-file-${output.targetId}-${output.outputId}`}
            >
              {output.targetId}/{output.outputId} · {output.fileName}{' '}
              <Typography.Text type="secondary">{formatSize(output.sizeBytes)}</Typography.Text>
            </Button>
          ))}
        </Flex>
      )}
    </Modal>
  );
}

/** A repository's publications, newest first; each opens to what it did. */
function PublicationList({ projectId }: { projectId: string }) {
  const { t, i18n } = useTranslation();
  const { data: page } = usePipelinePublications(projectId);
  return (
    <Table<PipelinePublication>
      size="small"
      rowKey="number"
      loading={!page}
      pagination={false}
      dataSource={page?.items ?? []}
      scroll={{ x: 'max-content' }}
      locale={{ emptyText: t('pipelines.releases.publicationsEmpty') }}
      data-testid="publications-table"
      expandable={{
        expandedRowRender: (publication) => <PublicationResult projectId={projectId} number={publication.number} />,
      }}
      columns={[
        { title: t('pipelines.releases.publicationNumber'), dataIndex: 'number' },
        {
          title: t('pipelines.releases.publicationRelease'),
          render: (_, publication) => (
            <Flex gap={4} wrap>
              {publication.releaseNumber}
              {publication.kind === 'rollback' && <Tag color="red">{t('pipelines.releases.kinds.rollback')}</Tag>}
            </Flex>
          ),
        },
        { title: t('pipelines.releases.publishedBy'), render: (_, publication) => publication.publishedBy?.name ?? '—' },
        {
          title: t('pipelines.releases.publishedAt'),
          render: (_, publication) =>
            publication.finishedAt || publication.startedAt
              ? new Date((publication.finishedAt ?? publication.startedAt)!).toLocaleString(i18n.language)
              : '—',
        },
        { title: t('pipelines.releases.how'), render: (_, publication) => t(`pipelines.releases.howValues.${publication.mode}`, { defaultValue: publication.mode }) },
        {
          title: '',
          render: (_, publication) => (
            <Flex vertical gap={0}>
              <Tag color={publication.status === 'failed' ? 'error' : publication.status === 'applied' ? 'success' : 'processing'}>
                {t(`pipelines.releases.statusValues.${publication.status}`, { defaultValue: publication.status })}
              </Tag>
              {publication.errorCode && <Typography.Text type="danger">{publishCodeText(publication.errorCode, t)}</Typography.Text>}
              {publication.tag && <PublicationTag tag={publication.tag} />}
            </Flex>
          ),
        },
      ]}
    />
  );
}

/**
 * The tag a publication leaves in the repository on this installation's git server: its name once it
 * is there, and until then that it is being written, or why it is not. The publication stands
 * whatever becomes of it, so nothing here is worded as a failure of the publication.
 */
function PublicationTag({ tag }: { tag: NonNullable<PipelinePublication['tag']> }) {
  const { t } = useTranslation();
  return (
    <Typography.Text type={tag.errorCode ? 'warning' : 'secondary'} data-testid="publication-tag">
      {tag.writtenAt
        ? t('pipelines.releases.tagWritten', { name: tag.name })
        : tag.errorCode
          ? publishCodeText(tag.errorCode, t)
          : t('pipelines.releases.tagWriting')}
    </Typography.Text>
  );
}

/** What one publication did, output by output. */
function PublicationResult({ projectId, number }: { projectId: string; number: number }) {
  const { t } = useTranslation();
  const { data: publication } = usePipelinePublication(projectId, number);
  if (!publication) {
    return null;
  }
  return (
    <Flex vertical gap={2} data-testid={`publication-result-${number}`}>
      {(publication.actions ?? []).map((action) => (
        <Flex key={`${action.targetId}/${action.outputId}`} vertical gap={0}>
          <Typography.Text>
            {action.targetId}/{action.outputId} · {roleText(action.role, t)} ·{' '}
            {t(`pipelines.publish.outcome.${action.outcome}`, { defaultValue: action.outcome })}
          </Typography.Text>
          {actionNotes(action, t).map((line) => (
            <Typography.Text key={line} type="secondary" style={{ marginInlineStart: 16 }}>
              {line}
            </Typography.Text>
          ))}
        </Flex>
      ))}
    </Flex>
  );
}
