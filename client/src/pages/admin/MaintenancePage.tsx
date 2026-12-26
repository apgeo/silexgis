// SPDX-License-Identifier: AGPL-3.0-or-later
import { SyncOutlined } from '@ant-design/icons';
import { Alert, App, Card, Flex, Skeleton, Tag, Typography } from 'antd';
import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import Button from '../../components/Button.tsx';
import ReadFailedAlert from '../../components/ReadFailedAlert.tsx';
import { hasAccessAction, useCapabilities } from '../../api/hooks.ts';
import type { ProcessingJob } from '../../api/hooks/imports.ts';
import {
  isMaintenanceSweepKind,
  sweepInProgressJobId,
  useMaintenanceSweeps,
  useStartMaintenanceSweep,
  useSurveyReaderStatus,
  type MaintenanceSweepKind,
} from '../../api/hooks/maintenance.ts';
import KarstnetStatus from './KarstnetStatus.tsx';
import { MAINTENANCE_SWEEP_TEXT_KEYS } from './maintenanceSweeps.ts';

const STATUS_COLOURS: Record<ProcessingJob['status'], string | undefined> = {
  queued: undefined,
  running: 'processing',
  succeeded: 'success',
  failed: 'error',
};

/**
 * The maintenance sweeps: work done when a file arrives, done again over everything the
 * installation already holds — after an upgrade changed that work, or for what arrived before it
 * existed.
 *
 * Seeing the sweeps and how their last runs went needs the right to read jobs; starting one needs
 * the right to run them, the one the server asks for. Each control asks the bar it needs, and the
 * server decides either way. Starting a sweep is not confirmed: like running a terrain build again
 * it destroys nothing, and every sweep passes over the work already waiting, so a second press
 * costs nothing — the server refuses it while one of its kind is under way, and the page then
 * follows that run.
 */
export default function MaintenancePage() {
  const { t } = useTranslation();
  const { data: capabilities } = useCapabilities();
  const canRead = hasAccessAction(capabilities?.domains.jobs, 'read');
  const canRun = hasAccessAction(capabilities?.domains.jobs, 'execute');
  const sweeps = useMaintenanceSweeps(canRead);
  const due = useSurveyReaderStatus(canRead);

  // Nothing is rendered until the answer is in: guessing either way makes a control appear and
  // then vanish, or refuse.
  if (!capabilities) {
    return null;
  }

  if (!canRead) {
    return <Alert type="error" showIcon title={t('admin.forbidden')} style={{ margin: 16 }} />;
  }

  return (
    <Flex vertical gap={16} style={{ padding: 16, maxWidth: 1000 }} data-testid="maintenance-page">
      <Typography.Title level={1} className="page-title-4" style={{ margin: 0 }}>
        <SyncOutlined /> {t('maintenance.title')}
      </Typography.Title>
      <Typography.Paragraph type="secondary" style={{ margin: 0 }}>
        {t('maintenance.intro')}
      </Typography.Paragraph>
      {!canRun && <Alert type="info" showIcon title={t('maintenance.readOnly')} data-testid="maintenance-read-only" />}
      {sweeps.isPending ? (
        <Skeleton active paragraph={{ rows: 6 }} />
      ) : sweeps.isError ? (
        <ReadFailedAlert
          isError
          error={sweeps.error}
          held={false}
          onRetry={() => void sweeps.refetch()}
          title={t('maintenance.loadFailed')}
        />
      ) : (
        sweeps.data
          .filter((sweep) => isMaintenanceSweepKind(sweep.kind))
          .map((sweep) => (
            <SweepCard
              key={sweep.kind}
              kind={sweep.kind as MaintenanceSweepKind}
              latest={sweep.latest ?? null}
              canRun={canRun}
              due={
                sweep.kind === 'survey-leg-dates-backfill' ? (
                  <SurveyDatesDue
                    isError={due.isError}
                    readByOlderReader={due.data?.readByOlderReader}
                    readingQueued={due.data?.readingQueued}
                  />
                ) : sweep.kind === 'karst-reference-backfill' ? (
                  <KarstnetStatus enabled={canRead} />
                ) : null
              }
            />
          ))
      )}
    </Flex>
  );
}

