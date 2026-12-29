// SPDX-License-Identifier: AGPL-3.0-or-later
import { ApartmentOutlined } from '@ant-design/icons';
import { Alert, App, Card, Descriptions, Flex, Skeleton, Table, Tabs, Tag, Typography } from 'antd';
import { useSearchParams } from 'react-router';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../api/client.ts';
import {
  hasAccessAction,
  useCapabilities,
  usePipelineAdminBuilds,
  usePipelineQueue,
  useRunPipelineRetention,
  type PipelineAdminBuild,
  type PipelineQueue,
} from '../../api/hooks.ts';
import Button from '../../components/Button.tsx';
import ReadFailedAlert from '../../components/ReadFailedAlert.tsx';
import { formatSize } from '../../components/attachments/fileFormat.ts';
import { useIsFullAdmin } from '../../components/reslinks/permissions.ts';
import { pipelineErrorText } from '../../components/pipelines/pipelineProblems.ts';
import InstallationCharts from '../../components/pipelines/charts/InstallationCharts.tsx';
import PublicSharesAdmin from '../../components/pipelines/admin/PublicSharesAdmin.tsx';
import WebhookEndpointsAdmin from '../../components/pipelines/admin/WebhookEndpointsAdmin.tsx';
import { callingState, WORKER_STATE_COLOURS } from '../../components/pipelines/admin/pipelineWorkerWords.ts';
import {
  COMPILER_MODES,
  CONFINEMENTS,
  CONFINEMENT_SCOPES,
  JOB_LANES,
  SERVICE_STATES,
  STEP_TYPES,
  stageText,
} from '../../components/pipelines/pipelineResources.ts';
import { SCAN_STEP_LABEL_KEYS } from '../../components/surveyUploads/scanSteps.ts';

/** The refusal of a clean-up asked for while one is queued or running. */
const SWEEP_IN_PROGRESS_CODE = 'job.sweep_in_progress';

const STATUS_COLOURS: Record<string, string> = {
  queued: 'default',
  running: 'processing',
  succeeded: 'success',
  failed: 'error',
  skipped: 'default',
  cancelled: 'warning',
};

type Translate = ReturnType<typeof useTranslation>['t'];

const known = <T extends string>(list: readonly T[], value: string): value is T => (list as readonly string[]).includes(value);

/** A step type in words, by its id without the version; the type as the server wrote it where there are none. */
function stepTypeText(stepType: string, t: Translate): string {
  const id = stepType.split('@')[0];
  return known(STEP_TYPES, id) ? t(`pipelines.stepType.${id}`) : stepType;
}

/** A wait in seconds, in the largest unit that reads naturally. */
function formatWait(seconds: number): string {
  if (seconds < 120) return `${seconds} s`;
  if (seconds < 7200) return `${Math.round(seconds / 60)} min`;
  return `${Math.round(seconds / 3600)} h`;
}

/**
 * How the queue and the repository builds stand: the queue's lanes, the build steps and the steps
 * of scans running, the survey compiler, where steps run, and the build store's space and its limits — and, for a full
 * administrator, the builds across every cave with the repositories that take the most space.
 *
 * Reading the queue needs the right to read jobs; it names no cave, repository or person. The
 * builds name both across the installation, so the server gives them to full administrators only,
 * and for anybody else the page says so and does not ask. Cleaning up now needs the right to run
 * jobs. The queue is asked again every five seconds while the page is shown, and not after a
 * refusal.
 *
 * Its second tab, `?tab=charts`, draws the builds of a period and what they used. Its third, the
 * outside addresses repositories tell about their builds, is for readers of the
 * settings; `?tab=webhooks` opens it. Its fourth, the public shares of build outputs — those waiting
 * to be opened, and withdrawing them all — is for full administrators only; `?tab=shares` opens it.
 */
