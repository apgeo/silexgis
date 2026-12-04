// SPDX-License-Identifier: AGPL-3.0-or-later
import { Alert, Card, Col, Empty, Row, Segmented, Spin, Typography } from 'antd';
import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';

import {
  useCaveListDistribution,
  useRegistryClustering,
  type CaveListDistribution,
  type CaveListDistributionParams,
  type CaveListItem,
  type CaveListParams,
} from '../../api/hooks.ts';
import {
  clusteredScatter,
  clusteringScopeFor,
  principalAxesMeasures,
  principalScatter,
  scatterClusteringMeasures,
  scatterPointsFor,
} from './caveClustering.ts';
import ClusterPopulationNote from './ClusterPopulationNote.tsx';
import {
  CcdfChart,
  CorrelationChart,
  PrincipalAxesChart,
  type CorrelationSeries,
} from './DistributionCharts.tsx';
import PrincipalAxesNote from './PrincipalAxesNote.tsx';
import { axisTitle } from './principalAxesLabels.ts';
import { RegistryDistributionChart } from './RegistryDistributionChart.tsx';
import type { DistributionBar } from './registryDistribution.ts';

interface CaveDistributionPanelProps {
  caves: CaveListItem[];
  /** Names for cave-type ids, so the box plot can say "Limestone" rather than "3". */
  typeName: (id: number) => string;
  /**
   * The narrowing the list is showing, so the grouping can be asked the same question the points
   * answer. Without it the colours would describe some other set of caves and say nothing about
   * having done so.
   */
  scope: CaveListParams;
  /**
   * The narrowing the list itself was asked with, without its paging. The length and by-type
   * counts are asked of the server with exactly this, so they cover every cave the list holds and
   * agree with its total.
   */
  counted: CaveListDistributionParams;
}

type View = 'histogram' | 'ccdf' | 'correlation' | 'byType';

/** What the length-and-depth view draws: the two measures themselves, or the grouped caves on their principal axes. */
type ScatterMode = 'measures' | 'axes';

/**
 * How the caves in front of the reader are distributed — length, the rank-size shape of that
 * length, length against depth, and length by cave type.
 *
 * <p>
 * The length and by-type views are counts, and counts are taken by the server over **every cave
 * the list holds** — the whole narrowed result under the list's own visibility rule, not the page
 * on screen — and drawn as bars. The rank–size and length-against-depth views need each cave's
 * own figures, so they are drawn from the rows the list already fetched and describe **the caves
 * on this page**. The note underneath says which of the two the chart in front of the reader is,
 * and that sentence is load-bearing rather than decorative: a reader who takes a page's picture
 * for registry-wide figures will draw a conclusion the data does not support.
 * </p>
 * <p>
 * A cave with no surveyed length is absent from these charts, not plotted as zero — an unmeasured
 * cave and a cave measured at nothing are different claims, and only one of them is ever true.
 * </p>
 */
