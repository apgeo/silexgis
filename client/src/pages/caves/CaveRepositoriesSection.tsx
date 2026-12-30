// SPDX-License-Identifier: AGPL-3.0-or-later
import { useEffect, useRef, useState, type Key } from 'react';
import {
  Alert,
  App,
  Card,
  Checkbox,
  Collapse,
  Drawer,
  Empty,
  Flex,
  Form,
  Input,
  InputNumber,
  Modal,
  Popconfirm,
  Popover,
  Switch,
  Table,
  Tag,
  Tooltip,
  Typography,
} from 'antd';
import { FileAddOutlined } from '@ant-design/icons';
import { Link } from 'react-router-dom';
import { useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../api/client.ts';
import { DownloadError, downloadFile, pipelineArtefactUrl } from '../../api/download.ts';
import {
  queryKeys,
  useBuildPipelineProject,
  useCancelPipelineRun,
  useDeletePipelineProject,
  usePipelineLinkOptions,
  useKeepPipelineRun,
  usePipelineArtefacts,
  usePipelineProjects,
  usePipelineRun,
  usePipelineRuns,
  usePipelineStatus,
  usePipelineStepLog,
  useRetryPipelineRun,
  useSetPipelineProjectStoreLimit,
  type PipelineArtefact,
  type PipelineProject,
  type PipelineRun,
  type PipelineRunStatus,
  type PipelineStep,
} from '../../api/hooks.ts';
import Button from '../../components/Button.tsx';
import HiddenTitle from '../../components/a11y/HiddenTitle.tsx';
import { FONT_SIZE } from '../../theme.ts';
import BuildChecks from '../../components/pipelines/BuildChecks.tsx';
import { pipelineErrorText, pipelineRequestErrorText, pipelineWarningText, stepNameKey } from '../../components/pipelines/pipelineProblems.ts';
import PermissionsModal from '../../components/permissions/PermissionsModal.tsx';
import CaveWatchButton from '../../components/caves/CaveWatchButton.tsx';
import CommandsDialog from '../../components/pipelines/CommandsDialog.tsx';
import { JoinSurveyDialog } from '../../components/pipelines/joins/StartJoin.tsx';
import PublishDialog from '../../components/pipelines/PublishDialog.tsx';
import RepositoryScans from '../../components/pipelines/scans/RepositoryScans.tsx';
import RepositoryCharts from '../../components/pipelines/charts/RepositoryCharts.tsx';
import PipelineDataPanel from '../../components/pipelines/data/PipelineDataPanel.tsx';
import PipelineSharesPanel from '../../components/pipelines/share/PipelineSharesPanel.tsx';
import PublishModeDialog from '../../components/pipelines/PublishModeDialog.tsx';
import ReleasesDrawer from '../../components/pipelines/ReleasesDrawer.tsx';
import { RepositoryPublishing, RepositorySlots, RepositoryTargets } from '../../components/pipelines/RepositoryPublishing.tsx';
import { PipelineLinkedOn } from '../../components/pipelines/TargetCaveCell.tsx';
import HandOverDialog from './HandOverDialog.tsx';
import RepositoryLinkDialog from './RepositoryLinkDialog.tsx';
import SaveOutputDialog from './SaveOutputDialog.tsx';
import { PIPELINE_FILE_NAME, latestFromFile } from './pipelineFile.ts';
import { HOSTED_POLL_ERROR_KEYS, hostedLooksEmpty } from './hostedLink.ts';
import { configurationOf } from '../../components/pipelines/pipelineDefinition.ts';
import {
  LARGE_FILE_BYTES,
  artefactKindText,
  artefactsByStep,
  killedByText,
  resourceFigures,
  stageText,
} from '../../components/pipelines/pipelineResources.ts';
import { formatSize } from '../../components/attachments/fileFormat.ts';
import { MapTooLargeLine, TrialScaleDialog, UseScaleDialog } from './PipelineScaleDialogs.tsx';
import { scaleText } from './pipelineScale.ts';

const STATUS_COLOURS: Record<PipelineRunStatus, string> = {
  queued: 'default',
  running: 'processing',
  succeeded: 'success',
  failed: 'error',
  skipped: 'default',
  cancelled: 'warning',
};

const unfinished = (status: PipelineRunStatus) => status === 'queued' || status === 'running';

/** A gibibyte: the unit space limits are typed in, as on the settings page. */
const GIB = 1024 * 1024 * 1024;

/**
 * The git repositories a cave's survey is built from, where the installation offers that: each
 * repository's branch is watched, and every new commit on it is compiled into a new version of a
 * survey of the cave, listed with the cave's other surveys above.
 *
 * Silent on an installation that does not offer it, and for a reader who may not see the cave's
 * survey (the server answers as if the cave had none). A cave with no repository shows the card
 * only to somebody who may link one.
 *
 * Every control is drawn from what the server says the caller may do: with each repository, from
 * its own rights — a repository has an owner, a club and rules of its own — and for linking a new
 * one, from whether the caller may change the cave. The page holds no copy of the rule.
 */
export default function CaveRepositoriesSection({ caveId, caveProtected = false }: { caveId: string; caveProtected?: boolean }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const { data: status } = usePipelineStatus();
  const enabled = status?.enabled === true;
  const { data: projects } = usePipelineProjects(caveId, enabled);
  // Asked only once the cave's repositories have been answered: a caller the server answers as if
  // the cave had no survey would be refused the options in the same way, and every refused request
  // is one more failed resource in the browser's console.
  const { data: linkOptions } = usePipelineLinkOptions(caveId, enabled && projects != null);
  const canLink = linkOptions?.canLink === true;
  const build = useBuildPipelineProject(caveId);
  const remove = useDeletePipelineProject(caveId);
  const queryClient = useQueryClient();
  const [editing, setEditing] = useState<PipelineProject | 'new' | null>(null);
  const [granting, setGranting] = useState<PipelineProject | null>(null);
  const [handingOver, setHandingOver] = useState<PipelineProject | null>(null);
  const [limiting, setLimiting] = useState<PipelineProject | null>(null);
  const [commanding, setCommanding] = useState<PipelineProject | null>(null);
  const [publishing, setPublishing] = useState<{ project: PipelineProject; release: number; rollback: boolean } | null>(null);
  const [moding, setModing] = useState<PipelineProject | null>(null);
  const [joining, setJoining] = useState<PipelineProject | null>(null);
  const [releasing, setReleasing] = useState<PipelineProject | null>(null);
  // Which repositories are open: only an open one asks for its builds, so a card with many
  // repositories does not ask for, and poll, the builds of every one of them.
  const [expanded, setExpanded] = useState<readonly Key[]>([]);

  if (!enabled || projects == null) {
    return null;
  }
  if (projects.length === 0 && !canLink) {
    return null;
  }

  const startBuild = async (project: PipelineProject) => {
    try {
      await build.mutateAsync(project.id);
      message.success(t('pipelines.buildQueued'));
    } catch (error) {
      message.error(pipelineRequestErrorText(error, t));
    }
  };

  return (
    <Card
      title={
        <Flex align="center" gap={8} wrap>
          {t('pipelines.title')}
          <Tag color="purple">{t('pipelines.experimental')}</Tag>
        </Flex>
      }
      extra={
        <Flex gap={4} wrap>
          {/* Whoever follows the cave hears of its publications too. */}
          <CaveWatchButton caveId={caveId} size="small" testId="cave-repositories-watch" />
          {canLink && (
            <Button size="small" onClick={() => setEditing('new')} data-testid="pipeline-add">
              {t('pipelines.add')}
            </Button>
          )}
        </Flex>
      }
      className="card-head-wraps"
      style={{ marginTop: 16 }}
      id="repositories"
      data-testid="cave-repositories"
    >
      <Typography.Paragraph type="secondary" className="hint-text">
        {status.pollMinutes > 0
          ? t('pipelines.explanation', { minutes: status.pollMinutes })
          : t('pipelines.explanationUnwatched')}
        {!status.compilerAvailable && ` ${t('pipelines.noCompiler')}`}
      </Typography.Paragraph>
      <Table<PipelineProject>
        scroll={{ x: 'max-content' }}
        rowKey="id"
        size="small"
        pagination={false}
        dataSource={projects}
        locale={{ emptyText: t('pipelines.none') }}
        expandable={{
          columnTitle: <HiddenTitle>{t('a11y.expandColumn')}</HiddenTitle>,
          // A fixed column is what keeps an opened row to the width of the card: without one the row is
          // as wide as the whole table, and what stands at its right is out of sight until scrolled to.
          fixed: 'left',
          expandedRowRender: (project) => (
            <Flex vertical gap={12}>
              <RepositoryTargets project={project} />
              <RepositorySlots project={project} caveProtected={caveProtected} />
              {/* What the repository gives beyond its files, below what it writes into the cave: the
                  survey data to bind, then its public shares. Each panel says nothing to whom it does
                  not concern - the shares' renders nothing while the server does not share. */}
              {project.data && (project.data.asked > 0 || project.data.allowed > 0) && (
                <PipelineDataPanel projectId={project.id} canBind={project.can.bindData === true} />
              )}
              <PipelineSharesPanel caveId={caveId} project={project} />
              <RepositoryScans projectId={project.id} />
              <RunList caveId={caveId} project={project} />
              {/* Read only once it is opened: a cave page with several repositories asks for none of them. */}
              <Collapse
                size="small"
                ghost
                destroyOnHidden
                items={[{ key: 'charts', label: t('pipelines.charts.title'), children: <RepositoryCharts projectId={project.id} /> }]}
              />
            </Flex>
          ),
          expandedRowKeys: expanded,
          onExpandedRowsChange: setExpanded,
        }}
        columns={[
          {
            title: t('pipelines.name'),
            render: (_, project) => (
              <Flex vertical gap={2}>
                <Typography.Text>{project.name}</Typography.Text>
                <PipelineLinkedOn project={project} pageCaveId={caveId} />
                <Typography.Text type="secondary" data-testid={`pipeline-owner-${project.id}`}>
                  {t('pipelines.rights.ownedBy', { name: project.owner.name })}
                </Typography.Text>
                {project.templateState && project.templateState !== 'current' && (
                  <Tooltip title={t(`pipelines.templates.linkStates.${project.templateState}Hint`, { template: project.template })}>
                    <Tag color={project.templateState === 'newer' ? 'blue' : 'warning'} data-testid={`pipeline-template-state-${project.id}`}>
                      {t(`pipelines.templates.linkStates.${project.templateState}`)}
                    </Tag>
                  </Tooltip>
                )}
              </Flex>
            ),
          },
          {
            title: t('pipelines.repository'),
            render: (_, project) => (
              <Flex vertical>
                {project.hosted ? (
                  <HostedRepository project={project} hosted={project.hosted} />
                ) : (
                  <Typography.Text copyable={{ text: project.repositoryUrl }}>{project.repositoryUrl}</Typography.Text>
                )}
                <Typography.Text type="secondary">
                  {[project.branch, configurationOf(project.definition)].filter(Boolean).join(' · ')}
                </Typography.Text>
                <StoreUse project={project} />
                <DefinitionNote projectId={project.id} open={expanded.includes(project.id)} />
                {project.watchPausedCode && (
                  <Alert
                    type="warning"
                    showIcon
                    style={{ marginTop: 4 }}
                    title={
                      project.watchPausedCode === 'pipeline_project.owner_unconfirmed'
                        ? t('pipelines.rights.pausedUnconfirmed')
                        : t('pipelines.rights.pausedUnfit')
                    }
                    data-testid={`pipeline-paused-${project.id}`}
                  />
                )}
                {project.audienceWiderThanCave && (
                  <Typography.Text type="warning" data-testid={`pipeline-audience-wider-${project.id}`}>
                    {t('pipelines.audience.widerThanCave')}
                  </Typography.Text>
                )}
              </Flex>
            ),
          },
          {
            title: t('pipelines.lastSeen'),
            render: (_, project) => (
              <Flex gap={4} wrap>
                {project.lastSeenCommit ? (
                  <Typography.Text code>{project.lastSeenCommit.slice(0, 12)}</Typography.Text>
                ) : (
                  <Typography.Text type="secondary">—</Typography.Text>
                )}
                {!project.watching && <Tag>{t('pipelines.notWatched')}</Tag>}
                {project.commands?.allowed && (
                  <Tooltip title={t('pipelines.commands.tagHint')}>
                    <Tag color="red" data-testid={`pipeline-commands-${project.id}`}>
                      {t('pipelines.commands.tag')}
                    </Tag>
                  </Tooltip>
                )}
                {project.pollErrorCode && (
                  <Tooltip
                    title={
                      project.hosted && HOSTED_POLL_ERROR_KEYS[project.pollErrorCode]
                        ? t(HOSTED_POLL_ERROR_KEYS[project.pollErrorCode]!)
                        : pipelineErrorText(project.pollErrorCode, null, t)
                    }
                  >
                    <Tag color="warning" data-testid={`pipeline-poll-error-${project.id}`}>
                      {t('pipelines.unreachable')}
                    </Tag>
                  </Tooltip>
                )}
              </Flex>
            ),
          },
          {
            title: t('pipelines.publish.column'),
            render: (_, project) => (
              <RepositoryPublishing
                caveId={caveId}
                project={project}
                actions={{
                  onPublish: (p, release, rollback) => setPublishing({ project: p, release, rollback }),
                  onMode: setModing,
                  onGrant: setGranting,
                  onReleases: setReleasing,
                }}
              />
            ),
          },
          {
            title: <HiddenTitle>{t('pipelines.actions')}</HiddenTitle>,
            render: (_, project) =>
              (project.can.build ||
                project.can.edit ||
                project.can.unlink ||
                project.can.manage ||
                project.can.handOver ||
                project.canSetStoreLimit) && (
                <Flex gap={4} wrap>
                  {project.can.build && (
                    <Button
                      size="small"
                      type="primary"
                      loading={build.isPending && build.variables === project.id}
                      onClick={() => void startBuild(project)}
                      data-testid={`pipeline-build-${project.id}`}
                    >
                      {t('pipelines.buildNow')}
                    </Button>
                  )}
                  {project.can.edit && (
                    <Button size="small" onClick={() => setEditing(project)} data-testid={`pipeline-edit-${project.id}`}>
                      {t('common.edit')}
                    </Button>
                  )}
                  {status.joinsOffered && project.can.edit && project.can.build && (
                    <Button size="small" onClick={() => setJoining(project)} data-testid={`pipeline-join-${project.id}`}>
                      {t('pipelineJoin.actionOnCard')}
                    </Button>
                  )}
                  {project.can.manage && (
                    <Button size="small" onClick={() => setGranting(project)} data-testid={`pipeline-access-${project.id}`}>
                      {t('pipelines.rights.access')}
                    </Button>
                  )}
                  {project.can.handOver && (
                    <Button size="small" onClick={() => setHandingOver(project)} data-testid={`pipeline-hand-over-${project.id}`}>
                      {t('pipelines.rights.handOver')}
                    </Button>
                  )}
                  {project.canSetStoreLimit && (
                    <Button size="small" onClick={() => setLimiting(project)} data-testid={`pipeline-store-limit-${project.id}`}>
                      {t('pipelines.storeLimit')}
                    </Button>
                  )}
                  {project.commands?.canSet && (status.shellImages.length > 0 || project.commands.allowed) && (
                    <Button size="small" onClick={() => setCommanding(project)} data-testid={`pipeline-commands-set-${project.id}`}>
                      {t('pipelines.commands.button')}
                    </Button>
                  )}
                  {project.can.unlink && (
                    // Kept builds go with the repository, so the question says how many: the
                    // server refuses to unlink one with kept builds unless it is told the person
                    // was asked.
                    <Popconfirm
                      title={
                        project.keptRuns > 0
                          ? t('pipelines.removeConfirmKept', { count: project.keptRuns })
                          : t('pipelines.removeConfirm')
                      }
                      description={
                        (project.shares?.live ?? 0) > 0
                          ? t('pipelines.share.unlinkLine', { count: project.shares?.live ?? 0 })
                          : undefined
                      }
                      onConfirm={async () => {
                        try {
                          await remove.mutateAsync({ id: project.id, deleteKept: project.keptRuns > 0 });
                        } catch (error) {
                          if (error instanceof ApiError && error.code === 'pipeline_project.kept_builds') {
                            // Kept since this page read the count: read it again, so the next
                            // question names them.
                            void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineProjects(caveId) });
                            message.error(pipelineRequestErrorText(error, t));
                          } else {
                            message.error(t('common.deleteFailed'));
                          }
                        }
                      }}
                    >
                      <Button size="small" type="text" danger data-testid={`pipeline-remove-${project.id}`}>
                        {t('pipelines.remove')}
                      </Button>
                    </Popconfirm>
                  )}
                </Flex>
              ),
          },
        ]}
      />
      {editing && (
        <RepositoryLinkDialog
          caveId={caveId}
          project={editing === 'new' ? null : editing}
          localRepositories={status.localRepositories}
          compilerAvailable={status.compilerAvailable}
          onClose={() => setEditing(null)}
          onSaved={(answer) => {
            // Automatic publishing now runs in the caller's name and has acknowledged nothing: the
            // mode dialog opens so they can say what it may do.
            if (answer.autoPublish === 'takenOver') setModing(answer);
          }}
        />
      )}
      {granting && (
        <PermissionsModal entityType="pipelineProject" entityId={granting.id} open onClose={() => setGranting(null)} />
      )}
      {handingOver && <HandOverDialog caveId={caveId} project={handingOver} onClose={() => setHandingOver(null)} />}
      {limiting && <StoreLimitModal caveId={caveId} project={limiting} onClose={() => setLimiting(null)} />}
      {commanding && (
        <CommandsDialog
          caveId={caveId}
          project={projects.find((p) => p.id === commanding.id) ?? commanding}
          images={status.shellImages}
          onClose={() => setCommanding(null)}
        />
      )}
      {publishing && (
        <PublishDialog
          caveId={caveId}
          project={projects.find((p) => p.id === publishing.project.id) ?? publishing.project}
          release={publishing.release}
          rollback={publishing.rollback}
          onClose={() => setPublishing(null)}
        />
      )}
      {moding && (
        <PublishModeDialog
          caveId={caveId}
          project={projects.find((p) => p.id === moding.id) ?? moding}
          everyBuildOffered={status.publishEveryBuildOffered}
          onClose={() => setModing(null)}
        />
      )}
      {joining && <JoinSurveyDialog project={joining} onClose={() => setJoining(null)} />}
      {releasing && (
        <ReleasesDrawer
          project={projects.find((p) => p.id === releasing.id) ?? releasing}
          onPublish={(release, rollback) => setPublishing({ project: releasing, release, rollback })}
          onClose={() => setReleasing(null)}
        />
      )}
    </Card>
  );
}

