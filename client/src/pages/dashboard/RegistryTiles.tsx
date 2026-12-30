// SPDX-License-Identifier: AGPL-3.0-or-later
import { useMemo, type ReactNode } from 'react';
import { Card, Col, Empty, Row, Skeleton, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router-dom';

import { isSettledRefusal } from '../../api/client.ts';
import {
  useCaveTypes,
  useRegistryCategories,
  useRegistryCorrelation,
  useRegistryCorrelationPairs,
  useRegistryDistribution,
  useRegistryTimeline,
  useRockTypes,
} from '../../api/hooks.ts';
import Button from '../../components/Button.tsx';
import ReadFailedAlert from '../../components/ReadFailedAlert.tsx';
import { SummaryBoxChart } from '../../components/statistics/DistributionCharts.tsx';
import { RegistryCorrelationChart } from '../../components/statistics/RegistryCorrelationChart.tsx';
import { RegistryDistributionChart } from '../../components/statistics/RegistryDistributionChart.tsx';
import { correlationLine } from '../../components/statistics/registryCorrelation.ts';
import { distributionBars } from '../../components/statistics/registryDistribution.ts';
import { cavePoints, tripPoints } from '../../components/statistics/registryTimeline.ts';
import { YearSeriesChart } from '../../components/statistics/YearSeriesChart.tsx';
import { roundToSize } from '../../i18n/numberFormat.ts';
import { boxOf } from '../../components/statistics/categoryBox.ts';
import {
  readRegistryCategoriesFilter,
  readRegistryCorrelationFilter,
  readRegistryDistributionFilter,
  registryCategoriesQuery,
  registryCorrelationQuery,
  registryDistributionQuery,
  writeRegistryCategoriesFilter,
  writeRegistryCorrelationFilter,
  writeRegistryDistributionFilter,
} from '../../components/statistics/registryStatisticsFilter.ts';
import {
  readRegistryTimelineFilter,
  registryTimelineQuery,
  writeRegistryTimelineFilter,
} from '../../components/statistics/registryTimelineFilter.ts';

const HEIGHT = 260;

/**
 * The questions the tiles ask: each explorer's own opening question, read and written by the code
 * that explorer reads and writes its address with. So a tile and the page it opens cannot be two
 * different questions, whatever an explorer's defaults become.
 */
const BARE = new URLSearchParams();
const LENGTHS = readRegistryDistributionFilter(BARE);
const PAIR = readRegistryCorrelationFilter(BARE);
const BOXES = readRegistryCategoriesFilter(BARE);
const TIME = readRegistryTimelineFilter(BARE);
const LENGTHS_QUERY = registryDistributionQuery(LENGTHS);
const PAIR_QUERY = registryCorrelationQuery(PAIR);
const BOXES_QUERY = registryCategoriesQuery(BOXES);
const TIME_QUERY = registryTimelineQuery(TIME);

function address(path: string, params: URLSearchParams): string {
  const query = params.toString();
  return query === '' ? path : `${path}?${query}`;
}

interface TileRead {
  isError: boolean;
  error: unknown;
  refetch: () => unknown;
}

/** The tiles there are; each one's title is looked up under its name. */
export type RegistryTileName = 'lengths' | 'lengthDepth' | 'boxes' | 'discoveries' | 'trips';

/**
 * One tile. A reader the server refuses gets no tile at all — an empty frame would announce
 * figures they may not have — while a read that merely failed says so and can be asked again.
 */
function Tile({ name, to, read, loaded, empty, note, children }: {
  name: RegistryTileName;
  to: string;
  read: TileRead;
  loaded: boolean;
  empty: boolean;
  note?: string;
  children: ReactNode;
}) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  if (read.isError && !loaded && isSettledRefusal(read.error)) {
    return null;
  }
  return (
    <Col xs={24} xl={12}>
      <Card
        size="small"
        title={t(`dashboard.registry.${name}`)}
        data-testid={`dashboard-registry-${name}`}
        extra={
          <Button
            type="link"
            size="small"
            aria-label={t('dashboard.registry.openNamed', { name: t(`dashboard.registry.${name}`) })}
            onClick={() => navigate(to)}
          >
            {t('dashboard.registry.open')}
          </Button>
        }
      >
        <ReadFailedAlert
          isError={read.isError}
          error={read.error}
          held={loaded}
          onRetry={read.refetch}
          testId={`dashboard-registry-${name}-failed`}
        />
        {!loaded ? (
          !read.isError && <Skeleton active paragraph={{ rows: 6 }} />
        ) : empty ? (
          <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description={t('dashboard.registry.empty')} />
        ) : (
          children
        )}
        {loaded && note !== undefined && (
          <Typography.Paragraph type="secondary" style={{ marginTop: 8, marginBottom: 0 }}>{note}</Typography.Paragraph>
        )}
      </Card>
    </Col>
  );
}

/**
 * What the registry adds up to, on the dashboard: a few of the statistics pages' own charts, each
 * opening the page it comes from.
 *
 * Kept in a file of its own that the dashboard asks for once it is on screen, because the chart
 * library is most of the weight of every page that draws one.
 */
