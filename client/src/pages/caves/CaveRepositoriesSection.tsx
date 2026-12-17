// SPDX-License-Identifier: AGPL-3.0-or-later
import { useEffect, useRef, useState } from 'react';
import { App, Card, Checkbox, Flex, Form, Input, InputNumber, Modal, Popconfirm, Switch, Table, Tag, Tooltip, Typography } from 'antd';
import { Link } from 'react-router-dom';
import { useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../api/client.ts';
import {
  queryKeys,
  useBuildPipelineProject,
  useDeletePipelineProject,
  usePipelineProjects,
  usePipelineRuns,
  usePipelineStatus,
  useSavePipelineProject,
  type PipelineProject,
  type PipelineProjectRequest,
  type PipelineRun,
  type PipelineRunStatus,
} from '../../api/hooks.ts';
import Button from '../../components/Button.tsx';
import HiddenTitle from '../../components/a11y/HiddenTitle.tsx';

const STATUS_COLOURS: Record<PipelineRunStatus, string> = {
  queued: 'default',
  running: 'processing',
  succeeded: 'success',
  failed: 'error',
  skipped: 'default',
};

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
                  <Tooltip title={t(`pipelines.errors.${errorKey(project.pollErrorCode)}`, { defaultValue: project.pollErrorCode })}>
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

/** The part of a problem code after its area, which names its sentence: `pipeline.git_auth` → `git_auth`. */
const errorKey = (code: string) => code.slice(code.indexOf('.') + 1);

/**
 * A repository's latest builds, each with its steps and, once it has become one, a link to the
 * version of the survey it made — whose page has the compiler's log and the outputs.
 */
function RunList({ caveId, project }: { caveId: string; project: PipelineProject }) {
  const { t, i18n } = useTranslation();
  const queryClient = useQueryClient();
  const { data: runs } = usePipelineRuns(project.id);

  // A build that ends has added or finished a version of the cave's survey: the surveys card
  // above, which stops asking once its own versions have ended, is told to ask again, and so is
  // the repository's own row, which learns from the first build which survey its versions join.
  const ended = runs?.filter((run) => run.status !== 'queued' && run.status !== 'running').length ?? 0;
  const seen = useRef(ended);
  useEffect(() => {
    if (ended !== seen.current) {
      seen.current = ended;
      void queryClient.invalidateQueries({ queryKey: queryKeys.caveSurveys(caveId) });
      void queryClient.invalidateQueries({ queryKey: queryKeys.pipelineProjects(caveId) });
    }
  }, [ended, caveId, queryClient]);

  return (
    <Table<PipelineRun>
      scroll={{ x: 'max-content' }}
      rowKey="id"
      size="small"
      pagination={false}
      loading={!runs}
      dataSource={runs ?? []}
      locale={{ emptyText: t('pipelines.noRuns') }}
      data-testid={`pipeline-runs-${project.id}`}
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
            <Tag color={STATUS_COLOURS[run.status]} data-testid={`pipeline-run-status-${run.id}`}>
              {t(`pipelines.statuses.${run.status}`)}
            </Tag>
          ),
        },
        {
          title: t('pipelines.steps'),
          render: (_, run) => (
            <Flex gap={4} wrap>
              {run.steps.map((step) => (
                <Tag key={step.stepId} color={STATUS_COLOURS[step.status]}>
                  {t(`pipelines.stepNames.${step.stepId}`, { defaultValue: step.stepId })}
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
                <Typography.Text type="danger">
                  {run.errorMessage ?? t(`pipelines.errors.${errorKey(run.errorCode)}`, { defaultValue: run.errorCode })}
                </Typography.Text>
              )}
              {run.surveyUploadId && project.caveSurveyId && (
                <Link to={`/caves/${caveId}/surveys/${project.caveSurveyId}/uploads/${run.surveyUploadId}`}>
                  {t('pipelines.openVersion')}
                </Link>
              )}
            </Flex>
          ),
        },
      ]}
    />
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
            extra={t('pipelines.thconfigHint')}
            rules={[{ required: true, whitespace: true }]}
            style={{ flex: 2, minWidth: 220 }}
          >
            <Input />
          </Form.Item>
        </Flex>
        <Form.Item name="scale" label={t('pipelines.scale')} extra={t('pipelines.scaleHint')}>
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