/**
 * A repository on the installation's own git server, as its link shows it: where to clone it, who
 * can — a sentence and the rule, because a clone cannot be taken back — who can change the branch
 * the link builds, and, while it is empty, the two lines that put a project into it.
 */
function HostedRepository({ project, hosted }: { project: PipelineProject; hosted: NonNullable<PipelineProject['hosted']> }) {
  const { t } = useTranslation();
  return (
    <Flex vertical gap={2} data-testid={`pipeline-hosted-${project.id}`}>
      <Flex gap={6} align="center" wrap>
        <Typography.Text code copyable={{ text: hosted.cloneUrl }} data-testid={`pipeline-clone-url-${project.id}`}>
          {hosted.cloneUrl}
        </Typography.Text>
        <Popover
          trigger="click"
          title={t('pipelines.link.whoCanClone')}
          content={
            <Flex vertical gap={6} style={{ maxWidth: 360 }} data-testid={`pipeline-who-can-clone-${project.id}`}>
              <Typography.Text>{t('gitAccess.cloneWarning')}</Typography.Text>
              <Typography.Text type="secondary">{t('pipelines.link.cloneRuleTitle')}</Typography.Text>
              <Typography.Text>{t('pipelines.link.cloneRuleAccount')}</Typography.Text>
              <Typography.Text>{t('pipelines.link.cloneRuleSee')}</Typography.Text>
              <Typography.Text>{t('pipelines.link.cloneRulePlace')}</Typography.Text>
              <Typography.Text>{t('pipelines.link.cloneRuleHeld')}</Typography.Text>
            </Flex>
          }
        >
          <Button size="small" type="link" style={{ padding: 0 }} data-testid={`pipeline-who-can-clone-open-${project.id}`}>
            {t('pipelines.link.whoCanClone')}
          </Button>
        </Popover>
      </Flex>
      <Typography.Text type="secondary" data-testid={`pipeline-branch-pushers-${project.id}`}>
        {hosted.protectBranch
          ? t('pipelines.link.branchSilexOnly', { branch: project.branch })
          : t('pipelines.link.branchPushers', { count: hosted.pushers, branch: project.branch })}
      </Typography.Text>
      {hostedLooksEmpty(project) && (
        <Alert
          type="info"
          showIcon
          style={{ marginTop: 4 }}
          title={t('pipelines.link.empty')}
          description={
            <Flex vertical>
              <Typography.Text code copyable>{`git remote add silexgis ${hosted.cloneUrl}`}</Typography.Text>
              <Typography.Text code copyable>{`git push silexgis ${project.branch}`}</Typography.Text>
            </Flex>
          }
          data-testid={`pipeline-hosted-empty-${project.id}`}
        />
      )}
    </Flex>
  );
}

