// SPDX-License-Identifier: AGPL-3.0-or-later
import { useMemo, useState } from 'react';
import { CloseOutlined } from '@ant-design/icons';
import { Alert, Card, Empty, Flex, Segmented, Skeleton, Table, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router-dom';

import { ApiError, isSettledRefusal } from '../../api/client.ts';
import { useRegistryCaveComparison, type RegistryComparedCave } from '../../api/hooks.ts';
import Button from '../../components/Button.tsx';
import ObjectSelector from '../../components/selector/ObjectSelector.tsx';
import RoseDiagram from '../../components/statistics/RoseDiagram.tsx';
import { roseScale, type RoseWeighting } from '../../components/statistics/roseGeometry.ts';
import { anchorScopes } from '../../filters/spatial.ts';
import { useSearchParamsAtOnce } from '../../hooks/useSearchParamsAtOnce.ts';
import { formatFigure, formatSignificant, roundToSize } from '../../i18n/numberFormat.ts';
import {
  MaximumComparedCaves,
  readComparedCaves,
  RegistryMeasureNames,
  RegistryMeasureSources,
  writeComparedCaves,
} from '../../components/statistics/registryStatisticsFilter.ts';

/** Caves and nothing else: only a cave has measurements to set beside another's. */
const CaveScopes = anchorScopes('object').filter((scope) => scope.id === 'caves');

interface MeasureRow {
  key: string;
  label: string;
  /** Set on a row that is a heading over the measurements below it. */
  heading: boolean;
  values: readonly (number | null)[];
}

/**
 * A few chosen caves side by side: which way the passages of each run, and every measurement the
 * register has of them.
 *
 * <p>
 * The roses are the reason the caves are chosen one by one rather than by a filter. A rose is read
 * by its shape, and shapes are compared by eye, so all of them are drawn under one weighting and
 * against one set of rings; each on rings of its own, the longest petal of every cave would reach
 * the edge and a cave with one strong direction would look like one with none.
 * </p>
 * <p>
 * What a reader may not see is a dash and no more. The answer does not say whether a cave has no
 * survey or has one this reader may not see, because the cave's own page does not say it either.
 * </p>
 */
export default function RegistryComparePage() {
  const { t, i18n } = useTranslation();
  const [searchParams, setSearchParams] = useSearchParamsAtOnce();
  const [weighting, setWeighting] = useState<RoseWeighting>('length');

  const chosen = useMemo(() => readComparedCaves(searchParams), [searchParams]);
  const choose = (caves: readonly string[]) => setSearchParams(writeComparedCaves(caves));

  const { data, isError, error, isPlaceholderData, refetch } = useRegistryCaveComparison(chosen);

  // The previous answer stays while a new one loads, so a cave just taken out is still in it.
  const caves = useMemo(
    () => (data?.caves ?? []).filter((cave) => chosen.includes(cave.caveId)),
    [data?.caves, chosen],
  );
  // Said only of an answer to the caves now chosen: one just added is missing from the previous one.
  const absent = data !== undefined && !isPlaceholderData ? chosen.length - caves.length : 0;

  const scale = useMemo(
    () => roseScale(caves.flatMap((cave) => cave.rose?.bins ?? []), weighting),
    [caves, weighting],
  );

  const nameOf = (cave: RegistryComparedCave) => cave.name ?? t('registryStats.compare.unnamed');

  const rows = useMemo<MeasureRow[]>(() => {
    if (data === undefined) return [];
    const answered = new Map(data.measures.map((measure, i) => [measure as string, i]));
    return (['record', 'network', 'survey'] as const).flatMap((source) => {
      const measured = RegistryMeasureNames.filter(
        (name) => RegistryMeasureSources[name] === source && answered.has(name),
      ).map((name) => ({
        key: name,
        label: t(`registryStats.measures.${name}`),
        heading: false,
        values: caves.map((cave) => cave.values[answered.get(name)!] ?? null),
      }));
      return measured.length === 0
        ? []
        : [
            { key: source, label: t(`registryStats.measureSources.${source}`), heading: true, values: [] },
            ...measured,
          ];
    });
  }, [data, caves, t]);

  const figure = (value: number | null) =>
    value === null
      ? t('registryStats.noFigure')
      : Math.abs(value) < 1
        ? formatSignificant(value, i18n.language, 2)
        : formatFigure(roundToSize(value), i18n.language, 2);

  return (
    <div style={{ padding: 24 }} data-testid="registry-compare">
      <Typography.Title level={1} className="page-title-3" style={{ marginTop: 0 }}>
        {t('registryStats.compare.title')}
      </Typography.Title>
      <Typography.Paragraph type="secondary">
        {t('registryStats.compare.intro', { max: MaximumComparedCaves })}
      </Typography.Paragraph>

      <Card size="small" style={{ marginBottom: 16 }}>
        <Typography.Text type="secondary">{t('registryStats.compare.pick')}</Typography.Text>
        <div style={{ maxWidth: 480 }}>
          <ObjectSelector
            scopes={CaveScopes}
            presentation="dropdown"
            multiple
            pageSize={8}
            sorts={[]}
            placeholder={t('registryStats.compare.pickPlaceholder')}
            aria-label={t('registryStats.compare.pickPlaceholder')}
            value={chosen}
            onChange={(value) => {
              const next = Array.isArray(value) ? value : [];
              // One too many is left out here rather than sent: the server would refuse the lot.
              choose(next.slice(0, MaximumComparedCaves));
            }}
            data-testid="registry-compare-caves"
          />
        </div>
        {chosen.length >= MaximumComparedCaves && (
          <Typography.Paragraph type="secondary" style={{ marginTop: 8, marginBottom: 0 }}>
            {t('registryStats.compare.full')}
          </Typography.Paragraph>
        )}
      </Card>

      {chosen.length === 0 ? (
        <Empty data-testid="registry-compare-none" description={t('registryStats.compare.none')} />
      ) : isError ? (
        <Alert
          type="error"
          showIcon
          data-testid="registry-compare-error"
          title={t('registryStats.compare.failed')}
          description={error instanceof ApiError ? error.detail : undefined}
          action={
            // A refusal is the registry's answer to this question; asking again would repeat it.
            isSettledRefusal(error) ? undefined : (
              <Button size="small" onClick={() => void refetch()}>
                {t('common.retry')}
              </Button>
            )
          }
        />
      ) : data === undefined ? (
        <Skeleton active paragraph={{ rows: 8 }} />
      ) : (
        <Flex vertical gap={16}>
          {absent > 0 && (
            <Alert
              type="info"
              showIcon
              data-testid="registry-compare-absent"
              title={t('registryStats.compare.absent', { missing: absent })}
            />
          )}

          {caves.length > 0 && (
            <>
              <Card
                size="small"
                title={t('registryStats.compare.roses')}
                extra={
                  <Segmented
                    size="small"
                    aria-label={t('statistics.orientation.weighting')}
                    data-testid="registry-compare-weighting"
                    value={weighting}
                    onChange={(value) => setWeighting(value as RoseWeighting)}
                    options={[
                      { value: 'length', label: t('statistics.orientation.byLength') },
                      { value: 'count', label: t('statistics.orientation.byCount') },
                    ]}
                  />
                }
              >
                <Flex wrap gap={16}>
                  {caves.map((cave) => (
                    <div key={cave.caveId} style={{ width: 200 }} data-testid="registry-compare-cave">
                      <Flex justify="space-between" align="center" gap={4}>
                        <Link
                          to={`/caves/${cave.caveId}`}
                          title={nameOf(cave)}
                          style={{ overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}
                        >
                          {nameOf(cave)}
                        </Link>
                        <Button
                          type="text"
                          size="small"
                          icon={<CloseOutlined />}
                          aria-label={t('registryStats.compare.remove', { cave: nameOf(cave) })}
                          onClick={() => choose(chosen.filter((id) => id !== cave.caveId))}
                        />
                      </Flex>
                      {cave.rose === null || cave.rose.segmentCount === 0 ? (
                        <Empty
                          image={Empty.PRESENTED_IMAGE_SIMPLE}
                          description={t('registryStats.compare.noRose')}
                        />
                      ) : (
                        <>
                          <RoseDiagram
                            bins={cave.rose.bins}
                            // The answer gives the mean trend by length only, so by count there is none.
                            meanAxis={{ length: cave.rose.meanAxisDegrees }}
                            weighting={weighting}
                            scale={scale}
                            size={200}
                            title={t('registryStats.compare.roseOf', { cave: nameOf(cave) })}
                          />
                          <Typography.Text type="secondary">
                            {t('registryStats.compare.roseFigures', {
                              metres: formatFigure(Math.round(cave.rose.totalLengthM), i18n.language, 0),
                            })}
                          </Typography.Text>
                          {cave.rose.isApproximation && (
                            <Typography.Paragraph type="secondary" style={{ marginBottom: 0 }}>
                              {t('registryStats.compare.approximate')}
                            </Typography.Paragraph>
                          )}
                        </>
                      )}
                    </div>
                  ))}
                </Flex>
                <Typography.Paragraph type="secondary" style={{ marginTop: 8, marginBottom: 0 }}>
                  {t('registryStats.compare.rosesNote')}
                </Typography.Paragraph>
              </Card>

              <Card size="small" title={t('registryStats.compare.measures')}>
                <Table<MeasureRow>
                  size="small"
                  pagination={false}
                  data-testid="registry-compare-table"
                  rowKey="key"
                  dataSource={rows}
                  scroll={{ x: 'max-content' }}
                  columns={[
                    {
                      title: t('registryStats.compare.measurement'),
                      key: 'measure',
                      fixed: 'left',
                      render: (_: unknown, row) =>
                        row.heading ? <Typography.Text strong>{row.label}</Typography.Text> : row.label,
                    },
                    ...caves.map((cave, i) => ({
                      title: nameOf(cave),
                      key: cave.caveId,
                      align: 'right' as const,
                      render: (_: unknown, row: MeasureRow) =>
                        row.heading ? null : figure(row.values[i] ?? null),
                    })),
                  ]}
                />
                <Typography.Paragraph type="secondary" style={{ marginTop: 8, marginBottom: 0 }}>
                  {t('registryStats.compare.measuresNote')}
                </Typography.Paragraph>
              </Card>
            </>
          )}
        </Flex>
      )}
    </div>
  );
}
