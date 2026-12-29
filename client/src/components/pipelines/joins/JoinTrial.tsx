// SPDX-License-Identifier: AGPL-3.0-or-later
import type { ReactNode } from 'react';
import { Alert, App, Card, Flex, Skeleton, Table, Tag, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router-dom';
import {
  JOIN_BUSY_CODE,
  usePipelineJoinComparison,
  useTryPipelineJoin,
  type JoinFigures,
  type JoinLoop,
  type PipelineJoin,
  type PipelineJoinComparison,
} from '../../../api/hooks.ts';
import { formatFigure } from '../../../i18n/numberFormat.ts';
import Button from '../../Button.tsx';
import { pipelineErrorText } from '../pipelineProblems.ts';
import BuildFirstButton from './BuildFirstButton.tsx';
import { isRepositoryChanged, joinRefusalText, joinRequestErrorText, remarkText } from './joinTexts.ts';

/** The remarks no figure can stand in for: nothing tells a wrong station from the right one. At most one is made. */
const UNPROVEN_CODES = ['join.one_tie', 'join.no_new_loops', 'join.loops_unknown'];

/**
 * The trial build of a join and what its figures say beside the project's own.
 *
 * <code>held</code> keeps the button off while what the person sees is not what the server has
 * checked: a change is still on its way, or the place has to be chosen first.
 */
export default function JoinTrial({
  join,
  held,
  model,
  onRepositoryChanged,
}: {
  join: PipelineJoin;
  held: boolean;
  model?: ReactNode;
  /** The page says it, with the way out beside it. */
  onRepositoryChanged: () => void;
}) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const attempt = useTryPipelineJoin(join.id);
  const trial = join.trial;
  const under = trial?.status === 'queued' || trial?.status === 'running';
  const busy = join.cannotTryCode === JOIN_BUSY_CODE;
  const compared = join.before?.sameCommit === true;

  const start = async () => {
    try {
      await attempt.mutateAsync();
    } catch (error) {
      if (isRepositoryChanged(error)) {
        onRepositoryChanged();
      } else {
        message.error(joinRequestErrorText(error, t));
      }
    }
  };

  return (
    <Card size="small" title={t('pipelineJoin.trialTitle')} data-testid="join-trial">
      <Flex vertical gap={12}>
        <Typography.Text type="secondary">{t('pipelineJoin.trialExplain')}</Typography.Text>
        {!compared && join.commit !== null && (
          <Alert
            type="info"
            showIcon
            title={t('pipelineJoin.noBefore')}
            data-testid="join-no-before"
            action={<BuildFirstButton join={join} testId="join-build-first" />}
          />
        )}
        <Flex gap={8} align="center" wrap>
          <Button type="primary" disabled={!join.canTry || held} loading={attempt.isPending || under} onClick={() => void start()} data-testid="join-try">
            {t(trial === null ? 'pipelineJoin.try' : 'pipelineJoin.tryAgain')}
          </Button>
          {!under && !join.canTry && join.cannotTryCode !== null && (
            <Typography.Text type="secondary" data-testid="join-cannot-try">
              {busy ? t('pipelineJoin.busyWaiting') : joinRefusalText(join.cannotTryCode, t)}
            </Typography.Text>
          )}
        </Flex>
        {trial !== null && (
          <Flex gap={8} align="center" wrap>
            <Typography.Text role="status" data-testid="join-trial-state">
              {trialText(trial, t)}
            </Typography.Text>
            {/* The builds are listed with the cave's repositories, where a trial's steps and log are. */}
            <Link to={`/caves/${join.caveId}#repositories`}>{t('pipelineJoin.trialBuilds')}</Link>
          </Flex>
        )}
        {trial !== null && (!trial.current || held) && !under && (
          <Alert type="warning" showIcon title={t('pipelineJoin.trialOutdated')} data-testid="join-trial-outdated" />
        )}
        {trial?.status === 'succeeded' && (
          <>
            <Comparison join={join} trialRunId={trial.runId} />
            {model}
          </>
        )}
      </Flex>
    </Card>
  );
}

type Translate = ReturnType<typeof useTranslation>['t'];

function trialText(trial: NonNullable<PipelineJoin['trial']>, t: Translate): string {
  switch (trial.status) {
    case 'queued':
      return t('pipelineJoin.trialQueued');
    case 'running':
      return t('pipelineJoin.trialRunning');
    case 'succeeded':
      return t('pipelineJoin.trialSucceeded');
    case 'failed':
      return t('pipelineJoin.trialFailed', { reason: pipelineErrorText(trial.errorCode ?? 'pipeline.failed', null, t) });
    default:
      return t('pipelineJoin.trialCancelled');
  }
}

