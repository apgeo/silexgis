// SPDX-License-Identifier: AGPL-3.0-or-later
import { useEffect, useRef, useState, type Key } from 'react';
import {
  App,
  Card,
  Checkbox,
  Drawer,
  Empty,
  Flex,
  Form,
  Input,
  InputNumber,
  Modal,
  Popconfirm,
  Switch,
  Table,
  Tag,
  Tooltip,
  Typography,
} from 'antd';
import { Link } from 'react-router-dom';
import { useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../api/client.ts';
import {
  queryKeys,
  useBuildPipelineProject,
  useCancelPipelineRun,
  useDeletePipelineProject,
  usePipelineProjects,
  usePipelineRun,
  usePipelineRuns,
  usePipelineStatus,
  usePipelineStepLog,
  useRetryPipelineRun,
  useSavePipelineProject,
  type PipelineProject,
  type PipelineProjectRequest,
  type PipelineRun,
  type PipelineRunStatus,
  type PipelineStep,
} from '../../api/hooks.ts';
import Button from '../../components/Button.tsx';
import HiddenTitle from '../../components/a11y/HiddenTitle.tsx';
import { FONT_SIZE } from '../../theme.ts';
import { pipelineErrorText, pipelineRequestErrorText, pipelineWarningText, stepNameKey } from './pipelineProblems.ts';

const STATUS_COLOURS: Record<PipelineRunStatus, string> = {
  queued: 'default',
  running: 'processing',
  succeeded: 'success',
  failed: 'error',
  skipped: 'default',
  cancelled: 'warning',
};

/** The name of the file in a repository's commit that describes its build. */
const PIPELINE_FILE_NAME = 'silexgis.pipeline.yaml';

const unfinished = (status: PipelineRunStatus) => status === 'queued' || status === 'running';

interface ProjectForm {
  name: string;
  repositoryUrl: string;
  branch: string;
  thconfig: string;
  scale?: number | null;
  username?: string;
  token?: string;
  clearToken: boolean;
  watching: boolean;
}

/**
 * The git repositories a cave's survey is built from, where the installation offers that: each
 * repository's branch is watched, and every new commit on it is compiled into a new version of a
 * survey of the cave, listed with the cave's other surveys above.
 *
 * Silent on an installation that does not offer it, and for a reader who may not see the cave's
 * survey (the server answers as if the cave had none). A cave with no repository shows the card
 * only to somebody who may link one.
 *
 * The token a repository is read with is never shown back: the form says whether one is kept, and
 * replaces it only when a new one is typed.
 */
export default function CaveRepositoriesSection({ caveId, canEdit }: { caveId: string; canEdit: boolean }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const { data: status } = usePipelineStatus();
  const enabled = status?.enabled === true;
  const { data: projects } = usePipelineProjects(caveId, enabled);
  const build = useBuildPipelineProject(caveId);
  const remove = useDeletePipelineProject(caveId);
  const [editing, setEditing] = useState<PipelineProject | 'new' | null>(null);
  // Which repositories are open: only an open one asks for its builds, so a card with many
  // repositories does not ask for, and poll, the builds of every one of them.
  const [expanded, setExpanded] = useState<readonly Key[]>([]);

  if (!enabled || projects == null) {
    return null;
  }
  if (projects.length === 0 && !canEdit) {
    return null;
  }

  const startBuild = async (project: PipelineProject) => {
    try {
      await build.mutateAsync(project.id);
      message.success(t('pipelines.buildQueued'));
    } catch (error) {
      message.error(
        error instanceof ApiError && error.code === 'pipeline_project.busy' ? t('pipelines.busy') : t('common.saveFailed'),
      );
    }
  };

  return (
    <Card
      title={
        <Flex align="center" gap={8}>
          {t('pipelines.title')}
          <Tag color="purple">{t('pipelines.experimental')}</Tag>
        </Flex>
      }
      extra={
        canEdit && (
          <Button size="small" onClick={() => setEditing('new')} data-testid="pipeline-add">
            {t('pipelines.add')}
          </Button>
        )
      }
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
          expandedRowRender: (project) => <RunList caveId={caveId} project={project} />,
          expandedRowKeys: expanded,
          onExpandedRowsChange: setExpanded,
        }}
        columns={[
          { title: t('pipelines.name'), dataIndex: 'name' },
          {
            title: t('pipelines.repository'),
            render: (_, project) => (
              <Flex vertical>
                <Typography.Text copyable={{ text: project.repositoryUrl }}>{project.repositoryUrl}</Typography.Text>
                <Typography.Text type="secondary">
                  {project.branch} · {project.thconfig}
                </Typography.Text>
                <DefinitionNote projectId={project.id} open={expanded.includes(project.id)} />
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
                {project.pollErrorCode && (
                  <Tooltip title={pipelineErrorText(project.pollErrorCode, null, t)}>
                    <Tag color="warning" data-testid={`pipeline-poll-error-${project.id}`}>
                      {t('pipelines.unreachable')}
                    </Tag>
                  </Tooltip>
                )}
              </Flex>
            ),
          },
          {
            title: <HiddenTitle>{t('pipelines.actions')}</HiddenTitle>,
            render: (_, project) =>
              project.writable && (
                <Flex gap={4} wrap>
                  <Button
                    size="small"
                    type="primary"
                    loading={build.isPending && build.variables === project.id}
                    onClick={() => void startBuild(project)}
                    data-testid={`pipeline-build-${project.id}`}
                  >
                    {t('pipelines.buildNow')}
                  </Button>
                  <Button size="small" onClick={() => setEditing(project)} data-testid={`pipeline-edit-${project.id}`}>
                    {t('common.edit')}
                  </Button>
                  <Popconfirm
                    title={t('pipelines.removeConfirm')}
                    onConfirm={async () => {
                      try {
                        await remove.mutateAsync(project.id);
                      } catch {
                        message.error(t('common.deleteFailed'));
                      }
                    }}
                  >
                    <Button size="small" type="text" danger data-testid={`pipeline-remove-${project.id}`}>
                      {t('pipelines.remove')}
                    </Button>
                  </Popconfirm>
                </Flex>
              ),
          },
        ]}
      />
      {editing && (
        <ProjectModal
          caveId={caveId}
          project={editing === 'new' ? null : editing}
          localRepositories={status.localRepositories}
          onClose={() => setEditing(null)}
        />
      )}
    </Card>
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

/** Whether the newest build that was planned at all was planned from the commit's pipeline file. */
const latestFromFile = (runs: PipelineRun[] | undefined) =>
  runs?.find((run) => run.definitionSource !== null)?.definitionSource === 'repository';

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
  const { data: runs } = usePipelineRuns(project.id);
  const cancel = useCancelPipelineRun(project.id);
  const retry = useRetryPipelineRun(project.id);
  const [log, setLog] = useState<{ runId: string; step: PipelineStep } | null>(null);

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

  return (
    <>
      <Table<PipelineRun>
        scroll={{ x: 'max-content' }}
        rowKey="id"
        size="small"
        pagination={false}
        loading={!runs}
        dataSource={runs ?? []}
        locale={{ emptyText: t('pipelines.noRuns') }}
        data-testid={`pipeline-runs-${project.id}`}
        expandable={{
          columnTitle: <HiddenTitle>{t('a11y.expandColumn')}</HiddenTitle>,
          expandedRowRender: (run) => (
            <RunDetail
              run={run}
              mayReadLogs={project.writable}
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
              </Flex>
            ),
          },
          {
            title: t('pipelines.steps'),
            render: (_, run) => (
              <Flex gap={4} wrap>
                {run.steps.map((step) => (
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
                {run.warnings.map((warning) => (
                  <Typography.Text key={warning.code} type="secondary" data-testid={`pipeline-run-warning-${run.id}`}>
                    {pipelineWarningText(warning.code, warning.message, t)}
                  </Typography.Text>
                ))}
                {run.surveyUploadId && project.caveSurveyId && (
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
              <Flex gap={4} wrap>
                {run.canCancel && (
                  <Popconfirm title={t('pipelines.cancelConfirm')} onConfirm={() => stop(run)}>
                    <Button size="small" danger loading={cancel.isPending && cancel.variables === run.id} data-testid={`pipeline-cancel-${run.id}`}>
                      {t('pipelines.cancel')}
                    </Button>
                  </Popconfirm>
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
                {project.writable && run.superseded && (run.status === 'failed' || run.status === 'cancelled') && (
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
    </>
  );
}

/** How long a step ran, in whole seconds; null while it has not both started and ended. */
function durationSeconds(step: PipelineStep): number | null {
  if (!step.startedAt || !step.finishedAt) {
    return null;
  }
  return Math.max(0, Math.round((Date.parse(step.finishedAt) - Date.parse(step.startedAt)) / 1000));
}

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
              <Flex vertical>
                <Typography.Text>{t(`pipelines.stepNames.${stepNameKey(step.stepId)}`, { defaultValue: step.stepId })}</Typography.Text>
                {step.targetId && <Typography.Text type="secondary">{step.targetId}</Typography.Text>}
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
              return seconds === null ? '—' : t('pipelines.seconds', { value: seconds });
            },
          },
          {
            title: <HiddenTitle>{t('pipelines.details')}</HiddenTitle>,
            render: (_, step) => (
              <Flex vertical gap={2}>
                {step.status === 'running' && step.progressMessage && (
                  <Typography.Text type="secondary">{step.progressMessage}</Typography.Text>
                )}
                {step.status === 'failed' && step.errorCode && (
                  <Typography.Text type="danger">{pipelineErrorText(step.errorCode, step.errorMessage, t)}</Typography.Text>
                )}
              </Flex>
            ),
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

function ProjectModal({
  caveId,
  project,
  localRepositories,
  onClose,
}: {
  caveId: string;
  project: PipelineProject | null;
  localRepositories: boolean;
  onClose: () => void;
}) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const [form] = Form.useForm<ProjectForm>();
  const save = useSavePipelineProject(caveId);
  // While the repository's commits carry a pipeline file, the file says what is built; the two
  // fields it replaces stay editable, because they apply again if the file is taken away.
  const { data: runs } = usePipelineRuns(project?.id ?? '', project !== null);
  const unusedHint = latestFromFile(runs) ? t('pipelines.fieldUnusedWithFile', { file: PIPELINE_FILE_NAME }) : null;

  const submit = async () => {
    const values = await form.validateFields();
    const body: PipelineProjectRequest = {
      name: values.name.trim(),
      repositoryUrl: values.repositoryUrl.trim(),
      branch: values.branch.trim(),
      thconfig: values.thconfig.trim(),
      scale: values.scale ?? null,
      username: values.username?.trim() || null,
      token: values.token?.trim() || null,
      clearToken: values.clearToken,
      watching: values.watching,
    };
    try {
      await save.mutateAsync({ id: project?.id, body });
      message.success(t('common.saved'));
      onClose();
    } catch (error) {
      if (error instanceof ApiError && error.status === 400) {
        // The server names each field it refused; the same fields carry the sentence here.
        const errors = (error.problem?.errors ?? {}) as Record<string, string[]>;
        const fields = Object.entries(errors).map(([name, messages]) => ({
          name: (name.charAt(0).toLowerCase() + name.slice(1)) as keyof ProjectForm,
          errors: messages,
        }));
        if (fields.length > 0) {
          form.setFields(fields);
          return;
        }
      }
      message.error(t('common.saveFailed'));
    }
  };

  return (
    <Modal
      title={project ? t('pipelines.editTitle') : t('pipelines.addTitle')}
      open
      onCancel={onClose}
      onOk={() => void submit()}
      okText={t('common.save')}
      confirmLoading={save.isPending}
      width="min(640px, 95vw)"
      destroyOnHidden
    >
      <Form<ProjectForm>
        form={form}
        layout="vertical"
        initialValues={{
          name: project?.name ?? '',
          repositoryUrl: project?.repositoryUrl ?? '',
          branch: project?.branch ?? 'main',
          thconfig: project?.thconfig ?? 'thconfig',
          scale: project?.scale ?? null,
          username: project?.username ?? '',
          token: '',
          clearToken: false,
          watching: project?.watching ?? true,
        }}
        data-testid="pipeline-form"
      >
        <Form.Item name="name" label={t('pipelines.name')} rules={[{ required: true, whitespace: true }]}>
          <Input maxLength={200} />
        </Form.Item>
        <Form.Item
          name="repositoryUrl"
          label={t('pipelines.repositoryUrl')}
          extra={localRepositories ? t('pipelines.repositoryUrlHintLocal') : t('pipelines.repositoryUrlHint')}
          rules={[{ required: true, whitespace: true }]}
        >
          <Input placeholder="https://git.example.org/club/cave.git" />
        </Form.Item>
        <Flex gap={12} wrap>
          <Form.Item name="branch" label={t('pipelines.branch')} rules={[{ required: true, whitespace: true }]} style={{ flex: 1, minWidth: 160 }}>
            <Input />
          </Form.Item>
          <Form.Item
            name="thconfig"
            label={t('pipelines.thconfig')}
            extra={unusedHint ?? t('pipelines.thconfigHint')}
            rules={[{ required: true, whitespace: true }]}
            style={{ flex: 2, minWidth: 220 }}
          >
            <Input />
          </Form.Item>
        </Flex>
        <Form.Item name="scale" label={t('pipelines.scale')} extra={unusedHint ?? t('pipelines.scaleHint')}>
          <InputNumber min={50} max={100000} prefix="1 :" style={{ width: 200 }} />
        </Form.Item>
        <Flex gap={12} wrap>
          <Form.Item name="username" label={t('pipelines.username')} style={{ flex: 1, minWidth: 160 }}>
            <Input autoComplete="off" />
          </Form.Item>
          <Form.Item
            name="token"
            label={t('pipelines.token')}
            extra={project?.hasToken ? t('pipelines.tokenKept') : t('pipelines.tokenHint')}
            style={{ flex: 2, minWidth: 220 }}
          >
            <Input.Password autoComplete="new-password" />
          </Form.Item>
        </Flex>
        {project?.hasToken && (
          <Form.Item name="clearToken" valuePropName="checked">
            <Checkbox>{t('pipelines.clearToken')}</Checkbox>
          </Form.Item>
        )}
        <Form.Item name="watching" valuePropName="checked" label={t('pipelines.watching')} extra={t('pipelines.watchingHint')}>
          <Switch />
        </Form.Item>
      </Form>
    </Modal>
  );
}
