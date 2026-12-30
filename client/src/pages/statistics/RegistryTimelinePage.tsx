// SPDX-License-Identifier: AGPL-3.0-or-later
import { useMemo, type ReactNode } from 'react';
import { Card, Empty, Flex, Segmented, Skeleton, Typography } from 'antd';
import { useTranslation } from 'react-i18next';

import { useRegistryTimeline, type RegistryTimeline } from '../../api/hooks.ts';
import IdPicker from '../../components/filters/IdPicker.tsx';
import ReadFailedAlert from '../../components/ReadFailedAlert.tsx';
import ObjectSelector from '../../components/selector/ObjectSelector.tsx';
import {
  cavePoints,
  depthPoints,
  lengthPoints,
  tripPoints,
} from '../../components/statistics/registryTimeline.ts';
import { YearSeriesChart } from '../../components/statistics/YearSeriesChart.tsx';
import { anchorScopes } from '../../filters/spatial.ts';
import { useSearchParamsAtOnce } from '../../hooks/useSearchParamsAtOnce.ts';
import {
  readRegistryTimelineFilter,
  registryTimelineQuery,
  TimelineScopeKinds,
  writeRegistryTimelineFilter,
  type RegistryTimelineFilter,
  type TimelineScopeKind,
} from '../../components/statistics/registryTimelineFilter.ts';

const AREA_SCOPES = anchorScopes('area').filter((scope) => scope.id === 'areas');

/** One series: its chart, or a sentence where it has no year in it, and what was left out of it. */
function SeriesCard({ title, testId, empty, notes, children }: {
  title: string;
  testId: string;
  /** Said in place of the chart when there is nothing to draw. */
  empty: string | null;
  notes: readonly (string | null)[];
  children: ReactNode;
}) {
  return (
    <Card size="small" title={title} data-testid={testId}>
      {empty === null ? children : <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description={empty} />}
      {notes.filter((note) => note !== null).map((note) => (
        <Typography.Paragraph key={note} type="secondary" style={{ marginTop: 8, marginBottom: 0 }}>
          {note}
        </Typography.Paragraph>
      ))}
    </Card>
  );
}

/**
 * How the registry came to be what it is: caves by the year they were discovered and, apart from
 * that, by the year they were registered; trips and the depth they reached; passage by the date it
 * was surveyed.
 *
 * Discovery and registration are never drawn together. Most registers were filled in long after
 * the caves were found, so one line made of both would show a rush of discoveries in the year the
 * archive was typed in.
 */
export default function RegistryTimelinePage() {
  const { t } = useTranslation();
  const [searchParams, setSearchParams] = useSearchParamsAtOnce();
  const filter = useMemo(() => readRegistryTimelineFilter(searchParams), [searchParams]);
  const apply = (next: RegistryTimelineFilter) => setSearchParams(writeRegistryTimelineFilter(next));

  const query = useMemo(() => registryTimelineQuery(filter), [filter]);
  const choosing = filter.kind !== 'registry' && filter.id === undefined;
  const { data, isError, error, isPlaceholderData, refetch } = useRegistryTimeline(query, !choosing);

  const pickerLabel = t(`registryTimeline.scope.${filter.kind}`);
  const pick = (value: string | string[] | null) =>
    apply({ kind: filter.kind, id: typeof value === 'string' && value !== '' ? value : undefined });

  return (
    <div style={{ padding: 24 }} data-testid="registry-timeline">
      <Typography.Title level={1} className="page-title-3" style={{ marginTop: 0 }}>
        {t('registryTimeline.title')}
      </Typography.Title>
      <Typography.Paragraph type="secondary">{t('registryTimeline.asVisibleToYou')}</Typography.Paragraph>

      <Card size="small" style={{ marginBottom: 16 }}>
        <Flex gap={12} wrap align="center">
          <Segmented<TimelineScopeKind>
            data-testid="registry-timeline-scope"
            value={filter.kind}
            onChange={(kind) => apply({ kind })}
            options={TimelineScopeKinds.map((kind) => ({
              value: kind,
              label: t(`registryTimeline.scope.${kind}`),
            }))}
          />
          {filter.kind === 'area' && (
            <ObjectSelector
              scopes={AREA_SCOPES}
              presentation="dropdown"
              sorts={[]}
              allowClear
              value={filter.id ?? null}
              onChange={pick}
              aria-label={pickerLabel}
              data-testid="registry-timeline-area"
            />
          )}
          {(filter.kind === 'cave' || filter.kind === 'cavingGroup') && (
            <IdPicker
              key={filter.kind}
              options={filter.kind === 'cave' ? 'caves' : 'cavingGroups'}
              multiple={false}
              value={filter.id === undefined ? [] : [filter.id]}
              onChange={(value) => pick(value[0] ?? null)}
              ariaLabel={pickerLabel}
              testId={`registry-timeline-${filter.kind}`}
            />
          )}
        </Flex>
        {filter.kind === 'cavingGroup' && (
          <Typography.Paragraph type="secondary" style={{ marginTop: 8, marginBottom: 0 }}>
            {t('registryTimeline.groupNote')}
          </Typography.Paragraph>
        )}
      </Card>

      <ReadFailedAlert
        isError={isError && !choosing}
        error={error}
        held={data !== undefined && !isPlaceholderData}
        onRetry={refetch}
        title={t('registryTimeline.failed')}
        testId="registry-timeline-failed"
      />
      {choosing ? (
        <Empty description={t('registryTimeline.chooseFirst')} />
      ) : data === undefined || isPlaceholderData ? (
        !isError && <Skeleton active paragraph={{ rows: 8 }} />
      ) : (
        <TimelineCards timeline={data} />
      )}
    </div>
  );
}