function Comparison({ join, trialRunId }: { join: PipelineJoin; trialRunId: string }) {
  const { t } = useTranslation();
  const { data, isError, isPending } = usePipelineJoinComparison(join.id, trialRunId, join.before?.sameCommit ? join.before.runId : null);
  if (isPending) {
    return <Skeleton active paragraph={{ rows: 4 }} title={false} />;
  }
  if (isError || data.figures === null) {
    return <Alert type="error" showIcon title={t('pipelineJoin.compareFailed')} />;
  }
  return <ComparisonFigures figures={data.figures} />;
}

export function ComparisonFigures({ figures }: { figures: NonNullable<PipelineJoinComparison['figures']> }) {
  const { t, i18n } = useTranslation();
  const metres = (value: number | null | undefined) => (value == null ? '—' : `${formatFigure(value, i18n.language)} m`);
  const percent = (value: number | null | undefined) => (value == null ? '—' : `${formatFigure(value, i18n.language, 2)} %`);
  const count = (value: number | null | undefined) => formatFigure(value, i18n.language, 0);
  const row = (key: string, label: string, of: (side: JoinFigures) => string) => ({
    key,
    label,
    project: figures.project ? of(figures.project) : '—',
    added: figures.newSurvey ? of(figures.newSurvey) : '—',
    joined: figures.joined ? of(figures.joined) : '—',
  });
  const unproven = figures.remarks.find((remark) => UNPROVEN_CODES.includes(remark.code));
  const others = figures.remarks.filter((remark) => remark !== unproven);

  return (
    <Flex vertical gap={12} data-testid="join-comparison">
      {/* The one thing no figure below can show, so it stands above them and is never folded away. */}
      {unproven && <Alert type="warning" showIcon title={remarkText(unproven, t, i18n.language)} data-testid={`join-remark-${unproven.code}`} />}
      {others.map((remark) => (
        <Alert
          key={remark.code}
          type={remark.code === 'join.new_loops' ? 'success' : 'warning'}
          showIcon
          title={remarkText(remark, t, i18n.language)}
          data-testid={`join-remark-${remark.code}`}
        />
      ))}
      <Table
        size="small"
        pagination={false}
        scroll={{ x: 'max-content' }}
        title={() => t('pipelineJoin.compareTitle')}
        data-testid="join-figures"
        dataSource={[
          row('length', t('pipelineJoin.figureLength'), (side) => metres(side.lengthM)),
          row('depth', t('pipelineJoin.figureDepth'), (side) => metres(side.depthM)),
          row('loops', t('pipelineJoin.figureLoops'), (side) => count(side.loops)),
          row('error', t('pipelineJoin.figureLoopError'), (side) => percent(side.averageLoopErrorPercent)),
          row('pieces', t('pipelineJoin.figurePieces'), (side) => count(side.pieces)),
        ]}
        columns={[
          { title: t('pipelineJoin.compareFigure'), dataIndex: 'label', rowScope: 'row' },
          { title: t('pipelineJoin.compareProject'), dataIndex: 'project', align: 'right' },
          { title: t('pipelineJoin.compareNew'), dataIndex: 'added', align: 'right' },
          { title: t('pipelineJoin.compareJoined'), dataIndex: 'joined', align: 'right' },
        ]}
      />
      <Flex gap={24} wrap data-testid="join-loops">
        <Loops title={t('pipelineJoin.loopsBefore')} loops={figures.loopsBefore} />
        <Loops title={t('pipelineJoin.loopsAfter')} loops={figures.loopsAfter} />
      </Flex>
    </Flex>
  );
}

function Loops({ title, loops }: { title: string; loops: JoinLoop[] }) {
  const { t, i18n } = useTranslation();
  const figure = (value: number, decimals: number) => formatFigure(value, i18n.language, decimals);
  return (
    <Flex vertical gap={4} style={{ flex: '1 1 260px', minWidth: 0 }}>
      <Typography.Text strong>{title}</Typography.Text>
      {loops.length === 0 ? (
        <Typography.Text type="secondary">{t('pipelineJoin.loopsNone')}</Typography.Text>
      ) : (
        <ol style={{ margin: 0, paddingInlineStart: 20 }}>
          {loops.map((loop, index) => (
            <li key={index} style={{ overflowWrap: 'anywhere' }}>
              <Tag>{t('pipelineJoin.loopLine', { percent: figure(loop.errorPercent, 2), error: figure(loop.errorM, 2), length: figure(loop.lengthM, 1) })}</Tag>
              <Typography.Text type="secondary">{loop.stations}</Typography.Text>
            </li>
          ))}
        </ol>
      )}
    </Flex>
  );
}