export default function PipelineQueuePage() {
  const { t } = useTranslation();
  const { data: capabilities } = useCapabilities();
  const [params, setParams] = useSearchParams();
  const canRead = hasAccessAction(capabilities?.domains.jobs, 'read');
  const canRun = hasAccessAction(capabilities?.domains.jobs, 'execute');
  const canReadSettings = hasAccessAction(capabilities?.domains.settings, 'read');
  const isFullAdmin = useIsFullAdmin();

  if (!capabilities) {
    return null;
  }

  // The tabs this caller may open, in their order; an address naming another opens the first.
  const tabs = [canRead && 'queue', canRead && 'charts', canReadSettings && 'webhooks', isFullAdmin && 'shares'].filter(
    (key): key is string => typeof key === 'string',
  );
  if (tabs.length === 0) {
    return <Alert type="error" showIcon title={t('admin.forbidden')} style={{ margin: 16 }} />;
  }

  const asked = params.get('tab');
  const tab = asked !== null && tabs.includes(asked) ? asked : tabs[0]!;
  return (
    <Flex vertical gap={16} style={{ padding: 16, maxWidth: 1200 }} data-testid="pipeline-queue-page">
      <Typography.Title level={1} className="page-title-4" style={{ margin: 0 }}>
        <ApartmentOutlined /> {t('admin.pipelines.title')}
      </Typography.Title>
      <Tabs
        activeKey={tab}
        onChange={(key) => setParams(key === tabs[0] ? {} : { tab: key }, { replace: true })}
        destroyOnHidden
        items={[
          ...(canRead
            ? [
                { key: 'queue', label: t('admin.pipelines.tabs.queue'), children: <QueueView canRun={canRun} isFullAdmin={isFullAdmin} /> },
                { key: 'charts', label: t('admin.pipelines.tabs.charts'), children: <InstallationCharts /> },
              ]
            : []),
          ...(canReadSettings
            ? [
                {
                  key: 'webhooks',
                  label: t('admin.pipelines.tabs.webhooks'),
                  children: (
                    <WebhookEndpointsAdmin
                      canWrite={hasAccessAction(capabilities.domains.settings, 'write')}
                      canExecute={hasAccessAction(capabilities.domains.settings, 'execute')}
                    />
                  ),
                },
              ]
            : []),
          ...(isFullAdmin ? [{ key: 'shares', label: t('admin.pipelines.shares.title'), children: <PublicSharesAdmin /> }] : []),
        ]}
      />
    </Flex>
  );
}

function QueueView({ canRun, isFullAdmin }: { canRun: boolean; isFullAdmin: boolean }) {
  const { t } = useTranslation();
  const queue = usePipelineQueue();

  return (
    <Flex vertical gap={16}>
      <Typography.Paragraph type="secondary" style={{ margin: 0 }}>
        {t('admin.pipelines.intro')}
      </Typography.Paragraph>
      {queue.isPending ? (
        <Skeleton active paragraph={{ rows: 8 }} />
      ) : queue.isError ? (
        <ReadFailedAlert
          isError
          error={queue.error}
          held={false}
          onRetry={() => void queue.refetch()}
          title={t('admin.pipelines.loadFailed')}
        />
      ) : (
        <>
          {!queue.data.enabled && (
            <Alert type="info" showIcon title={t('admin.pipelines.off')} data-testid="pipeline-queue-off" />
          )}
          <LanesPanel queue={queue.data} />
          <CompilerPanel queue={queue.data} />
          <StorePanel queue={queue.data} canRun={canRun} />
          {queue.data.enabled && <BuildsPanel isFullAdmin={isFullAdmin} />}
        </>
      )}
    </Flex>
  );
}

