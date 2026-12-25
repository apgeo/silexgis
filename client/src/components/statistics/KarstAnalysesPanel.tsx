// SPDX-License-Identifier: AGPL-3.0-or-later
import { useState } from 'react';
import { App, Card, Popconfirm, Tag, Typography } from 'antd';
import { useTranslation } from 'react-i18next';

import {
  karstAnalysisIsBusy,
  useDeleteKarstAnalysis,
  useKarstAnalyses,
  type KarstAnalysis,
} from '../../api/hooks.ts';
import { formatFigure, formatSignificant } from '../../i18n/numberFormat.ts';
import Button from '../Button.tsx';
import List from '../List.tsx';
import KarstAnalysisCurveChart from './KarstAnalysisCurveChart.tsx';
import KarstAnalysisForm from './KarstAnalysisForm.tsx';
import StatisticsCardReadFailed from './StatisticsCardReadFailed.tsx';

const FAILURES = [
  'karstnet.too_few_points',
  'karstnet.no_trend',
  'karstnet.leg_without_length',
  'karstnet.station_not_in_network',
  'karstnet.stations_not_connected',
  'karstnet.same_place',
  'karstnet.time_limit',
  'karstnet.no_worker',
  'karstnet.too_large',
];

const STATUS_COLOUR = { queued: 'default', running: 'processing', ready: 'success', failed: 'warning' } as const;

/**
 * The slower figures of a cave's passage network, computed on request by the karstnet worker.
 *
 * Shown to everyone who may read the cave, and only where there is something to show: a cave with a
 * measured network, in an installation that runs the worker or holds results from when it did.
 */
export default function KarstAnalysesPanel({ caveId }: { caveId: string }) {
  const { t } = useTranslation();
  const { data, isError, error, refetch } = useKarstAnalyses(caveId);
  const [asking, setAsking] = useState(false);

  if (isError) {
    return (
      <StatisticsCardReadFailed title={t('statistics.analyses.title')} error={error} onRetry={refetch} testId="karst-analyses-read-failed" />
    );
  }
  if (!data?.measured || (!data.mayRun && data.analyses.length === 0)) return null;

  return (
    <Card
      size="small"
      title={t('statistics.analyses.title')}
      style={{ marginTop: 16 }}
      data-testid="karst-analyses"
      extra={
        data.mayRun && (
          <Button size="small" onClick={() => setAsking(true)} data-testid="karst-analysis-new">
            {t('statistics.analyses.start')}
          </Button>
        )
      }
    >
      <Typography.Paragraph type="secondary">
        {t(data.enabled ? 'statistics.analyses.intro' : 'statistics.analyses.disabled')}
      </Typography.Paragraph>
      {data.enabled && !data.workerRunning && (
        <Typography.Paragraph type="warning" data-testid="karst-analyses-away">
          {t('statistics.analyses.away')}
        </Typography.Paragraph>
      )}
      <List
        size="small"
        dataSource={data.analyses}
        locale={{ emptyText: t('statistics.analyses.none') }}
        renderItem={(analysis) => <AnalysisRow key={analysis.id} caveId={caveId} analysis={analysis} />}
      />
      {asking && <KarstAnalysisForm caveId={caveId} data={data} onClose={() => setAsking(false)} />}
    </Card>
  );
}

