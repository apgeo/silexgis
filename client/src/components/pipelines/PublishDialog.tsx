// SPDX-License-Identifier: AGPL-3.0-or-later
import { useMemo, useState } from 'react';
import { Alert, App, Checkbox, Empty, Flex, Modal, Spin, Table, Tag, Typography } from 'antd';
import { Link } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import {
  usePipelinePublication,
  usePublishPipelineRelease,
  usePublishPreview,
  type PipelineProject,
  type PipelinePublication,
  type PublishAction,
  type PublishPreview,
} from '../../api/hooks.ts';
import { useReleaseScans } from '../../api/hooks/pipelineScans.ts';
import { checkNotes } from './BuildChecks.tsx';
import { pipelineRequestErrorText, publishCodeText } from './pipelineProblems.ts';
import PublishNotes from './PublishNotes.tsx';
import { scanNotes } from './scans/scanWords.ts';
import {
  actionNotes,
  actionsByTarget,
  distinctPowers,
  entityPath,
  powerTexts,
  recordChangeText,
  replacesModel,
  roleText,
} from './publishing.ts';

const OUTCOME_COLOURS: Record<string, string> = {
  create: 'green',
  update: 'blue',
  unchanged: 'default',
  withheld: 'warning',
  download: 'default',
};

interface PublishDialogProps {
  caveId: string;
  project: PipelineProject;
  /** The release to publish: the newest by default, or one chosen in the releases drawer. */
  release: number;
  /** Publish it as the rollback it has to be, because it is older than what is Live. */
  rollback?: boolean;
  onClose: () => void;
}

/**
 * Publishing one release of a linked repository into its caves.
 *
 * It opens on the server's preview — what each output would become, per target when there are
 * several, and every output that would be withheld with its reason — and asks for each power the
 * release needs, unticked every time it opens, before **Publish** can be pressed. Then it follows the
 * publication: queued, applying, and what it did. The preview is advice: the publication plans again
 * when its files are in place, and may withhold an output that changed meanwhile; the result says so.
 */
