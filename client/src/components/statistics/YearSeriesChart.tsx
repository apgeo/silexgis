// SPDX-License-Identifier: AGPL-3.0-or-later
import { theme } from 'antd';
import { useMemo } from 'react';
import type { EChartsOption } from 'echarts';

import { axisStyle, paletteFor, themedTooltip } from './chartTheme.ts';
import type { YearPoint } from './registryTimeline.ts';
import { useECharts } from './useECharts.ts';

/**
 * One quantity over the years: a bar for each year and a line for how far it had got by then.
 *
 * Nothing is counted here. A run of years the registry joined keeps its own bar in the second
 * colour, because it is wider than its neighbours and would otherwise be read as one busy year.
 */
export function YearSeriesChart({
  points,
  valueLabel,
  soFarLabel,
  joinedNote,
  oneAxis = false,
  height = 300,
  testId,
}: {
  points: readonly YearPoint[];
  valueLabel: string;
  soFarLabel: string;
  /** Said in the tooltip of a joined run. Needed only by a series that can have one. */
  joinedNote?: string;
  /**
   * Both on one scale. Right where the running figure is never far above the yearly one, as the
   * deepest point is; a running total would press the bars into the floor.
   */
  oneAxis?: boolean;
  height?: number;
  testId: string;
}) {
  const { token } = theme.useToken();

  const option = useMemo<EChartsOption | null>(() => {
    if (points.length === 0) return null;
    const palette = paletteFor(token);

    return {
      grid: { left: 64, right: oneAxis ? 24 : 72, top: 48, bottom: 48 },
      xAxis: {
        type: 'category',
        data: points.map((point) => point.label),
        ...axisStyle(token),
        axisLabel: { ...axisStyle(token).axisLabel, hideOverlap: true },
      },
      yAxis: oneAxis
        ? { type: 'value', ...axisStyle(token) }
        : [
            { type: 'value', ...axisStyle(token) },
            // One set of horizontal lines: two would be drawn at two sets of ticks.
            { type: 'value', ...axisStyle(token), splitLine: { show: false } },
          ],
      series: [
        {
          type: 'bar',
          name: valueLabel,
          itemStyle: { color: palette.series[0] },
          data: points.map((point) =>
            point.joined
              ? { value: point.value ?? undefined, itemStyle: { color: palette.series[1] } }
              : { value: point.value ?? undefined }),
        },
        {
          type: 'line',
          name: soFarLabel,
          yAxisIndex: oneAxis ? 0 : 1,
          // Flat between the years and rising at one: the figure was reached in that year and not
          // somewhere on the way to it.
          step: 'end',
          symbol: 'none',
          data: points.map((point) => point.soFar ?? undefined),
          lineStyle: { color: palette.fit, width: 2 },
          itemStyle: { color: palette.fit },
        },
      ],
      legend: { top: 0, textStyle: { color: palette.axisLabel } },
      tooltip: {
        ...themedTooltip(palette),
        trigger: 'axis',
        formatter: (params: unknown) => {
          const first = (params as { dataIndex: number }[])[0];
          const point = first === undefined ? undefined : points[first.dataIndex];
          if (point === undefined) return '';
          const written = (value: number | null) => (value === null ? '—' : value.toLocaleString());
          return [
            point.label,
            `${valueLabel}: ${written(point.value)}`,
            `${soFarLabel}: ${written(point.soFar)}`,
            ...(point.joined && joinedNote !== undefined ? [joinedNote] : []),
          ].join('<br/>');
        },
      },
    };
  }, [points, valueLabel, soFarLabel, joinedNote, oneAxis, token]);

  const container = useECharts(option);
  return <div ref={container} data-testid={testId} style={{ width: '100%', height }} />;
}