/**
 * What a repository's builds take against the space they may, and how many of them are kept;
 * marked when a full administrator gave this repository a limit of its own.
 */
function StoreUse({ project }: { project: PipelineProject }) {
  const { t } = useTranslation();
  const figures = {
    used: formatSize(project.storeBytes),
    kept: project.keptRuns,
    max: project.maxKeptRuns,
  };
  return (
    <Flex gap={4} wrap align="center" data-testid={`pipeline-store-${project.id}`}>
      <Typography.Text type="secondary">
        {project.storeLimitBytes != null
          ? t('pipelines.storeUse', { ...figures, limit: formatSize(project.storeLimitBytes) })
          : t('pipelines.storeUseNoLimit', figures)}
      </Typography.Text>
      {project.storeMaxBytes != null && <Tag data-testid={`pipeline-store-own-${project.id}`}>{t('pipelines.storeOwnLimit')}</Tag>}
    </Flex>
  );
}

/**
 * A full administrator's space limit for one repository: a figure in gigabytes, or nothing for the
 * installation's limit for every repository.
 */
function StoreLimitModal({ caveId, project, onClose }: { caveId: string; project: PipelineProject; onClose: () => void }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const [form] = Form.useForm<{ gb: number | null }>();
  const save = useSetPipelineProjectStoreLimit(caveId);

  const submit = async () => {
    const { gb } = await form.validateFields();
    try {
      await save.mutateAsync({ id: project.id, storeMaxBytes: gb ? Math.round(gb * GIB) : null });
      message.success(t('pipelines.storeLimitSaved'));
      onClose();
    } catch {
      message.error(t('common.saveFailed'));
    }
  };

  return (
    <Modal
      open
      title={t('pipelines.storeLimitTitle')}
      okText={t('common.save')}
      onOk={() => void submit()}
      confirmLoading={save.isPending}
      onCancel={onClose}
      destroyOnHidden
    >
      <Typography.Paragraph type="secondary">{t('pipelines.storeLimitExplanation')}</Typography.Paragraph>
      <Form
        form={form}
        layout="vertical"
        initialValues={{ gb: project.storeMaxBytes != null ? Math.round((project.storeMaxBytes / GIB) * 100) / 100 : null }}
      >
        <Form.Item name="gb" label={t('pipelines.storeLimitGb')}>
          <InputNumber min={0.01} max={1_000_000} step={1} style={{ width: '100%' }} data-testid="pipeline-store-limit-gb" />
        </Form.Item>
      </Form>
    </Modal>
  );
}

