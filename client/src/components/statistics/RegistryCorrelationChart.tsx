// SPDX-License-Identifier: AGPL-3.0-or-later
import { theme } from 'antd';
import { useMemo } from 'react';
import type { EChartsOption } from 'echarts';
import { useTranslation } from 'react-i18next';

import { formatSignificant } from '../../i18n/numberFormat.ts';
import { axisStyle, paletteFor, themedTooltip } from './chartTheme.ts';
import { useECharts } from './useECharts.ts';
import type { CorrelationLine } from './registryCorrelation.ts';

/** One list for every chart without caves, so an absent list is the same one on every drawing. */
const NoCaves: readonly CorrelationCave[] = [];

/** One cave the relationship was fitted through. */
export interface CorrelationCave {
  name: string | null;
  x: number;
  y: number;
}

/**
 * What a point says when it is pointed at: whose it is and its two readings. Built as an element
 * and not as text, because the chart library writes text into the page as markup and a cave's name
 * is whatever somebody typed.
 */
function caveTooltip(cave: CorrelationCave, xLabel: string, yLabel: string, language: string): HTMLElement {
  const box = document.createElement('div');
  for (const [i, text] of [
    cave.name ?? '',
    `${xLabel}: ${formatSignificant(cave.x, language)}`,
    `${yLabel}: ${formatSignificant(cave.y, language)}`,
  ].entries()) {
    const line = document.createElement('div');
    line.textContent = text;
    if (i === 0) line.style.fontWeight = '600';
    box.append(line);
  }
  return box;
}

/**
 * The fitted relationship, drawn as a line over the caves it was fitted through.
 *
 * <p>
 * The points say how well the line describes the caves, which the line alone cannot: the same
 * slope goes through a narrow band and through a cloud. The caves are the ones the registry
 * answered with and no others, and where they have not arrived the line stands without them.
 * </p>
 * <p>
 * The axes are logarithmic exactly when the fit was, because a relationship fitted through the
 * logarithms of two measurements is a straight line only in that form; drawn on linear axes it is
 * a curve, and drawing it straight there would be a different claim about the caves.
 * </p>
 * <p>
 * A line is drawn only when the caller has one to pass. Where the answer supported no fit this
 * component is handed nothing and draws nothing, and the reason is said in words by the page —
 * an empty pair of axes on its own reads as a relationship that is flat.
 * </p>
 */
export function RegistryCorrelationChart({
  line,
  caves = NoCaves,
  logarithmic,
  xLabel,
  yLabel,
  height = 340,
  testId = 'chart-registry-correlation',
}: {
  line: CorrelationLine | null;
  /** The caves the line was fitted through, where they are known. */
  caves?: readonly CorrelationCave[];
  logarithmic: boolean;
  xLabel: string;
  yLabel: string;
  height?: number;
  testId?: string;
}) {
  const { token } = theme.useToken();
  const { i18n } = useTranslation();

  const option = useMemo<EChartsOption | null>(() => {
    if (line === null) return null;
    const palette = paletteFor(token);
    const axis = logarithmic ? ('log' as const) : ('value' as const);

    return {
      grid: { left: 80, right: 32, top: 24, bottom: 72 },
      xAxis: {
        type: axis,
        name: xLabel,
        nameLocation: 'middle',
        nameGap: 44,
        ...axisStyle(token),
      },
      yAxis: {
        type: axis,
        name: yLabel,
        nameLocation: 'middle',
        nameGap: 60,
        ...axisStyle(token),
      },
      tooltip: {
        ...themedTooltip(palette),
        trigger: 'item',
        formatter: (params: unknown) => {
          const at = params as { seriesType?: string; dataIndex?: number };
          const cave = at.seriesType === 'scatter' ? caves[at.dataIndex ?? -1] : undefined;
          return cave === undefined ? '' : caveTooltip(cave, xLabel, yLabel, i18n.language);
        },
      },
      series: [
        ...(caves.length > 0
          ? [
              {
                type: 'scatter' as const,
                symbolSize: 7,
                data: caves.map((cave) => [cave.x, cave.y]),
                // See-through, so a crowd of caves in one place looks like a crowd.
                itemStyle: { color: palette.series[0], opacity: 0.45 },
              },
            ]
          : []),
        {
          type: 'line',
          name: yLabel,
          symbol: 'none',
          data: line.map(([x, y]) => [x, y]),
          z: 3,
          lineStyle: { color: palette.fit },
          itemStyle: { color: palette.fit },
        },
      ],
    };
  }, [line, caves, logarithmic, xLabel, yLabel, token, i18n.language]);

  const container = useECharts(option);
  return <div ref={container} data-testid={testId} style={{ width: '100%', height }} />;
}