export default function PublishDialog({ caveId, project, release, rollback = false, onClose }: PublishDialogProps) {
  const { t, i18n } = useTranslation();
  const { message } = App.useApp();
  // Null publishes every target of the release; a list, only those.
  const [targets, setTargets] = useState<string[] | null>(null);
  const [agreed, setAgreed] = useState<ReadonlySet<string>>(new Set());
  const [publicationNumber, setPublicationNumber] = useState<number | null>(null);
  const preview = usePublishPreview(project.id, release, { targets, rollback });
  const { data: scans } = useReleaseScans(project.id, release);
  const publish = usePublishPipelineRelease(caveId, project.id);
  const { data: publication } = usePipelinePublication(project.id, publicationNumber);

  // The release's targets as the first answer listed them: choosing fewer asks again, and the
  // checkboxes stay where they are meanwhile.
  const [allTargets, setAllTargets] = useState<PublishPreview['live'] | null>(null);
  if (preview.data && allTargets === null) {
    setAllTargets(preview.data.live);
  }

  // A share that keeps one version is not changed by publishing.
  const following = (project.shares?.live ?? 0) - (project.shares?.fixed ?? 0);
  const powers = useMemo(() => distinctPowers(preview.data?.powersAsked ?? []), [preview.data]);
  const chosen = targets ?? allTargets?.map((l) => l.targetId) ?? [];
  // A release of sources alone — all an installation without a compiler records — has no target
  // to choose: it is published whole, as a version of the link's cave.
  const someChosen = chosen.length > 0 || allTargets?.length === 0;
  const ready =
    !!preview.data && !preview.data.refusal && someChosen && powers.every((p) => agreed.has(p.name)) && !publish.isPending;

  const submit = async () => {
    try {
      const answer = await publish.mutateAsync({ release, targets, rollback, acknowledge: [...agreed] });
      setPublicationNumber(answer.number);
    } catch (error) {
      message.error(pipelineRequestErrorText(error, t));
    }
  };

  const title = rollback ? (
    <Typography.Text type="danger" data-testid="publish-dialog-title">
      {t('pipelines.publish.rollbackTitle', { number: release })}
    </Typography.Text>
  ) : (
    <span data-testid="publish-dialog-title">{t('pipelines.publish.title', { number: release })}</span>
  );

  if (publicationNumber !== null) {
    return (
      <Modal
        open
        title={title}
        onCancel={onClose}
        okText={t('pipelines.publish.close')}
        onOk={onClose}
        cancelButtonProps={{ style: { display: 'none' } }}
        width={760}
        destroyOnHidden
        data-testid="publish-dialog"
      >
        <PublicationProgress publication={publication} release={release} caveId={caveId} />
      </Modal>
    );
  }

  return (
    <Modal
      open
      title={title}
      okText={t('pipelines.publish.confirm')}
      okButtonProps={{ disabled: !ready, danger: rollback, 'data-testid': 'publish-confirm' } as never}
      confirmLoading={publish.isPending}
      onOk={() => void submit()}
      onCancel={onClose}
      width={760}
      destroyOnHidden
      data-testid="publish-dialog"
    >
      <Flex vertical gap={12}>
        {rollback && <Alert type="error" showIcon title={t('pipelines.publish.rollbackStopsAuto')} data-testid="publish-rollback-warning" />}
        {following > 0 && (
          <Alert
            type="warning"
            showIcon
            title={t('pipelines.share.publishLine', { count: following })}
            data-testid="publish-shares-line"
          />
        )}
        {allTargets && allTargets.length > 1 && (
          <Flex vertical gap={4} data-testid="publish-targets">
            <Typography.Text strong>{t('pipelines.publish.targetsChoice')}</Typography.Text>
            <Checkbox.Group
              value={chosen}
              onChange={(next) => {
                const list = (next as string[]).slice();
                setTargets(list.length === allTargets.length ? null : list);
                setAgreed(new Set());
              }}
              options={allTargets.map((live) => ({
                value: live.targetId,
                label: (
                  <span data-testid={`publish-target-${live.targetId}`}>
                    {live.targetId}{' '}
                    <Typography.Text type="secondary">
                      {live.releaseNumber != null
                        ? t('pipelines.publish.targetLive', { number: live.releaseNumber })
                        : t('pipelines.publish.targetNothing')}
                    </Typography.Text>
                  </span>
                ),
              }))}
            />
            {chosen.length === 0 && <Typography.Text type="danger">{t('pipelines.publish.nothingChosen')}</Typography.Text>}
          </Flex>
        )}
        {preview.isPending ? (
          <Flex gap={8} align="center">
            <Spin size="small" />
            <Typography.Text type="secondary">{t('pipelines.publish.loading')}</Typography.Text>
          </Flex>
        ) : preview.isError ? (
          <Alert type="error" showIcon title={pipelineRequestErrorText(preview.error, t) || t('pipelines.publish.loadFailed')} data-testid="publish-preview-error" />
        ) : (
          <>
            {preview.data.refusal && (
              <Alert
                type="error"
                showIcon
                title={publishCodeText(preview.data.refusal, t)}
                description={
                  (preview.data.stagesNeeded ?? []).length > 0
                    ? t('pipelines.stages.needs', { stages: preview.data.stagesNeeded.join(', ') })
                    : undefined
                }
                data-testid="publish-refusal"
              />
            )}
            <PublishNotes
              notes={[
                ...checkNotes(preview.data.checks ?? [], (allTargets?.length ?? 0) > 1, t),
                ...scanNotes(scans ?? [], targets, t, i18n.language),
              ]}
            />
            <ActionTables actions={preview.data.actions} caveId={caveId} several={(allTargets?.length ?? 0) > 1} />
            {replacesModel(preview.data.actions) && (
              <Typography.Text type="secondary" data-testid="publish-station-links-later">
                {t('pipelines.publish.stationLinksLater')}
              </Typography.Text>
            )}
            <RecordChanges preview={preview.data} />
            {powers.length > 0 && (
              <Flex vertical gap={6} data-testid="publish-powers">
                <Typography.Text strong>{t('pipelines.publish.powersTitle')}</Typography.Text>
                {powers.map((power) => {
                  const { label, notes } = powerTexts(power, t);
                  return (
                    <Flex key={power.name} vertical gap={0}>
                      <Checkbox
                        checked={agreed.has(power.name)}
                        onChange={(event) => {
                          const next = new Set(agreed);
                          if (event.target.checked) next.add(power.name);
                          else next.delete(power.name);
                          setAgreed(next);
                        }}
                        data-testid={`publish-power-${power.name}`}
                      >
                        {label}
                      </Checkbox>
                      {notes.map((note) => (
                        <Typography.Text
                          key={note}
                          type={power.caveProtected && power.name === 'cave-record' ? 'warning' : 'secondary'}
                          style={{ marginInlineStart: 24 }}
                          data-testid={`publish-power-note-${power.name}`}
                        >
                          {note}
                        </Typography.Text>
                      ))}
                    </Flex>
                  );
                })}
              </Flex>
            )}
            <Typography.Text type="secondary">{t('pipelines.publish.previewIsAdvice')}</Typography.Text>
            <Typography.Text type="secondary" data-testid="publish-account-held">
              {t('pipelines.publish.accountHeld')}
            </Typography.Text>
          </>
        )}
      </Flex>
    </Modal>
  );
}

