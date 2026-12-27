// SPDX-License-Identifier: AGPL-3.0-or-later
import { lazy, Suspense, useEffect, useRef, useState } from 'react';
import { App, Card, Popconfirm, Tag, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router-dom';

import {
  fetchKarstAnalysisDetails,
  karstAnalysisIsBusy,
  useDeleteKarstAnalysis,
  useKarstAnalyses,
  type KarstAnalysis,
} from '../../api/hooks.ts';
import { formatFigure, formatSignificant } from '../../i18n/numberFormat.ts';
import { fitLonLatExtent, getWorkspaceMap } from '../../map/mapContext.ts';
import { formatMapHash } from '../../map/urlHash.ts';
import {
  karstDrawingBounds,
  karstDrawingTop,
  setKarstDrawing,
  type KarstDrawing,
  type KarstDrawingKind,
} from '../../workspace/karstDrawing.ts';
import Button from '../Button.tsx';
import List from '../List.tsx';
import KarstAnalysisCurveChart from './KarstAnalysisCurveChart.tsx';
import KarstVariogramChart from './KarstVariogramChart.tsx';
import KarstCleanUpList from './KarstCleanUpList.tsx';
import KarstAnalysisForm from './KarstAnalysisForm.tsx';
import StatisticsCardReadFailed from './StatisticsCardReadFailed.tsx';

// The viewer comes with it, and most readers of a cave's page never open one.
const KarstModelModal = lazy(() => import('./KarstModelModal.tsx'));

const FAILURES = [
  'karstnet.too_few_points',
  'karstnet.no_trend',
  'karstnet.leg_without_length',
  'karstnet.station_not_in_network',
  'karstnet.stations_not_connected',
  'karstnet.same_place',
  'karstnet.too_few_stations',
  'karstnet.no_sectors',
  'karstnet.no_wall_shots',
  'karstnet.no_measurable_station',
  'karstnet.too_few_sizes',
  'karstnet.sizes_too_scattered',
  'karstnet.same_size_everywhere',
  'karstnet.nothing_to_estimate',
  'karstnet.time_limit',
  'karstnet.no_worker',
  'karstnet.too_large',
];

const STATUS_COLOUR = { queued: 'default', running: 'processing', ready: 'success', failed: 'warning' } as const;

/** The middle of what is drawn, at a zoom that holds the longer side of it on an ordinary screen. */
function viewOf([west, south, east, north]: [number, number, number, number]) {
  const span = Math.max(east - west, (north - south) * 1.5, 0.0005);
  return { lon: (west + east) / 2, lat: (south + north) / 2, zoom: Math.min(17, Math.floor(Math.log2(900 / span) * 10) / 10) };
}

/**
 * The slower figures of a cave's passage network, computed on request by the karstnet worker.
 *
 * Shown to everyone who may read the cave, and only where there is something to show: a cave with a
 * measured network, in an installation that runs the worker or holds results from when it did.
 */
export default function KarstAnalysesPanel({ caveId, caveName }: { caveId: string; caveName: string }) {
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
        renderItem={(analysis) => <AnalysisRow key={analysis.id} caveId={caveId} caveName={caveName} surveyModelId={data.surveyModelId ?? null} analysis={analysis} />}
      />
      {asking && <KarstAnalysisForm caveId={caveId} data={data} onClose={() => setAsking(false)} />}
    </Card>
  );
}

