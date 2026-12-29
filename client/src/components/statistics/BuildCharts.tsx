// SPDX-License-Identifier: AGPL-3.0-or-later
import { useId, useMemo, useState } from 'react';
import { Empty, Flex, Segmented, Switch, Typography, theme } from 'antd';
import { useTranslation } from 'react-i18next';
import type { EChartsOption } from 'echarts';
import type { PipelineCharts } from '../../api/hooks.ts';
import { formatSize } from '../attachments/fileFormat.ts';
import { paletteFor } from './chartTheme.ts';
import { useECharts } from './useECharts.ts';
import { CHART_PERIODS, chartOption, endedIn, formatSpan, sizeStep, spanStep, type ChartPeriod, type ChartRow, type ChartSeries } from './buildChartOption.ts';
import './BuildCharts.css';

export function PeriodChoice({ value, onChange }: { value: ChartPeriod; onChange: (days: ChartPeriod) => void }) {
  const { t } = useTranslation();
  return (
    <Segmented
      aria-label={t('pipelines.charts.period')}
      value={value}
      onChange={onChange}
      options={CHART_PERIODS.map((days) => ({ value: days, label: t(`pipelines.charts.periods.${days}`) }))}
    />
  );
}

function Figure({ title, option, summary, testId }: { title: string; option: EChartsOption | null; summary: string; testId: string }) {
  const container = useECharts(option);
  const { t } = useTranslation();
  return (
    <figure className="build-charts-figure">
      <figcaption>
        <Typography.Text strong>{title}</Typography.Text>
      </figcaption>
      <div className="build-charts-plot">
        <div ref={container} role="img" aria-label={summary} data-testid={testId} className="build-charts-canvas" />
        {option === null && (
          <Typography.Text type="secondary" className="build-charts-nothing">
            {t('pipelines.charts.notMeasured')}
          </Typography.Text>
        )}
      </div>
    </figure>
  );
}

/**
 * What builds — or, for one machine, the steps it ran — came to over a period: how they ended, how
 * long they waited and took, and what they used, a small chart each. The same figures stand in a table
 * beside the charts, which a screen reader always has and anybody else can switch to.
 */
export default function BuildCharts({ charts }: { charts: PipelineCharts }) {
  const { t, i18n } = useTranslation();
  const { token } = theme.useToken();
  const [asTable, setAsTable] = useState(false);
  const switchId = useId();
  const language = i18n.language;
  const { rows } = charts;
  const total = rows.reduce((sum, row) => sum + endedIn(row), 0);
  const well = rows.reduce((sum, row) => sum + row.succeeded, 0);
  const steps = charts.unit === 'steps';

  const figures = useMemo(() => {
    const palette = paletteFor(token);
    const day = new Intl.DateTimeFormat(language, { day: 'numeric', month: 'short', timeZone: 'UTC' });
    const label = (row: ChartRow) => day.format(new Date(`${row.day}T00:00:00Z`));
    const span = (value: number) => formatSpan(value, language);
    const size = (value: number) => formatSize(value, language);
    const count = (value: number) => new Intl.NumberFormat(language).format(value);
    const results = (series: ChartSeries[]) => chartOption(rows, series, { token, label, format: count, stacked: true });
    const spans = (series: ChartSeries[]) => chartOption(rows, series, { token, label, format: span, step: spanStep });
    const sizes = (series: ChartSeries[]) => chartOption(rows, series, { token, label, format: size, step: sizeStep });
    // Not the brand's own colour: as a fill on the dark page it is too dark to be read as a mark.
    const figure = token.colorInfo;
    const usual = (pick: ChartSeries['pick']): ChartSeries => ({ name: t('pipelines.charts.median'), color: figure, pick });
    const longest = (pick: ChartSeries['pick']): ChartSeries => ({
      name: t('pipelines.charts.longest'),
      color: palette.fit,
      pick,
      dot: true,
    });
    const alone = (name: string, pick: ChartSeries['pick']): ChartSeries => ({ name, color: figure, pick });
    return [
      {
        key: 'results',
        title: t(steps ? 'pipelines.charts.stepsByResult' : 'pipelines.charts.buildsByResult'),
        // The quiet grey of the cancelled lies between the other two, so the two that mean the most
        // never touch.
        option: results([
          { name: t('pipelines.charts.succeeded'), color: token.colorSuccess, pick: (row) => row.succeeded },
          { name: t('pipelines.charts.cancelled'), color: token.colorTextTertiary, pick: (row) => row.cancelled },
          { name: t('pipelines.charts.failed'), color: token.colorError, pick: (row) => row.failed },
        ]),
      },
      {
        key: 'waiting',
        title: t('pipelines.charts.waiting'),
        option: spans([usual((row) => row.waitMedianSeconds), longest((row) => row.waitLongestSeconds)]),
      },
      {
        key: 'duration',
        title: t('pipelines.charts.duration'),
        option: spans([usual((row) => row.durationMedianSeconds), longest((row) => row.durationLongestSeconds)]),
      },
      { key: 'cpu', title: t('pipelines.charts.cpu'), option: spans([alone(t('pipelines.charts.cpu'), (row) => row.cpuSeconds)]) },
      {
        key: 'memory',
        title: t('pipelines.charts.memory'),
        option: sizes([alone(t('pipelines.charts.memory'), (row) => row.peakMemoryBytes)]),
      },
      {
        key: 'stored',
        title: t('pipelines.charts.stored'),
        option: sizes([alone(t('pipelines.charts.stored'), (row) => row.storedBytes)]),
      },
    ];
  }, [rows, steps, token, language, t]);

  if (total === 0) {
    return <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description={t(steps ? 'pipelines.charts.noSteps' : 'pipelines.charts.noBuilds')} />;
  }

  const oldest = charts.oldestBuild == null ? null : new Date(charts.oldestBuild);
  return (
    <Flex vertical gap={12} data-testid="build-charts">
      <Flex justify="space-between" align="center" gap={12} wrap>
        <Typography.Text>
          {t(steps ? 'pipelines.charts.stepTotal' : 'pipelines.charts.total', { count: total, well, share: Math.round((well / total) * 100) })}
        </Typography.Text>
        <Flex align="center" gap={8}>
          <Switch id={switchId} size="small" checked={asTable} onChange={setAsTable} />
          <label htmlFor={switchId}>{t('pipelines.charts.asTable')}</label>
        </Flex>
      </Flex>
      {!asTable && (
        <div className="build-charts-grid">
          {figures.map((figure) => (
            <Figure
              key={figure.key}
              title={figure.title}
              option={figure.option}
              summary={t('pipelines.charts.imageLabel', { title: figure.title })}
              testId={`build-chart-${figure.key}`}
            />
          ))}
        </div>
      )}
      <FiguresTable charts={charts} hidden={!asTable} />
      {oldest !== null && oldest.toISOString().slice(0, 10) > charts.from && (
        <Typography.Text type="secondary">
          {t('pipelines.charts.keptSince', { day: oldest.toLocaleDateString(language, { timeZone: 'UTC' }) })}
        </Typography.Text>
      )}
      <Typography.Text type="secondary">{t('pipelines.charts.note')}</Typography.Text>
    </Flex>
  );
}

