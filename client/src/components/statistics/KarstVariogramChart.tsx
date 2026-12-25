// SPDX-License-Identifier: AGPL-3.0-or-later
import { useMemo } from 'react';
import { theme } from 'antd';
import type { EChartsOption } from 'echarts';
import { useTranslation } from 'react-i18next';

import type { KarstVariogram } from '../../api/hooks.ts';
import { formatSignificant } from '../../i18n/numberFormat.ts';
import { axisStyle, paletteFor, themedTooltip } from './chartTheme.ts';
import { useECharts } from './useECharts.ts';
import { variogramLine } from './variogramLine.ts';

/**
 * How much the sizes of two places differ with the way between them: what an estimate of the sizes
 * nobody measured rests on. Where the points lie flat from the start, a near station says no more of
 * a place than a far one.
 */
export default function KarstVariogramChart({ width, height }: { width: KarstVariogram; height: KarstVariogram }) {
  const { t, i18n } = useTranslation();
  const { token } = theme.useToken();

  const option = useMemo<EChartsOption>(() => {
    const palette = paletteFor(token);
    const both = [
      { name: t('statistics.analyses.variogram.width'), of: width, colour: palette.series[0] },
      { name: t('statistics.analyses.variogram.height'), of: height, colour: palette.series[1] },
    ];
    const axis = (which: 'x' | 'y') => ({
      type: 'value' as const,
      name: t(`statistics.analyses.variogram.${which}`),
      nameLocation: 'middle' as const,
      ...axisStyle(token),
    });
    return {
      grid: { left: 72, right: 16, top: 32, bottom: 48 },
      legend: { top: 0, textStyle: { color: palette.axisLabel } },
      xAxis: { ...axis('x'), min: 0, nameGap: 28 },
      yAxis: { ...axis('y'), min: 0, nameGap: 52 },
      // The points and the curve of one size share a name, so that the legend switches them together.
      series: both.flatMap(({ name, of, colour }) => [
        {
          type: 'scatter' as const,
          name,
          symbolSize: 8,
          itemStyle: { color: colour },
          data: of.points.flatMap(({ x, y }) => (typeof x === 'number' && typeof y === 'number' ? [[x, y]] : [])),
        },
        {
          type: 'line' as const,
          name,
          showSymbol: false,
          silent: true,
          lineStyle: { color: colour },
          itemStyle: { color: colour },
          data: variogramLine(of),
        },
      ]),
      tooltip: {
        ...themedTooltip(palette),
        trigger: 'item',
        formatter: (params: unknown) => {
          const [x, y] = (params as { value: number[] }).value;
          return `${formatSignificant(x, i18n.language)} m · ${formatSignificant(y, i18n.language)}`;
        },
      },
    };
  }, [width, height, token, t, i18n.language]);

  const container = useECharts(option);
  return <div ref={container} data-testid="karst-variogram" style={{ width: '100%', height: 280 }} />;
}