/**
 * Says, under a repository, that its build is described by the pipeline file of its commit, when
 * its latest build was planned from one: the settings of the form are then not what is built.
 *
 * It asks for the builds only while its repository is open, where the list of builds asks for the
 * same answer anyway; once read, the answer stays shown after the repository is closed again.
 */
function DefinitionNote({ projectId, open }: { projectId: string; open: boolean }) {
  const { t } = useTranslation();
  const { data: runs } = usePipelineRuns(projectId, open);
  if (!latestFromFile(runs)) {
    return null;
  }
  return (
    <Typography.Text type="secondary" data-testid={`pipeline-from-file-${projectId}`}>
      {t('pipelines.fromRepositoryFile', { file: PIPELINE_FILE_NAME })}
    </Typography.Text>
  );
}

/**
 * A repository's latest builds, each with its steps and, once it has become one, a link to the
 * version of the survey it made. A build opens to its steps, their logs for those who may change
 * the cave, and what was wrong with a pipeline file, line by line. Stopping a build and running
 * it again are offered where the server says the caller may.
 */
function RunList({ caveId, project }: { caveId: string; project: PipelineProject }) {
  const { t, i18n } = useTranslation();
  const { message } = App.useApp();
  const queryClient = useQueryClient();
  const [keptOnly, setKeptOnly] = useState(false);
  const { data: runs } = usePipelineRuns(project.id, true, keptOnly);
  const cancel = useCancelPipelineRun(project.id);
  const retry = useRetryPipelineRun(project.id);
  const keep = useKeepPipelineRun(caveId, project.id);
  const [log, setLog] = useState<{ runId: string; step: PipelineStep } | null>(null);
  const [keeping, setKeeping] = useState<PipelineRun | null>(null);
  const [trying, setTrying] = useState<PipelineRun | null>(null);
  const [usingScale, setUsingScale] = useState<PipelineRun | null>(null);

  // A build that ends has added or finished a version of the cave's survey: the surveys card
  // above, which stops asking once its own versions have ended, is told to ask again, and so is
  // the repository's own row, which learns from the first build which survey its versions join.
  const ended = runs?.filter((run) => !unfinished(run.status)).length ?? 0;
  const seen = useRef(ended);
  useEffect(() => {
    if (ended !== seen.current) {
      seen.current = ended;
      void queryClient.invalidateQueries({ queryKey: queryKeys.caveSurveys(caveId) });
      void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineProjects(caveId) });
    }
  }, [ended, caveId, queryClient]);

  const stop = async (run: PipelineRun) => {
    try {
      await cancel.mutateAsync(run.id);
    } catch (error) {
      message.error(pipelineRequestErrorText(error, t));
    }
  };

  const runAgain = async (run: PipelineRun, fromStep: string | null) => {
    try {
      await retry.mutateAsync({ runId: run.id, fromStep });
      message.success(t('pipelines.buildQueued'));
    } catch (error) {
      message.error(pipelineRequestErrorText(error, t));
    }
  };

  const unkeep = async (run: PipelineRun) => {
    try {
      await keep.mutateAsync({ runId: run.id, keep: false });
      message.success(t('pipelines.unkept'));
    } catch (error) {
      message.error(pipelineRequestErrorText(error, t));
    }
  };

  return (
    <>
      <Checkbox
        checked={keptOnly}
        onChange={(event) => setKeptOnly(event.target.checked)}
        style={{ marginBottom: 8 }}
        data-testid={`pipeline-kept-only-${project.id}`}
      >
        {t('pipelines.keptOnly')}
      </Checkbox>
      <Table<PipelineRun>
        scroll={{ x: 'max-content' }}
        rowKey="id"
        size="small"
        pagination={false}
        loading={!runs}
        dataSource={runs ?? []}
        locale={{ emptyText: keptOnly ? t('pipelines.noKeptRuns') : t('pipelines.noRuns') }}
        data-testid={`pipeline-runs-${project.id}`}
        expandable={{
          columnTitle: <HiddenTitle>{t('a11y.expandColumn')}</HiddenTitle>,
          fixed: 'left', // As above: an opened build keeps to the card's width.
          expandedRowRender: (run) => (
            <RunDetail
              run={run}
              mayReadLogs={project.can.logs}
              onLog={(step) => setLog({ runId: run.id, step })}
              onRunAgain={(fromStep) => void runAgain(run, fromStep)}
              retrying={retry.isPending}
            />
          ),
        }}
        columns={[
          { title: t('pipelines.when'), render: (_, run) => new Date(run.createdAt).toLocaleString(i18n.language) },
          { title: t('pipelines.trigger'), render: (_, run) => t(`pipelines.triggers.${run.trigger}`) },
          {
            title: t('pipelines.commit'),
            render: (_, run) =>
              run.commitSha ? <Typography.Text code>{run.commitSha.slice(0, 12)}</Typography.Text> : '—',
          },
          {
            title: t('pipelines.status'),
            render: (_, run) => (
              <Flex gap={4} wrap>
                <Tag color={STATUS_COLOURS[run.status]} data-testid={`pipeline-run-status-${run.id}`}>
                  {t(`pipelines.statuses.${run.status}`)}
                </Tag>
                {run.cancelRequested && unfinished(run.status) && <Tag>{t('pipelines.stopping')}</Tag>}
                {run.trialScale != null && (
                  <Tooltip title={t('pipelines.trial.tagHint')}>
                    <Tag color="cyan" data-testid={`pipeline-run-trial-${run.id}`}>
                      {t('pipelines.trial.tag', { scale: scaleText(run.trialScale) })}
                    </Tag>
                  </Tooltip>
                )}
                {run.joinTrial && (
                  <Tooltip title={t('pipelines.trial.joinTagHint')}>
                    <Tag color="cyan" data-testid={`pipeline-run-trial-${run.id}`}>
                      {t('pipelines.trial.joinTag')}
                    </Tag>
                  </Tooltip>
                )}
                {run.keptAt && (
                  <Tooltip title={t('pipelines.keptHint', { date: new Date(run.keptAt).toLocaleDateString(i18n.language) })}>
                    <Tag color="gold" data-testid={`pipeline-run-kept-${run.id}`}>
                      {t('pipelines.kept')}
                    </Tag>
                  </Tooltip>
                )}
              </Flex>
            ),
          },
          {
            title: t('pipelines.steps'),
            // Drawn even for a build listed without its steps or warnings, so one ill-formed entry
            // in the list leaves the rest of the card standing.
            render: (_, run) => (
              <Flex gap={4} wrap>
                {(run.steps ?? []).map((step) => (
                  <Tag key={step.stepId} color={STATUS_COLOURS[step.status]}>
                    {t(`pipelines.stepNames.${stepNameKey(step.stepId)}`, { defaultValue: step.stepId })}
                  </Tag>
                ))}
              </Flex>
            ),
          },
          {
            title: <HiddenTitle>{t('pipelines.details')}</HiddenTitle>,
            render: (_, run) => (
              <Flex vertical gap={2}>
                {run.errorCode && (
                  <Typography.Text type="danger">{pipelineErrorText(run.errorCode, run.errorMessage, t)}</Typography.Text>
                )}
                {run.mapTooLarge && (
                  <span data-testid={`pipeline-run-too-large-${run.id}`}>
                    <MapTooLargeLine tooLarge={run.mapTooLarge} />
                  </span>
                )}
                {run.keptNote && (
                  <Typography.Text italic data-testid={`pipeline-run-kept-note-${run.id}`}>
                    {run.keptNote}
                  </Typography.Text>
                )}
                {(run.warnings ?? []).map((warning) => (
                  <Typography.Text key={warning.code} type="secondary" data-testid={`pipeline-run-warning-${run.id}`}>
                    {pipelineWarningText(warning.code, warning.message, t)}
                  </Typography.Text>
                ))}
                {run.releaseNumber != null && (
                  <Typography.Text data-testid={`pipeline-run-release-${run.id}`}>
                    {run.releaseUnchanged
                      ? t('pipelines.releases.unchanged', { number: run.releaseNumber })
                      : t('pipelines.releases.ofRun', { number: run.releaseNumber })}
                  </Typography.Text>
                )}
                {/* A build from before releases wrote a survey version itself; later builds make a
                    release, and only publishing it writes the cave. */}
                {run.releaseNumber == null && run.surveyUploadId && project.caveSurveyId && (
                  <Link to={`/caves/${caveId}/surveys/${project.caveSurveyId}/uploads/${run.surveyUploadId}`}>
                    {t('pipelines.openVersion')}
                  </Link>
                )}
              </Flex>
            ),
          },
          {
            title: <HiddenTitle>{t('pipelines.actions')}</HiddenTitle>,
            render: (_, run) => (
              <Flex gap={4} wrap align="center">
                {run.canKeep &&
                  (run.keptAt ? (
                    <>
                      <Popconfirm title={t('pipelines.unkeepConfirm')} onConfirm={() => unkeep(run)}>
                        <Switch
                          size="small"
                          checked
                          checkedChildren={t('pipelines.keep')}
                          loading={keep.isPending && keep.variables?.runId === run.id}
                          aria-label={t('pipelines.unkeep')}
                          data-testid={`pipeline-keep-${run.id}`}
                        />
                      </Popconfirm>
                      <Button size="small" type="link" onClick={() => setKeeping(run)} data-testid={`pipeline-keep-note-${run.id}`}>
                        {t('pipelines.editKeepNote')}
                      </Button>
                    </>
                  ) : (
                    <Switch
                      size="small"
                      checked={false}
                      unCheckedChildren={t('pipelines.keep')}
                      onChange={() => setKeeping(run)}
                      aria-label={t('pipelines.keepTitle')}
                      data-testid={`pipeline-keep-${run.id}`}
                    />
                  ))}
                {run.canCancel && (
                  <Popconfirm title={t('pipelines.cancelConfirm')} onConfirm={() => stop(run)}>
                    <Button size="small" danger loading={cancel.isPending && cancel.variables === run.id} data-testid={`pipeline-cancel-${run.id}`}>
                      {t('pipelines.cancel')}
                    </Button>
                  </Popconfirm>
                )}
                {run.canTryScale && (
                  <Button size="small" onClick={() => setTrying(run)} data-testid={`pipeline-try-scale-${run.id}`}>
                    {t('pipelines.trial.try')}
                  </Button>
                )}
                {run.trialScale != null && run.status === 'succeeded' && !run.mapTooLarge && (
                  <Button size="small" onClick={() => setUsingScale(run)} data-testid={`pipeline-use-scale-${run.id}`}>
                    {run.definitionSource === 'repository'
                      ? t('pipelines.trial.showChange')
                      : t('pipelines.trial.use', { scale: scaleText(run.trialScale) })}
                  </Button>
                )}
                {run.canRetry && run.status !== 'succeeded' && (
                  <Button
                    size="small"
                    loading={retry.isPending && retry.variables?.runId === run.id && !retry.variables.fromStep}
                    onClick={() => void runAgain(run, null)}
                    data-testid={`pipeline-retry-${run.id}`}
                  >
                    {t('pipelines.runAgain')}
                  </Button>
                )}
                {/* Where the button would be for a build that stopped short: only the latest can be run again. */}
                {project.can.build && run.superseded && (run.status === 'failed' || run.status === 'cancelled') && (
                  <Tooltip title={t('pipelines.supersededHint')}>
                    <Tag data-testid={`pipeline-run-superseded-${run.id}`}>{t('pipelines.superseded')}</Tag>
                  </Tooltip>
                )}
              </Flex>
            ),
          },
        ]}
      />
      {log && <StepLogDrawer runId={log.runId} step={log.step} onClose={() => setLog(null)} />}
      {trying && <TrialScaleDialog run={trying} projectId={project.id} onClose={() => setTrying(null)} />}
      {usingScale && (
        <UseScaleDialog
          run={usingScale}
          caveId={caveId}
          projectId={project.id}
          canBuild={project.can.build}
          onClose={() => setUsingScale(null)}
        />
      )}
      {keeping && (
        <KeepModal
          run={keeping}
          max={project.maxKeptRuns}
          saving={keep.isPending}
          onKeep={async (note) => {
            try {
              await keep.mutateAsync({ runId: keeping.id, keep: true, note });
              message.success(t('pipelines.keepSaved'));
              setKeeping(null);
            } catch (error) {
              message.error(pipelineRequestErrorText(error, t));
            }
          }}
          onClose={() => setKeeping(null)}
        />
      )}
    </>
  );
}