export default function RegistryTiles() {
  const { t } = useTranslation();

  const lengths = useRegistryDistribution(LENGTHS_QUERY);
  const pair = useRegistryCorrelation(PAIR_QUERY);
  // The caves the line was fitted through: they are drawn, and the line ends where they do.
  const behind = useRegistryCorrelationPairs(PAIR_QUERY);
  const boxes = useRegistryCategories(BOXES_QUERY);
  const time = useRegistryTimeline(TIME_QUERY);
  const { data: caveTypes } = useCaveTypes();
  const { data: rockTypes } = useRockTypes();

  const measure = (name: string) => t(`registryStats.measures.${name}`, { defaultValue: name });

  const bars = useMemo(
    () =>
      distributionBars(lengths.data?.bins ?? [], {
        bound: (value) => roundToSize(value).toLocaleString(),
        joined: (ends) => t('registryStats.joinedLabel', ends),
      }),
    [lengths.data, t],
  );

  const { line } = useMemo(
    () =>
      correlationLine(
        pair.data,
        behind.data !== undefined
          ? { state: 'answered', minimum: behind.data.xMinimum, maximum: behind.data.xMaximum }
          : { state: behind.isError ? 'unavailable' : 'pending' },
      ),
    [pair.data, behind.data, behind.isError],
  );

  const groups = boxes.data?.groups ?? [];
  const vocabulary = BOXES.category === 'caveType' ? caveTypes : rockTypes;
  const summaries = groups.map(boxOf);

  const discovered = useMemo(() => cavePoints(time.data?.discovered?.periods ?? []), [time.data]);
  const trips = useMemo(() => (time.data === undefined ? [] : tripPoints(time.data.trips)), [time.data]);
  const noYear =
    (time.data?.discovered?.withoutDateCount ?? 0) + (time.data?.discovered?.unclearDateCount ?? 0);

  // The line needs both answers; the tile speaks for whichever of the two failed.
  const pairRead: TileRead = {
    isError: pair.isError || behind.isError,
    error: pair.isError ? pair.error : behind.error,
    refetch: () => Promise.all([pair.refetch(), behind.refetch()]),
  };
  const timeAddress = address('/statistics/timeline', writeRegistryTimelineFilter(TIME));

  return (
    <section data-testid="dashboard-registry" style={{ marginTop: 24 }}>
      <Typography.Title level={2} className="page-title-4" style={{ marginTop: 0 }}>
        {t('dashboard.registry.title')}
      </Typography.Title>
      <Typography.Paragraph type="secondary">{t('dashboard.registry.note')}</Typography.Paragraph>
      <Row gutter={[16, 16]}>
        <Tile
          name="lengths"
          to={address('/statistics/distribution', writeRegistryDistributionFilter(LENGTHS))}
          read={lengths}
          loaded={lengths.data !== undefined}
          empty={bars.length === 0}
        >
          <RegistryDistributionChart
            bars={bars}
            xLabel={measure(LENGTHS.measure)}
            height={HEIGHT}
            testId="chart-dashboard-lengths"
          />
        </Tile>
        <Tile
          name="lengthDepth"
          to={address('/statistics/correlation', writeRegistryCorrelationFilter(PAIR))}
          read={pairRead}
          loaded={pair.data !== undefined && behind.data !== undefined}
          empty={line === null}
          note={
            line === null || pair.data === undefined
              ? undefined
              : t('dashboard.registry.lengthDepthNote', { caves: pair.data.count })
          }
        >
          <RegistryCorrelationChart
            line={line}
            caves={behind.data?.pairs}
            logarithmic={pair.data?.logarithmic ?? true}
            xLabel={measure(PAIR.x)}
            yLabel={measure(PAIR.y)}
            height={HEIGHT}
            testId="chart-dashboard-length-depth"
          />
        </Tile>
        <Tile
          name="boxes"
          to={address('/statistics/categories', writeRegistryCategoriesFilter(BOXES))}
          read={boxes}
          loaded={boxes.data !== undefined}
          empty={summaries.every((box) => box === null)}
          note={
            boxes.data === undefined
              ? undefined
              : t('registryStats.categoriesNote', { count: boxes.data.minimumGroupCaveCount })
          }
        >
          <SummaryBoxChart
            testId="chart-dashboard-boxes"
            categories={groups.map((group) =>
              group.categoryId === null
                ? t('registryStats.noCategory')
                : (vocabulary?.find((entry) => Number(entry.id) === group.categoryId)?.name
                  ?? String(group.categoryId)))}
            series={[{ name: measure(BOXES.measure), summaries }]}
            yLabel={measure(BOXES.measure)}
            height={HEIGHT}
          />
        </Tile>
        <Tile
          name="discoveries"
          to={timeAddress}
          read={time}
          loaded={time.data !== undefined}
          empty={discovered.length === 0}
          note={
            noYear > 0
              ? t('dashboard.registry.withoutYear', { missing: noYear, total: time.data?.discovered?.caveCount ?? 0 })
              : undefined
          }
        >
          <YearSeriesChart
            points={discovered}
            valueLabel={t('registryTimeline.cavesDiscovered')}
            soFarLabel={t('registryTimeline.soFar')}
            joinedNote={t('registryTimeline.joinedNote', { floor: time.data?.minimumPeriodCaveCount ?? 0 })}
            height={HEIGHT}
            testId="chart-dashboard-discoveries"
          />
        </Tile>
        <Tile
          name="trips"
          to={timeAddress}
          read={time}
          loaded={time.data !== undefined}
          empty={trips.length === 0}
        >
          <YearSeriesChart
            points={trips}
            valueLabel={t('registryTimeline.tripsPerYear')}
            soFarLabel={t('registryTimeline.soFar')}
            height={HEIGHT}
            testId="chart-dashboard-trips"
          />
        </Tile>
      </Row>
    </section>
  );
}