/** What each output would become, or became: one table, or one per target when there are several. */
function ActionTables({ actions, caveId, several }: { actions: readonly PublishAction[]; caveId: string; several: boolean }) {
  const { t } = useTranslation();
  if (actions.length === 0) {
    return <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description={t('pipelines.slots.title')} />;
  }
  return (
    <Flex vertical gap={8}>
      {actionsByTarget(actions).map((group) => (
        <Flex key={group.targetId} vertical gap={4} data-testid={`publish-actions-${group.targetId}`}>
          {several && <Typography.Text strong>{t('pipelines.publish.target', { target: group.targetId })}</Typography.Text>}
          <Table<PublishAction>
            size="small"
            pagination={false}
            rowKey={(action) => `${action.targetId}/${action.outputId}`}
            dataSource={group.actions}
            columns={[
              { title: t('pipelines.publish.output'), render: (_, action) => <Typography.Text code>{action.outputId}</Typography.Text> },
              { title: t('pipelines.publish.what'), render: (_, action) => roleText(action.role, t) },
              {
                title: t('pipelines.publish.happens'),
                render: (_, action) => {
                  const path = entityPath(action.role, action.entityId, action.caveId ?? caveId);
                  return (
                    <Flex vertical gap={2} data-testid={`publish-action-${action.targetId}-${action.outputId}`}>
                      <Flex gap={6} align="center" wrap>
                        <Tag color={OUTCOME_COLOURS[action.outcome] ?? 'default'}>
                          {t(`pipelines.publish.outcome.${action.outcome}`, { defaultValue: action.outcome })}
                        </Tag>
                        {path && action.outcome !== 'withheld' && <Link to={path}>{t('pipelines.publish.open')}</Link>}
                      </Flex>
                      {actionNotes(action, t).map((line) => (
                        <Typography.Text key={line} type={action.outcome === 'withheld' ? 'warning' : 'secondary'}>
                          {line}
                        </Typography.Text>
                      ))}
                      {action.role === 'map-sheet' && action.outcome === 'create' && (
                        <Typography.Text type="secondary">{t('pipelines.publish.sheetCost')}</Typography.Text>
                      )}
                    </Flex>
                  );
                },
              },
            ]}
          />
        </Flex>
      ))}
    </Flex>
  );
}

/** The changes a publication would make to the caves' records, old → new, with what the cave page thinks of them. */
function RecordChanges({ preview }: { preview: Pick<PublishPreview, 'caveRecord'> }) {
  const { t, i18n } = useTranslation();
  if (preview.caveRecord.length === 0) {
    return null;
  }
  return (
    <Flex vertical gap={2} data-testid="publish-record">
      <Typography.Text strong>{t('pipelines.publish.recordTitle')}</Typography.Text>
      {preview.caveRecord.map((change) => {
        const text = recordChangeText(change, t, i18n.language);
        return (
          <Flex key={`${change.targetId}/${change.field}`} vertical gap={0}>
            <Typography.Text>
              {text.label}: {text.change}
            </Typography.Text>
            {text.notes.map((note) => (
              <Typography.Text key={note} type="secondary" style={{ marginInlineStart: 16 }}>
                {note}
              </Typography.Text>
            ))}
          </Flex>
        );
      })}
    </Flex>
  );
}

/** A publication after **Publish**: queued, then applying, then what it did or why it failed. */
function PublicationProgress({
  publication,
  release,
  caveId,
}: {
  publication: PipelinePublication | undefined;
  release: number;
  caveId: string;
}) {
  const { t } = useTranslation();
  if (!publication || publication.status === 'applying') {
    return (
      <Flex gap={8} align="center" data-testid="publish-progress">
        <Spin size="small" />
        <Typography.Text>
          {publication?.queued !== false ? t('pipelines.publish.queued', { number: release }) : t('pipelines.publish.applying', { number: release })}
        </Typography.Text>
      </Flex>
    );
  }
  if (publication.status === 'failed') {
    return (
      <Alert
        type="error"
        showIcon
        data-testid="publish-failed"
        title={t('pipelines.publish.failed', {
          number: release,
          reason: publication.errorCode ? publishCodeText(publication.errorCode, t) : '—',
        })}
      />
    );
  }
  return (
    <Flex vertical gap={8} data-testid="publish-result">
      <Alert type="success" showIcon title={t('pipelines.publish.done', { number: release })} />
      <Typography.Text strong>{t('pipelines.publish.resultTitle')}</Typography.Text>
      <ActionTables actions={publication.actions ?? []} caveId={caveId} several={publication.targets.length > 1} />
      <RecordChanges preview={{ caveRecord: publication.caveRecord ?? [] }} />
      <Typography.Text type="secondary">{t('pipelines.publish.resultAdvice')}</Typography.Text>
    </Flex>
  );
}