/**
 * Keeping a build, with a note saying why: what keeping does, the limit of builds kept, and the
 * note, which a build kept already has replaced.
 */
function KeepModal({
  run,
  max,
  saving,
  onKeep,
  onClose,
}: {
  run: PipelineRun;
  max: number;
  saving: boolean;
  onKeep: (note: string | null) => Promise<void>;
  onClose: () => void;
}) {
  const { t } = useTranslation();
  const [note, setNote] = useState(run.keptNote ?? '');
  return (
    <Modal
      open
      title={t('pipelines.keepTitle')}
      okText={t('pipelines.keep')}
      onOk={() => void onKeep(note.trim() || null)}
      confirmLoading={saving}
      onCancel={onClose}
      destroyOnHidden
    >
      <Typography.Paragraph type="secondary">{t('pipelines.keepExplanation', { max })}</Typography.Paragraph>
      <Form layout="vertical">
        <Form.Item label={t('pipelines.keepNote')}>
          <Input
            value={note}
            maxLength={300}
            showCount
            placeholder={t('pipelines.keepNotePlaceholder')}
            onChange={(event) => setNote(event.target.value)}
            data-testid="pipeline-keep-note"
          />
        </Form.Item>
      </Form>
    </Modal>
  );
}

/** How long a step ran, in whole seconds; null while it has not both started and ended. */
function durationSeconds(step: PipelineStep): number | null {
  if (!step.startedAt || !step.finishedAt) {
    return null;
  }
  return Math.max(0, Math.round((Date.parse(step.finishedAt) - Date.parse(step.startedAt)) / 1000));
}