function LanesPanel({ queue }: { queue: PipelineQueue }) {
  const { t, i18n } = useTranslation();
  return (
    <Card size="small" title={t('admin.pipelines.lanes')} data-testid="pipeline-queue-lanes">
      <Flex vertical gap={12}>
        <Table
          size="small"
          rowKey="lane"
          pagination={false}
          scroll={{ x: 'max-content' }}
          dataSource={queue.lanes}
          columns={[
            {
              title: t('admin.pipelines.laneHeading'),
              render: (_, lane) => (known(JOB_LANES, lane.lane) ? t(`admin.pipelines.lane.${lane.lane}`) : lane.lane),
            },
            { title: t('admin.pipelines.queued'), dataIndex: 'queued' },
            { title: t('admin.pipelines.running'), dataIndex: 'running' },
            {
              title: t('admin.pipelines.oldestQueued'),
              render: (_, lane) => (lane.oldestQueuedSeconds == null ? '—' : formatWait(lane.oldestQueuedSeconds)),
            },
            {
              title: t('admin.pipelines.failedLastDay'),
              render: (_, lane) =>
                lane.failedLastDay > 0 ? <Tag color="error">{lane.failedLastDay}</Tag> : lane.failedLastDay,
            },
          ]}
        />
        <Typography.Text>
          {t('admin.pipelines.stepWorkers')}: <Typography.Text strong>{queue.stepWorkers}</Typography.Text>
        </Typography.Text>
        {/* Only where steps may go to build workers: such a step takes none of the places above. */}
        {queue.stepsElsewhere != null && (
          <Typography.Text data-testid="pipeline-queue-steps-elsewhere">
            {t('admin.pipelines.stepsElsewhere')}: <Typography.Text strong>{queue.stepsElsewhere}</Typography.Text>
          </Typography.Text>
        )}
        <Typography.Text strong>{t('admin.pipelines.runningSteps')}</Typography.Text>
        <Table
          size="small"
          rowKey="jobId"
          pagination={false}
          scroll={{ x: 'max-content' }}
          dataSource={queue.runningSteps}
          locale={{ emptyText: t('admin.pipelines.noRunningSteps') }}
          data-testid="pipeline-queue-running-steps"
          columns={[
            { title: t('admin.pipelines.job'), dataIndex: 'jobId' },
            { title: t('admin.pipelines.stepType'), render: (_, step) => stepTypeText(step.stepType, t) },
            { title: t('admin.pipelines.attempt'), dataIndex: 'attempt' },
            {
              title: t('admin.pipelines.started'),
              render: (_, step) => new Date(step.startedAt).toLocaleString(i18n.language),
            },
            {
              title: t('admin.pipelines.stage'),
              render: (_, step) => {
                const stage = stageText(step.progressCode, null, t);
                const fraction = step.progressFraction == null ? null : `${Math.round(step.progressFraction * 100)} %`;
                return [stage, fraction].filter(Boolean).join(' · ') || '—';
              },
            },
          ]}
        />
        <Typography.Text strong>{t('admin.pipelines.runningScanSteps')}</Typography.Text>
        <Table
          size="small"
          rowKey="jobId"
          pagination={false}
          scroll={{ x: 'max-content' }}
          dataSource={queue.runningScanSteps}
          locale={{ emptyText: t('admin.pipelines.noRunningScanSteps') }}
          data-testid="pipeline-queue-running-scan-steps"
          columns={[
            { title: t('admin.pipelines.job'), dataIndex: 'jobId' },
            {
              title: t('admin.pipelines.stepType'),
              render: (_, step) => {
                const words = SCAN_STEP_LABEL_KEYS[step.stepId];
                return words ? t(words) : step.stepId;
              },
            },
            { title: t('admin.pipelines.attempt'), dataIndex: 'attempt' },
            {
              title: t('admin.pipelines.started'),
              render: (_, step) => new Date(step.startedAt).toLocaleString(i18n.language),
            },
          ]}
        />
      </Flex>
    </Card>
  );
}

