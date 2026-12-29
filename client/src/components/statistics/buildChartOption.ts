// SPDX-License-Identifier: AGPL-3.0-or-later
import type { GlobalToken } from 'antd';
import type { EChartsOption } from 'echarts';
import type { PipelineCharts } from '../../api/hooks.ts';
import { axisStyle, paletteFor, themedTooltip } from './chartTheme.ts';

export type ChartRow = PipelineCharts['rows'][number];

/** The periods the server answers for, in days. */
export const CHART_PERIODS = [7, 30, 90, 364] as const;
export type ChartPeriod = (typeof CHART_PERIODS)[number];

/** One thing a chart draws: its words, its colour, and the figure of a row, null where nothing was measured. */
export interface ChartSeries {
  name: string;
  color: string;
  pick: (row: ChartRow) => number | null;
  /** Drawn as a dot over the bars instead of as a bar: the longest beside the usual. */
  dot?: boolean;
}

/** A span of time short enough for an axis: seconds, then minutes, then hours. */
export function formatSpan(seconds: number, language: string): string {
  const figure = (value: number, digits: number) => new Intl.NumberFormat(language, { maximumFractionDigits: digits }).format(value);
  if (seconds < 90) return `${figure(seconds, seconds < 10 ? 1 : 0)} s`;
  if (seconds < 5400) return `${figure(seconds / 60, 0)} min`;
  return `${figure(seconds / 3600, 1)} h`;
}

/** How many of a row ended, whatever the result. */
export const endedIn = (row: ChartRow) => row.succeeded + row.failed + row.cancelled;

/**
 * One small chart: a bar per row, stacked where the series are parts of one count, with dots over the
 * bars for a series that is their extreme. One value axis, always from nought. Colours come from the
 * theme in force, so the same chart reads on a light page and on a dark one.
 */
export function chartOption(
  rows: readonly ChartRow[],
  series: readonly ChartSeries[],
  { token, label, format, stacked = false }: {
    token: GlobalToken;
    label: (row: ChartRow) => string;
    format: (value: number) => string;
    stacked?: boolean;
  },
): EChartsOption | null {
  if (rows.length === 0 || series.every((s) => rows.every((row) => !s.pick(row)))) return null;
  const palette = paletteFor(token);
  const axis = axisStyle(token);
  return {
    grid: { left: 64, right: 12, top: 12, bottom: series.length > 1 ? 56 : 32 },
    xAxis: { type: 'category', data: rows.map(label), ...axis, axisTick: { show: false } },
    yAxis: {
      type: 'value',
      min: 0,
      ...(stacked ? { minInterval: 1 } : {}),
      ...axis,
      axisLabel: { ...axis.axisLabel, formatter: (value: number) => format(value) },
    },
    series: series.map((s) =>
      s.dot
        ? {
            type: 'scatter' as const,
            name: s.name,
            symbolSize: 8,
            itemStyle: { color: s.color, borderColor: token.colorBgContainer, borderWidth: 1 },
            data: rows.map(s.pick),
          }
        : {
            type: 'bar' as const,
            name: s.name,
            ...(stacked ? { stack: 'count' } : {}),
            barMaxWidth: 28,
            // The surface's own colour round each part keeps two touching parts apart without
            // leaning on their colours alone.
            itemStyle: { color: s.color, borderColor: token.colorBgContainer, borderWidth: stacked && rows.length <= 60 ? 1 : 0 },
            data: rows.map(s.pick),
          },
    ),
    ...(series.length > 1 ? { legend: { bottom: 0, textStyle: { color: palette.axisLabel } } } : {}),
    tooltip: {
      trigger: 'axis',
      ...themedTooltip(palette),
      valueFormatter: (value: unknown) => (typeof value === 'number' ? format(value) : '—'),
    },
  };
}