/** The widest a step's name and the sentences under it get before they wrap, in pixels. */
const STEP_TEXT_WIDTH = 320;

/**
 * One build opened: what was wrong with its pipeline file, where, and its steps — each with its
 * status, attempts, time, stage while running, the sentence for why it failed, its log and a way
 * to run the build again from it.
 */
function RunDetail({
  run,
  mayReadLogs,
  onLog,
  onRunAgain,
  retrying,
}: {
  run: PipelineRun;
  mayReadLogs: boolean;
  onLog: (step: PipelineStep) => void;
  onRunAgain: (fromStep: string) => void;
  retrying: boolean;
}) {
  const { t } = useTranslation();
  return (
    <Flex vertical gap={8} data-testid={`pipeline-run-detail-${run.id}`}>
      {run.problems.length > 0 && (
        <Flex vertical gap={2} data-testid={`pipeline-run-problems-${run.id}`}>
          <Typography.Text strong>{t('pipelines.problemsTitle')}</Typography.Text>
          {run.problems.map((problem, index) => (
            <Typography.Text key={`${problem.code}-${index}`} type="danger">
              {problem.line != null && (
                <Typography.Text code>{problem.column != null ? `${problem.line}:${problem.column}` : `${problem.line}`}</Typography.Text>
              )}{' '}
              {pipelineErrorText(problem.code, problem.message, t)}
            </Typography.Text>
          ))}
        </Flex>
      )}
      <Table<PipelineStep>
        scroll={{ x: 'max-content' }}
        rowKey="stepId"
        size="small"
        pagination={false}
        dataSource={run.steps}
        data-testid={`pipeline-steps-${run.id}`}
        columns={[
          {
            title: t('pipelines.step'),
            render: (_, step) => (
              // What a step is doing, or why it failed, stands under its name: the table is wider than its
              // card on a common screen, and a column further right is out of sight until it is scrolled.
              // The width is bounded because the table is as wide as its longest line otherwise.
              <Flex vertical style={{ maxWidth: STEP_TEXT_WIDTH }}>
                <Typography.Text>{t(`pipelines.stepNames.${stepNameKey(step.stepId)}`, { defaultValue: step.stepId })}</Typography.Text>
                {step.targetId && <Typography.Text type="secondary">{step.targetId}</Typography.Text>}
                {step.worker && (
                  <Typography.Text type="secondary" data-testid={`pipeline-step-worker-${run.id}-${step.stepId}`}>
                    {t('pipelines.ranOnWorker', { worker: step.worker })}
                  </Typography.Text>
                )}
                {step.status === 'running' && stageText(step.progressCode, step.progressMessage, t) && (
                  <Typography.Text type="secondary" data-testid={`pipeline-step-stage-${run.id}-${step.stepId}`}>
                    {stageText(step.progressCode, step.progressMessage, t)}
                  </Typography.Text>
                )}
                {(step.status === 'failed' || step.status === 'cancelled') && step.errorCode && (
                  <Typography.Text type="danger" data-testid={`pipeline-step-reason-${run.id}-${step.stepId}`}>
                    {pipelineErrorText(step.errorCode, step.errorMessage, t)}
                  </Typography.Text>
                )}
              </Flex>
            ),
          },
          {
            title: t('pipelines.status'),
            render: (_, step) => (
              <Flex gap={4} wrap data-testid={`pipeline-step-status-${run.id}-${step.stepId}`}>
                <Tag color={STATUS_COLOURS[step.status]}>{t(`pipelines.statuses.${step.status}`)}</Tag>
                {step.reused && <Tag color="cyan">{t('pipelines.reused')}</Tag>}
                {step.attempt > 1 && <Tag>{t('pipelines.attempt', { attempt: step.attempt })}</Tag>}
              </Flex>
            ),
          },
          {
            title: t('pipelines.duration'),
            render: (_, step) => {
              const seconds = durationSeconds(step);
              const figures = resourceFigures(step.resources, t);
              const killedBy = killedByText(step.resources?.killedBy, t);
              return (
                <Flex vertical gap={2}>
                  <span>{seconds === null ? '—' : t('pipelines.seconds', { value: seconds })}</span>
                  {figures.length > 0 && (
                    <Tooltip title={step.resources?.maxRssBytes != null ? t('pipelines.peakMemoryHint') : undefined}>
                      <Typography.Text type="secondary" data-testid={`pipeline-step-figures-${run.id}-${step.stepId}`}>
                        {figures.join(' · ')}
                      </Typography.Text>
                    </Tooltip>
                  )}
                  {killedBy && (
                    <Tooltip
                      title={
                        step.resources?.killedBy === 'cpu'
                          ? t('pipelines.killedByCpuHint')
                          : step.resources?.killedBy === 'oom'
                            ? t('pipelines.killedByOomHint')
                            : undefined
                      }
                    >
                      <Tag color="warning" data-testid={`pipeline-step-killed-${run.id}-${step.stepId}`}>
                        {killedBy}
                      </Tag>
                    </Tooltip>
                  )}
                </Flex>
              );
            },
          },
          {
            title: <HiddenTitle>{t('pipelines.actions')}</HiddenTitle>,
            render: (_, step) => (
              <Flex gap={4} wrap>
                {mayReadLogs && (
                  <Button size="small" onClick={() => onLog(step)} data-testid={`pipeline-log-${run.id}-${step.stepId}`}>
                    {t('pipelines.log')}
                  </Button>
                )}
                {run.canRetry && (
                  <Button
                    size="small"
                    disabled={retrying}
                    onClick={() => onRunAgain(step.stepId)}
                    data-testid={`pipeline-retry-from-${run.id}-${step.stepId}`}
                  >
                    {t('pipelines.runAgainFromHere')}
                  </Button>
                )}
              </Flex>
            ),
          },
        ]}
      />
      {run.warnings.length > 0 && (
        <Flex vertical gap={4} data-testid={`pipeline-run-notes-${run.id}`}>
          {run.warnings.map((note) => (
            <Alert
              key={note.code}
              type={INFORMATION_NOTES.has(note.code) ? 'info' : 'warning'}
              showIcon
              title={pipelineWarningText(note.code, note.message, t)}
              data-testid={`pipeline-run-note-${run.id}-${note.code}`}
            />
          ))}
        </Flex>
      )}
      <BuildChecks
        checks={run.checks ?? []}
        several={new Set((run.checks ?? []).map((check) => check.targetId)).size > 1}
      />
      {!unfinished(run.status) && <RunFiles runId={run.id} />}
    </Flex>
  );
}