function CompilerPanel({ queue }: { queue: PipelineQueue }) {
  const { t } = useTranslation();
  const compiler = queue.compiler;
  const yesNo = (value: boolean) => (value ? t('admin.pipelines.yes') : t('admin.pipelines.no'));
  const serviceState =
    compiler.serviceState == null
      ? null
      : known(SERVICE_STATES, compiler.serviceState)
        ? t(`admin.pipelines.serviceState.${compiler.serviceState}`)
        : compiler.serviceState;
  return (
    <Card size="small" title={t('admin.pipelines.compiler')} data-testid="pipeline-queue-compiler">
      <Flex vertical gap={12}>
        {!compiler.available && serviceState === null && queue.workers.length === 0 && (
          <Alert type="warning" showIcon title={t('admin.pipelines.noCompiler')} data-testid="pipeline-queue-no-compiler" />
        )}
        {!compiler.available && serviceState === null && queue.workers.length > 0 && (
          <Alert type="info" showIcon title={t('admin.pipelines.workersCompile')} data-testid="pipeline-queue-workers-compile" />
        )}
        {!compiler.available && serviceState !== null && (
          <Alert
            type="warning"
            showIcon
            title={t('admin.pipelines.serviceNotAnswering')}
            description={serviceState}
            data-testid="pipeline-queue-service-not-answering"
          />
        )}
        {compiler.available && !compiler.launcher && !compiler.isolatesCompiles && (
          <Alert type="info" showIcon title={t('admin.pipelines.launcherNeeded')} data-testid="pipeline-queue-launcher-needed" />
        )}
        <Descriptions
          size="small"
          column={{ xs: 1, md: 2 }}
          items={[
            {
              key: 'mode',
              label: t('admin.pipelines.compilerMode'),
              children: known(COMPILER_MODES, compiler.mode) ? t(`admin.pipelines.mode.${compiler.mode}`) : compiler.mode,
            },
            ...(serviceState === null
              ? []
              : [
                  {
                    key: 'serviceState',
                    label: t('admin.pipelines.serviceStateLabel'),
                    children:
                      compiler.serviceStateAgeSeconds == null
                        ? serviceState
                        : t('admin.pipelines.serviceStateAge', { state: serviceState, seconds: compiler.serviceStateAgeSeconds }),
                  },
                ]),
            { key: 'version', label: t('admin.pipelines.compilerVersion'), children: compiler.version ?? '—' },
            {
              key: 'environment',
              label: t('admin.pipelines.environment'),
              children: compiler.environment ? <Typography.Text code>{compiler.environment.slice(0, 16)}</Typography.Text> : '—',
            },
            {
              key: 'confinement',
              label: t('admin.pipelines.confinementLabel'),
              children: (
                <>
                  {known(CONFINEMENTS, compiler.confinement)
                    ? t(`admin.pipelines.confinement.${compiler.confinement}`)
                    : compiler.confinement}
                  {compiler.landlockAbi != null && ` (ABI ${compiler.landlockAbi})`}
                  {compiler.scopes.length > 0 &&
                    ` · ${compiler.scopes.map((scope) => (known(CONFINEMENT_SCOPES, scope) ? t(`admin.pipelines.scope.${scope}`) : scope)).join(', ')}`}
                </>
              ),
            },
            { key: 'launcher', label: t('admin.pipelines.launcher'), children: yesNo(compiler.launcher) },
            { key: 'isolates', label: t('admin.pipelines.isolatesCompiles'), children: yesNo(compiler.isolatesCompiles) },
            { key: 'pathMode', label: t('admin.pipelines.pathMode'), children: yesNo(compiler.pathMode) },
            { key: 'slots', label: t('admin.pipelines.slots'), children: compiler.slots },
            {
              key: 'turns',
              label: t('admin.pipelines.turns'),
              children: `${compiler.turnsInUse} / ${compiler.turns}`,
            },
            { key: 'waiting', label: t('admin.pipelines.turnsWaiting'), children: compiler.turnsWaiting },
          ]}
        />
        <Typography.Text strong>{t('admin.pipelines.runners')}</Typography.Text>
        <Table
          size="small"
          rowKey="name"
          pagination={false}
          scroll={{ x: 'max-content' }}
          dataSource={queue.runners}
          data-testid="pipeline-queue-runners"
          columns={[
            { title: t('admin.pipelines.runner'), dataIndex: 'name' },
            { title: t('admin.pipelines.confined'), render: (_, r) => yesNo(r.confined) },
            { title: t('admin.pipelines.perJobIsolation'), render: (_, r) => yesNo(r.perJobIsolation) },
            { title: t('admin.pipelines.resourceLimits'), render: (_, r) => yesNo(r.resourceLimits) },
            { title: t('admin.pipelines.resourceMetrics'), render: (_, r) => yesNo(r.resourceMetrics) },
            { title: t('admin.pipelines.networkIsolation'), render: (_, r) => yesNo(r.networkIsolation) },
            { title: t('admin.pipelines.inputProtection'), dataIndex: 'inputProtection' },
            { title: t('admin.pipelines.toolVersion'), render: (_, r) => r.toolVersion ?? '—' },
          ]}
        />
        {/* The machines a build's compile may run on besides, in no more than what this page's
            readers may know of them: which they are, whether they are there, and what they hold. */}
        {queue.workers.length > 0 && (
          <>
            <Typography.Text strong>{t('admin.pipelines.workers')}</Typography.Text>
            <Table
              size="small"
              rowKey="name"
              pagination={false}
              scroll={{ x: 'max-content' }}
              dataSource={queue.workers}
              data-testid="pipeline-queue-workers"
              columns={[
                { title: t('admin.pipelines.workerName'), dataIndex: 'name' },
                {
                  title: t('admin.pipelines.workerState'),
                  render: (_, worker) => {
                    const state = callingState(worker);
                    return <Tag color={WORKER_STATE_COLOURS[state]}>{t(`pipelineWorkers.states.${state}`)}</Tag>;
                  },
                },
                { title: t('admin.pipelines.workerHolding'), render: (_, worker) => `${worker.holding} / ${worker.maxConcurrent}` },
              ]}
            />
          </>
        )}
      </Flex>
    </Card>
  );
}