function AnalysisRow({
  caveId,
  caveName,
  surveyModelId,
  analysis,
}: {
  caveId: string;
  caveName: string;
  surveyModelId: string | null;
  analysis: KarstAnalysis;
}) {
  const { t, i18n } = useTranslation();
  const { message } = App.useApp();
  const remove = useDeleteKarstAnalysis(caveId);
  const [curveShown, setCurveShown] = useState(false);
  const [listShown, setListShown] = useState(false);
  const [opening, setOpening] = useState<'map' | 'model' | null>(null);
  const [inModel, setInModel] = useState<{ drawing: KarstDrawing; surveyModelId: string } | null>(null);
  const navigate = useNavigate();
  const { kind, parameters, result } = analysis;
  const busy = karstAnalysisIsBusy(analysis);
  const figure = (value: number | null | undefined, decimals: number) => formatFigure(value, i18n.language, decimals);

  const between = kind === 'equivalent-conductance' || kind === 'flow';

  // Somebody who has gone elsewhere while a large survey was being read is not pulled to the map.
  const here = useRef(true);
  useEffect(() => {
    here.current = true;
    return () => {
      here.current = false;
    };
  }, []);

  const show = async (where: 'map' | 'model') => {
    setOpening(where);
    try {
      const { legs } = await fetchKarstAnalysisDetails(caveId, analysis.id);
      if (!here.current) return;
      const drawn = legs.map(({ line, from, to, value, low, high }) => ({ line, from, to, value: value ?? null, low: low ?? null, high: high ?? null }));
      const drawing: KarstDrawing = {
        analysisId: analysis.id,
        caveId,
        caveName,
        kind: kind as KarstDrawingKind,
        legs: drawn,
        top: karstDrawingTop(kind as KarstDrawingKind, drawn.map((leg) => leg.value)),
      };
      if (where === 'model') {
        // The model of this moment: one that replaces it while the window is open has other stations.
        if (surveyModelId) setInModel({ drawing, surveyModelId });
        setOpening(null);
        return;
      }
      setKarstDrawing(drawing);
      // The address carries the place, so the map opens on it also where none has been on screen yet.
      const bounds = karstDrawingBounds(drawing);
      if (bounds) fitLonLatExtent(bounds);
      void navigate(bounds && !getWorkspaceMap().getSize() ? `/map${formatMapHash(viewOf(bounds))}` : '/map');
    } catch {
      if (!here.current) return;
      message.error(t('statistics.analyses.detailsFailed'));
      setOpening(null);
    }
  };

  const asked = [
    between
      ? parameters.fromStation && parameters.toStation
        ? t('statistics.analyses.between', { from: parameters.fromStation, to: parameters.toStation })
        : t('statistics.analyses.betweenHidden')
      : null,
    ...(['sectors', 'joinWithinM', 'maxRadius', 'walks', 'pairs', 'seed'] as const).map((name) =>
      typeof parameters[name] === 'number' ? `${t(`statistics.analyses.${name}`)}: ${figure(parameters[name], name === 'joinWithinM' ? 1 : 0)}` : null,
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
        (result?.curve || result?.widthEstimate) && (
          <Button key="curve" type="link" size="small" aria-expanded={curveShown} onClick={() => setCurveShown(!curveShown)}>
            {t(curveShown ? 'statistics.analyses.hideCurve' : 'statistics.analyses.showCurve')}
          </Button>
        ),
        analysis.hasDetails && kind !== 'clean-up' && (
          <Button key="map" type="link" size="small" loading={opening === 'map'} onClick={() => void show('map')} data-testid="karst-analysis-on-map">
            {t('statistics.analyses.showOnMap')}
          </Button>
        ),
        analysis.hasDetails && surveyModelId && kind !== 'clean-up' && (
          <Button
            key="model"
            type="link"
            size="small"
            loading={opening === 'model'}
            onClick={() => void show('model')}
            data-testid="karst-analysis-in-3d"
          >
            {t('statistics.analyses.showIn3d')}
          </Button>
        ),
        analysis.hasDetails && kind === 'clean-up' && (result?.value ?? 0) > 0 && (
          <Button key="list" type="link" size="small" aria-expanded={listShown} onClick={() => setListShown(!listShown)}>
            {t(listShown ? 'statistics.analyses.hideList' : 'statistics.analyses.showList')}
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
            {between
              ? formatSignificant(result.value, i18n.language)
              : kind === 'passage-size' || kind === 'passage-size-estimate'
                ? t(kind === 'passage-size' ? 'statistics.analyses.size' : 'statistics.analyses.sizeEstimated', {
                    width: figure(result.value, 1),
                    height: figure(result.medianHeightM, 1),
                  })
                : figure(result.value, 3)}
          </Typography.Text>
        ) : (
          <Tag color={STATUS_COLOUR[analysis.status]}>{t(`statistics.analyses.status.${analysis.status}`)}</Tag>
        )}
        {result && between && result.value > 0 && (
          <Typography.Text type="secondary">
            {' '}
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
            {typeof result.legsCarrying === 'number' &&
              t('statistics.analyses.carrying', {
                count: result.legsCarrying,
                legs: result.legsUsed,
                metres: figure(result.carryingM, 0),
              })}{' '}
            {result.sectors &&
              t('statistics.analyses.sectorSizes', {
                sizes: result.sectors.map((sector) => t('statistics.analyses.metres', { value: figure(sector.lengthM, 0) })).join(', '),
                count: result.joiningLegs ?? 0,
              })}{' '}
            {(result.sectors?.length ?? 0) > (parameters.sectors ?? Infinity) && t('statistics.analyses.sectorsDivided')}{' '}
            {kind === 'passage-size' &&
              t('statistics.analyses.sizedStations', {
                measured: result.stationsUsed,
                stations: result.stations,
                junctions: result.junctions ?? 0,
                unmeasured: result.unmeasured ?? 0,
              })}{' '}
            {result.widthEstimate && result.heightEstimate && (
              <>
                {t('statistics.analyses.estimatedStations', {
                  estimated: result.estimated ?? 0,
                  measured: result.stationsUsed,
                  outOfReach: result.outOfReach ?? 0,
                })}{' '}
                {t('statistics.analyses.estimateError', {
                  width: figure(result.widthEstimate.typicalErrorPercent, 0),
                  height: figure(result.heightEstimate.typicalErrorPercent, 0),
                  plainWidth: figure(result.widthEstimate.plainErrorPercent, 0),
                  plainHeight: figure(result.heightEstimate.plainErrorPercent, 0),
                  coverage: Math.round((result.coverage ?? 0) * 100),
                })}{' '}
                {[result.widthEstimate, result.heightEstimate].some((side) => side.typicalErrorPercent >= side.plainErrorPercent) &&
                  t('statistics.analyses.estimateNoBetter')}{' '}
              </>
            )}
            {kind === 'clean-up' &&
              t('statistics.analyses.suggested', {
                wallShots: result.likelyWallShots ?? 0,
                joints: result.missingJoints ?? 0,
                loops: result.possibleLoops ?? 0,
              })}{' '}
            {result.pieces > 1 && kind !== 'clean-up' && kind !== 'passage-size' && kind !== 'passage-size-estimate' &&
              t('statistics.analyses.coverage', { pieces: result.pieces, used: result.stationsUsed, stations: result.stations })}{' '}
            {t('statistics.analyses.computed', {
              version: analysis.karstnetVersion,
              date: analysis.computedAt ? new Date(analysis.computedAt).toLocaleString(i18n.language) : '',
            })}
          </Typography.Text>
        )}
        {inModel && (
          <Suspense fallback={null}>
            <KarstModelModal drawing={inModel.drawing} surveyModelId={inModel.surveyModelId} onClose={() => setInModel(null)} />
          </Suspense>
        )}
        {listShown && <KarstCleanUpList caveId={caveId} analysis={analysis} surveyModelId={surveyModelId} />}
        {curveShown && result?.curve && <KarstAnalysisCurveChart kind={kind} curve={result.curve} />}
        {curveShown && result?.widthEstimate && result.heightEstimate && (
          <KarstVariogramChart width={result.widthEstimate.variogram} height={result.heightEstimate.variogram} />
        )}
      </div>
    </List.Item>
  );
}