/**
 * The notes a build's steps give that say how it went rather than warn: nothing it reads had
 * changed, or it was set to compile every commit. Every other note is something the reader should
 * act on or tell an administrator.
 */
const INFORMATION_NOTES = new Set(['pipeline.unchanged', 'pipeline.every_commit']);

/**
 * The files an ended build made, grouped by the step that made them: each a button that fetches it
 * with the account's token and hands it to the browser to save. A link the browser followed by
 * itself would carry no token and be refused; the server answers a reader of the cave with the
 * compiled outputs alone, and only somebody who may place the cave exactly with anything.
 */
function RunFiles({ runId }: { runId: string }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const queryClient = useQueryClient();
  const { data: files, isError } = usePipelineArtefacts(runId, true);
  const [loading, setLoading] = useState<string | null>(null);
  const [saving, setSaving] = useState<PipelineArtefact | null>(null);

  const save = async (file: PipelineArtefact) => {
    setLoading(file.id);
    try {
      await downloadFile(pipelineArtefactUrl(runId, file.id));
    } catch (error) {
      // The list was right when it was read: a file gone since, or a right lost since, is said as
      // such, and the list is read again so it stops offering what the server will not hand over.
      const status = error instanceof DownloadError ? error.status : undefined;
      if (status === 404 || status === 403) {
        message.error(t(status === 404 ? 'pipelines.fileNoLongerThere' : 'pipelines.fileNotAllowed'));
        void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineArtefacts(runId) });
      } else {
        message.error(t('pipelines.fileDownloadFailed'));
      }
    } finally {
      setLoading(null);
    }
  };

  return (
    <Flex vertical gap={4} data-testid={`pipeline-run-files-${runId}`}>
      <Typography.Text strong>{t('pipelines.files')}</Typography.Text>
      {isError ? (
        <Typography.Text type="danger">{t('pipelines.filesFailed')}</Typography.Text>
      ) : !files ? null : files.length === 0 ? (
        <Typography.Text type="secondary">{t('pipelines.filesEmpty')}</Typography.Text>
      ) : (
        artefactsByStep(files).map((group) => (
          <Flex key={group.stepId} vertical gap={2}>
            <Typography.Text type="secondary">
              {t(`pipelines.stepNames.${stepNameKey(group.stepId)}`, { defaultValue: group.stepId })}
            </Typography.Text>
            <Flex gap={4} wrap>
              {group.files.map((file) => {
                const large = file.sizeBytes > LARGE_FILE_BYTES;
                const button = (
                  <Button
                    size="small"
                    disabled={!file.available}
                    loading={loading === file.id}
                    onClick={() => void save(file)}
                    data-testid={`pipeline-file-${file.id}`}
                  >
                    {file.fileName}{' '}
                    <Typography.Text type="secondary">
                      {t('pipelines.fileSize', { kind: artefactKindText(file.kind, t), size: formatSize(file.sizeBytes) })}
                    </Typography.Text>
                  </Button>
                );
                return (
                  <Flex key={file.id} vertical gap={0}>
                    <Flex gap={2}>
                      <Tooltip title={file.available ? t('pipelines.fileDownload') : t('pipelines.fileGone')}>{button}</Tooltip>
                      {file.maySaveAsDocument && file.available && (
                        <Tooltip title={t('pipelines.saveDocument.action')}>
                          <Button
                            size="small"
                            type="text"
                            icon={<FileAddOutlined />}
                            aria-label={t('pipelines.saveDocument.actionOf', { file: file.fileName })}
                            onClick={() => setSaving(file)}
                            data-testid={`pipeline-save-file-${file.id}`}
                          />
                        </Tooltip>
                      )}
                    </Flex>
                    {large && (
                      <Typography.Text type="warning" data-testid={`pipeline-file-large-${file.id}`}>
                        {t('pipelines.fileLarge')}
                      </Typography.Text>
                    )}
                  </Flex>
                );
              })}
            </Flex>
          </Flex>
        ))
      )}
      {saving && <SaveOutputDialog runId={runId} file={saving} onClose={() => setSaving(null)} />}
    </Flex>
  );
}

