// SPDX-License-Identifier: AGPL-3.0-or-later
import { useEffect, useRef } from 'react';
import { Alert, App, Flex, Spin, Table, Tag, Typography } from 'antd';
import { DownloadOutlined, ExclamationCircleOutlined } from '@ant-design/icons';
import { Link } from 'react-router-dom';
import { useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { downloadFile } from '../../api/download.ts';
import {
  pipelineLatestUrl,
  queryKeys,
  usePipelinePublication,
  usePipelineSlots,
  type PipelineProject,
  type PipelineSlot,
  type PipelineTarget,
} from '../../api/hooks.ts';
import Button from '../Button.tsx';
import { publishCodeText } from './pipelineProblems.ts';
import { targetBindingColumns } from './pipelineTargetColumns.tsx';
import { entityPath, liveLines, roleText } from './publishing.ts';

/** What the card's publishing lines can open. */
export interface PublishingActions {
  /** The publish dialog, for a release, as a rollback when it must be one. */
  onPublish: (project: PipelineProject, release: number, rollback: boolean) => void;
  /** The automatic publishing dialog. */
  onMode: (project: PipelineProject) => void;
  /** The access dialog, where Publish is given. */
  onGrant: (project: PipelineProject) => void;
  /** The releases drawer. */
  onReleases: (project: PipelineProject) => void;
}

/**
 * Under a repository on the cave's card: what is published — one line, or one per target when the
 * targets do not show the same release — a newer release waiting, a publication queued or under
 * way, a model that could not be read, how publishing runs and whether it is paused; with
 * **Publish…** for whoever may, and for whoever may not, who to ask.
 */
export function RepositoryPublishing({ caveId, project, actions }: { caveId: string; project: PipelineProject; actions: PublishingActions }) {
  const { t, i18n } = useTranslation();
  const queryClient = useQueryClient();
  // The publication that made what is Live: who published it, and whether its model could be read.
  const { data: livePublication } = usePipelinePublication(project.id, project.live?.publicationNumber);
  const unreadable = livePublication?.actions?.some((action) => action.readingFailed === true) ?? false;
  const publishing = project.publishing;
  const newest = project.newestRelease;
  const applying = project.applying;

  // A publication that ends has written the cave: its surveys, its things and the releases' tags
  // are read again.
  const wasApplying = useRef(applying != null);
  useEffect(() => {
    if (wasApplying.current && applying == null) {
      void queryClient.invalidateQueries({ queryKey: queryKeys.caveSurveys(caveId) });
      void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineSlots(project.id) });
      void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineReleases(project.id) });
      void queryClient.invalidateQueries({ queryKey: queryKeys.pipelinePublications(project.id) });
    }
    wasApplying.current = applying != null;
  }, [applying, caveId, project.id, queryClient]);

  const publishButton = (release: number) =>
    project.can.publish && (
      <Button size="small" type="primary" onClick={() => actions.onPublish(project, release, false)} data-testid={`pipeline-publish-${project.id}`}>
        {t('pipelines.publish.action')}
      </Button>
    );

  return (
    <Flex vertical gap={4} data-testid={`pipeline-publishing-${project.id}`}>
      <Flex vertical gap={0} data-testid={`pipeline-live-${project.id}`}>
        {liveLines(project, t, i18n.language, livePublication?.publishedBy?.name).map((line) => (
          <Typography.Text key={line}>{line}</Typography.Text>
        ))}
      </Flex>
      {applying ? (
        <Flex gap={6} align="center" data-testid={`pipeline-applying-${project.id}`}>
          {applying.queued ? (
            <Typography.Text type="secondary">{t('pipelines.publish.queued', { number: applying.releaseNumber })}</Typography.Text>
          ) : (
            <>
              <Spin size="small" />
              <Typography.Text>{t('pipelines.publish.applying', { number: applying.releaseNumber })}</Typography.Text>
            </>
          )}
        </Flex>
      ) : (
        newest?.waiting && (
          <Flex gap={6} align="center" wrap>
            <Tag color="gold" data-testid={`pipeline-waiting-${project.id}`}>
              {t('pipelines.publish.waiting', { number: newest.number })}
            </Tag>
            {publishButton(newest.number)}
            {!project.can.publish && (
              <Typography.Text type="secondary" data-testid={`pipeline-ask-publish-${project.id}`}>
                {t('pipelines.publish.askSomebody')}
              </Typography.Text>
            )}
            {!project.can.publish && project.can.manage && (
              <Button size="small" type="link" onClick={() => actions.onGrant(project)} data-testid={`pipeline-give-publish-${project.id}`}>
                {t('pipelines.publish.givePublish')}
              </Button>
            )}
          </Flex>
        )
      )}
      {unreadable && (
        <Flex gap={6} align="center" wrap data-testid={`pipeline-model-unreadable-${project.id}`}>
          <Typography.Text type="danger">
            <ExclamationCircleOutlined aria-hidden /> {t('pipelines.publish.modelUnreadable')}
          </Typography.Text>
          {project.can.publish && (
            <Button
              size="small"
              danger
              onClick={() =>
                livePublication?.previousReleaseNumber != null
                  ? actions.onPublish(project, livePublication.previousReleaseNumber, true)
                  : actions.onReleases(project)
              }
              data-testid={`pipeline-rollback-${project.id}`}
            >
              {t('pipelines.publish.rollbackAction')}
            </Button>
          )}
        </Flex>
      )}
      {(project.slotsNeedProtecting ?? 0) > 0 && (
        <Alert
          type="warning"
          showIcon
          title={t('pipelines.publish.needsProtecting')}
          action={newest && publishButton(newest.number)}
          data-testid={`pipeline-needs-protecting-${project.id}`}
        />
      )}
      <Flex gap={6} align="center" wrap>
        <Typography.Text type="secondary" data-testid={`pipeline-mode-${project.id}`}>
          {t(`pipelines.mode.line.${publishing.mode}`, { name: publishing.by?.name ?? '—' })}
        </Typography.Text>
        {(project.can.setAutoPublish || (project.can.edit && publishing.mode !== 'manual')) && (
          <Button size="small" type="link" onClick={() => actions.onMode(project)} data-testid={`pipeline-mode-change-${project.id}`}>
            {t('pipelines.mode.change')}
          </Button>
        )}
        <Button size="small" type="link" onClick={() => actions.onReleases(project)} data-testid={`pipeline-releases-${project.id}`}>
          {t('pipelines.releases.open')}
        </Button>
      </Flex>
      {publishing.pausedCode && (
        <Alert
          type="warning"
          showIcon
          title={t('pipelines.mode.paused', { reason: publishCodeText(publishing.pausedCode, t) })}
          action={newest && publishButton(newest.number)}
          data-testid={`pipeline-publish-paused-${project.id}`}
        />
      )}
    </Flex>
  );
}