function SweepCard({
  kind,
  latest,
  canRun,
  due,
}: {
  kind: MaintenanceSweepKind;
  latest: ProcessingJob | null;
  canRun: boolean;
  due: ReactNode;
}) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const start = useStartMaintenanceSweep();
  const sweepKey = MAINTENANCE_SWEEP_TEXT_KEYS[kind];
  const underWay = latest?.status === 'queued' || latest?.status === 'running';

  const run = async () => {
    try {
      await start.mutateAsync(kind);
      message.success(t('maintenance.started'));
    } catch (error) {
      // Refused because one is already under way: not a failure, and the list — read again by the
      // mutation either way — now shows the run the refusal named.
      if (sweepInProgressJobId(error) !== undefined) {
        message.info(t('maintenance.alreadyRunning'));
      } else {
        message.error(t('maintenance.startFailed'));
      }
    }
  };

  return (
    <Card
      size="small"
      title={t(`maintenance.sweeps.${sweepKey}.title`)}
      data-testid={`maintenance-sweep-${kind}`}
      extra={
        canRun ? (
          <Button
            type="primary"
            loading={start.isPending}
            disabled={underWay}
            onClick={() => void run()}
            data-testid={`maintenance-run-${kind}`}
          >
            {t('maintenance.run')}
          </Button>
        ) : null
      }
    >
      <Flex vertical gap={8}>
        <Typography.Paragraph style={{ margin: 0 }}>{t(`maintenance.sweeps.${sweepKey}.body`)}</Typography.Paragraph>
        {due}
        <LastRun latest={latest} kind={kind} />
      </Flex>
    </Card>
  );
}

function LastRun({ latest, kind }: { latest: ProcessingJob | null; kind: MaintenanceSweepKind }) {
  const { t, i18n } = useTranslation();
  const when = (value: string | null | undefined) =>
    value ? new Date(value).toLocaleString(i18n.language) : '';

  if (!latest) {
    return (
      <Typography.Text type="secondary" data-testid={`maintenance-last-${kind}`}>
        {t('maintenance.neverRun')}
      </Typography.Text>
    );
  }

  const at =
    latest.status === 'queued'
      ? latest.createdAt
      : latest.status === 'running'
        ? (latest.startedAt ?? latest.createdAt)
        : (latest.completedAt ?? latest.startedAt ?? latest.createdAt);

  return (
    <Flex vertical gap={4} data-testid={`maintenance-last-${kind}`}>
      <span>
        <Typography.Text type="secondary">{t('maintenance.lastRun')} </Typography.Text>
        <Tag color={STATUS_COLOURS[latest.status]}>{t(`maintenance.statuses.${latest.status}`)}</Tag>
        <Typography.Text type="secondary">{when(at)}</Typography.Text>
      </span>
      {latest.status === 'queued' && (
        <Typography.Text type="secondary">
          {latest.error ? t('maintenance.queuedAgain', { error: latest.error }) : t('maintenance.queuedHint')}
        </Typography.Text>
      )}
      {latest.status === 'failed' && latest.error && (
        <Typography.Text type="danger">{latest.error}</Typography.Text>
      )}
    </Flex>
  );
}

/** What the survey-dates sweep has left to do: counts only, never which caves. */
function SurveyDatesDue({
  isError,
  readByOlderReader,
  readingQueued,
}: {
  isError: boolean;
  readByOlderReader: number | undefined;
  readingQueued: number | undefined;
}) {
  const { t } = useTranslation();
  if (isError) {
    return <Typography.Text type="warning">{t('maintenance.dueFailed')}</Typography.Text>;
  }
  if (readByOlderReader === undefined) {
    return null;
  }
  return (
    <Typography.Text strong={readByOlderReader > 0} data-testid="maintenance-due-survey-leg-dates-backfill">
      {readByOlderReader === 0
        ? t('maintenance.dueNone')
        : t('maintenance.due', { count: readByOlderReader, queued: readingQueued ?? 0 })}
    </Typography.Text>
  );
}