/**
 * A step's log in a drawer, read piece by piece and followed at its end while the step runs. The
 * server answers it only to those who may change the cave: it holds the tool's own output, which
 * can name stations, fixed points and the repository's files.
 */
function StepLogDrawer({ runId, step, onClose }: { runId: string; step: PipelineStep; onClose: () => void }) {
  const { t } = useTranslation();
  const { data: log, error } = usePipelineStepLog(runId, step.stepId, { enabled: true });
  // The step as it stands now, followed while the build runs; the row it was opened from is only
  // where it stood then.
  const { data: run } = usePipelineRun(runId);
  const now = run?.steps.find((candidate) => candidate.stepId === step.stepId) ?? step;
  const end = useRef<HTMLDivElement>(null);
  const length = log?.text.length ?? 0;
  useEffect(() => {
    end.current?.scrollIntoView?.({ block: 'end' });
  }, [length]);

  const name = t(`pipelines.stepNames.${stepNameKey(step.stepId)}`, { defaultValue: step.stepId });
  return (
    <Drawer
      open
      onClose={onClose}
      title={
        <Flex gap={8} align="center" wrap>
          {t('pipelines.logTitle', { step: name })}
          <Tag color={STATUS_COLOURS[now.status]}>{t(`pipelines.statuses.${now.status}`)}</Tag>
        </Flex>
      }
      size="large"
      destroyOnHidden
      data-testid="pipeline-log-drawer"
    >
      {error ? (
        <Typography.Text type="danger">{pipelineRequestErrorText(error, t)}</Typography.Text>
      ) : log && log.text.length === 0 && log.complete ? (
        <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description={t('pipelines.logEmpty')} />
      ) : (
        <pre
          data-testid="pipeline-log-text"
          style={{ margin: 0, fontSize: FONT_SIZE.sm, whiteSpace: 'pre-wrap', wordBreak: 'break-word' }}
        >
          {log?.text ?? ''}
        </pre>
      )}
      {log?.truncated && (
        <Typography.Text type="warning" data-testid="pipeline-log-cut">
          {t('pipelines.logCut')}
        </Typography.Text>
      )}
      {log && !log.complete && <Typography.Text type="secondary">{t('pipelines.logFollowing')}</Typography.Text>}
      <div ref={end} />
    </Drawer>
  );
}