function StorePanel({ queue, canRun }: { queue: PipelineQueue; canRun: boolean }) {
  const { t, i18n } = useTranslation();
  const { message } = App.useApp();
  const collect = useRunPipelineRetention();
  const store = queue.store;
  const cap = (bytes: number) => (bytes > 0 ? formatSize(bytes) : t('admin.pipelines.noCap'));
  const underWay = store.lastRetentionStatus === 'queued' || store.lastRetentionStatus === 'running';

  const run = async () => {
    try {
      await collect.mutateAsync();
      message.success(t('admin.pipelines.collectQueued'));
    } catch (error) {
      if (error instanceof ApiError && error.code === SWEEP_IN_PROGRESS_CODE) {
        message.info(t('admin.pipelines.collectInProgress'));
      } else {
        message.error(t('admin.pipelines.collectFailed'));
      }
    }
  };

  return (
    <Card
      size="small"
      title={t('admin.pipelines.store')}
      data-testid="pipeline-queue-store"
      extra={
        canRun && queue.enabled ? (
          <Button loading={collect.isPending} disabled={underWay} onClick={() => void run()} data-testid="pipeline-collect-now">
            {t('admin.pipelines.collectNow')}
          </Button>
        ) : null
      }
    >
      <Flex vertical gap={8}>
        <Descriptions
          size="small"
          column={{ xs: 1, md: 2 }}
          items={[
            { key: 'named', label: t('admin.pipelines.storeNamed'), children: formatSize(store.namedBytes) },
            { key: 'free', label: t('admin.pipelines.storeFree'), children: formatSize(store.freeBytes) },
            { key: 'min', label: t('admin.pipelines.minFree'), children: formatSize(store.minFreeBytes) },
            { key: 'cap', label: t('admin.pipelines.storeCap'), children: cap(store.storeMaxBytes) },
            { key: 'project', label: t('admin.pipelines.projectCap'), children: cap(store.projectStoreMaxBytes) },
            {
              key: 'last',
              label: t('admin.pipelines.lastRetention'),
              children: store.lastRetentionStatus ? (
                <span data-testid="pipeline-last-retention">
                  <Tag color={STATUS_COLOURS[store.lastRetentionStatus]}>
                    {t(`maintenance.statuses.${store.lastRetentionStatus}`, { defaultValue: store.lastRetentionStatus })}
                  </Tag>
                  {store.lastRetentionAt && new Date(store.lastRetentionAt).toLocaleString(i18n.language)}
                </span>
              ) : (
                t('admin.pipelines.neverCollected')
              ),
            },
          ]}
        />
        <Typography.Text type="secondary">{t('admin.pipelines.storeFullNotice')}</Typography.Text>
      </Flex>
    </Card>
  );
}

/** A build's cave by its name, marked when the cave has been deleted and its builds stay. */
function CaveName({ name, deleted }: { name: string | null | undefined; deleted: boolean }) {
  const { t } = useTranslation();
  return (
    <Flex gap={4} align="center" wrap>
      <span>{name ?? '—'}</span>
      {deleted && <Tag data-testid="pipeline-build-cave-deleted">{t('admin.pipelines.caveDeleted')}</Tag>}
    </Flex>
  );
}