export default function CaveDistributionPanel({ caves, typeName, scope, counted }: CaveDistributionPanelProps) {
  const { t, i18n } = useTranslation();
  const [view, setView] = useState<View>('histogram');
  const [scatterMode, setScatterMode] = useState<ScatterMode>('measures');

  // The grouping is asked only for a narrowing it can be asked about, and only while the chart
  // that shows it is the one on screen. A null scope is not a failure: it says the list is
  // narrowed by something the registry-wide grouping has no parameter for, so the honest picture
  // is the uncoloured one.
  // The principal axes are taken over more measures than the two the plain scatter draws, so the
  // grouping that colours them is asked over the same ones. The two modes are therefore two
  // different questions with two cache entries, and flipping the toggle never paints one mode's
  // grouping over the other's picture.
  const axes = scatterMode === 'axes';
  const measures = axes ? principalAxesMeasures : scatterClusteringMeasures;
  const clusteringScope = clusteringScopeFor(scope, measures);
  const { data: answered } = useRegistryClustering(
    clusteringScope ?? { measures },
    clusteringScope !== null && view === 'correlation',
  );

  // Not asking is not the same as having no answer. A request that is switched off still names a
  // cache entry, and the entry an unaskable narrowing falls back to is the one the unnarrowed
  // grouping filled in: view the scatter with no filters, then type a search term, and the answer
  // for the whole registry is still there to be read. Drawing it would colour these caves by a
  // grouping of other caves while the note beside it says they are uncoloured — the exact
  // contradiction the null scope exists to prevent. So the scope, not the cache, decides whether
  // there is a grouping on this screen at all.
  const clustering = clusteringScope === null ? undefined : answered;

  // The counts over the whole result, asked only while a view that draws them is on screen.
  const wholeView = view === 'histogram' || view === 'byType';
  const whole = useCaveListDistribution(counted, wholeView);

  const lengths = useMemo(
    () => caves.map((c) => c.surveyedLength).filter((v): v is number => typeof v === 'number' && v > 0),
    [caves],
  );

  const pairs = useMemo(() => scatterPointsFor(caves).map((p) => p.point), [caves]);

  /**
   * The same points, split by the group the server put each cave in.
   *
   * The label a reader sees counts from one because a group numbered zero reads as an absence.
   * It is a renaming of a label that carries no rank either way — group two is not larger, better
   * or more interesting than group one, which is why the colours come from a categorical palette
   * and why nothing here sorts the groups by size.
   */
  const clusterSeries = useMemo<CorrelationSeries[] | undefined>(() => {
    const groups = clusteredScatter(caves, clustering);
    if (groups === null) return undefined;
    return groups.map((group) => ({
      cluster: group.cluster,
      points: group.points,
      name:
        group.cluster === null
          ? t('karstStats.clusterUngrouped')
          : t('karstStats.clusterGroup', { group: group.cluster + 1 }),
    }));
  }, [caves, clustering, t]);

  /** The same grouping's caves on the two principal axes; null where the server published none. */
  const axesSeries = useMemo<CorrelationSeries[] | null>(() => {
    if (!axes) return null;
    const placed = principalScatter(caves, clustering);
    if (placed === null) return null;
    return placed.map((group) => ({
      cluster: group.cluster,
      points: group.points,
      name:
        group.cluster === null
          ? t('karstStats.clusterUngrouped')
          : t('karstStats.clusterGroup', { group: group.cluster + 1 }),
    }));
  }, [axes, caves, clustering, t]);

  const lengthLabel = t('karstStats.lengthAxis');

  const wholeBars = useMemo(
    () => (whole.data ? countBars(whole.data, view, typeName, i18n.language) : []),
    [whole.data, view, typeName, i18n.language],
  );

  const wholeBody = () => {
    if (whole.isError && !whole.data) {
      return <Alert type="warning" showIcon title={t('karstStats.countsFailed')} data-testid="cave-distribution-failed" />;
    }
    if (!whole.data) {
      return <Spin />;
    }
    if (wholeBars.length === 0) {
      return <Empty description={t(view === 'byType' ? 'karstStats.nothingListed' : 'karstStats.nothingMeasuredWhole')} />;
    }
    return (
      <RegistryDistributionChart
        bars={wholeBars}
        xLabel={view === 'byType' ? t('karstStats.typeAxis') : lengthLabel}
        testId={view === 'byType' ? 'chart-cave-types' : 'chart-cave-lengths'}
      />
    );
  };

  const body = () => {
    if (wholeView) {
      return wholeBody();
    }
    if (lengths.length === 0) {
      return <Empty description={t('karstStats.nothingMeasured')} />;
    }
    switch (view) {
      case 'ccdf':
        return <CcdfChart values={lengths} xLabel={lengthLabel} />;
      case 'correlation':
        // The account of who could not be grouped is drawn above the picture, not beneath it.
        // A reader who meets the colours first has already drawn a conclusion by the time they
        // reach the sentence saying which caves the colours could say nothing about.
        if (axes) {
          const projection = clustering?.projection;
          const drawn = axesSeries?.reduce((n, g) => n + g.points.length, 0) ?? 0;
          return (
            <>
              <ClusterPopulationNote
                clustering={clustering}
                unaskable={clusteringScope === null}
                axes
              />
              {projection && axesSeries ? (
                <>
                  <PrincipalAxesChart
                    series={axesSeries}
                    xLabel={axisTitle(t, 1, projection)}
                    yLabel={axisTitle(t, 2, projection)}
                  />
                  <PrincipalAxesNote projection={projection} positioned={drawn} onPage={caves.length} />
                </>
              ) : (
                clustering !== undefined && (
                  <Empty description={t('karstStats.axesNone')} data-testid="principal-axes-none" />
                )
              )}
            </>
          );
        }
        return (
          <>
            <ClusterPopulationNote clustering={clustering} unaskable={clusteringScope === null} />
            <CorrelationChart
              pairs={pairs}
              series={clusterSeries}
              xLabel={lengthLabel}
              yLabel={t('karstStats.depthAxis')}
            />
          </>
        );
      default:
        return null;
    }
  };

  const note = () => {
    if (!wholeView) {
      return t('karstStats.scopeNote', { shown: lengths.length, total: caves.length });
    }
    if (!whole.data) {
      return null;
    }
    return view === 'byType'
      ? t('karstStats.wholeTypeNote', { total: whole.data.total })
      : t('karstStats.wholeLengthNote', { measured: whole.data.measured, total: whole.data.total });
  };

  return (
    <Card
      size="small"
      title={t('karstStats.title')}
      style={{ marginTop: 16 }}
      extra={
        <Segmented
          size="small"
          value={view}
          onChange={(v) => setView(v as View)}
          options={[
            { value: 'histogram', label: t('karstStats.viewHistogram') },
            { value: 'ccdf', label: t('karstStats.viewRankSize') },
            { value: 'correlation', label: t('karstStats.viewLengthDepth') },
            { value: 'byType', label: t('karstStats.viewByType') },
          ]}
        />
      }
    >
      <div data-testid="cave-distributions">
        {view === 'correlation' && (
          <Segmented
            size="small"
            value={scatterMode}
            onChange={(v) => setScatterMode(v as ScatterMode)}
            style={{ marginBottom: 8 }}
            data-testid="scatter-mode"
            options={[
              { value: 'measures', label: t('karstStats.modeMeasures') },
              { value: 'axes', label: t('karstStats.modeAxes') },
            ]}
          />
        )}
        <Row>
          <Col span={24}>{body()}</Col>
        </Row>
        <Typography.Paragraph
          type="secondary"
          style={{ marginTop: 8, marginBottom: 0 }}
          data-testid="cave-distribution-note"
        >
          {note()}
        </Typography.Paragraph>
      </div>
    </Card>
  );
}

/**
 * The server's counts as bars: the length intervals in their order, every one of them, an empty
 * interval included; or the cave types, most numerous first, named rather than numbered.
 */
function countBars(
  answer: CaveListDistribution,
  view: View,
  typeName: (id: number) => string,
  language: string,
): DistributionBar[] {
  if (view === 'byType') {
    return answer.byType.map((entry) => ({
      lowerBound: 0,
      upperBound: 0,
      count: entry.count,
      merged: false,
      label: typeName(entry.caveTypeId) || String(entry.caveTypeId),
    }));
  }
  const bound = new Intl.NumberFormat(language, { maximumFractionDigits: 1 });
  return answer.lengths.map((interval) => ({
    lowerBound: interval.lowerBound,
    upperBound: interval.upperBound,
    count: interval.count,
    merged: false,
    label: `${bound.format(interval.lowerBound)}–${bound.format(interval.upperBound)}`,
  }));
}