function AnalysisRow({ caveId, analysis }: { caveId: string; analysis: KarstAnalysis }) {
  const { t, i18n } = useTranslation();
  const { message } = App.useApp();
  const remove = useDeleteKarstAnalysis(caveId);
  const [curveShown, setCurveShown] = useState(false);
  const { kind, parameters, result } = analysis;
  const busy = karstAnalysisIsBusy(analysis);
  const figure = (value: number | null | undefined, decimals: number) => formatFigure(value, i18n.language, decimals);

  const asked = [
    kind === 'equivalent-conductance'
      ? parameters.fromStation && parameters.toStation
        ? t('statistics.analyses.between', { from: parameters.fromStation, to: parameters.toStation })
        : t('statistics.analyses.betweenHidden')
      : null,
    ...(['maxRadius', 'walks', 'pairs', 'seed'] as const).map((name) =>
      typeof parameters[name] === 'number' ? `${t(`statistics.analyses.${name}`)}: ${figure(parameters[name], 0)}` : null,
    ),
    parameters.conductance
      ? `${t('statistics.analyses.conductance')} ${t(`statistics.analyses.conductanceOption.${parameters.conductance}`)}`
      : null,
  ].filter((part) => part !== null);

  const failure = FAILURES.includes(analysis.failureCode ?? '') ? analysis.failureCode!.replace('.', '_') : 'other';

  return (
    <List.Item
      data-testid={`karst-analysis-${kind}`}
      actions={[
        result?.curve && (
          <Button key="curve" type="link" size="small" aria-expanded={curveShown} onClick={() => setCurveShown(!curveShown)}>
            {t(curveShown ? 'statistics.analyses.hideCurve' : 'statistics.analyses.showCurve')}
          </Button>
        ),
        analysis.mayDelete && (
          <Popconfirm
            key="delete"
            title={t(busy ? 'statistics.analyses.cancelConfirm' : 'statistics.analyses.deleteConfirm')}
            okText={t(busy ? 'statistics.analyses.cancelRun' : 'statistics.analyses.delete')}
            cancelText={t('common.cancel')}
            onConfirm={() => remove.mutateAsync(analysis.id).catch(() => void message.error(t('statistics.analyses.deleteFailed')))}
          >
            <Button type="link" danger size="small">
              {t(busy ? 'statistics.analyses.cancelRun' : 'statistics.analyses.delete')}
            </Button>
          </Popconfirm>
        ),
      ].filter(Boolean)}
    >
      <div style={{ width: '100%' }}>
        <Typography.Text strong>{t(`statistics.analyses.kinds.${kind}`)}</Typography.Text>{' '}
        {result ? (
          <Typography.Text strong data-testid="karst-analysis-value">
            {kind === 'equivalent-conductance' ? formatSignificant(result.value, i18n.language) : figure(result.value, 3)}
          </Typography.Text>
        ) : (
          <Tag color={STATUS_COLOUR[analysis.status]}>{t(`statistics.analyses.status.${analysis.status}`)}</Tag>
        )}
        {result && kind === 'equivalent-conductance' && result.value > 0 && (
          <Typography.Text type="secondary">
            {t(parameters.conductance === 'equal' ? 'statistics.analyses.asLegs' : 'statistics.analyses.asPassage', {
              value: formatSignificant(1 / result.value, i18n.language),
            })}
          </Typography.Text>
        )}
        {result?.curve && (
          <Typography.Text type="secondary">
            {' ('}
            {typeof result.low === 'number' && typeof result.high === 'number'
              ? t('statistics.analyses.interval', {
                  low: figure(result.low, 3),
                  high: figure(result.high, 3),
                  percent: Math.round((result.confidence ?? 0) * 100),
                })
              : typeof result.low === 'number'
                ? t('statistics.analyses.atLeast', {
                    low: figure(result.low, 3),
                    percent: Math.round((result.confidence ?? 0) * 100),
                  })
                : t('statistics.analyses.noInterval')}
            {')'}
          </Typography.Text>
        )}
        <div>
          <Typography.Text type="secondary">{asked.join(' · ')}</Typography.Text>
        </div>
        {analysis.status === 'failed' && <div>{t(`statistics.analyses.failure.${failure}`)}</div>}
        {result && (
          <Typography.Text type="secondary" className="hint-text">
            {t(`statistics.analyses.gloss.${kind}`)}{' '}
            {typeof result.shortestWayM === 'number' && typeof result.straightLineM === 'number' &&
              t('statistics.analyses.distances', { way: figure(result.shortestWayM, 1), line: figure(result.straightLineM, 1) })}{' '}
            {result.pieces > 1 &&
              t('statistics.analyses.coverage', { pieces: result.pieces, used: result.stationsUsed, stations: result.stations })}{' '}
            {t('statistics.analyses.computed', {
              version: analysis.karstnetVersion,
              date: analysis.computedAt ? new Date(analysis.computedAt).toLocaleString(i18n.language) : '',
            })}
          </Typography.Text>
        )}
        {curveShown && result?.curve && <KarstAnalysisCurveChart kind={kind} curve={result.curve} />}
      </div>
    </List.Item>
  );
}