function BuildsPanel({ isFullAdmin }: { isFullAdmin: boolean }) {
  const { t, i18n } = useTranslation();
  const builds = usePipelineAdminBuilds(isFullAdmin);

  if (!isFullAdmin) {
    return (
      <Card size="small" title={t('admin.pipelines.builds')}>
        <Typography.Text type="secondary" data-testid="pipeline-builds-full-admins">
          {t('admin.pipelines.onlyFullAdmins')}
        </Typography.Text>
      </Card>
    );
  }

  const when = (value: string | null | undefined) => (value ? new Date(value).toLocaleString(i18n.language) : '—');
  const columns = [
    { title: t('admin.pipelines.repository'), render: (_: unknown, b: PipelineAdminBuild) => b.projectName },
    {
      title: t('admin.pipelines.cave'),
      render: (_: unknown, b: PipelineAdminBuild) => <CaveName name={b.caveName} deleted={b.caveDeleted} />,
    },
    {
      title: t('admin.pipelines.status'),
      render: (_: unknown, b: PipelineAdminBuild) => (
        <Tag color={STATUS_COLOURS[b.status]}>{t(`pipelines.statuses.${b.status}`)}</Tag>
      ),
    },
    { title: t('admin.pipelines.trigger'), render: (_: unknown, b: PipelineAdminBuild) => t(`pipelines.triggers.${b.trigger}`) },
    {
      title: t('admin.pipelines.currentStep'),
      render: (_: unknown, b: PipelineAdminBuild) => (b.currentStepType ? stepTypeText(b.currentStepType, t) : '—'),
    },
    { title: t('admin.pipelines.created'), render: (_: unknown, b: PipelineAdminBuild) => when(b.createdAt) },
    { title: t('admin.pipelines.finished'), render: (_: unknown, b: PipelineAdminBuild) => when(b.finishedAt) },
    {
      title: t('admin.pipelines.error'),
      render: (_: unknown, b: PipelineAdminBuild) =>
        b.errorCode ? <Typography.Text type="danger">{pipelineErrorText(b.errorCode, null, t)}</Typography.Text> : '—',
    },
    // Only where a collector is told of builds; without one no build has a trace.
    ...([...(builds.data?.active ?? []), ...(builds.data?.recent ?? [])].some((b) => b.traceId)
      ? [
          {
            title: t('admin.pipelines.trace'),
            render: (_: unknown, b: PipelineAdminBuild) =>
              b.traceId ? (
                <Typography.Text code copyable={{ text: b.traceId }}>
                  {b.traceId.slice(0, 8)}
                </Typography.Text>
              ) : (
                '—'
              ),
          },
        ]
      : []),
  ];

  return (
    <Card size="small" title={t('admin.pipelines.builds')} data-testid="pipeline-queue-builds">
      {builds.isError ? (
        <Typography.Text type="danger">{t('admin.pipelines.buildsFailed')}</Typography.Text>
      ) : !builds.data ? (
        <Skeleton active paragraph={{ rows: 4 }} />
      ) : (
        <Flex vertical gap={12}>
          <Typography.Text strong>{t('admin.pipelines.buildsActive')}</Typography.Text>
          <Table
            size="small"
            rowKey="runId"
            pagination={false}
            scroll={{ x: 'max-content' }}
            dataSource={builds.data.active}
            locale={{ emptyText: t('admin.pipelines.buildsNone') }}
            columns={columns}
            data-testid="pipeline-builds-active"
          />
          <Typography.Text strong>{t('admin.pipelines.buildsRecent')}</Typography.Text>
          <Table
            size="small"
            rowKey="runId"
            pagination={{ pageSize: 10, hideOnSinglePage: true }}
            scroll={{ x: 'max-content' }}
            dataSource={builds.data.recent}
            locale={{ emptyText: t('admin.pipelines.buildsNone') }}
            columns={columns}
            data-testid="pipeline-builds-recent"
          />
          <Typography.Text strong>{t('admin.pipelines.largest')}</Typography.Text>
          <Table
            size="small"
            rowKey="projectId"
            pagination={false}
            scroll={{ x: 'max-content' }}
            dataSource={builds.data.largest}
            locale={{ emptyText: t('admin.pipelines.buildsNone') }}
            data-testid="pipeline-builds-largest"
            columns={[
              { title: t('admin.pipelines.repository'), dataIndex: 'projectName' },
              { title: t('admin.pipelines.cave'), render: (_, p) => <CaveName name={p.caveName} deleted={p.caveDeleted} /> },
              { title: t('admin.pipelines.size'), render: (_, p) => formatSize(p.storeBytes) },
              {
                title: t('admin.pipelines.limit'),
                render: (_, p) => (
                  <Flex gap={4} align="center" data-testid={`pipeline-builds-limit-${p.projectId}`}>
                    {p.storeLimitBytes != null ? formatSize(p.storeLimitBytes) : t('admin.pipelines.noCap')}
                    {p.storeMaxBytes != null && <Tag>{t('admin.pipelines.ownLimit')}</Tag>}
                  </Flex>
                ),
              },
              { title: t('admin.pipelines.runs'), dataIndex: 'runs' },
              { title: t('admin.pipelines.keptRuns'), dataIndex: 'keptRuns' },
            ]}
          />
        </Flex>
      )}
    </Card>
  );
}