function TimelineCards({ timeline }: { timeline: RegistryTimeline }) {
  const { t } = useTranslation();
  const { discovered, registered, trips, surveyedLength, minimumPeriodCaveCount } = timeline;
  const soFar = t('registryTimeline.soFar');
  const joinedNote = t('registryTimeline.joinedNote', { floor: minimumPeriodCaveCount });
  const noYear = discovered === null ? 0 : discovered.withoutDateCount + discovered.unclearDateCount;
  // Too few to publish by year is not the same as none, and is said differently.
  const dated = discovered === null ? 0 : discovered.caveCount - noYear;
  const metres = (value: number) => Math.round(value).toLocaleString();

  const discoveredPoints = useMemo(() => cavePoints(discovered?.periods ?? []), [discovered]);
  const registeredPoints = useMemo(() => cavePoints(registered ?? []), [registered]);
  const perTripYear = useMemo(() => tripPoints(trips), [trips]);
  const depths = useMemo(() => depthPoints(trips), [trips]);
  const lengths = useMemo(() => lengthPoints(surveyedLength), [surveyedLength]);

  return (
    <Flex vertical gap={16}>
      {discovered !== null && (
        <SeriesCard
          title={t('registryTimeline.discovered')}
          testId="registry-timeline-discovered"
          empty={
            discoveredPoints.length > 0
              ? null
              : t(dated > 0 ? 'registryTimeline.tooFew' : 'registryTimeline.noneDated', {
                  floor: minimumPeriodCaveCount,
                })
          }
          notes={[
            noYear > 0
              ? t('registryTimeline.withoutYear', {
                  missing: noYear,
                  total: discovered.caveCount,
                  blank: discovered.withoutDateCount,
                  unclear: discovered.unclearDateCount,
                })
              : null,
            discoveredPoints.some((point) => point.joined) ? joinedNote : null,
          ]}
        >
          <YearSeriesChart
            points={discoveredPoints}
            valueLabel={t('registryTimeline.cavesDiscovered')}
            soFarLabel={soFar}
            joinedNote={joinedNote}
            testId="chart-timeline-discovered"
          />
        </SeriesCard>
      )}
      {registered !== null && (
        <SeriesCard
          title={t('registryTimeline.registered')}
          testId="registry-timeline-registered"
          empty={
            registeredPoints.length > 0
              ? null
              : t((discovered?.caveCount ?? 0) > 0 ? 'registryTimeline.tooFew' : 'registryTimeline.noCaves', {
                  floor: minimumPeriodCaveCount,
                })
          }
          notes={[
            t('registryTimeline.registeredNote'),
            registeredPoints.some((point) => point.joined) ? joinedNote : null,
          ]}
        >
          <YearSeriesChart
            points={registeredPoints}
            valueLabel={t('registryTimeline.cavesRegistered')}
            soFarLabel={soFar}
            joinedNote={joinedNote}
            testId="chart-timeline-registered"
          />
        </SeriesCard>
      )}
      <SeriesCard
        title={t('registryTimeline.trips')}
        testId="registry-timeline-trips"
        empty={perTripYear.length === 0 ? t('registryTimeline.noTrips') : null}
        notes={[t('registryTimeline.tripsNote')]}
      >
        <YearSeriesChart
          points={perTripYear}
          valueLabel={t('registryTimeline.tripsPerYear')}
          soFarLabel={soFar}
          testId="chart-timeline-trips"
        />
      </SeriesCard>
      <SeriesCard
        title={t('registryTimeline.depth')}
        testId="registry-timeline-depth"
        empty={depths.length === 0 ? t('registryTimeline.noDepths') : null}
        notes={[
          t('registryTimeline.depthNote', { withDepth: trips.tripsWithDepth, total: trips.tripCount }),
        ]}
      >
        <YearSeriesChart
          points={depths}
          valueLabel={t('registryTimeline.deepest')}
          soFarLabel={t('registryTimeline.deepestSoFar')}
          oneAxis
          testId="chart-timeline-depth"
        />
      </SeriesCard>
      <SeriesCard
        title={t('registryTimeline.surveyed')}
        testId="registry-timeline-surveyed"
        empty={lengths.length === 0 ? t('registryTimeline.noSurveys') : null}
        notes={[
          t('registryTimeline.surveyedNote', { caves: surveyedLength.surveyedCaveCount }),
          surveyedLength.undatedLengthM > 0
            ? t('registryTimeline.undated', { metres: metres(surveyedLength.undatedLengthM) })
            : null,
        ]}
      >
        <YearSeriesChart
          points={lengths}
          valueLabel={t('registryTimeline.metresSurveyed')}
          soFarLabel={soFar}
          testId="chart-timeline-surveyed"
        />
      </SeriesCard>
      <Typography.Text type="secondary" data-testid="registry-timeline-basis">
        {t(timeline.basisKind === 'area' ? 'registryTimeline.basisArea' : 'registryTimeline.basisReadable')}
      </Typography.Text>
    </Flex>
  );
}