/**
 * What a repository's publications write into its caves, one row per thing: the output, what it is
 * with a way to it, the release it holds, and the two warnings — changed by hand since, or a
 * protected cave's document still shared as before. Of a protected cave the document is offered as
 * a download of what was published rather than as a link most readers of the card cannot open.
 */
export function RepositorySlots({ project, caveProtected }: { project: PipelineProject; caveProtected: boolean }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const { data: slots } = usePipelineSlots(project.id);
  if (!slots || slots.length === 0) {
    return null;
  }
  const save = async (slot: PipelineSlot) => {
    try {
      await downloadFile(pipelineLatestUrl(project.id, slot.outputId, slot.targetId));
    } catch {
      message.error(t('pipelines.slots.downloadFailed'));
    }
  };
  return (
    <Flex vertical gap={4} data-testid={`pipeline-slots-${project.id}`}>
      <Typography.Text strong>{t('pipelines.slots.title')}</Typography.Text>
      <Table<PipelineSlot>
        size="small"
        pagination={false}
        rowKey={(slot) => `${slot.targetId}/${slot.outputId}/${slot.role}`}
        dataSource={slots}
        scroll={{ x: 'max-content' }}
        columns={[
          {
            title: t('pipelines.slots.output'),
            render: (_, slot) => (
              <Typography.Text code>{(project.targets ?? []).length > 1 ? `${slot.targetId}/${slot.outputId}` : slot.outputId}</Typography.Text>
            ),
          },
          {
            title: t('pipelines.slots.what'),
            render: (_, slot) => {
              const path = entityPath(slot.role, slot.entityId, slot.caveId);
              const download = slot.role === 'document' && caveProtected;
              return (
                <Flex gap={6} align="center" wrap>
                  {roleText(slot.role, t)}
                  {slot.entityThere && download && (
                    <Button size="small" icon={<DownloadOutlined />} onClick={() => void save(slot)} data-testid={`pipeline-slot-download-${slot.outputId}`}>
                      {t('pipelines.slots.download')}
                    </Button>
                  )}
                  {slot.entityThere && !download && path && <Link to={path}>{t('pipelines.slots.open')}</Link>}
                </Flex>
              );
            },
          },
          { title: t('pipelines.slots.release'), render: (_, slot) => slot.lastReleaseNumber ?? '—' },
          {
            title: '',
            render: (_, slot) => (
              <Flex vertical gap={2} data-testid={`pipeline-slot-${slot.targetId}-${slot.outputId}`}>
                {!slot.entityThere && <Typography.Text type="secondary">{t('pipelines.slots.gone')}</Typography.Text>}
                {slot.retired && <Typography.Text type="secondary">{t('pipelines.slots.retired')}</Typography.Text>}
                {slot.changedByHand && (
                  <Tag color="warning" data-testid={`pipeline-slot-hand-${slot.outputId}`}>
                    {t('pipelines.publish.changedByHandRow')}
                  </Tag>
                )}
                {slot.needsProtecting && (
                  <Typography.Text type="warning" data-testid={`pipeline-slot-protect-${slot.outputId}`}>
                    {t('pipelines.publish.needsProtecting')}
                  </Typography.Text>
                )}
              </Flex>
            ),
          },
        ]}
      />
    </Flex>
  );
}

/**
 * A repository's targets with what is Live for each and the cave each feeds, with binding one to
 * another cave and unbinding it back — shown when its definition builds more than one target, or
 * when one of them is bound, so that a binding can always be undone from here.
 */
export function RepositoryTargets({ project }: { project: PipelineProject }) {
  const { t } = useTranslation();
  const targets = project.targets ?? [];
  if (targets.length < 2 && !targets.some((target) => target.bound)) {
    return null;
  }
  return (
    <Flex vertical gap={4} data-testid={`pipeline-targets-${project.id}`}>
      <Typography.Text strong>{t('pipelines.targetsTitle')}</Typography.Text>
      <Table<PipelineTarget>
        size="small"
        pagination={false}
        rowKey="targetId"
        dataSource={targets}
        columns={[
          { title: t('pipelines.releases.target'), render: (_, target) => <Typography.Text code>{target.targetId}</Typography.Text> },
          {
            title: t('pipelines.targetsLive'),
            render: (_, target) =>
              target.liveReleaseNumber != null
                ? t('pipelines.releases.ofRun', { number: target.liveReleaseNumber })
                : t('pipelines.publish.nothingYet'),
          },
          ...targetBindingColumns(t, project),
        ]}
      />
    </Flex>
  );
}