/** The charts' figures as text, days with nothing left out; out of sight but not out of reach while the charts are shown. */
function FiguresTable({ charts, hidden }: { charts: PipelineCharts; hidden: boolean }) {
  const { t, i18n } = useTranslation();
  const language = i18n.language;
  const span = (value: number | null) => (value === null ? '—' : formatSpan(value, language));
  const size = (value: number | null) => (value === null ? '—' : formatSize(value, language));
  const columns: [string, (row: ChartRow) => string | number][] = [
    [t('pipelines.charts.succeeded'), (row) => row.succeeded],
    [t('pipelines.charts.failed'), (row) => row.failed],
    [t('pipelines.charts.cancelled'), (row) => row.cancelled],
    [`${t('pipelines.charts.waiting')} (${t('pipelines.charts.median')})`, (row) => span(row.waitMedianSeconds)],
    [`${t('pipelines.charts.waiting')} (${t('pipelines.charts.longest')})`, (row) => span(row.waitLongestSeconds)],
    [`${t('pipelines.charts.duration')} (${t('pipelines.charts.median')})`, (row) => span(row.durationMedianSeconds)],
    [`${t('pipelines.charts.duration')} (${t('pipelines.charts.longest')})`, (row) => span(row.durationLongestSeconds)],
    [t('pipelines.charts.cpu'), (row) => span(row.cpuSeconds)],
    [t('pipelines.charts.memory'), (row) => size(row.peakMemoryBytes)],
    [t('pipelines.charts.stored'), (row) => size(row.storedBytes)],
  ];
  return (
    <div className={hidden ? 'visually-hidden' : 'build-charts-scroll'}>
      <table className="build-charts-table" data-testid="build-charts-table">
        <caption>{t(charts.daysPerRow > 1 ? 'pipelines.charts.tableCaptionWeeks' : 'pipelines.charts.tableCaption')}</caption>
        <thead>
          <tr>
            <th scope="col">{t(charts.daysPerRow > 1 ? 'pipelines.charts.weekFrom' : 'pipelines.charts.day')}</th>
            {columns.map(([title]) => (
              <th key={title} scope="col">
                {title}
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {charts.rows
            .filter((row) => endedIn(row) > 0)
            .map((row) => (
              <tr key={row.day}>
                <th scope="row">{new Date(`${row.day}T00:00:00Z`).toLocaleDateString(language, { timeZone: 'UTC' })}</th>
                {columns.map(([title, read]) => (
                  <td key={title}>{read(row)}</td>
                ))}
              </tr>
            ))}
        </tbody>
      </table>
    </div>
  );
}
